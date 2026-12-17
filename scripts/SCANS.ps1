# Création du compte local SCANS, du dossier C:\SCANS partagé en lecture/écriture, activation de la découverte réseau et raccourci Bureau
#Requires -RunAsAdministrator

$ErrorActionPreference = 'Stop'

$UserName  = 'SCANS'
$Password  = '123'
$Folder    = 'C:\SCANS'
$ShareName = 'SCANS'

Write-Host "=== Configuration du partage $ShareName ===" -ForegroundColor Cyan

# 1. Création du compte local SCANS (mot de passe 123, n'expire pas)
$securePwd = ConvertTo-SecureString $Password -AsPlainText -Force
$existingUser = Get-LocalUser -Name $UserName -ErrorAction SilentlyContinue

if ($null -eq $existingUser) {
    New-LocalUser -Name $UserName `
                  -Password $securePwd `
                  -FullName 'Compte Scan' `
                  -Description 'Compte local pour les scans réseau' `
                  -PasswordNeverExpires `
                  -UserMayNotChangePassword | Out-Null
    Write-Host "[OK] Compte local '$UserName' créé." -ForegroundColor Green
} else {
    Set-LocalUser -Name $UserName -Password $securePwd -PasswordNeverExpires $true
    Enable-LocalUser -Name $UserName -ErrorAction SilentlyContinue
    Write-Host "[INFO] Le compte '$UserName' existe déjà : mot de passe réinitialisé et compte activé." -ForegroundColor Yellow
}

# 2. Création du dossier C:\SCANS
if (-not (Test-Path -Path $Folder)) {
    New-Item -Path $Folder -ItemType Directory -Force | Out-Null
    Write-Host "[OK] Dossier '$Folder' créé." -ForegroundColor Green
} else {
    Write-Host "[INFO] Le dossier '$Folder' existe déjà." -ForegroundColor Yellow
}

# Droits NTFS : Lecture/Écriture (Modify) pour SCANS (et héritage sous-dossiers/fichiers)
$acl = Get-Acl -Path $Folder
$rule = New-Object System.Security.AccessControl.FileSystemAccessRule(
    $UserName,
    'Modify',
    'ContainerInherit,ObjectInherit',
    'None',
    'Allow'
)
$acl.SetAccessRule($rule)
Set-Acl -Path $Folder -AclObject $acl
Write-Host "[OK] Droits NTFS 'Modifier' (lecture/écriture) appliqués pour '$UserName'." -ForegroundColor Green

# 3. Partage SMB C:\SCANS avec droits Change (lecture/écriture) pour SCANS
$existingShare = Get-SmbShare -Name $ShareName -ErrorAction SilentlyContinue
if ($null -eq $existingShare) {
    New-SmbShare -Name $ShareName -Path $Folder -ChangeAccess $UserName | Out-Null
    Write-Host "[OK] Partage réseau '\\$env:COMPUTERNAME\$ShareName' créé (lecture/écriture pour '$UserName')." -ForegroundColor Green
} else {
    Grant-SmbShareAccess -Name $ShareName -AccountName $UserName -AccessRight Change -Force | Out-Null
    Write-Host "[INFO] Le partage '$ShareName' existe déjà : accès lecture/écriture vérifié pour '$UserName'." -ForegroundColor Yellow
}

# 4. Vérification / activation de la découverte réseau (services + pare-feu)
$netServices = @('FDResPub', 'FDPHost', 'SSDPSRV', 'upnphost')
foreach ($svcName in $netServices) {
    $svc = Get-Service -Name $svcName -ErrorAction SilentlyContinue
    if ($null -ne $svc) {
        if ($svc.StartType -ne 'Automatic') {
            Set-Service -Name $svcName -StartupType Automatic
        }
        if ($svc.Status -ne 'Running') {
            Start-Service -Name $svcName
        }
    }
}

$discoveryRules = Get-NetFirewallRule -DisplayGroup 'Découverte de réseau', 'Network Discovery' -ErrorAction SilentlyContinue
if ($discoveryRules) {
    $disabledDiscovery = $discoveryRules | Where-Object { $_.Enabled -eq 'False' }
    if ($disabledDiscovery) {
        $disabledDiscovery | Enable-NetFirewallRule
        Write-Host "[OK] Découverte réseau activée dans le pare-feu." -ForegroundColor Green
    } else {
        Write-Host "[INFO] La découverte réseau est déjà activée." -ForegroundColor Yellow
    }
}

# Active aussi les règles de partage de fichiers (SMB) pour que le partage soit accessible sur le LAN
$sharingRules = Get-NetFirewallRule -DisplayGroup 'Partage de fichiers et d''imprimantes', 'File and Printer Sharing' -ErrorAction SilentlyContinue
if ($sharingRules) {
    $sharingRules | Where-Object { $_.Enabled -eq 'False' } | Enable-NetFirewallRule
    Write-Host "[OK] Règles de partage de fichiers (SMB) vérifiées/activées." -ForegroundColor Green
}

# 5. Création du raccourci C:\SCANS sur le Bureau (de l'utilisateur courant)
$desktopPath = [Environment]::GetFolderPath('Desktop')
$shortcutPath = Join-Path -Path $desktopPath -ChildPath 'SCANS.lnk'

$wshShell = New-Object -ComObject WScript.Shell
$shortcut = $wshShell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $Folder
$shortcut.WorkingDirectory = $Folder
$shortcut.Description = 'Dossier de réception des scans'
$shortcut.Save()

Write-Host "[OK] Raccourci créé sur le Bureau : $shortcutPath" -ForegroundColor Green
Write-Host "`nTerminé ! Chemin réseau : \\$env:COMPUTERNAME\$ShareName" -ForegroundColor Cyan