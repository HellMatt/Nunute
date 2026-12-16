using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Nunute.Models;
using Nunute.Services;

namespace Nunute;

public partial class SettingsWindow : Window
{
    private readonly WingetService _winget = new();
    private readonly IconService _icons = new();
    private readonly AppSizeService _sizes = new();
    private readonly ShortcutService _shortcutsService = new();

	public SettingsWindow(bool openShortcutsTab = false, bool openChangelogTab = false)
    {
        InitializeComponent();
		RefreshLocalInstallState();
		LoadChangelog();
        RefreshCategories();
        RefreshConfiguredGrid();
        RefreshShortcutsGrid();
        _ = LoadShortcutsGridIconsAsync();

        if (openChangelogTab)
            SettingsTabs.SelectedIndex = 2;
        else if (openShortcutsTab)
            SettingsTabs.SelectedIndex = 1;
    }

    private string Res(string key, string fallback) => TryFindResource(key) as string ?? fallback;

    private bool IsShortcutsTabSelected => SettingsTabs?.SelectedIndex == 1;

    private void RefreshCategories()
    {
        var categories = App.Config.Apps
            .Select(a => a.Category)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (categories.Count == 0)
            categories = new List<string> { "Browsers", "Development", "Media", "Security", "Utilities" };

        CategoryCombo.ItemsSource = categories;
        SelectedCategoryCombo.ItemsSource = categories;
        if (string.IsNullOrWhiteSpace(CategoryCombo.Text))
            CategoryCombo.Text = categories[0];
    }

    private void RefreshConfiguredGrid()
    {
        string filter = ConfiguredFilterBox?.Text.Trim() ?? string.Empty;
        IEnumerable<AppEntry> items = App.Config.Apps;

        if (!string.IsNullOrEmpty(filter))
        {
            items = items.Where(a =>
                a.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                a.Category.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                a.WingetId.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        ConfiguredAppsGrid.ItemsSource = null;
        ConfiguredAppsGrid.ItemsSource = items.ToList();
        UpdateConfiguredSelectionButtons();
    }

    private void UpdateConfiguredSelectionButtons()
    {
        if (DeleteAppBtn is null || SaveEditBtn is null)
            return;

        int count = ConfiguredAppsGrid.SelectedItems.Count;
        string deleteBase = Res("settings_delete_btn", "Delete");
        DeleteAppBtn.Content = count > 1 ? $"{deleteBase} ({count})" : deleteBase;
        DeleteAppBtn.IsEnabled = count > 0;
        SaveEditBtn.IsEnabled = count == 1;
    }

    private static string GetSelectedScopeTag(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;

    private static void SelectScopeByTag(ComboBox combo, string? scope)
    {
        string normalized = (scope ?? string.Empty).Trim().ToLowerInvariant();
        for (int i = 0; i < combo.Items.Count; i++)
        {
            if (combo.Items[i] is ComboBoxItem item &&
                string.Equals(item.Tag?.ToString(), normalized, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedIndex = i;
                return;
            }
        }
        combo.SelectedIndex = 0;
    }

    private void OnSearchResultsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int count = SearchResultsGrid.SelectedItems.Count;
        if (count > 1)
        {
            string fmt = Res("settings_add_selected_btn", "Add selected ({0})");
            AddSelectedResultsBtn.Content = string.Format(fmt, count);
            AddSelectedResultsBtn.Visibility = Visibility.Visible;
        }
        else
        {
            AddSelectedResultsBtn.Visibility = Visibility.Collapsed;
        }

        if (SearchResultsGrid.SelectedItem is WingetSearchResult item)
        {
            NewNameBox.Text = item.Name;
            NewWingetIdBox.Text = item.WingetId;
        }
    }

    private void OnAddSelectedResultsClick(object sender, RoutedEventArgs e)
    {
        var selected = SearchResultsGrid.SelectedItems.OfType<WingetSearchResult>().ToList();
        if (selected.Count == 0)
            return;

        string category = string.IsNullOrWhiteSpace(CategoryCombo.Text)
            ? "Utilities"
            : CategoryCombo.Text.Trim();

        string scope = GetSelectedScopeTag(NewScopeCombo);
        string overrideArgs = NewOverrideBox.Text.Trim();

        int added = 0;
        int skipped = 0;

        foreach (WingetSearchResult item in selected)
        {
            if (string.IsNullOrWhiteSpace(item.WingetId))
                continue;

            bool exists = App.Config.Apps.Any(a =>
                string.Equals(a.WingetId, item.WingetId, StringComparison.OrdinalIgnoreCase));

            if (exists)
            {
                skipped++;
                continue;
            }

            App.Config.Apps.Add(new AppEntry
            {
                Name = string.IsNullOrWhiteSpace(item.Name) ? item.WingetId : item.Name.Trim(),
                Category = category,
                WingetId = item.WingetId.Trim(),
                Scope = scope,
                OverrideArgs = overrideArgs
            });
            added++;
        }

        if (added > 0)
        {
            App.Config.Save();
            RefreshCategories();
            RefreshConfiguredGrid();
        }

        string fmt = Res("settings_batch_added", "{0} application(s) added ({1} already present).");
        MessageBox.Show(this, string.Format(fmt, added, skipped), Title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void OnSearchClick(object sender, RoutedEventArgs e)
    {
        string query = SearchQueryBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(query))
            return;

        SearchBtn.IsEnabled = false;
        ScanPcBtn.IsEnabled = false;
        SettingsStatusText.Text = "...";

        try
        {
            List<WingetSearchResult> results = await _winget.SearchAsync(query);
            SearchResultsGrid.ItemsSource = results;
            SettingsStatusText.Text = $"{results.Count}";
            _ = EnrichSearchResultsAsync(results);
        }
        finally
        {
            SearchBtn.IsEnabled = true;
            ScanPcBtn.IsEnabled = true;
        }
    }

    private async void OnScanPcClick(object sender, RoutedEventArgs e)
    {
        SearchBtn.IsEnabled = false;
        ScanPcBtn.IsEnabled = false;
        SettingsStatusText.Text = "...";

        try
        {
            List<WingetSearchResult> installed = await _winget.GetInstalledPackagesAsync();
            var configuredIds = App.Config.Apps
                .Select(a => a.WingetId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            List<WingetSearchResult> missing = installed
                .Where(r => !string.IsNullOrWhiteSpace(r.WingetId) &&
                            r.WingetId.Contains('.') &&
                            !configuredIds.Contains(r.WingetId))
                .ToList();

            SearchResultsGrid.ItemsSource = missing;
            SettingsStatusText.Text = $"{missing.Count}";
            _ = EnrichSearchResultsAsync(missing);
        }
        finally
        {
            SearchBtn.IsEnabled = true;
            ScanPcBtn.IsEnabled = true;
        }
    }

    private async Task EnrichSearchResultsAsync(List<WingetSearchResult> results)
    {
        bool isFr = string.Equals(App.Language.CurrentLanguage, "fr", StringComparison.OrdinalIgnoreCase);
        using var semaphore = new SemaphoreSlim(3);

        var tasks = results.Take(30).Select(async item =>
        {
            await semaphore.WaitAsync();
            try
            {
                var icon = await _icons.GetIconForWingetIdAsync(item.WingetId, displayName: item.Name);
                long? bytes = await _sizes.GetSizeBytesByWingetIdAsync(item.WingetId);
                await Dispatcher.InvokeAsync(() =>
                {
                    item.Icon = icon;
                    item.SizeBytes = bytes;
                    item.SizeText = AppSizeService.FormatSize(bytes, isFr);
                });
            }
            catch
            {
                // Ignoré
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);
    }

    private void OnAddAppClick(object sender, RoutedEventArgs e)
    {
        string name = NewNameBox.Text.Trim();
        string id = NewWingetIdBox.Text.Trim();
        string category = string.IsNullOrWhiteSpace(CategoryCombo.Text) ? "Utilities" : CategoryCombo.Text.Trim();
        string scope = GetSelectedScopeTag(NewScopeCombo);
        string overrideArgs = NewOverrideBox.Text.Trim();
        string iconPath = NewIconPathBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id))
            return;

        if (App.Config.Apps.Any(a => string.Equals(a.WingetId, id, StringComparison.OrdinalIgnoreCase)))
            return;

        App.Config.Apps.Add(new AppEntry
        {
            Name = name,
            Category = category,
            WingetId = id,
            Scope = scope,
            OverrideArgs = overrideArgs,
            IconPath = iconPath
        });

        App.Config.Save();
        NewNameBox.Clear();
        NewWingetIdBox.Clear();
        NewScopeCombo.SelectedIndex = 0;
        NewOverrideBox.Clear();
        NewIconPathBox.Clear();
        RefreshCategories();
        RefreshConfiguredGrid();
    }

    private void OnConfiguredFilterChanged(object sender, TextChangedEventArgs e) => RefreshConfiguredGrid();

    private void OnConfiguredAppSelected(object sender, SelectionChangedEventArgs e)
    {
        UpdateConfiguredSelectionButtons();

        if (ConfiguredAppsGrid.SelectedItems.Count != 1 || ConfiguredAppsGrid.SelectedItem is not AppEntry app)
        {
            ClearEditFields();
            return;
        }

        EditNameBox.Text = app.Name;
        SelectedCategoryCombo.Text = app.Category;
        EditWingetIdBox.Text = app.WingetId;
        SelectScopeByTag(EditScopeCombo, app.Scope);
        EditOverrideBox.Text = app.OverrideArgs;
        EditIconPathBox.Text = app.IconPath;
    }

    private void ClearEditFields()
    {
        EditNameBox.Clear();
        EditWingetIdBox.Clear();
        EditScopeCombo.SelectedIndex = 0;
        EditOverrideBox.Clear();
        EditIconPathBox.Clear();
    }

    private void OnSaveEditClick(object sender, RoutedEventArgs e)
    {
        if (ConfiguredAppsGrid.SelectedItems.Count != 1 || ConfiguredAppsGrid.SelectedItem is not AppEntry app)
            return;

        string newId = EditWingetIdBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(newId))
            return;

        bool duplicateId = App.Config.Apps.Any(a =>
            !ReferenceEquals(a, app) &&
            string.Equals(a.WingetId, newId, StringComparison.OrdinalIgnoreCase));

        if (duplicateId)
        {
            string msg = string.Format(
                Res("settings_duplicate_id_warning", "The Winget ID '{0}' is already assigned to another application."),
                newId);
            MessageBox.Show(this, msg, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        bool idOrIconChanged = !string.Equals(app.WingetId, newId, StringComparison.OrdinalIgnoreCase) ||
                               !string.Equals(app.IconPath, EditIconPathBox.Text.Trim(), StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(EditNameBox.Text))
            app.Name = EditNameBox.Text.Trim();

        if (!string.IsNullOrWhiteSpace(SelectedCategoryCombo.Text))
            app.Category = SelectedCategoryCombo.Text.Trim();

        app.WingetId = newId;
        app.Scope = GetSelectedScopeTag(EditScopeCombo);
        app.OverrideArgs = EditOverrideBox.Text.Trim();
        app.IconPath = EditIconPathBox.Text.Trim();

        if (idOrIconChanged)
            app.Icon = null;

        App.Config.Save();
        RefreshCategories();
        RefreshConfiguredGrid();
    }

    private void OnDeleteAppClick(object sender, RoutedEventArgs e)
    {
        var selectedApps = ConfiguredAppsGrid.SelectedItems.OfType<AppEntry>().ToList();
        if (selectedApps.Count == 0)
            return;

        if (selectedApps.Count > 1)
        {
            string confirm = string.Format(
                Res("settings_delete_multi_confirm", "Are you sure you want to delete the {0} selected applications?"),
                selectedApps.Count);
            if (MessageBox.Show(this, confirm, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
        }

        foreach (AppEntry app in selectedApps)
            App.Config.Apps.Remove(app);

        App.Config.Save();
        ClearEditFields();
        RefreshCategories();
        RefreshConfiguredGrid();
    }

    // --- GESTION DE L'ONGLET RACCOURCIS ---

    private void RefreshShortcutsGrid()
    {
        string filter = ShortcutsFilterBox?.Text.Trim() ?? string.Empty;
        IEnumerable<WebShortcut> items = _shortcutsService.Shortcuts;

        if (!string.IsNullOrEmpty(filter))
        {
            items = items.Where(s =>
                s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                s.Url.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        ShortcutsGrid.ItemsSource = null;
        ShortcutsGrid.ItemsSource = items.ToList();
        UpdateShortcutSelectionButtons();
    }

    private void UpdateShortcutSelectionButtons()
    {
        if (DeleteShortcutBtn is null || SaveShortcutBtn is null)
            return;

        int count = ShortcutsGrid.SelectedItems.Count;
        string deleteBase = Res("settings_delete_btn", "Delete");
        DeleteShortcutBtn.Content = count > 1 ? $"{deleteBase} ({count})" : deleteBase;
        DeleteShortcutBtn.IsEnabled = count > 0;
        SaveShortcutBtn.IsEnabled = count == 1;
    }

    private async Task LoadShortcutsGridIconsAsync()
    {
        foreach (WebShortcut sc in _shortcutsService.Shortcuts)
        {
            if (sc.Icon is null)
                sc.Icon = await _shortcutsService.GetPreviewIconAsync(sc);
        }
    }

    private void OnShortcutsFilterChanged(object sender, TextChangedEventArgs e) => RefreshShortcutsGrid();

    private void OnShortcutSelected(object sender, SelectionChangedEventArgs e)
    {
        UpdateShortcutSelectionButtons();

        if (ShortcutsGrid.SelectedItems.Count != 1 || ShortcutsGrid.SelectedItem is not WebShortcut sc)
        {
            ClearShortcutFields();
            return;
        }

        ShortcutNameBox.Text = sc.Name;
        ShortcutUrlBox.Text = sc.Url;
        ShortcutIconBox.Text = sc.IconPath;
    }

    private void ClearShortcutFields()
    {
        ShortcutNameBox.Clear();
        ShortcutUrlBox.Clear();
        ShortcutIconBox.Clear();
    }

    private async void OnAddShortcutClick(object sender, RoutedEventArgs e)
    {
        string name = ShortcutNameBox.Text.Trim();
        string url = ShortcutService.NormalizeUrl(ShortcutUrlBox.Text);
        string iconPath = ShortcutIconBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
            return;

        var entry = new WebShortcut
        {
            Name = name,
            Url = url,
            IconPath = iconPath
        };

        _shortcutsService.Shortcuts.Add(entry);
        _shortcutsService.Save();

        ClearShortcutFields();
        RefreshShortcutsGrid();
        entry.Icon = await _shortcutsService.GetPreviewIconAsync(entry);
    }

    private async void OnSaveShortcutEditClick(object sender, RoutedEventArgs e)
    {
        if (ShortcutsGrid.SelectedItems.Count != 1 || ShortcutsGrid.SelectedItem is not WebShortcut sc)
            return;

        string name = ShortcutNameBox.Text.Trim();
        string url = ShortcutService.NormalizeUrl(ShortcutUrlBox.Text);
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
            return;

        sc.Name = name;
        sc.Url = url;
        sc.IconPath = ShortcutIconBox.Text.Trim();
        sc.Icon = null;

        _shortcutsService.Save();
        RefreshShortcutsGrid();
        sc.Icon = await _shortcutsService.GetPreviewIconAsync(sc);
    }

    private void OnDeleteShortcutClick(object sender, RoutedEventArgs e)
    {
        var selected = ShortcutsGrid.SelectedItems.OfType<WebShortcut>().ToList();
        if (selected.Count == 0)
            return;

        if (selected.Count > 1)
        {
            string confirm = string.Format(
                Res("settings_shortcut_delete_multi_confirm", "Are you sure you want to delete the {0} selected shortcuts?"),
                selected.Count);
            if (MessageBox.Show(this, confirm, Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
        }

        foreach (WebShortcut sc in selected)
            _shortcutsService.Shortcuts.Remove(sc);

        _shortcutsService.Save();
        ClearShortcutFields();
        RefreshShortcutsGrid();
    }

    private void OnBrowseShortcutIconClick(object sender, RoutedEventArgs e)
    {
        string? file = BrowseIconFile();
        if (file is not null)
            ShortcutIconBox.Text = file;
    }

    private void OnBrowseNewIconClick(object sender, RoutedEventArgs e)
    {
        string? file = BrowseIconFile();
        if (file is not null)
            NewIconPathBox.Text = file;
    }

    private void OnBrowseEditIconClick(object sender, RoutedEventArgs e)
    {
        string? file = BrowseIconFile();
        if (file is not null)
            EditIconPathBox.Text = file;
    }

    private static string? BrowseIconFile()
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Images & Exécutables|*.png;*.ico;*.jpg;*.exe|Tous les fichiers|*.*"
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dlg.ShowDialog() != true)
            return;

        if (IsShortcutsTabSelected)
        {
            _shortcutsService.ImportFrom(dlg.FileName);
            RefreshShortcutsGrid();
            await LoadShortcutsGridIconsAsync();
        }
        else
        {
            App.Config.ImportFrom(dlg.FileName);
            RefreshCategories();
            RefreshConfiguredGrid();
        }
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json",
            FileName = IsShortcutsTabSelected ? "shortcuts.json" : "apps.json"
        };
        if (dlg.ShowDialog() != true)
            return;

        if (IsShortcutsTabSelected)
            _shortcutsService.ExportTo(dlg.FileName);
        else
            App.Config.ExportTo(dlg.FileName);
    }

    private async void OnRefreshIconsClick(object sender, RoutedEventArgs e)
    {
        if (IsShortcutsTabSelected)
        {
            foreach (WebShortcut sc in _shortcutsService.Shortcuts)
            {
                sc.Icon = null;
                sc.Icon = await _shortcutsService.GetPreviewIconAsync(sc);
            }
            RefreshShortcutsGrid();
            return;
        }

        _icons.ClearCache();
        foreach (AppEntry app in App.Config.Apps)
        {
            app.Icon = null;
            app.Icon = await _icons.GetIconAsync(app);
        }
        RefreshConfiguredGrid();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        App.Config.Save();
        _shortcutsService.Save();
        Close();
    }
	
	private void RefreshLocalInstallState()
    {
        if (!IsInitialized)
            return;

        Nunute.Services.ExistingInstallationInfo info = Nunute.Services.SelfInstallService.DetectExistingInstallation();

        if (info.IsInstalled)
        {
            InstallStatusIcon.Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(34, 197, 94));
            InstallSectionTitleText.Text = TryFindResource("set_installed_section_title") as string
                ?? "Nunute est installé sur ce PC";

            string pathFmt = TryFindResource("set_installed_path_fmt") as string
                ?? "Emplacement d'installation : {0}";
            InstallSectionDescText.Text = string.Format(pathFmt, info.InstalledExePath);
            InstallSectionDescText.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            InstallSectionDescText.FontWeight = FontWeights.SemiBold;
            InstallSectionDescText.Cursor = System.Windows.Input.Cursors.Hand;
            InstallSectionDescText.ToolTip = TryFindResource("set_open_install_dir_tooltip") as string
                ?? "Cliquer pour ouvrir le dossier d'installation dans l'Explorateur";

            InstallProgramFilesRadio.IsChecked = info.LocationKind == Nunute.Services.SelfInstallLocationKind.ProgramFiles;
            InstallAppDataRadio.IsChecked = info.LocationKind == Nunute.Services.SelfInstallLocationKind.AppData;

            InstallAppDataRadio.IsEnabled = false;
            InstallProgramFilesRadio.IsEnabled = false;
            InstallDesktopShortcutCheckBox.IsEnabled = false;

            if (TryFindResource("DangerButtonStyle") is Style dangerStyle)
                InstallNunuteOnPcBtn.Style = dangerStyle;

            InstallNunuteOnPcBtn.Content = TryFindResource("uninstall_btn") as string ?? "Désinstaller";
        }
        else
        {
            InstallStatusIcon.Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
            InstallSectionTitleText.Text = TryFindResource("set_install_section_title") as string
                ?? "Installer Nunute sur ce PC";

            InstallSectionDescText.SetResourceReference(TextBlock.TextProperty, "set_install_section_desc");
            InstallSectionDescText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            InstallSectionDescText.FontWeight = FontWeights.Normal;
            InstallSectionDescText.Cursor = System.Windows.Input.Cursors.Arrow;
            InstallSectionDescText.ToolTip = null;

            InstallAppDataRadio.IsEnabled = true;
            InstallProgramFilesRadio.IsEnabled = true;
            InstallDesktopShortcutCheckBox.IsEnabled = true;

            if (TryFindResource("PrimaryAccentButtonStyle") is Style primaryStyle)
                InstallNunuteOnPcBtn.Style = primaryStyle;

            InstallNunuteOnPcBtn.Content = TryFindResource("set_install_pc_btn") as string ?? "Installer sur ce PC";
        }
    }

    private void OnInstallPathClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        Nunute.Services.ExistingInstallationInfo info = Nunute.Services.SelfInstallService.DetectExistingInstallation();
        if (!info.IsInstalled || !System.IO.File.Exists(info.InstalledExePath))
            return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "explorer.exe",
                $"/select,\"{info.InstalledExePath}\"")
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignoré
        }
    }

    private async void OnInstallNunuteOnPcClick(object sender, RoutedEventArgs e)
    {
        Nunute.Services.ExistingInstallationInfo existing = Nunute.Services.SelfInstallService.DetectExistingInstallation();
        string title = TryFindResource("set_install_section_title") as string ?? "Nunute";

        if (existing.IsInstalled)
        {
            string uninstallConfirmFmt = TryFindResource("set_uninstall_confirm_msg") as string
                ?? "Voulez-vous désinstaller Nunute de :\n{0} ?";

            if (MessageBox.Show(
                    this,
                    string.Format(uninstallConfirmFmt, existing.InstalledDir),
                    title,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return;
            }

            InstallNunuteOnPcBtn.IsEnabled = false;
            try
            {
                var installer = new Nunute.Services.SelfInstallService();
                Nunute.Services.SelfInstallResult result = await installer.UninstallNunuteAsync(existing);

                if (!result.Success)
                {
                    MessageBox.Show(this, result.ErrorMessage, title, MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (result.RequiresAppShutdown)
                {
                    string restartMsg = TryFindResource("set_uninstall_shutdown_msg") as string
                        ?? "Nunute va se fermer pour terminer la suppression de son dossier d'installation.";
                    MessageBox.Show(this, restartMsg, title, MessageBoxButton.OK, MessageBoxImage.Information);
                    Application.Current.Shutdown();
                    return;
                }

                string uninstalledMsg = TryFindResource("set_uninstall_done_msg") as string
                    ?? "Nunute a été désinstallé de ce PC.";
                MessageBox.Show(this, uninstalledMsg, title, MessageBoxButton.OK, MessageBoxImage.Information);
                RefreshLocalInstallState();
            }
            finally
            {
                InstallNunuteOnPcBtn.IsEnabled = true;
            }
            return;
        }

        var locationKind = InstallProgramFilesRadio.IsChecked == true
            ? Nunute.Services.SelfInstallLocationKind.ProgramFiles
            : Nunute.Services.SelfInstallLocationKind.AppData;

        bool createShortcut = InstallDesktopShortcutCheckBox.IsChecked == true;
        string targetDir = Nunute.Services.SelfInstallService.GetTargetDirectory(locationKind);

        string confirmFmt = TryFindResource("set_install_confirm_msg") as string
            ?? "Voulez-vous installer Nunute dans :\n{0} ?";

        if (MessageBox.Show(
                this,
                string.Format(confirmFmt, targetDir),
                title,
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        InstallNunuteOnPcBtn.IsEnabled = false;
        try
        {
            var installer = new Nunute.Services.SelfInstallService();
            Nunute.Services.SelfInstallResult result = await installer.InstallNunuteAsync(locationKind, createShortcut);

            if (result.Success)
            {
                string doneFmt = TryFindResource("set_install_done_msg") as string
                    ?? "Nunute a été installé avec succès :\n{0}";
                MessageBox.Show(
                    this,
                    string.Format(doneFmt, result.InstalledExePath),
                    title,
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                RefreshLocalInstallState();
            }
            else
            {
                MessageBox.Show(
                    this,
                    result.ErrorMessage,
                    title,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
        finally
        {
            InstallNunuteOnPcBtn.IsEnabled = true;
        }
    }
	
	private List<Nunute.Services.ChangelogMajorVersionItem> _changelogVersions = new();

    private void LoadChangelog()
    {
        if (ChangelogVersionsList is null)
            return;

        bool isFr = App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);
        _changelogVersions = Nunute.Services.ChangelogProvider.GetChangelog(isFr);
        ChangelogVersionsList.ItemsSource = _changelogVersions;
    }

    private void OnChangelogMajorHeaderClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Nunute.Services.ChangelogMajorVersionItem item })
            item.IsExpanded = !item.IsExpanded;
    }

    private void OnExpandAllChangelogClick(object sender, RoutedEventArgs e)
    {
        foreach (Nunute.Services.ChangelogMajorVersionItem item in _changelogVersions)
            item.IsExpanded = true;
    }

    private void OnCollapseAllChangelogClick(object sender, RoutedEventArgs e)
    {
        foreach (Nunute.Services.ChangelogMajorVersionItem item in _changelogVersions)
            item.IsExpanded = false;
    }

    private void OnChangelogSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (ChangelogVersionsList is null)
            return;

        string query = ChangelogSearchBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            ChangelogVersionsList.ItemsSource = _changelogVersions;
            return;
        }

        var filtered = _changelogVersions
            .Where(v =>
                v.MajorVersion.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                v.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                v.SubVersionsLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                v.Sections.Any(s =>
                    s.SubVersionTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    s.Changes.Any(c => c.Contains(query, StringComparison.OrdinalIgnoreCase))))
            .ToList();

        foreach (Nunute.Services.ChangelogMajorVersionItem item in filtered)
            item.IsExpanded = true;

        ChangelogVersionsList.ItemsSource = filtered;
    }
}