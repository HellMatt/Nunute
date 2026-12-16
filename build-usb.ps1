param(
    [string]$Version,
    [switch]$Release,
    [string]$Message
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$CsprojPath = Join-Path $PSScriptRoot "Nunute.csproj"
$AboutPath  = Join-Path $PSScriptRoot "AboutWindow.xaml"
$OutputDir  = Join-Path $PSScriptRoot "publish-usb"

function Invoke-Git {
    param([string[]]$GitArgs)
    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        & git @GitArgs
        if ($LASTEXITCODE -ne 0) {
            throw "La commande 'git $($GitArgs -join ' ')' a échoué (code $LASTEXITCODE)."
        }
    } finally {
        $ErrorActionPreference = $prevPref
    }
}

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
$escapedReleaseMessage = ($Message -replace '"', '\"' -replace ';', '%3B')

dotnet publish $CsprojPath -c Release -r win-x64 --self-contained true `
    -p:Version=$targetVersion `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $OutputDir
	
if (-not [string]::IsNullOrWhiteSpace($Message)) {
    $env:ReleaseMessage = $Message
}

try {
    dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$OutputDir"
    if ($LASTEXITCODE -ne 0) { throw "Échec de la compilation." }
}
finally {
    Remove-Item Env:ReleaseMessage -ErrorAction SilentlyContinue
}

if ($LASTEXITCODE -ne 0) {
    Write-Host "Échec de la compilation." -ForegroundColor Red
    exit $LASTEXITCODE
}

# Copie optionnelle de la configuration personnalisée si elle existe dans le dossier Debug
$DebugConfig = Join-Path $PSScriptRoot "bin\Debug\net8.0-windows\Nunute\apps.json"
if (-not (Test-Path $DebugConfig)) {
    $DebugConfig = Join-Path $PSScriptRoot "bin\Debug\net8.0-windows\apps.json"
}
if (Test-Path $DebugConfig) {
    $PublishDataDir = Join-Path $OutputDir "Nunute"
    New-Item -ItemType Directory -Path $PublishDataDir -Force | Out-Null
    Copy-Item $DebugConfig -Destination (Join-Path $PublishDataDir "apps.json") -Force
    Write-Host "Fichier apps.json copié dans publish-usb\Nunute." -ForegroundColor DarkGray
}

$ExePath = Join-Path $OutputDir "Nunute.exe"
$SizeMo = [math]::Round((Get-Item $ExePath).Length / 1MB, 1)

Write-Host ""
Write-Host "Publication locale v$targetVersion terminée avec succès ($SizeMo Mo) :" -ForegroundColor Green
Write-Host " -> $ExePath" -ForegroundColor White

# Publication automatique sur GitHub (commit + tag + push) si -Release est spécifié
if ($Release) {
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
        Write-Host "Git n'est pas disponible dans le PATH." -ForegroundColor Red
        exit 1
    }

    $tagName = "v$targetVersion"
    $releaseMsg = if ([string]::IsNullOrWhiteSpace($Message)) { "Release $tagName" } else { $Message.Trim() }

    Write-Host ""
    Write-Host "=== Publication GitHub ($tagName) ===" -ForegroundColor Cyan

    Invoke-Git @("add", "-A")

    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    & git diff --cached --quiet
    $hasStagedChanges = ($LASTEXITCODE -ne 0)
    $ErrorActionPreference = $prevPref

    if ($hasStagedChanges) {
        Invoke-Git @("commit", "-m", $releaseMsg)
    } else {
        Write-Host "Aucune nouvelle modification à commiter, poursuite vers le push..." -ForegroundColor DarkGray
    }

    Invoke-Git @("push", "origin", "main")

    # Remplace le tag s'il existait déjà localement ou sur origin
    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $localTagExists = (& git tag -l $tagName)
    $remoteTagExists = (& git ls-remote --tags origin "refs/tags/$tagName")
    $ErrorActionPreference = $prevPref

    if (-not [string]::IsNullOrWhiteSpace($localTagExists)) {
        Write-Host "Suppression de l'ancien tag local $tagName..." -ForegroundColor Yellow
        Invoke-Git @("tag", "-d", $tagName)
    }

    if (-not [string]::IsNullOrWhiteSpace($remoteTagExists)) {
        Write-Host "Suppression de l'ancien tag distant $tagName..." -ForegroundColor Yellow
        Invoke-Git @("push", "origin", ":refs/tags/$tagName")
    }

    Invoke-Git @("tag", "-a", $tagName, "-m", $releaseMsg)
    Invoke-Git @("push", "origin", $tagName)

    Write-Host ""
    Write-Host "Release $tagName envoyée sur GitHub !" -ForegroundColor Green
    Write-Host " -> Workflow : https://github.com/HellMatt/Nunute/actions" -ForegroundColor White
    Write-Host " -> Releases : https://github.com/HellMatt/Nunute/releases" -ForegroundColor White
}
elseif ($versionChanged) {
    Write-Host ""
    Write-Host "Pour publier cette version sur GitHub, relancez avec -Release :" -ForegroundColor Cyan
    Write-Host "  .\build-usb.ps1 -Version $targetVersion -Release" -ForegroundColor Gray
}