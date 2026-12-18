# Nunute

**Nunute** est une application de bureau Windows légère et portable développée en **.NET 8 (WPF)** permettant de déployer, mettre à jour, désinstaller et cloner par lot vos logiciels Windows via **WinGet** (`winget.exe`).

Conçue pour fonctionner aussi bien sur un poste personnel que depuis une **clé USB** lors d'interventions techniques ou de préparations de postes, Nunute regroupe vos applications par catégories avec suivi de statut en temps réel, gestion de profils et exécution silencieuse automatisable en ligne de commande.

---

## Fonctionnalités principales

### Déploiement & Gestion par lot
* **Détection automatique des statuts :** Analyse au démarrage les paquets installés et les mises à jour disponibles via `winget` avec code couleur intuitif (*À jour*, *Mise à jour disponible*, *Non installé*, *En cours*).
* **Actions groupées & individuelles :** Installation, mise à jour et désinstallation silencieuses par lot ou à l'unité via le menu contextuel (clic droit sur chaque application).
* **Épinglage de version (`IgnoreUpdates`) :** Possibilité d'ignorer les mises à jour pour certains logiciels critiques afin de les exclure de la sélection rapide des mises à jour et de l'option `--update-all`.
* **Interruption propre :** Bouton **Annuler** permettant de stopper immédiatement le processus `winget` en cours et d'annuler le reste de la file d'attente.
* **Vérification de l'espace disque :** Contrôle automatique de l'espace libre disponible sur le lecteur système avant le lancement d'un lot volumineux.

### Profils (Presets) & Clonage de configuration
* **Profils personnalisés :** Création, application et suppression de listes d'applications prédéfinies dans `apps.json`.
* **Capturer ce PC :** Génère en un clic un profil contenant toutes les applications du catalogue déjà installées sur la machine actuelle pour les répliquer sur un autre poste.

### Interface, Ergonomie & Portabilité
* **100 % Portable (Clé USB) :** Fonctionne depuis un unique exécutable autonome (`Nunute.exe`). Les fichiers de configuration (`apps.json`), langues (`lang/`), cache d'icônes (`icons-cache/`) et historiques (`history.log`) sont stockés directement à côté de l'exécutable.
* **Thèmes Clair & Sombre :** Bascule instantanée avec synchronisation native de la barre de titre Windows (DWM).
* **Multilingue :** Interface dynamique en **Français** (`fr`) et **Anglais** (`en`), extensible par simple ajout de fichier JSON dans le dossier `lang/`.
* **Console en direct & Historique :** Tiroir de logs temps réel intégré, fenêtre dédiée et journalisation persistante des opérations (`history.log`).
* **Support Administrateur (UAC) :** Indicateur de privilèges élevés et bouton de relance en mode Administrateur pour éviter les demandes UAC répétitives lors d'un déploiement.
* **Raccourcis clavier :**
  * `Ctrl + F` : Rechercher une application
  * `F5` : Rafraîchir l'état des applications via WinGet
  * `Ctrl + Entrée` : Lancer l'installation / mise à jour de la sélection
  * `Échap` : Réinitialiser les filtres actifs

---

## Prérequis

* **Système d'exploitation :** Windows 10 (version 1809+) ou Windows 11 (x64)
* **Gestionnaire de paquets :** [Gestionnaire d'application (WinGet)](https://aka.ms/getwinget) installé sur le système *(un bandeau d'aide intégré propose son installation s'il est absent)*
* **Pour compiler depuis les sources :** [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

---

## Utilisation en ligne de commande (CLI)

Nunute prend en charge des arguments en ligne de commande pour automatiser la maintenance ou le déploiement de postes :

| Option | Alias | Description |
| :--- | :--- | :--- |
| `--update-all` | — | Met à jour automatiquement toutes les applications installées disposant d'une mise à jour (hors applications épinglées). |
| `--profile "<Nom>"` | `--preset` | Sélectionne et installe/met à jour toutes les applications du profil spécifié. |
| `--install <ID1,ID2>` | — | Installe ou met à jour une liste d'identifiants WinGet séparés par des virgules ou des points-virgules. |
| `--silent` | `-s` | Exécute le traitement sans afficher la boîte de dialogue récapitulative à la fin. |
| `--help` | `-h`, `/?` | Affiche l'aide des paramètres en ligne de commande. |

### Exemples

```powershell
# Mettre à jour toutes les applications éligibles silencieusement
Nunute.exe --update-all --silent

# Déployer un profil enregistré nommé "Poste Bureau"
Nunute.exe --profile "Poste Bureau"

# Installer directement une liste de paquets spécifiques
Nunute.exe --install "Google.Chrome,7zip.7zip,VideoLAN.VLC" --silent
```

---

## Compilation & Publication portable (Clé USB)

### Lancer en mode développement
```powershell
dotnet run
```

### Générer l'exécutable autonome unique (`Nunute.exe`)
Vous pouvez exécuter le script `.\build-usb.ps1` ou lancer directement :

```powershell
dotnet publish Nunute.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none `
  -p:DebugSymbols=false `
  -o .\publish-usb
```

L'exécutable généré dans `publish-usb\Nunute.exe` embarque le runtime .NET 8, WPF et les ressources graphiques : copiez-le simplement sur votre clé USB (accompagné de votre fichier `apps.json` si vous souhaitez conserver votre catalogue personnalisé).

---

## Structure du projet

```text
Nunute/
├── .github/workflows/build.yml   # Compilation automatique CI/CD (GitHub Actions)
├── Assets/                       # Icônes embarquées (app.ico, nunute-icon-256.png)
├── Models/                       # Modèles de données (AppEntry, AppPreset, CategoryGroup, CliOptions...)
├── Services/                     # Logique métier (WingetService, ConfigService, ThemeService, IconService...)
├── MainWindow.xaml(.cs)          # Fenêtre principale, catégories, profils et console en direct
├── SettingsWindow.xaml(.cs)      # Gestion du catalogue WinGet, scan du PC et import/export JSON
├── LogWindow.xaml(.cs)           # Journaux de session et historique persistant
├── AboutWindow.xaml(.cs)         # Informations de version et aide CLI
├── App.xaml(.cs)                 # Ressources globales, styles et point d'entrée CLI
├── build-usb.ps1                 # Script PowerShell de publication portable
└── Nunute.csproj                 # Configuration du projet .NET 8 WPF
```

## Historique des versions

<!-- CHANGELOG_START -->
- **v1.7.3** (2026-12-18) — ## Nunute v1.7.3
  - ### Nouveautés
  - **Filtre rapide dans l'overlay** : ajout du menu de sélection des composants (CPU, RAM, GPU, FPS, Réseau, Disques) avec mise en surbrillance du bouton lorsqu'un filtre est actif.
  - **Masquage individuel des disques (`D0`–`D3`)** : possibilité d'afficher ou masquer chaque disque séparément dans l'overlay avec recalcul automatique des marges et persistance locale (`nunute-overlay-hidden-disks.json`).
  - **Raccourcis de menu** : actions rapides *Masquer les disques* et *Tout afficher* synchronisées avec `OverlaySettingsService`.
  - ### Correctifs
  - Maintien de l'en-tête de l'overlay visible pendant l'ouverture du menu de filtre (protection contre l'auto-masquage à 3 secondes).
  - Résolution dynamique du bouton de filtre en XAML (`TilesFilterBtn` / `OverlayTilesFilterBtn`), alias `OnOverlayTilesFilterClick` et qualification `System.IO.Path` pour lever l'ambiguïté avec `System.Windows.Shapes.Path`.




