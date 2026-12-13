param(
    [ValidatePattern('^\d{1,4}\.\d{1,4}\.\d{1,5}$')]
    [string]$Version = '1.0.0',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../artifacts'),
    [string]$PostgresArchive,
    [string]$InnoCompiler,
    [switch]$Portable
)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$output = New-Item -ItemType Directory -Path $OutputDirectory -Force
$release = New-Item -ItemType Directory -Path (Join-Path $output.FullName ("package-$Version-" + [guid]::NewGuid().ToString('N')))
$payload = Join-Path $release.FullName 'payload'
$api = Join-Path $payload "Demo/Api-$Version"
$db = Join-Path $payload 'Demo/PostgreSQL-17.12'
$postgresUrl = 'https://get.enterprisedb.com/postgresql/postgresql-17.12-1-windows-x64-binaries.zip'
$expectedHash = 'a2cd8a774389347b70be7748ac4a37ef43cb6ee539c5fc3e85ae264b15e4a04c'

if (-not $PostgresArchive) {
    $PostgresArchive = Join-Path $output.FullName 'postgresql-17.12-1-windows-x64-binaries.zip'
    if (-not (Test-Path -LiteralPath $PostgresArchive)) {
        $partial = Join-Path $release.FullName 'postgresql-download.zip'
        Invoke-WebRequest -Uri $postgresUrl -OutFile $partial -TimeoutSec 270 -MaximumRetryCount 2
        if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $expectedHash) {
            throw 'The downloaded PostgreSQL archive did not match the expected SHA-256.'
        }
        Move-Item -LiteralPath $partial -Destination $PostgresArchive
    }
}
if ((Get-FileHash -LiteralPath $PostgresArchive -Algorithm SHA256).Hash -ne $expectedHash) {
    throw 'The PostgreSQL archive did not match the expected SHA-256.'
}

dotnet publish (Join-Path $workspace 'desktop/FbrInvoicing.Desktop') --configuration Release --runtime win-x64 --self-contained -p:Version=$Version -o $payload
if ($LASTEXITCODE -ne 0) { throw 'The Windows app could not be published.' }
dotnet publish (Join-Path $workspace 'cloud/FbrInvoicing.Api') --configuration Release --runtime win-x64 --self-contained -p:Version=$Version -o $api
if ($LASTEXITCODE -ne 0) { throw 'The demo backend could not be published.' }

$archivePath = (Resolve-Path -LiteralPath $PostgresArchive).Path
$zip = [IO.Compression.ZipFile]::OpenRead($archivePath)
try {
    $destinationRoot = [IO.Path]::GetFullPath($db) + [IO.Path]::DirectorySeparatorChar
    foreach ($entry in $zip.Entries) {
        if (-not $entry.Name -or $entry.FullName -notmatch '^pgsql/(share/.+|bin/[^/]+\.dll|bin/(createdb|initdb|pg_ctl|postgres|psql)\.exe|lib/(dict_snowball|plpgsql)\.dll|server_license\.txt|commandlinetools_3rd_party_licenses\.txt)$') { continue }
        $destination = [IO.Path]::GetFullPath((Join-Path $db $entry.FullName.Substring(6)))
        if (-not $destination.StartsWith($destinationRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected PostgreSQL archive path.' }
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destination, $false)
    }
} finally {
    $zip.Dispose()
}

if ($Portable) {
    $asset = Join-Path $output.FullName "FBR-Invoicing-$Version-win-x64.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($payload, $asset, [IO.Compression.CompressionLevel]::Fastest, $false)
} else {
    if (-not $InnoCompiler) {
        $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
        $InnoCompiler = if ($command) { $command.Source } else { Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe' }
    }
    if (-not (Test-Path -LiteralPath $InnoCompiler)) { throw 'Inno Setup 6 is required to compile the Windows installer.' }
    $icon = Join-Path $workspace 'desktop/FbrInvoicing.Desktop/Assets/FbrInvoicing.ico'
    & $InnoCompiler "/DAppVersion=$Version" "/DPayload=$payload" "/DOutputDirectory=$($output.FullName)" "/DAppIcon=$icon" (Join-Path $PSScriptRoot 'FbrInvoicing.iss')
    if ($LASTEXITCODE -ne 0) { throw 'The Windows installer could not be compiled.' }
    $asset = Join-Path $output.FullName "FBR-Invoicing-Setup-$Version-win-x64.exe"
}
if (-not (Test-Path -LiteralPath $asset)) { throw 'The expected Windows download is missing.' }
$hash = (Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$asset.sha256" -Value "$hash  $([IO.Path]::GetFileName($asset))" -Encoding ascii
Write-Output $asset
