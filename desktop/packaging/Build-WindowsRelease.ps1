param(
    [ValidatePattern('^\d{1,4}\.\d{1,4}\.\d{1,5}$')]
    [string]$Version = '1.0.0',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../artifacts'),
    [string]$InnoCompiler,
    [switch]$Portable
)

$ErrorActionPreference = 'Stop'
$workspace = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$output = New-Item -ItemType Directory -Path $OutputDirectory -Force
$release = New-Item -ItemType Directory -Path (Join-Path $output.FullName ("package-$Version-" + [guid]::NewGuid().ToString('N')))
$payload = Join-Path $release.FullName 'payload'
dotnet publish (Join-Path $workspace 'desktop/FbrInvoicing.Desktop') --configuration Release --runtime win-x64 --self-contained -p:Version=$Version -p:LocalDevelopmentClient=false -o $payload
if ($LASTEXITCODE -ne 0) { throw 'The Windows app could not be published.' }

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
