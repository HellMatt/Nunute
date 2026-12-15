using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nunute.Services;

namespace Nunute;

public partial class StartupManagerWindow : Window
{
    private readonly StartupManagerService _service = new();
    private List<StartupEntryItem> _allEntries = new();

    public StartupManagerWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadEntriesAsync();
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private async Task LoadEntriesAsync()
    {
        RefreshStartupBtn.IsEnabled = false;
        StartupStatusText.Text = Res("sysinfo_loading");

        try
        {
            _allEntries = await _service.LoadStartupEntriesAsync(IsFrench);
            ApplyFilters();
            StartupStatusText.Text = string.Empty;
        }
        finally
        {
            RefreshStartupBtn.IsEnabled = true;
        }
    }

    private void ApplyFilters()
    {
        if (!IsInitialized)
            return;

        string query = StartupSearchBox.Text.Trim();
        string scope = (ScopeFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";

        IEnumerable<StartupEntryItem> filtered = _allEntries;

        filtered = scope switch
        {
            "Enabled" => filtered.Where(e => e.IsEnabled),
            "Disabled" => filtered.Where(e => !e.IsEnabled),
            "User" => filtered.Where(e => !e.IsMachineScope),
            "System" => filtered.Where(e => e.IsMachineScope),
            _ => filtered
        };

        if (!string.IsNullOrWhiteSpace(query))
        {
            filtered = filtered.Where(e =>
                e.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.LocationLabel.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.Command.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var list = filtered.ToList();
        StartupGrid.ItemsSource = list;

        int activeCount = _allEntries.Count(e => e.IsEnabled);
        StartupSummaryText.Text = string.Format(Res("start_summary_fmt"), activeCount, _allEntries.Count);
        UpdateSelectionButtons();
    }

    private void UpdateSelectionButtons()
    {
        bool hasSelection = StartupGrid.SelectedItem is StartupEntryItem;
        OpenLocationBtn.IsEnabled = hasSelection;
        DeleteEntryBtn.IsEnabled = hasSelection;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        ClearStartupSearchBtn.Visibility = string.IsNullOrEmpty(StartupSearchBox.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
        ApplyFilters();
    }

    private void OnClearSearchClick(object sender, RoutedEventArgs e)
    {
        StartupSearchBox.Text = string.Empty;
        StartupSearchBox.Focus();
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) =>
        ApplyFilters();

    private void OnGridSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateSelectionButtons();

    private void OnEntryToggleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: StartupEntryItem item } cb)
            return;

        bool targetState = cb.IsChecked == true;
        bool ok = _service.SetEntryEnabled(item, targetState);

        if (!ok)
        {
            cb.IsChecked = item.IsEnabled;
            StartupStatusText.Text = Res("start_admin_required_err");
            return;
        }

        int activeCount = _allEntries.Count(x => x.IsEnabled);
        StartupSummaryText.Text = string.Format(Res("start_summary_fmt"), activeCount, _allEntries.Count);
        StartupStatusText.Text = string.Format(
            targetState ? Res("start_enabled_status") : Res("start_disabled_status"),
            item.Name);
    }

    private void OnOpenLocationClick(object sender, RoutedEventArgs e)
    {
        if (StartupGrid.SelectedItem is not StartupEntryItem item)
            return;

        OpenTargetInExplorer(item);
    }

    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (StartupGrid.SelectedItem is StartupEntryItem item)
            OpenTargetInExplorer(item);
    }

    private static void OpenTargetInExplorer(StartupEntryItem item)
    {
        string path = item.ExecutablePath;
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
        }
        catch
        {
            // Ignoré
        }
    }

    private void OnDeleteEntryClick(object sender, RoutedEventArgs e)
    {
        if (StartupGrid.SelectedItem is not StartupEntryItem item)
            return;

        string confirm = string.Format(Res("start_delete_confirm"), item.Name);
        if (MessageBox.Show(this, confirm, Res("start_window_title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        if (_service.DeleteEntry(item))
        {
            _allEntries.Remove(item);
            ApplyFilters();
            StartupStatusText.Text = string.Format(Res("start_deleted_status"), item.Name);
        }
        else
        {
            StartupStatusText.Text = Res("start_admin_required_err");
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) =>
        await LoadEntriesAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}