$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$OutputDir = Join-Path $PSScriptRoot "publish-usb"

Write-Host "=== Nettoyage des builds précédents ===" -ForegroundColor Cyan
if (Test-Path $OutputDir) {
    Remove-Item $OutputDir -Recurse -Force
}
dotnet clean -c Release --nologo -v quiet

Write-Host "=== Compilation portable autonome (win-x64 Single-File) ===" -ForegroundColor Cyan
dotnet publish -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $OutputDir

if ($LASTEXITCODE -ne 0) {
    Write-Host "Échec de la compilation." -ForegroundColor Red
    exit $LASTEXITCODE
}

# Copie optionnelle de la configuration personnalisée si elle existe dans le dossier Debug
$DebugConfig = Join-Path $PSScriptRoot "bin\Debug\net8.0-windows\apps.json"
if (Test-Path $DebugConfig) {
    Copy-Item $DebugConfig -Destination (Join-Path $OutputDir "apps.json") -Force
    Write-Host "Fichier apps.json copié dans publish-usb." -ForegroundColor DarkGray
}

$ExePath = Join-Path $OutputDir "Nunute.exe"
$SizeMo = [math]::Round((Get-Item $ExePath).Length / 1MB, 1)

Write-Host ""
Write-Host "Publication terminée avec succès ($SizeMo Mo) :" -ForegroundColor Green
Write-Host " -> $ExePath" -ForegroundColor White