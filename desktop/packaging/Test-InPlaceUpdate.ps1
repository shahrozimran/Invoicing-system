param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$ReleaseDirectory,
    [switch]$VerifyFirstTimeSetup
)

$ErrorActionPreference = 'Stop'
$previous = '1.0.5'
$directory = Join-Path $env:RUNNER_TEMP 'fbr installed smoke'
$previousName = "FBR-Invoicing-Setup-$previous-win-x64.exe"
$previousUrl = "https://github.com/shahrozimran/Invoicing-system/releases/download/v$previous/$previousName"
$previousInstaller = Join-Path $ReleaseDirectory $previousName
$installer = Join-Path $ReleaseDirectory "FBR-Invoicing-Setup-$Version-win-x64.exe"
$key = 'HKCU:/Software/Microsoft/Windows/CurrentVersion/Uninstall/FBRInvoicing.Windows_is1'
$exe = Join-Path $directory 'FbrInvoicing.Desktop.exe'
$api = 'http://127.0.0.1:5075/api/v1'

function Wait-ForSuccessfulProcess($Process, [string]$Name) {
    if (-not $Process.WaitForExit(150000)) { throw "$Name timed out." }
    if ($Process.ExitCode -ne 0) { throw "$Name failed with exit code $($Process.ExitCode)." }
}

function Confirm-InstalledVersion([string]$Expected) {
    $entry = Get-ItemProperty -LiteralPath $key
    if ($entry.DisplayVersion -ne $Expected -or $entry.InstallLocation.TrimEnd('\') -ne $directory) {
        throw "Expected version $Expected in the original install directory."
    }
}

function Confirm-DemoStarts {
    $demo = Start-Process -FilePath $exe -ArgumentList '--verify-local-demo' -WindowStyle Hidden -PassThru
    Wait-ForSuccessfulProcess $demo 'The installed demo'
}

function Get-DemoAuthorization {
    $login = Invoke-RestMethod "$api/development/sign-in" -Method Post -ContentType 'application/json' -Body (
        @{ userId = 'DEV-ALPHA'; password = 'InvoiceDemo-26!' } | ConvertTo-Json
    )
    return @{ Authorization = "Bearer $($login.accessToken)" }
}

function Find-ReopenedApp([string]$Path) {
    for ($attempt = 0; $attempt -lt 45; $attempt++) {
        $app = Get-Process FbrInvoicing.Desktop -ErrorAction SilentlyContinue | Where-Object Path -EQ $Path | Select-Object -First 1
        if ($app -and $app.MainWindowHandle -ne [IntPtr]::Zero) { return $app }
        Start-Sleep -Milliseconds 300
    }
    throw 'Setup did not reopen FBR Invoicing.'
}

if ($VerifyFirstTimeSetup) {
    $defaultDirectory = Join-Path $env:LOCALAPPDATA 'Programs/FBR Invoicing'
    if ((Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath $defaultDirectory)) {
        throw 'The first-time setup test requires a fresh Windows runner.'
    }
    $bootstrapLog = Join-Path $ReleaseDirectory 'first-time.log'
    $placeholder = Start-Process -FilePath 'pwsh' -ArgumentList '-NoProfile -Command Start-Sleep -Seconds 5' -WindowStyle Hidden -PassThru
    $bootstrapArgs = '/VERYSILENT /SP- /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /FBRBootstrap=1 /FBRWaitForPid={0} /LOG="{1}"' -f $placeholder.Id, $bootstrapLog
    $bootstrap = Start-Process -FilePath $installer -ArgumentList $bootstrapArgs -WindowStyle Hidden -PassThru
    try {
        Wait-ForSuccessfulProcess $bootstrap 'The first-time setup'
    } catch {
        if (Test-Path -LiteralPath $bootstrapLog) { Get-Content -LiteralPath $bootstrapLog -Tail 40 }
        throw
    }
    $registered = Get-ItemProperty -LiteralPath $key
    if ($registered.DisplayVersion -ne $Version -or $registered.InstallLocation.TrimEnd('\') -ne $defaultDirectory) {
        throw 'First-time setup did not register the new version in the per-user folder.'
    }
    $fresh = Find-ReopenedApp (Join-Path $defaultDirectory 'FbrInvoicing.Desktop.exe')
    if (-not $placeholder.HasExited -or -not $fresh.CloseMainWindow() -or -not $fresh.WaitForExit(15000)) {
        throw 'First-time setup did not complete its restart.'
    }
    $uninstall = Start-Process -FilePath (Join-Path $defaultDirectory 'unins000.exe') -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -WindowStyle Hidden -PassThru
    Wait-ForSuccessfulProcess $uninstall 'The test installation cleanup'
    if (Test-Path -LiteralPath $key) { throw 'The first-time test registration was not cleaned up.' }
    Write-Output "Verified first-time in-app setup and restart for $Version."
}

$publishedChecksum = Invoke-RestMethod "$previousUrl.sha256" -TimeoutSec 30
if ($publishedChecksum -notmatch ('^([a-f0-9]{64})\s+' + [regex]::Escape($previousName) + '\s*$')) {
    throw 'The baseline release checksum was unavailable.'
}
$expectedHash = $Matches[1]
Invoke-WebRequest $previousUrl -OutFile $previousInstaller -TimeoutSec 150
if ((Get-FileHash -LiteralPath $previousInstaller -Algorithm SHA256).Hash -ne $expectedHash) {
    throw 'The baseline installer did not match its checksum.'
}

$argsForSetup = '/VERYSILENT /SP- /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /DIR="{0}"' -f $directory
$baseline = Start-Process -FilePath $previousInstaller -ArgumentList $argsForSetup -WindowStyle Hidden -PassThru
Wait-ForSuccessfulProcess $baseline 'The baseline installer'
Confirm-InstalledVersion $previous
Confirm-DemoStarts

$sample = [guid]::NewGuid()
$title = 'Saved before the in-place update'
Invoke-RestMethod "$api/todo/items/$sample" -Method Put -ContentType 'application/json' -Headers (Get-DemoAuthorization) -Body (
    @{
        expectedRevision = [guid]::Empty
        fields = @{ title = $title; stage = 'inbox'; highPriority = $false; archived = $false }
    } | ConvertTo-Json -Depth 4
) | Out-Null

$placeholder = Start-Process -FilePath 'pwsh' -ArgumentList '-NoProfile -Command Start-Sleep -Seconds 8' -WindowStyle Hidden -PassThru
$installerLog = Join-Path $ReleaseDirectory 'upgrade.log'
$updateArgs = '{0} /FBRUpdate=1 /FBRWaitForPid={1} /LOG="{2}"' -f $argsForSetup, $placeholder.Id, $installerLog
$update = Start-Process -FilePath $installer -ArgumentList $updateArgs -WindowStyle Hidden -PassThru
try {
    Wait-ForSuccessfulProcess $update 'The in-place updater'
} catch {
    if (Test-Path -LiteralPath $installerLog) { Get-Content -LiteralPath $installerLog -Tail 40 }
    throw
}
if (-not $placeholder.HasExited) { throw 'The updater did not wait for the closing application.' }
Confirm-InstalledVersion $Version

$null = Find-ReopenedApp $exe
Confirm-DemoStarts
$tasks = Invoke-RestMethod "$api/todo" -Headers (Get-DemoAuthorization)
if (-not ($tasks.items | Where-Object { $_.id -eq $sample -and $_.fields.title -eq $title })) {
    throw 'The saved task was missing after updating.'
}
Write-Output "Verified an in-place update from $previous to $Version. The app reopened and retained the saved task."
