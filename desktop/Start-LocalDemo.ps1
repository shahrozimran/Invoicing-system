param(
    [string]$PostgresBin = (Join-Path $env:LOCALAPPDATA 'FbrInvoicing/PostgreSQL/bin'),
    [ValidateSet('Debug','Release')]
    [string]$DesktopConfiguration = 'Release',
    [switch]$BackendOnly,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent $PSScriptRoot
$demoDirectory = Join-Path $env:LOCALAPPDATA 'FbrInvoicing/Demo'
$pgData = Join-Path $demoDirectory 'postgres-data'
$passwordFile = Join-Path $demoDirectory 'postgres-password.txt'
$apiPidFile = Join-Path $demoDirectory 'api.pid'
$apiPort = 5075
$pgPort = 55436
$database = 'fbr_desktop_demo'
$dbUser = 'fbrdemo'
$demoPassword = 'InvoiceDemo-26!'

if (-not (Test-Path -LiteralPath (Join-Path $PostgresBin 'pg_ctl.exe'))) {
    $installedPostgres = Get-Command pg_ctl.exe -ErrorAction SilentlyContinue
    if ($installedPostgres) {
        $PostgresBin = Split-Path -Parent $installedPostgres.Source
    } else {
        throw 'PostgreSQL tools are required. Pass the PostgreSQL bin folder with -PostgresBin.'
    }
}

New-Item -ItemType Directory -Path $demoDirectory -Force | Out-Null
if (-not (Test-Path -LiteralPath $passwordFile)) {
    if (Test-Path -LiteralPath (Join-Path $pgData 'PG_VERSION')) {
        throw 'The database password file is missing from the existing demo directory.'
    }
    $dbSecret = [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
    Set-Content -LiteralPath $passwordFile -Value $dbSecret -NoNewline -Encoding ascii
}
$dbSecret = Get-Content -LiteralPath $passwordFile -Raw
if (-not (Test-Path -LiteralPath (Join-Path $pgData 'PG_VERSION'))) {
    & (Join-Path $PostgresBin 'initdb.exe') -D $pgData -U $dbUser --encoding=UTF8 --locale=C --auth=scram-sha-256 --pwfile=$passwordFile
    if ($LASTEXITCODE -ne 0) { throw 'PostgreSQL initialization failed.' }
}

& (Join-Path $PostgresBin 'pg_ctl.exe') status -D $pgData | Out-Null
if ($LASTEXITCODE -ne 0) {
    & (Join-Path $PostgresBin 'pg_ctl.exe') start -D $pgData -o "-p $pgPort -h 127.0.0.1" -l (Join-Path $demoDirectory 'postgres.log') -w
    if ($LASTEXITCODE -ne 0) { throw "PostgreSQL could not start. See $demoDirectory/postgres.log." }
}

$previousPassword = $env:PGPASSWORD
try {
    $env:PGPASSWORD = $dbSecret
    $exists = & (Join-Path $PostgresBin 'psql.exe') -h 127.0.0.1 -p $pgPort -U $dbUser -d postgres -X -qAt -v ON_ERROR_STOP=1 -c "select 1 from pg_database where datname = '$database'"
    if ($LASTEXITCODE -ne 0) { throw 'Could not connect to the local demo database server.' }
    if ($exists -ne '1') {
        & (Join-Path $PostgresBin 'createdb.exe') -h 127.0.0.1 -p $pgPort -U $dbUser $database
        if ($LASTEXITCODE -ne 0) { throw 'Could not create the local demo database.' }
    }
} finally {
    $env:PGPASSWORD = $previousPassword
}

$listener = Get-NetTCPConnection -LocalPort $apiPort -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
if ($listener) {
    $expectedPid = if (Test-Path -LiteralPath $apiPidFile) { Get-Content -LiteralPath $apiPidFile -Raw }
    if ("$($listener.OwningProcess)" -ne $expectedPid) {
        throw "Port $apiPort is in use by another process."
    }
} else {
    $apiProject = Join-Path $workspace 'cloud/FbrInvoicing.Api'
    if (-not $NoBuild) {
        dotnet build $apiProject --nologo
        if ($LASTEXITCODE -ne 0) { throw 'The cloud backend did not build.' }
    }
    $apiDll = Join-Path $apiProject 'bin/Debug/net10.0/FbrInvoicing.Api.dll'
    if (-not (Test-Path -LiteralPath $apiDll)) { throw 'The built API was not found.' }
    $apiProcess = Start-Process -FilePath 'dotnet' -ArgumentList ('"{0}" --urls http://127.0.0.1:{1}' -f $apiDll, $apiPort) -WorkingDirectory $apiProject -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $demoDirectory 'api.log') -RedirectStandardError (Join-Path $demoDirectory 'api-error.log') -Environment @{
        ASPNETCORE_ENVIRONMENT = 'Development'
        DOTNET_ENVIRONMENT = 'Development'
        ConnectionStrings__Invoicing = "Host=127.0.0.1;Port=$pgPort;Database=$database;Username=$dbUser;Password=$dbSecret"
        DevelopmentLogin__Enabled = 'true'
        DevelopmentLogin__SeedPassword = $demoPassword
    }
    Set-Content -LiteralPath $apiPidFile -Value $apiProcess.Id -NoNewline -Encoding ascii
}

$ready = $false
foreach ($attempt in 1..40) {
    try {
        $ready = (Invoke-WebRequest "http://127.0.0.1:$apiPort/health/ready" -SkipHttpErrorCheck -TimeoutSec 2).StatusCode -eq 200
    } catch {
        $ready = $false
    }
    if ($ready) { break }
    Start-Sleep -Milliseconds 500
}
if (-not $ready) { throw "The demo API did not become ready. See $demoDirectory/api.log and api-error.log." }

if (-not $BackendOnly) {
    $desktopProject = Join-Path $PSScriptRoot 'FbrInvoicing.Desktop'
    if (-not $NoBuild) {
        dotnet build $desktopProject --configuration $DesktopConfiguration -p:LocalDevelopmentClient=true --nologo
        if ($LASTEXITCODE -ne 0) { throw 'The desktop application did not build.' }
    }
    $desktopExe = Join-Path $desktopProject "bin/$DesktopConfiguration/net10.0-windows/FbrInvoicing.Desktop.exe"
    Start-Process -FilePath $desktopExe -WorkingDirectory (Split-Path -Parent $desktopExe) -ErrorAction Stop
}

Write-Output "Local demo is ready at http://127.0.0.1:$apiPort."
