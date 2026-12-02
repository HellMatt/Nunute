param(
    [string]$Version
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$CsprojPath = Join-Path $PSScriptRoot "Nunute.csproj"
$AboutPath  = Join-Path $PSScriptRoot "AboutWindow.xaml"
$OutputDir  = Join-Path $PSScriptRoot "publish-usb"

if (-not (Test-Path $CsprojPath)) {
    Write-Host "Fichier introuvable : $CsprojPath" -ForegroundColor Red
    exit 1
}

# Lecture de la version actuelle dans Nunute.csproj
$csprojContent = Get-Content $CsprojPath -Raw -Encoding UTF8
$currentVersion = "1.0.0"
if ($csprojContent -match '<Version>([^<]+)</Version>') {
    $currentVersion = $Matches[1].Trim()
}

# Sélection de la version cible (paramètre CLI ou saisie interactive)
if ([string]::IsNullOrWhiteSpace($Version)) {
    $inputVersion = Read-Host "Numéro de version à compiler [actuelle : $currentVersion] (Entrée pour conserver)"
    $targetVersion = if ([string]::IsNullOrWhiteSpace($inputVersion)) { $currentVersion } else { $inputVersion.Trim() }
} else {
    $targetVersion = $Version.Trim()
}

# Suppression d'un éventuel préfixe "v" (ex. v1.0.2 -> 1.0.2)
$targetVersion = $targetVersion -replace '^[vV]', ''

if ($targetVersion -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') {
    Write-Host "Format de version invalide : '$targetVersion' (attendu : X.Y.Z, ex. 1.0.2)" -ForegroundColor Red
    exit 1
}

# Mise à jour de Nunute.csproj et AboutWindow.xaml (UTF-8 sans BOM)
$utf8NoBom = New-Object System.Text.UTF8Encoding $false
$versionChanged = $false

$updatedCsproj = $csprojContent -replace '<Version>[^<]+</Version>', "<Version>$targetVersion</Version>"
if ($updatedCsproj -ne $csprojContent) {
    [System.IO.File]::WriteAllText($CsprojPath, $updatedCsproj, $utf8NoBom)
    Write-Host "Nunute.csproj mis à jour -> v$targetVersion" -ForegroundColor Yellow
    $versionChanged = $true
}

if (Test-Path $AboutPath) {
    $aboutContent = Get-Content $AboutPath -Raw -Encoding UTF8
    $updatedAbout = $aboutContent -replace 'Version \d+\.\d+\.\d+(\.\d+)?', "Version $targetVersion"
    if ($updatedAbout -ne $aboutContent) {
        [System.IO.File]::WriteAllText($AboutPath, $updatedAbout, $utf8NoBom)
        Write-Host "AboutWindow.xaml mis à jour -> Version $targetVersion" -ForegroundColor Yellow
        $versionChanged = $true
    }
}

Write-Host "=== Nettoyage des builds précédents ===" -ForegroundColor Cyan
if (Test-Path $OutputDir) {
    Remove-Item $OutputDir -Recurse -Force
}
dotnet clean -c Release --nologo -v quiet

Write-Host "=== Compilation portable autonome v$targetVersion (win-x64 Single-File) ===" -ForegroundColor Cyan
dotnet publish $CsprojPath -c Release -r win-x64 --self-contained true `
    -p:Version=$targetVersion `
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
Write-Host "Publication v$targetVersion terminée avec succès ($SizeMo Mo) :" -ForegroundColor Green
Write-Host " -> $ExePath" -ForegroundColor White

if ($versionChanged) {
    Write-Host ""
    Write-Host "Pour publier cette version sur GitHub :" -ForegroundColor Cyan
    Write-Host "  git add Nunute.csproj AboutWindow.xaml" -ForegroundColor Gray
    Write-Host "  git commit -m `"Bump version to v$targetVersion`"" -ForegroundColor Gray
    Write-Host "  git push origin main" -ForegroundColor Gray
    Write-Host "  git tag -a v$targetVersion -m `"Release v$targetVersion`"" -ForegroundColor Gray
    Write-Host "  git push origin v$targetVersion" -ForegroundColor Gray
}