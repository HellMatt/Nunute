using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Nunute.Services;

namespace Nunute;

public partial class SystemInfoWindow : Window
{
    private readonly SystemInventoryService _service = new();
    private SystemInventorySnapshot? _snapshot;

    public SystemInfoWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadInventoryAsync();
    }

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private async Task LoadInventoryAsync()
    {
        RefreshInfoBtn.IsEnabled = false;
        CopySheetBtn.IsEnabled = false;
        InfoStatusText.Text = Res("sysinfo_loading");

        try
        {
            _snapshot = await _service.CollectAsync(IsFrench);

            HostNameBox.Text = _snapshot.HostName;
            DomainBox.Text = _snapshot.DomainOrWorkgroup;
            UserBox.Text = _snapshot.UserName;
            OsBox.Text = $"{_snapshot.OsEdition} {_snapshot.OsDisplayVersion}".Trim();
            BuildBox.Text = $"{_snapshot.OsBuild} ({_snapshot.Architecture})";
            UptimeBox.Text = _snapshot.Uptime;

            ManufacturerBox.Text = _snapshot.Manufacturer;
            ModelBox.Text = _snapshot.Model;
            ManufacturerSiteLinkText.Text = _snapshot.ManufacturerSiteLabel;
            ManufacturerSiteLinkText.Tag = _snapshot.ManufacturerSiteUrl;
            ManufacturerSiteLinkText.ToolTip = _snapshot.IsDirectModelSupportPage
                ? $"{Res("sysinfo_site_model_tooltip")}\n{_snapshot.ManufacturerSiteUrl}"
                : $"{Res("sysinfo_site_fallback_tooltip")}\n{_snapshot.ManufacturerSiteUrl}";
            SerialBox.Text = _snapshot.SerialNumber;
            BiosBox.Text = _snapshot.BiosVersion;
            CpuBox.Text = $"{_snapshot.CpuName} ({_snapshot.CpuCoresSummary})";
            RamBox.Text = _snapshot.RamSummary;
            GpuBox.Text = _snapshot.GpuName;

            DisksListControl.ItemsSource = _snapshot.Disks;
            NetworkListControl.ItemsSource = _snapshot.NetworkAdapters;
            InfoStatusText.Text = string.Empty;
        }
        finally
        {
            RefreshInfoBtn.IsEnabled = true;
            CopySheetBtn.IsEnabled = _snapshot is not null;
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) =>
        await LoadInventoryAsync();

    private void OnCopySheetClick(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null)
            return;

        Clipboard.SetText(_snapshot.ToClipboardText(IsFrench));
        InfoStatusText.Text = Res("sysinfo_copied_status");
    }

    private void OnOpenManufacturerSiteClick(object sender, MouseButtonEventArgs e)
    {
        if (ManufacturerSiteLinkText.Tag is string url && !string.IsNullOrWhiteSpace(url))
        {
            try
            {
                Process.Start(new ProcessStartInfo(url)
                {
                    UseShellExecute = true
                });
            }
            catch
            {
                // Ignoré
            }
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}