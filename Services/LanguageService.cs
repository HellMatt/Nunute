using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace Nunute.Services;

public class LanguageService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _langDir = PortablePaths.GetDataPath("lang");
    private ResourceDictionary? _currentDict;

    public IReadOnlyList<string> AvailableLanguages { get; } = new[] { "fr", "en" };
    public string CurrentLanguage { get; private set; } = "fr";

    public void SetLanguage(string code)
    {
        string normalized = AvailableLanguages.Contains(code, StringComparer.OrdinalIgnoreCase)
            ? code.ToLowerInvariant()
            : "fr";

        CurrentLanguage = normalized;

        if (App.Config is not null && !string.Equals(App.Config.Language, normalized, StringComparison.OrdinalIgnoreCase))
        {
            App.Config.Language = normalized;
            App.Config.Save();
        }

        Dictionary<string, string> entries = LoadOrSyncLanguageFile(normalized);

        var dict = new ResourceDictionary();
        foreach (var kv in entries)
            dict[kv.Key] = kv.Value;

        if (Application.Current is not null)
        {
            var merged = Application.Current.Resources.MergedDictionaries;
            if (_currentDict is not null)
                merged.Remove(_currentDict);

            _currentDict = dict;
            merged.Add(dict);

            if (App.Config?.Apps is not null)
            {
                foreach (var app in App.Config.Apps)
                    app.NotifyLanguageChanged();
            }
        }
    }

    private Dictionary<string, string> LoadOrSyncLanguageFile(string code)
    {
        Directory.CreateDirectory(_langDir);
        string filePath = Path.Combine(_langDir, $"{code}.json");
        Dictionary<string, string> defaults = code == "en" ? CreateEnglishEntries() : CreateFrenchEntries();

        if (!File.Exists(filePath))
        {
            File.WriteAllText(filePath, JsonSerializer.Serialize(defaults, JsonOptions), new UTF8Encoding(false));
            return defaults;
        }

        try
        {
            string json = File.ReadAllText(filePath, Encoding.UTF8);
            var existing = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
            bool updated = false;

            foreach (var kv in defaults)
            {
                if (!existing.ContainsKey(kv.Key))
                {
                    existing[kv.Key] = kv.Value;
                    updated = true;
                }
            }

            if (updated)
                File.WriteAllText(filePath, JsonSerializer.Serialize(existing, JsonOptions), new UTF8Encoding(false));

            return existing;
        }
        catch
        {
            return defaults;
        }
    }

    private static Dictionary<string, string> CreateFrenchEntries() => new()
    {
        ["app_title"] = "Nunute — Déploiement & Mises à jour WinGet",
        ["theme_to_dark_tooltip"] = "Passer en mode sombre",
        ["theme_to_light_tooltip"] = "Passer en mode clair",
        ["logs_menu_btn"] = "Logs",
        ["logs_menu_show_drawer"] = "Afficher la console en direct",
        ["logs_menu_hide_drawer"] = "Masquer la console en direct",
        ["logs_menu_open_window"] = "Ouvrir le journal complet...",
        ["logs_menu_open_history"] = "Ouvrir l'historique des installations...",
        ["logs_menu_update_sources"] = "Mettre à jour les sources WinGet",
        ["live_log_header"] = "Console WinGet en direct",
        ["log_clear_btn"] = "Effacer",
        ["log_export_btn"] = "Exporter...",
        ["log_window_title"] = "Journaux & Historique — Nunute",
        ["log_tab_session"] = "Console de session",
        ["log_tab_history"] = "Historique (history.log)",
        ["history_col_date"] = "Date & Heure",
        ["history_col_action"] = "Action",
        ["history_col_app"] = "Application",
        ["history_col_id"] = "ID Winget",
        ["history_col_status"] = "Résultat",
        ["history_col_duration"] = "Durée",
        ["history_clear_btn"] = "Vider l'historique",
        ["about_btn"] = "À propos",
        ["about_title"] = "À propos de Nunute",
        ["about_subtitle"] = "Gestionnaire portable de déploiement et de mise à jour par lot via WinGet",
        ["about_winget_status_label"] = "État de WinGet :",
        ["about_winget_ok"] = "Opérationnel ({0})",
        ["about_winget_ko"] = "Non détecté sur ce système",
        ["about_portable_dir_label"] = "Dossier portable actif :",
        ["about_cli_header"] = "Automatisation en ligne de commande (CLI) :",
        ["settings_btn"] = "Paramètres",
        ["settings_title"] = "Paramètres — Catalogue des applications",
        ["settings_search_group"] = "Rechercher sur WinGet ou scanner les applications installées",
        ["settings_search_btn"] = "Rechercher",
        ["settings_scan_btn"] = "Scanner le PC",
        ["settings_add_btn"] = "Ajouter",
        ["settings_configured_group"] = "Applications configurées (apps.json)",
        ["settings_save_btn"] = "Enregistrer",
        ["settings_delete_btn"] = "Supprimer",
        ["settings_delete_multi_confirm"] = "Voulez-vous vraiment supprimer les {0} applications sélectionnées ?",
        ["settings_duplicate_id_warning"] = "L'identifiant Winget « {0} » est déjà attribué à une autre application.",
        ["settings_import_btn"] = "Importer...",
        ["settings_export_btn"] = "Exporter...",
        ["settings_refresh_icons_btn"] = "Actualiser les icônes",
        ["settings_close_btn"] = "Fermer",
        ["col_name"] = "Nom",
        ["col_category"] = "Catégorie",
        ["col_winget_id"] = "Identifiant Winget",
        ["col_version"] = "Version",
        ["col_size"] = "Taille",
        ["col_source"] = "Source",
        ["col_icon"] = "Icône (URL ou chemin)",
        ["col_ignore_updates"] = "Épingler",
        ["winget_missing_banner"] = "WinGet n'est pas installé ou n'est pas disponible sur ce poste.",
        ["winget_auto_installing_banner"] = "WinGet n'est pas installé sur ce poste — Installation automatique en cours...",
        ["winget_auto_install_success"] = "WinGet a été installé automatiquement avec succès.",
        ["winget_install_btn"] = "Installer WinGet",
        ["winget_retry_btn"] = "Revérifier",
        ["winget_missing_short"] = "Absent",
        ["preset_label"] = "Profil :",
        ["preset_apply_btn"] = "Appliquer",
        ["preset_save_tooltip"] = "Enregistrer la sélection actuelle dans un profil",
        ["preset_delete_tooltip"] = "Supprimer le profil sélectionné",
        ["preset_prompt_title"] = "Profil de sélection",
        ["preset_prompt_label"] = "Nom du profil :",
        ["preset_empty_selection"] = "Cochez au moins une application avant d'enregistrer un profil.",
        ["preset_delete_confirm"] = "Supprimer définitivement le profil « {0} » ?",
        ["preset_capture_btn"] = "Capturer ce PC",
        ["preset_capture_tooltip"] = "Créer un profil à partir des applications du catalogue déjà installées sur ce PC",
        ["preset_capture_empty"] = "Aucune application du catalogue n'est actuellement installée sur ce PC.",
        ["filter_status_all"] = "Toutes",
        ["filter_status_installed"] = "Installées",
        ["filter_status_updates"] = "Mises à jour",
        ["filter_status_not_installed"] = "Non installées",
        ["filter_reset_btn"] = "Réinitialiser",
        ["filter_reset_tooltip"] = "Effacer la recherche et les filtres (Échap)",
        ["select_updates_btn"] = "Sélectionner les mises à jour",
        ["select_all_btn"] = "Tout sélectionner",
        ["deselect_all_btn"] = "Tout désélectionner",
        ["collapse_all_btn"] = "Tout replier",
        ["expand_all_btn"] = "Tout déplier",
        ["advanced_menu_btn"] = "Avancé",
        ["advanced_group_dotnet"] = ".NET (Runtimes & SDK)",
        ["advanced_group_vcpp"] = "Visual C++ (VC++ 2005–2022)",
        ["advanced_group_redist"] = "Redistributables & Runtimes système",
        ["advanced_group_java"] = "Java & OpenJDK",
        ["advanced_install_pack"] = "Installer tout le pack ({0})",
        ["download_btn"] = "Installer / Mettre à jour",
        ["uninstall_btn"] = "Désinstaller",
        ["cancel_btn"] = "Annuler",
        ["confirm_uninstall"] = "Voulez-vous vraiment désinstaller {0} application(s) sélectionnée(s) ?",
        ["status_ready"] = "Prêt.",
        ["status_scanning"] = "Analyse des applications installées via WinGet...",
        ["status_selection_count"] = "{0} / {1} sélectionnée(s)",
        ["status_installing"] = "Installation de {0}...",
        ["status_updating"] = "Mise à jour de {0}...",
        ["status_uninstalling"] = "Désinstallation de {0}...",
        ["status_updating_sources"] = "Mise à jour des sources WinGet...",
        ["status_cancelling"] = "Annulation du lot en cours...",
        ["status_cancelled"] = "Traitement annulé par l'utilisateur.",
        ["status_id_copied"] = "Identifiant copié : {0}",
        ["summary_title"] = "Récapitulatif de l'opération",
        ["summary_status_line"] = "Terminé — Réussi(s) : {0} | Ignoré(s) : {1} | Échec(s) : {2}",
        ["summary_installed"] = "Installé(s) : {0}",
        ["summary_updated"] = "Mis à jour : {0}",
        ["summary_uninstalled"] = "Désinstallé(s) : {0}",
        ["summary_skipped"] = "Déjà à jour / ignoré(s) : {0}",
        ["summary_cancelled"] = "Annulé(s) : {0}",
        ["summary_failed"] = "Échec(s) : {0}",
        ["tooltip_winget_id"] = "ID Winget : {0}",
        ["tooltip_installed_version"] = "Version installée : {0}",
        ["tooltip_available_version"] = "Mise à jour disponible : {0}",
        ["tooltip_not_installed"] = "Statut : Non installée",
        ["tooltip_unknown_version"] = "Inconnue",
        ["tooltip_updates_ignored"] = "Mises à jour : Ignorées (épinglée)",
        ["admin_badge_active"] = "Admin",
        ["admin_badge_tooltip"] = "Nunute s'exécute avec les droits administrateur",
        ["admin_relaunch_btn"] = "Mode Admin",
        ["admin_relaunch_tooltip"] = "Relancer Nunute en administrateur pour éviter les fenêtres UAC",
        ["admin_relaunch_error"] = "Impossible de relancer en mode administrateur : {0}",
        ["disk_space_warning_title"] = "Espace disque insuffisant",
        ["disk_space_warning_msg"] = "L'espace requis estimé ({0}) dépasse l'espace libre disponible sur {1} ({2}).\n\nVoulez-vous continuer malgré tout ?",
        ["ctx_install_or_update"] = "Installer / Mettre à jour uniquement cette application",
        ["ctx_uninstall"] = "Désinstaller cette application",
        ["ctx_copy_id"] = "Copier l'identifiant Winget",
        ["ctx_ignore_updates"] = "Ignorer les mises à jour (épingler)",
        ["placeholder_search"] = "Rechercher un nom, une catégorie ou un ID... (Ctrl+F)",
        ["placeholder_winget_search"] = "Rechercher sur WinGet (ex. Firefox, 7zip, VLC...)",
        ["placeholder_app_name"] = "Nom affiché",
        ["placeholder_winget_id"] = "Identifiant Winget (ex. VideoLAN.VLC)",
        ["placeholder_icon_path"] = "Icône : URL ou chemin local (optionnel)",
        ["placeholder_configured_filter"] = "Filtrer les applications configurées...",
        ["about_update_header"] = "Mise à jour de Nunute (GitHub Releases) :",
        ["about_update_checking"] = "Recherche d'une nouvelle version sur GitHub...",
        ["about_update_up_to_date"] = "Nunute est à jour (v{0}).",
        ["about_update_available"] = "Nouvelle version disponible : v{0} (actuelle : v{1})",
        ["about_update_no_asset"] = "Version v{0} détectée sur GitHub (aucun .exe attaché).",
        ["about_update_error"] = "Impossible de vérifier les mises à jour : {0}",
        ["about_check_update_btn"] = "Vérifier",
        ["about_install_update_btn"] = "Mettre à jour",
        ["about_open_release_btn"] = "GitHub",
        ["about_update_downloading"] = "Téléchargement de la mise à jour... {0:0}%",
        ["about_update_restart_title"] = "Mise à jour installée",
        ["about_update_restart_prompt"] = "Nunute v{0} a été téléchargé avec succès.\n\nVoulez-vous redémarrer l'application maintenant ?",
        ["main_update_badge"] = "⬆ v{0}",
        ["main_update_badge_tooltip"] = "Nouvelle version v{0} disponible sur GitHub (cliquez pour mettre à jour)",
        ["main_clear_search_tooltip"] = "Effacer la recherche (Échap)",
        ["main_selection_size_suffix"] = " — {0} requis",
        ["main_export_ps1_btn"] = "Exporter .ps1",
        ["main_export_ps1_title"] = "Exporter la sélection en script PowerShell",
        ["main_export_ps1_done"] = "Script PowerShell exporté : {0}",
        ["settings_add_selected_btn"] = "Ajouter la sélection ({0})",
        ["settings_batch_added"] = "{0} application(s) ajoutée(s) ({1} déjà présente(s)).",
        ["settings_col_scope"] = "Portée",
        ["settings_col_override"] = "Arguments --override",
        ["settings_scope_auto"] = "Portée : Auto",
        ["settings_scope_machine"] = "Portée : Machine",
        ["settings_scope_user"] = "Portée : Utilisateur",
        ["placeholder_override_args"] = "Arguments --override (optionnel)",
		["advanced_install_all"] = "Tout installer ({0})",
        ["refresh_btn"] = "Actualiser",
        ["refresh_btn_tooltip"] = "Actualiser l'état des applications (F5)",
		["startup_update_title"] = "Mise à jour disponible — Nunute",
        ["startup_update_prompt"] = "Une nouvelle version de Nunute est disponible : v{0}{1}\nVersion installée : v{2}\n\nVoulez-vous la télécharger et l'installer maintenant ?",
        ["ctx_open_settings"] = "Modifier dans les paramètres",
		["nav_applications"] = "Applications",
        ["nav_shortcuts"] = "Raccourcis",
        ["shortcuts_search_placeholder"] = "Rechercher un raccourci par nom ou URL...",
        ["shortcuts_add_desktop_btn"] = "Ajouter les raccourcis",
        ["shortcuts_selection_count"] = "{0} / {1} raccourci(s) sélectionné(s)",
        ["shortcuts_on_desktop_badge"] = "Sur le Bureau",
        ["shortcuts_added_status"] = "{0} raccourci(s) créé(s) sur le Bureau.",
        ["shortcuts_empty_hint"] = "Aucun raccourci configuré. Ajoutez-en depuis Paramètres → Raccourcis.",
        ["settings_tab_applications"] = "Applications",
        ["settings_tab_shortcuts"] = "Raccourcis",
        ["settings_shortcuts_group"] = "Raccourcis web configurés (shortcuts.json)",
        ["col_url"] = "URL",
        ["placeholder_shortcut_name"] = "Nom du raccourci (ex. Intranet)",
        ["placeholder_shortcut_url"] = "URL (ex. https://intranet.domaine.fr)",
        ["placeholder_shortcut_icon"] = "Icône : URL, .ico, .png (vide = favicon auto)",
        ["placeholder_shortcuts_filter"] = "Filtrer les raccourcis configurés...",
        ["settings_shortcut_delete_multi_confirm"] = "Voulez-vous vraiment supprimer les {0} raccourcis sélectionnés ?",
		["theme_btn"] = "Thème",
        ["lang_btn_tooltip"] = "Changer la langue de l'interface"
    };

    private static Dictionary<string, string> CreateEnglishEntries() => new()
    {
        ["app_title"] = "Nunute — WinGet Batch Installer & Updater",
        ["theme_to_dark_tooltip"] = "Switch to dark mode",
        ["theme_to_light_tooltip"] = "Switch to light mode",
        ["logs_menu_btn"] = "Logs",
        ["logs_menu_show_drawer"] = "Show live console",
        ["logs_menu_hide_drawer"] = "Hide live console",
        ["logs_menu_open_window"] = "Open full log viewer...",
        ["logs_menu_open_history"] = "Open installation history...",
        ["logs_menu_update_sources"] = "Update WinGet sources",
        ["live_log_header"] = "Live WinGet Console",
        ["log_clear_btn"] = "Clear",
        ["log_export_btn"] = "Export...",
        ["log_window_title"] = "Logs & History — Nunute",
        ["log_tab_session"] = "Session Console",
        ["log_tab_history"] = "History (history.log)",
        ["history_col_date"] = "Date & Time",
        ["history_col_action"] = "Action",
        ["history_col_app"] = "Application",
        ["history_col_id"] = "Winget ID",
        ["history_col_status"] = "Result",
        ["history_col_duration"] = "Duration",
        ["history_clear_btn"] = "Clear History",
        ["about_btn"] = "About",
        ["about_title"] = "About Nunute",
        ["about_subtitle"] = "Portable batch deployment and update manager powered by WinGet",
        ["about_winget_status_label"] = "WinGet status:",
        ["about_winget_ok"] = "Available ({0})",
        ["about_winget_ko"] = "Not detected on this system",
        ["about_portable_dir_label"] = "Active portable folder:",
        ["about_cli_header"] = "Command-Line Automation (CLI):",
        ["settings_btn"] = "Settings",
        ["settings_title"] = "Settings — Application Catalog",
        ["settings_search_group"] = "Search on WinGet or scan installed applications",
        ["settings_search_btn"] = "Search",
        ["settings_scan_btn"] = "Scan PC",
        ["settings_add_btn"] = "Add",
        ["settings_configured_group"] = "Configured applications (apps.json)",
        ["settings_save_btn"] = "Save",
        ["settings_delete_btn"] = "Delete",
        ["settings_delete_multi_confirm"] = "Are you sure you want to delete the {0} selected applications?",
        ["settings_duplicate_id_warning"] = "The Winget ID '{0}' is already assigned to another application.",
        ["settings_import_btn"] = "Import...",
        ["settings_export_btn"] = "Export...",
        ["settings_refresh_icons_btn"] = "Refresh icons",
        ["settings_close_btn"] = "Close",
        ["col_name"] = "Name",
        ["col_category"] = "Category",
        ["col_winget_id"] = "Winget ID",
        ["col_version"] = "Version",
        ["col_size"] = "Size",
        ["col_source"] = "Source",
        ["col_icon"] = "Icon (URL or path)",
        ["col_ignore_updates"] = "Pin",
        ["winget_missing_banner"] = "WinGet is not installed or unavailable on this PC.",
        ["winget_auto_installing_banner"] = "WinGet is not installed on this PC — Installing automatically...",
        ["winget_auto_install_success"] = "WinGet has been installed automatically.",
        ["winget_install_btn"] = "Install WinGet",
        ["winget_retry_btn"] = "Re-check",
        ["winget_missing_short"] = "Missing",
        ["preset_label"] = "Preset:",
        ["preset_apply_btn"] = "Apply",
        ["preset_save_tooltip"] = "Save current selection as a preset",
        ["preset_delete_tooltip"] = "Delete selected preset",
        ["preset_prompt_title"] = "Selection Preset",
        ["preset_prompt_label"] = "Preset name:",
        ["preset_empty_selection"] = "Select at least one application before saving a preset.",
        ["preset_delete_confirm"] = "Delete preset '{0}'?",
        ["preset_capture_btn"] = "Capture PC",
        ["preset_capture_tooltip"] = "Create a preset from catalog apps already installed on this PC",
        ["preset_capture_empty"] = "No catalog applications are currently installed on this PC.",
        ["filter_status_all"] = "All",
        ["filter_status_installed"] = "Installed",
        ["filter_status_updates"] = "Updates",
        ["filter_status_not_installed"] = "Not installed",
        ["filter_reset_btn"] = "Reset",
        ["filter_reset_tooltip"] = "Clear search and filters (Esc)",
        ["select_updates_btn"] = "Select updates",
        ["select_all_btn"] = "Select all",
        ["deselect_all_btn"] = "Deselect all",
        ["collapse_all_btn"] = "Collapse all",
        ["expand_all_btn"] = "Expand all",
        ["advanced_menu_btn"] = "Advanced",
        ["advanced_group_dotnet"] = ".NET (Runtimes & SDK)",
        ["advanced_group_vcpp"] = "Visual C++ (VC++ 2005–2022)",
        ["advanced_group_redist"] = "Redistributables & System Runtimes",
        ["advanced_group_java"] = "Java & OpenJDK",
        ["advanced_install_pack"] = "Install full pack ({0})",
        ["download_btn"] = "Install / Update",
        ["uninstall_btn"] = "Uninstall",
        ["cancel_btn"] = "Cancel",
        ["confirm_uninstall"] = "Are you sure you want to uninstall {0} selected application(s)?",
        ["status_ready"] = "Ready.",
        ["status_scanning"] = "Scanning installed applications via WinGet...",
        ["status_selection_count"] = "{0} / {1} selected",
        ["status_installing"] = "Installing {0}...",
        ["status_updating"] = "Updating {0}...",
        ["status_uninstalling"] = "Uninstalling {0}...",
        ["status_updating_sources"] = "Updating WinGet sources...",
        ["status_cancelling"] = "Cancelling batch...",
        ["status_cancelled"] = "Batch cancelled by user.",
        ["status_id_copied"] = "Copied ID: {0}",
        ["summary_title"] = "Batch Summary",
        ["summary_status_line"] = "Done — Succeeded: {0} | Skipped: {1} | Failed: {2}",
        ["summary_installed"] = "Installed: {0}",
        ["summary_updated"] = "Updated: {0}",
        ["summary_uninstalled"] = "Uninstalled: {0}",
        ["summary_skipped"] = "Already up to date / skipped: {0}",
        ["summary_cancelled"] = "Cancelled: {0}",
        ["summary_failed"] = "Failed: {0}",
        ["tooltip_winget_id"] = "Winget ID: {0}",
        ["tooltip_installed_version"] = "Installed version: {0}",
        ["tooltip_available_version"] = "Available update: {0}",
        ["tooltip_not_installed"] = "Status: Not installed",
        ["tooltip_unknown_version"] = "Unknown",
        ["tooltip_updates_ignored"] = "Updates: Ignored (pinned)",
        ["admin_badge_active"] = "Admin",
        ["admin_badge_tooltip"] = "Nunute is running with administrator privileges",
        ["admin_relaunch_btn"] = "Admin Mode",
        ["admin_relaunch_tooltip"] = "Relaunch Nunute as administrator to avoid UAC prompts",
        ["admin_relaunch_error"] = "Unable to relaunch as administrator: {0}",
        ["disk_space_warning_title"] = "Low disk space",
        ["disk_space_warning_msg"] = "Estimated required space ({0}) exceeds available free space on {1} ({2}).\n\nDo you want to continue anyway?",
        ["ctx_install_or_update"] = "Install / Update this app only",
        ["ctx_uninstall"] = "Uninstall this app",
        ["ctx_copy_id"] = "Copy Winget ID",
        ["ctx_ignore_updates"] = "Ignore updates (pin)",
        ["placeholder_search"] = "Search by name, category or ID... (Ctrl+F)",
        ["placeholder_winget_search"] = "Search WinGet (e.g. Firefox, 7zip, VLC...)",
        ["placeholder_app_name"] = "Display name",
        ["placeholder_winget_id"] = "Winget ID (e.g. VideoLAN.VLC)",
        ["placeholder_icon_path"] = "Icon: URL or local path (optional)",
        ["placeholder_configured_filter"] = "Filter configured applications...",
        ["about_update_header"] = "Nunute Update (GitHub Releases):",
        ["about_update_checking"] = "Checking GitHub for updates...",
        ["about_update_up_to_date"] = "Nunute is up to date (v{0}).",
        ["about_update_available"] = "New version available: v{0} (current: v{1})",
        ["about_update_no_asset"] = "Version v{0} found on GitHub (no .exe asset attached).",
        ["about_update_error"] = "Unable to check for updates: {0}",
        ["about_check_update_btn"] = "Check",
        ["about_install_update_btn"] = "Update now",
        ["about_open_release_btn"] = "GitHub",
        ["about_update_downloading"] = "Downloading update... {0:0}%",
        ["about_update_restart_title"] = "Update Installed",
        ["about_update_restart_prompt"] = "Nunute v{0} has been downloaded successfully.\n\nDo you want to restart the application now?",
        ["main_update_badge"] = "⬆ v{0}",
        ["main_update_badge_tooltip"] = "New version v{0} available on GitHub (click to update)",
        ["main_clear_search_tooltip"] = "Clear search (Esc)",
        ["main_selection_size_suffix"] = " — {0} required",
        ["main_export_ps1_btn"] = "Export .ps1",
        ["main_export_ps1_title"] = "Export selection as PowerShell script",
        ["main_export_ps1_done"] = "PowerShell script exported: {0}",
        ["settings_add_selected_btn"] = "Add selected ({0})",
        ["settings_batch_added"] = "{0} application(s) added ({1} already present).",
        ["settings_col_scope"] = "Scope",
        ["settings_col_override"] = "Override args",
        ["settings_scope_auto"] = "Scope: Auto",
        ["settings_scope_machine"] = "Scope: Machine",
        ["settings_scope_user"] = "Scope: User",
        ["placeholder_override_args"] = "Arguments --override (optional)",
		["advanced_install_all"] = "Install all ({0})",
        ["refresh_btn"] = "Refresh",
        ["refresh_btn_tooltip"] = "Refresh application status (F5)",
		["startup_update_title"] = "Update Available — Nunute",
        ["startup_update_prompt"] = "A new version of Nunute is available: v{0}{1}\nCurrent version: v{2}\n\nDo you want to download and install it now?",
        ["ctx_open_settings"] = "Edit in Settings",
		["nav_applications"] = "Applications",
        ["nav_shortcuts"] = "Shortcuts",
        ["shortcuts_search_placeholder"] = "Search shortcuts by name or URL...",
        ["shortcuts_add_desktop_btn"] = "Add shortcuts",
        ["shortcuts_selection_count"] = "{0} / {1} shortcut(s) selected",
        ["shortcuts_on_desktop_badge"] = "On Desktop",
        ["shortcuts_added_status"] = "{0} shortcut(s) added to Desktop.",
        ["shortcuts_empty_hint"] = "No shortcuts configured yet. Add some in Settings → Shortcuts.",
        ["settings_tab_applications"] = "Applications",
        ["settings_tab_shortcuts"] = "Shortcuts",
        ["settings_shortcuts_group"] = "Configured web shortcuts (shortcuts.json)",
        ["col_url"] = "URL",
        ["placeholder_shortcut_name"] = "Shortcut name (e.g. Intranet)",
        ["placeholder_shortcut_url"] = "URL (e.g. https://intranet.domain.com)",
        ["placeholder_shortcut_icon"] = "Icon: URL, .ico, .png (empty = auto favicon)",
        ["placeholder_shortcuts_filter"] = "Filter configured shortcuts...",
        ["settings_shortcut_delete_multi_confirm"] = "Are you sure you want to delete the {0} selected shortcuts?",
		["theme_btn"] = "Theme",
        ["lang_btn_tooltip"] = "Change interface language"
    };
}