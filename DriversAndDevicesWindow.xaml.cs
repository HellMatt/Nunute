using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Nunute.Services;

namespace Nunute;

public partial class DriversAndDevicesWindow : Window
{
    private readonly DriversAndDevicesService _service = new();
    private DriversAndDevicesSnapshot? _snapshot;

    public DriversAndDevicesWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadDataAsync();
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private async Task LoadDataAsync()
    {
        RefreshDriversBtn.IsEnabled = false;
        DriversStatusText.Text = Res("sysinfo_loading");

        try
        {
            _snapshot = await _service.LoadSnapshotAsync(IsFrench);

            int errCount = _snapshot.ErrorDevicesCount;
            ErrorDevicesCountText.Text = errCount.ToString("N0");
            ErrorDevicesCountText.Foreground = errCount > 0
                ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
                : new SolidColorBrush(Color.FromRgb(34, 197, 94));

            TotalDevicesCountText.Text = _snapshot.Devices.Count.ToString("N0");
            ThirdPartyDriversCountText.Text = _snapshot.ThirdPartyDriversCount.ToString("N0");

            // Si aucun périphérique n'est en erreur, afficher tous les périphériques par défaut
            OnlyErrorsCheckBox.IsChecked = errCount > 0;

            ApplyDeviceFilter();
            ApplyDriverFilter();
            DriversStatusText.Text = string.Empty;
        }
        finally
        {
            RefreshDriversBtn.IsEnabled = true;
        }
    }

    private void ApplyDeviceFilter()
    {
        if (!IsInitialized || _snapshot is null)
            return;

        string query = DeviceSearchBox.Text.Trim();
        bool onlyErrors = OnlyErrorsCheckBox.IsChecked == true;

        IEnumerable<PnpDeviceEntry> filtered = _snapshot.Devices;
        if (onlyErrors)
            filtered = filtered.Where(d => d.HasError);

        if (!string.IsNullOrWhiteSpace(query))
        {
            filtered = filtered.Where(d =>
                d.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                d.Manufacturer.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                d.PnpClass.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                d.PrimaryHardwareId.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        DevicesGrid.ItemsSource = filtered.ToList();
        UpdateCopyButton();
    }

    private void ApplyDriverFilter()
    {
        if (!IsInitialized || _snapshot is null)
            return;

        string query = DriverSearchBox.Text.Trim();
        bool showMs = ShowMicrosoftDriversCheckBox.IsChecked == true;

        IEnumerable<SignedDriverEntry> filtered = _snapshot.Drivers;
        if (!showMs)
            filtered = filtered.Where(d => d.IsThirdParty);

        if (!string.IsNullOrWhiteSpace(query))
        {
            filtered = filtered.Where(d =>
                d.DeviceName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                d.ProviderName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                d.DriverVersion.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                d.InfName.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        DriversGrid.ItemsSource = filtered.ToList();
    }

    private void UpdateCopyButton()
    {
        CopyHardwareIdBtn.IsEnabled = DriversTabControl.SelectedIndex == 0 &&
                                      DevicesGrid.SelectedItem is PnpDeviceEntry;
    }

    private void OnTabChanged(object sender, SelectionChangedEventArgs e) => UpdateCopyButton();
    private void OnDeviceFilterChanged(object sender, RoutedEventArgs e) => ApplyDeviceFilter();
    private void OnDeviceSearchChanged(object sender, TextChangedEventArgs e) => ApplyDeviceFilter();
    private void OnDeviceSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCopyButton();
    private void OnDriverFilterChanged(object sender, RoutedEventArgs e) => ApplyDriverFilter();
    private void OnDriverSearchChanged(object sender, TextChangedEventArgs e) => ApplyDriverFilter();

    private void OnCopyHardwareIdClick(object sender, RoutedEventArgs e)
    {
        if (DevicesGrid.SelectedItem is PnpDeviceEntry dev && !string.IsNullOrWhiteSpace(dev.PrimaryHardwareId))
        {
            Clipboard.SetText(dev.PrimaryHardwareId);
            DriversStatusText.Text = string.Format(Res("drv_hwid_copied_fmt"), dev.PrimaryHardwareId);
        }
    }

    private async void OnExportDriversClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = Res("drv_export_folder_title")
        };

        if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FolderName))
            return;

        string subFolder = Path.Combine(
            dlg.FolderName,
            $"Drivers_{Environment.MachineName}_{DateTime.Now:yyyyMMdd_HHmm}");

        ExportDriversBtn.IsEnabled = false;
        DriversStatusText.Text = Res("drv_exporting_status");

        try
        {
            (bool success, int count, string message) = await _service.ExportAllDriversAsync(
                subFolder,
                IsFrench,
                CancellationToken.None);

            DriversStatusText.Text = message;
            if (success && Directory.Exists(subFolder))
            {
                string openConfirm = string.Format(Res("drv_export_done_msg"), count, subFolder);
                if (MessageBox.Show(this, openConfirm, Res("drv_window_title"), MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{subFolder}\"") { UseShellExecute = true });
                }
            }
            else if (!success)
            {
                MessageBox.Show(this, message, Res("drv_window_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            ExportDriversBtn.IsEnabled = true;
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) =>
        await LoadDataAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}