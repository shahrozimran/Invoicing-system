param(
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9.-]*$')]
    [string]$Version = '0.1.0'
)

$ErrorActionPreference = 'Stop'
$cloud = Split-Path -Parent $PSScriptRoot
$project = Join-Path $cloud 'FbrInvoicing.Api/FbrInvoicing.Api.csproj'
$artifacts = Join-Path $cloud 'artifacts'
$package = Join-Path $artifacts "fbr-invoicing-api-$Version.zip"
$publishDirectory = Join-Path $artifacts ("publish-" + [guid]::NewGuid().ToString('N'))

if (Test-Path -LiteralPath $package) {
    throw "A package for version $Version already exists."
}

dotnet publish $project -c Release --no-self-contained -p:UseAppHost=false -o $publishDirectory
if ($LASTEXITCODE -ne 0) {
    throw 'The .NET publish failed.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($publishDirectory, $package)
Write-Output $package
