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

    public SettingsWindow()
    {
        InitializeComponent();
        RefreshCategories();
        RefreshConfiguredGrid();
    }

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

    private void OnSearchResultSelected(object sender, SelectionChangedEventArgs e)
    {
        if (SearchResultsGrid.SelectedItem is not WingetSearchResult item)
            return;

        NewNameBox.Text = item.Name;
        NewWingetIdBox.Text = item.WingetId;
    }

    private void OnAddAppClick(object sender, RoutedEventArgs e)
    {
        string name = NewNameBox.Text.Trim();
        string id = NewWingetIdBox.Text.Trim();
        string category = string.IsNullOrWhiteSpace(CategoryCombo.Text) ? "Utilities" : CategoryCombo.Text.Trim();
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
            IconPath = iconPath
        });

        App.Config.Save();
        NewNameBox.Clear();
        NewWingetIdBox.Clear();
        NewIconPathBox.Clear();
        RefreshCategories();
        RefreshConfiguredGrid();
    }

    private void OnConfiguredFilterChanged(object sender, TextChangedEventArgs e) => RefreshConfiguredGrid();

    private void OnConfiguredAppSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ConfiguredAppsGrid.SelectedItem is not AppEntry app)
            return;

        EditNameBox.Text = app.Name;
        SelectedCategoryCombo.Text = app.Category;
        EditIconPathBox.Text = app.IconPath;
    }

    private void OnSaveEditClick(object sender, RoutedEventArgs e)
    {
        if (ConfiguredAppsGrid.SelectedItem is not AppEntry app)
            return;

        if (!string.IsNullOrWhiteSpace(EditNameBox.Text))
            app.Name = EditNameBox.Text.Trim();

        if (!string.IsNullOrWhiteSpace(SelectedCategoryCombo.Text))
            app.Category = SelectedCategoryCombo.Text.Trim();

        app.IconPath = EditIconPathBox.Text.Trim();
        app.Icon = null;

        App.Config.Save();
        RefreshCategories();
        RefreshConfiguredGrid();
    }

    private void OnDeleteAppClick(object sender, RoutedEventArgs e)
    {
        if (ConfiguredAppsGrid.SelectedItem is not AppEntry app)
            return;

        App.Config.Apps.Remove(app);
        App.Config.Save();
        EditNameBox.Clear();
        EditIconPathBox.Clear();
        RefreshCategories();
        RefreshConfiguredGrid();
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

    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dlg.ShowDialog() == true)
        {
            App.Config.ImportFrom(dlg.FileName);
            RefreshCategories();
            RefreshConfiguredGrid();
        }
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "apps.json" };
        if (dlg.ShowDialog() == true)
            App.Config.ExportTo(dlg.FileName);
    }

    private async void OnRefreshIconsClick(object sender, RoutedEventArgs e)
    {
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
        Close();
    }
}
