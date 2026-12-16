using System.ComponentModel;
using System.Windows.Media;

namespace Nunute.Services;

public sealed class ChangelogReleaseSection
{
    public string SubVersionTitle { get; init; } = string.Empty;
    public List<string> Changes { get; init; } = new();
}

public sealed class ChangelogMajorVersionItem : INotifyPropertyChanged
{
    private bool _isExpanded;

    public string MajorVersion { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string SubVersionsLabel { get; init; } = string.Empty;
    public bool IsLatest { get; init; }
    public List<ChangelogReleaseSection> Sections { get; init; } = new();

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded != value)
            {
                _isExpanded = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ExpandGlyph)));
            }
        }
    }

    public string ExpandGlyph => IsExpanded ? "▾" : "▸";

    public Brush BadgeBackground => IsLatest
        ? new SolidColorBrush(Color.FromRgb(2, 132, 199))
        : new SolidColorBrush(Color.FromRgb(51, 65, 85));

    public event PropertyChangedEventHandler? PropertyChanged;
}

public static class ChangelogProvider
{
    public static List<ChangelogMajorVersionItem> GetChangelog(bool isFrench) =>
        isFrench ? GetFrenchChangelog() : GetEnglishChangelog();

    private static List<ChangelogMajorVersionItem> GetFrenchChangelog() =>
    [
        new ChangelogMajorVersionItem
        {
            MajorVersion = "v1.5",
            Title = "Boîte à outils système & matériel (16 utilitaires), installation locale et nettoyage",
            SubVersionsLabel = "v1.5.0 • v1.5.1 • v1.5.2 • v1.5.3 • v1.5.4",
            IsLatest = true,
            IsExpanded = true,
            Sections =
            [
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.5.4 — Barres de progression (% / OK), recherche Wi-Fi & compteur Outils",
                    Changes =
                    [
                        "Barres de progression en pourcentage avec statut OK : double barre (application en cours + progression générale) dans Applications et suivi étape par étape dans Debloat et Avancé.",
                        "Clés Windows & Wi-Fi : ajout d'un champ de recherche instantanée par nom de réseau (SSID) ou mot de passe.",
                        "Menu Outils : calcul dynamique du nombre d'utilitaires disponibles (16) dans la barre d'état inférieure."
                    ]
                },
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.5.3 — Correctifs barre d'actions (Debloat / Avancé) & Changelog intégré",
                    Changes =
                    [
                        "Correction de l'affichage exclusif des boutons d'action inférieurs selon l'onglet actif (Applications, Debloat, Raccourcis, Avancé).",
                        "Rétablissement de l'activation et de l'exécution des tâches dans les vues Debloat Windows et Avancé (Runtimes & Maintenance).",
                        "Ajout de l'onglet Changelog dépliable par version majeure dans les Paramètres."
                    ]
                },
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.5.2 — Audit Pilotes, Bascule IP & Correctifs capteurs/batterie",
                    Changes =
                    [
                        "Audit Périphériques & Pilotes : détection des périphériques en erreur (ConfigManagerErrorCode), copie de l'ID matériel et sauvegarde complète des pilotes via pnputil.",
                        "Bascule de Profils IP : profils IPv4 portables (ip-profiles.json), capture de la configuration active, bascule IP statique / DHCP en un clic et test ping.",
                        "Batterie & Capteurs : support WMI direct (BatteryStaticData / BatteryCycleCount), repli thermique ACPI et bouton Relancer en Administrateur."
                    ]
                },
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.5.1 — Surveillance avancée, maintenance Windows & auto-installation",
                    Changes =
                    [
                        "Ajout de 8 modules : Démarrage Windows, Clés Windows & Wi-Fi, Réparation Windows (DISM/SFC/Réseau), Désinstalleur complet, Capteurs & Températures, Batterie & Alimentation, Fiabilité & Crashs, Services & Tâches tiers.",
                        "Nettoyage automatique des dossiers et clés Registre résiduels après désinstallation d'une application.",
                        "Installation / désinstallation locale de Nunute sur le PC (%APPDATA% ou Program Files) avec voyant d'état et raccourci Bureau."
                    ]
                },
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.5.0 — Nouveau hub Outils, S.M.A.R.T. & Scanner de ports",
                    Changes =
                    [
                        "Création du menu Outils sur 2 colonnes regroupant Raccourcis Web, Debloat Windows, Renamer, Cleaner, Doublons et Dossiers vides.",
                        "Ajout de la fiche santé S.M.A.R.T. et du Benchmark de débit séquentiel/aléatoire dans l'onglet Disque.",
                        "Ajout du testeur de ports TCP et de l'accès direct au support constructeur dans la Fiche PC."
                    ]
                }
            ]
        },
        new ChangelogMajorVersionItem
        {
            MajorVersion = "v1.4",
            Title = "Scanner Réseau complet & Fiche PC détaillée",
            SubVersionsLabel = "v1.4.0 • v1.4.1",
            IsLatest = false,
            IsExpanded = false,
            Sections =
            [
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.4.0 — Découverte réseau & inventaire matériel",
                    Changes =
                    [
                        "Nouvel onglet Réseau : balayage rapide de plage IP, résolution DNS/NetBIOS, fabricant MAC (OUI), détection des services HTTP/HTTPS/SMB/RDP/SSH, favoris et Wake-on-LAN.",
                        "Nouvelle fenêtre Fiche PC : inventaire complet CPU, carte mère, BIOS/UEFI, barrettes RAM, GPU, stockage, réseau et licence Windows avec export rapport."
                    ]
                }
            ]
        },
        new ChangelogMajorVersionItem
        {
            MajorVersion = "v1.3",
            Title = "Analyseur d'espace disque (Treemap) & Onglet Avancé",
            SubVersionsLabel = "v1.3.0 • v1.3.1",
            IsLatest = false,
            IsExpanded = false,
            Sections =
            [
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.3.0 — Visualisation disque & Runtimes système",
                    Changes =
                    [
                        "Nouvel onglet Disque : analyse rapide de partitions ou dossiers avec arborescence, répartition par extensions et Treemap interactif zoomable.",
                        "Nouvel onglet Avancé : installation groupée des runtimes (.NET, Visual C++, Java Temurin, DirectX, WebView2) et tâches de maintenance (fichiers temporaires, DISM, Windows Update)."
                    ]
                }
            ]
        },
        new ChangelogMajorVersionItem
        {
            MajorVersion = "v1.2",
            Title = "Module Debloat Windows & Export de déploiement PowerShell",
            SubVersionsLabel = "v1.2.0",
            IsLatest = false,
            IsExpanded = false,
            Sections =
            [
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.2.0 — Optimisation Windows & script autonome .ps1",
                    Changes =
                    [
                        "Ajout des optimisations Debloat Windows : suppression des bloatwares préinstallés, désactivation de la télémétrie, optimisation RAM/CPU et réglages poste de travail.",
                        "Création automatique d'un point de restauration système avant application et fonction de restauration des paramètres par défaut.",
                        "Export global d'un script PowerShell autonome (.ps1) combinant applications WinGet, tâches Debloat et raccourcis Bureau."
                    ]
                }
            ]
        },
        new ChangelogMajorVersionItem
        {
            MajorVersion = "v1.1",
            Title = "Préréglages PC, Raccourcis Web, Thèmes & Mise à jour GitHub",
            SubVersionsLabel = "v1.1.0 • v1.1.1",
            IsLatest = false,
            IsExpanded = false,
            Sections =
            [
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.1.0 — Personnalisation & auto-mise à jour",
                    Changes =
                    [
                        "Gestion des préréglages de déploiement et capture instantanée des logiciels installés sur un PC modèle.",
                        "Gestionnaire de raccourcis Web sur le Bureau avec récupération automatique des favicons.",
                        "Support bilingue Français / Anglais, bascule Thème Clair / Sombre et vérification automatique des mises à jour via GitHub Releases."
                    ]
                }
            ]
        },
        new ChangelogMajorVersionItem
        {
            MajorVersion = "v1.0",
            Title = "Version initiale portable USB",
            SubVersionsLabel = "v1.0.0",
            IsLatest = false,
            IsExpanded = false,
            Sections =
            [
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.0.0 — Déploiement et mise à jour WinGet en lot",
                    Changes =
                    [
                        "Interface portable sans installation pour déployer, mettre à jour ou désinstaller des applications via WinGet.",
                        "Filtres par statut (Installées, Mises à jour disponibles, Non installées), console de logs en direct, historique et support des arguments silencieux / scope."
                    ]
                }
            ]
        }
    ];

    private static List<ChangelogMajorVersionItem> GetEnglishChangelog() =>
    [
        new ChangelogMajorVersionItem
        {
            MajorVersion = "v1.5",
            Title = "System & Hardware Toolbox (16 utilities), Local Install & Residual Cleanup",
            SubVersionsLabel = "v1.5.0 • v1.5.1 • v1.5.2 • v1.5.3 • v1.5.4",
            IsLatest = true,
            IsExpanded = true,
            Sections =
            [
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.5.4 — Percentage / OK Progress Bars, Wi-Fi Search & Dynamic Tools Counter",
                    Changes =
                    [
                        "Percentage progress bars with OK status: dual bar (current app + overall progress) in Applications and step-by-step tracking in Debloat and Advanced.",
                        "Windows & Wi-Fi Keys: added instant search filtering by network name (SSID) or password.",
                        "Tools Hub: automatic dynamic count of available utilities (16) in the bottom status bar."
                    ]
                },
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.5.3 — Debloat / Advanced Action Buttons Fix & Integrated Changelog",
                    Changes =
                    [
                        "Fixed exclusive bottom action bar visibility per active tab (Applications, Debloat, Shortcuts, Advanced).",
                        "Restored button activation and task execution in Windows Debloat and Advanced (Runtimes & Maintenance).",
                        "Added an expandable Changelog tab grouped by major version inside Settings."
                    ]
                },
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.5.2 — Drivers Audit, IP Switcher & Sensor/Battery Fixes",
                    Changes =
                    [
                        "Devices & Drivers Audit: isolate malfunctioning PnP devices (ConfigManagerErrorCode), copy hardware IDs, and back up all Windows drivers via pnputil.",
                        "IP Profile Switcher: store portable IPv4 profiles (ip-profiles.json), capture current adapter settings, switch static IP / DHCP in one click, and test ping.",
                        "Battery & Sensors: direct WMI battery telemetry (BatteryStaticData / BatteryCycleCount), ACPI thermal fallback, and one-click Relaunch as Administrator."
                    ]
                },
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.5.1 — Advanced Monitoring, Windows Repair & Local Self-Install",
                    Changes =
                    [
                        "Added 8 modules: Windows Startup, Windows & Wi-Fi Keys, Windows Repair (DISM/SFC/Network), Full Uninstaller, Sensors & Temperatures, Battery & Power, Reliability & Crash History, Services & 3rd-Party Tasks.",
                        "Automatic post-uninstall scan and cleanup of leftover folders and Registry keys.",
                        "Local PC installation and uninstallation (%APPDATA% or Program Files) with status indicator and Desktop shortcut."
                    ]
                },
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.5.0 — New Tools Hub, S.M.A.R.T. & Port Scanner",
                    Changes =
                    [
                        "Introduced the 2-column Tools hub featuring Web Shortcuts, Windows Debloat, Renamer, Cleaner, Duplicate Finder, and Empty Folders.",
                        "Added S.M.A.R.T. drive health diagnostics and sequential/random Disk Benchmark.",
                        "Added TCP port scanner and direct OEM support link in System Info."
                    ]
                }
            ]
        },
        new ChangelogMajorVersionItem
        {
            MajorVersion = "v1.4",
            Title = "Full Network Scanner & Detailed System Info",
            SubVersionsLabel = "v1.4.0 • v1.4.1",
            IsLatest = false,
            IsExpanded = false,
            Sections =
            [
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.4.0 — Network discovery & hardware inventory",
                    Changes =
                    [
                        "New Network tab: fast IP range scan, DNS/NetBIOS resolution, MAC vendor (OUI), HTTP/HTTPS/SMB/RDP/SSH service discovery, favorites, and Wake-on-LAN.",
                        "New System Info window: complete CPU, motherboard, BIOS/UEFI, RAM sticks, GPU, storage, network, and Windows license report."
                    ]
                }
            ]
        },
        new ChangelogMajorVersionItem
        {
            MajorVersion = "v1.3",
            Title = "Visual Disk Space Analyzer (Treemap) & Advanced Tab",
            SubVersionsLabel = "v1.3.0 • v1.3.1",
            IsLatest = false,
            IsExpanded = false,
            Sections =
            [
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.3.0 — Disk visualization & system runtimes",
                    Changes =
                    [
                        "New Disk tab: fast drive or folder analyzer with directory tree, file extension breakdown, and zoomable interactive Treemap.",
                        "New Advanced tab: batch installation of runtimes (.NET, Visual C++, Java Temurin, DirectX, WebView2) and maintenance tasks (Temp cleanup, DISM, Windows Update)."
                    ]
                }
            ]
        },
        new ChangelogMajorVersionItem
        {
            MajorVersion = "v1.2",
            Title = "Windows Debloat Module & PowerShell Deployment Export",
            SubVersionsLabel = "v1.2.0",
            IsLatest = false,
            IsExpanded = false,
            Sections =
            [
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.2.0 — Windows optimization & standalone .ps1 script",
                    Changes =
                    [
                        "Added Windows Debloat tweaks: preinstalled bloatware removal, telemetry disabling, RAM/CPU optimizations, and workstation presets.",
                        "Automatic System Restore Point creation before execution and one-click restore to defaults.",
                        "Global standalone PowerShell (.ps1) export combining WinGet apps, Debloat tasks, and Desktop shortcuts."
                    ]
                }
            ]
        },
        new ChangelogMajorVersionItem
        {
            MajorVersion = "v1.1",
            Title = "PC Presets, Web Shortcuts, Themes & GitHub Auto-Update",
            SubVersionsLabel = "v1.1.0 • v1.1.1",
            IsLatest = false,
            IsExpanded = false,
            Sections =
            [
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.1.0 — Customization & self-updater",
                    Changes =
                    [
                        "Deployment presets management and instant snapshot capture of installed apps from a reference PC.",
                        "Desktop Web Shortcuts manager with automatic favicon fetching.",
                        "Bilingual English / French UI, Light / Dark theme toggle, and automatic GitHub Releases update check."
                    ]
                }
            ]
        },
        new ChangelogMajorVersionItem
        {
            MajorVersion = "v1.0",
            Title = "Initial Portable USB Release",
            SubVersionsLabel = "v1.0.0",
            IsLatest = false,
            IsExpanded = false,
            Sections =
            [
                new ChangelogReleaseSection
                {
                    SubVersionTitle = "v1.0.0 — Batch WinGet deployment & updates",
                    Changes =
                    [
                        "Zero-install portable utility to batch install, update, or uninstall applications via WinGet.",
                        "Status filters (Installed, Updates Available, Not Installed), live console drawer, action history, and silent scope/override support."
                    ]
                }
            ]
        }
    ];
}