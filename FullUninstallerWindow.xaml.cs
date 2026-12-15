using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nunute.Services;

namespace Nunute;

public partial class FullUninstallerWindow : Window
{
    private readonly FullUninstallerService _service = new();
    private List<InstalledSoftwareEntry> _allApps = new();
    private List<ResidualItemEntry> _currentResiduals = new();

    public FullUninstallerWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAppsAsync();
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private async Task LoadAppsAsync()
    {
        RefreshUninstallerBtn.IsEnabled = false;
        UninstallerStatusText.Text = Res("sysinfo_loading");

        try
        {
            bool includeSystem = ShowSystemComponentsCheckBox.IsChecked == true;
            _allApps = await _service.LoadInstalledSoftwareAsync(includeSystem, IsFrench);
            ApplyFilter();
            UninstallerStatusText.Text = string.Empty;
        }
        finally
        {
            RefreshUninstallerBtn.IsEnabled = true;
        }
    }

    private void ApplyFilter()
    {
        if (!IsInitialized)
            return;

        string query = UninstallerSearchBox.Text.Trim();
        IEnumerable<InstalledSoftwareEntry> filtered = _allApps;

        if (!string.IsNullOrWhiteSpace(query))
        {
            filtered = filtered.Where(a =>
                a.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                a.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                a.DisplayVersion.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var list = filtered.ToList();
        InstalledAppsGrid.ItemsSource = list;
        UninstallerCountText.Text = string.Format(Res("uninst_count_fmt"), list.Count);
        UpdateActionButtons();
    }

    private void UpdateActionButtons()
    {
        var selected = InstalledAppsGrid.SelectedItem as InstalledSoftwareEntry;
        bool hasSelection = selected is not null;

        UninstallStandardBtn.IsEnabled = hasSelection && !string.IsNullOrWhiteSpace(selected!.UninstallString);
        UninstallSilentBtn.IsEnabled = hasSelection && selected!.HasQuietUninstall;
        ScanResidualsBtn.IsEnabled = hasSelection;
        RemoveRegEntryBtn.IsEnabled = hasSelection;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        ClearUninstallerSearchBtn.Visibility = string.IsNullOrEmpty(UninstallerSearchBox.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
        ApplyFilter();
    }

    private void OnClearSearchClick(object sender, RoutedEventArgs e)
    {
        UninstallerSearchBox.Text = string.Empty;
        UninstallerSearchBox.Focus();
    }

    private async void OnToggleSystemComponentsClick(object sender, RoutedEventArgs e) =>
        await LoadAppsAsync();

    private void OnGridSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateActionButtons();

    private void OnGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (InstalledAppsGrid.SelectedItem is InstalledSoftwareEntry app &&
            !string.IsNullOrWhiteSpace(app.InstallLocation) &&
            Directory.Exists(app.InstallLocation))
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{app.InstallLocation}\"") { UseShellExecute = true });
            }
            catch
            {
                // Ignoré
            }
        }
    }

    private async void OnUninstallStandardClick(object sender, RoutedEventArgs e) =>
        await ExecuteUninstallAsync(silent: false);

    private async void OnUninstallSilentClick(object sender, RoutedEventArgs e) =>
        await ExecuteUninstallAsync(silent: true);

    private async Task ExecuteUninstallAsync(bool silent)
    {
        if (InstalledAppsGrid.SelectedItem is not InstalledSoftwareEntry app)
            return;

        string confirm = string.Format(Res("uninst_confirm_msg"), app.DisplayName);
        if (MessageBox.Show(this, confirm, Res("uninst_window_title"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        UninstallStandardBtn.IsEnabled = false;
        UninstallSilentBtn.IsEnabled = false;
        UninstallerStatusText.Text = string.Format(Res("uninst_running_status"), app.DisplayName);

        try
        {
            await _service.RunUninstallerAsync(app, silent);
        }
        catch (Exception ex)
        {
            UninstallerStatusText.Text = ex.Message;
        }

        // Actualiser l'inventaire Registre et scanner automatiquement les dossiers résiduels
        await LoadAppsAsync();
        await ShowResidualsForAppAsync(app);
    }

    private async void OnScanResidualsClick(object sender, RoutedEventArgs e)
    {
        if (InstalledAppsGrid.SelectedItem is InstalledSoftwareEntry app)
            await ShowResidualsForAppAsync(app);
    }

    private async Task ShowResidualsForAppAsync(InstalledSoftwareEntry app)
    {
        UninstallerStatusText.Text = string.Format(Res("uninst_scanning_residuals"), app.DisplayName);
        _currentResiduals = await _service.ScanResidualsAsync(app, IsFrench);

        if (_currentResiduals.Count == 0)
        {
            UninstallerStatusText.Text = string.Format(Res("uninst_no_residuals"), app.DisplayName);
            return;
        }

        long totalBytes = _currentResiduals.Sum(r => r.SizeBytes);
        ResidualsHeaderText.Text = string.Format(
            Res("uninst_residuals_header_fmt"),
            app.DisplayName,
            _currentResiduals.Count,
            SystemInventoryService.FormatBytes(totalBytes));

        ResidualsGrid.ItemsSource = _currentResiduals;
        ResidualsRowDef.Height = new GridLength(185);
        ResidualsPanel.Visibility = Visibility.Visible;
        UninstallerStatusText.Text = string.Empty;
    }

    private async void OnDeleteResidualsClick(object sender, RoutedEventArgs e)
    {
        var toClean = _currentResiduals.Where(r => r.IsChecked).ToList();
        if (toClean.Count == 0)
            return;

        int moved = 0;
        foreach (ResidualItemEntry resItem in toClean)
        {
            if (Directory.Exists(resItem.FullPath))
            {
                bool ok = await Task.Run(() => DiskAnalyzerService.MoveToRecycleBin(resItem.FullPath));
                if (ok)
                    moved++;
            }
        }

        OnCloseResidualsPanelClick(sender, e);
        UninstallerStatusText.Text = string.Format(Res("uninst_residuals_cleaned_status"), moved);
    }

    private void OnCloseResidualsPanelClick(object sender, RoutedEventArgs e)
    {
        ResidualsPanel.Visibility = Visibility.Collapsed;
        ResidualsRowDef.Height = new GridLength(0);
        _currentResiduals.Clear();
    }

    private void OnRemoveRegistryEntryClick(object sender, RoutedEventArgs e)
    {
        if (InstalledAppsGrid.SelectedItem is not InstalledSoftwareEntry app)
            return;

        string confirm = string.Format(Res("uninst_remove_reg_confirm"), app.DisplayName);
        if (MessageBox.Show(this, confirm, Res("uninst_window_title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        if (_service.RemoveOrphanRegistryEntry(app))
        {
            _allApps.Remove(app);
            ApplyFilter();
            UninstallerStatusText.Text = string.Format(Res("uninst_reg_removed_status"), app.DisplayName);
        }
        else
        {
            UninstallerStatusText.Text = Res("start_admin_required_err");
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) =>
        await LoadAppsAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}