using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Nunute.Services;

namespace Nunute;

public partial class HardwareMonitorWindow : Window
{
    private readonly HardwareSensorsService _service = new();
    private readonly DispatcherTimer _timer;
    private List<SensorReadingItem> _latestSensors = new();
    private bool _isPolling;

    public HardwareMonitorWindow()
    {
        InitializeComponent();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _timer.Tick += async (_, _) => await PollSensorsAsync();

        Loaded += async (_, _) =>
        {
            await PollSensorsAsync();
            _timer.Start();
        };

        Closed += (_, _) =>
        {
            _timer.Stop();
            _service.Dispose();
        };
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private async Task PollSensorsAsync()
    {
        if (_isPolling)
            return;

        _isPolling = true;
        try
        {
            HardwareSensorsSnapshot snap = await _service.ReadSensorsAsync(IsFrench);
            _latestSensors = snap.Sensors;

            CpuTempSummaryText.Text = snap.CpuMaxTempC.HasValue ? $"{snap.CpuMaxTempC.Value:F1} °C" : "N/A";
            GpuTempSummaryText.Text = snap.GpuMaxTempC.HasValue ? $"{snap.GpuMaxTempC.Value:F1} °C" : "N/A";

            if (snap.MaxFanRpm.HasValue)
                FanMaxSummaryText.Text = $"{snap.MaxFanRpm.Value:N0} RPM";
            else if (snap.HasZeroRpmFansOnly && !snap.NeedsAdminForFullSensors)
                FanMaxSummaryText.Text = Res("hw_fan_zero_stop");
            else
                FanMaxSummaryText.Text = "N/A";

            if (snap.NeedsAdminForFullSensors)
            {
                RelaunchAdminBtn.Visibility = Visibility.Visible;
                SensorsStatusText.Text = Res("hw_wmi_fallback_hint");
            }
            else
            {
                RelaunchAdminBtn.Visibility = Visibility.Collapsed;
            }

            ApplyFilter();
        }
        finally
        {
            _isPolling = false;
        }
    }

    private void OnRelaunchAsAdminClick(object sender, RoutedEventArgs e)
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath))
            return;

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                Verb = "runas"
            });
            Application.Current.Shutdown();
        }
        catch
        {
            // Élévation UAC annulée par l'utilisateur
        }
    }

    private void ApplyFilter()
    {
        if (!IsInitialized)
            return;

        string query = SensorSearchBox.Text.Trim();
        string unitFilter = (SensorTypeFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";

        IEnumerable<SensorReadingItem> filtered = _latestSensors;
        if (unitFilter != "All")
            filtered = filtered.Where(s => s.Unit == unitFilter);

        if (!string.IsNullOrWhiteSpace(query))
        {
            filtered = filtered.Where(s =>
                s.HardwareName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.SensorName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.SensorTypeLabel.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        SensorsGrid.ItemsSource = filtered.ToList();
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();
    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnAutoRefreshChanged(object sender, RoutedEventArgs e)
    {
        if (AutoRefreshCheckBox.IsChecked == true)
            _timer.Start();
        else
            _timer.Stop();
    }

    private async void OnResetMinMaxClick(object sender, RoutedEventArgs e)
    {
        _service.ResetMinMax();
        await PollSensorsAsync();
    }

    private async void OnManualRefreshClick(object sender, RoutedEventArgs e) =>
        await PollSensorsAsync();

    private void OnCopySensorsClick(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== Nunute — Capteurs Matériels ({Environment.MachineName}) ===");
        foreach (SensorReadingItem s in _latestSensors)
            sb.AppendLine($"{s.HardwareName} | {s.SensorName} : {s.CurrentFormatted} (Min: {s.MinFormatted}, Max: {s.MaxFormatted})");

        Clipboard.SetText(sb.ToString().TrimEnd());
        SensorsStatusText.Text = Res("sysinfo_copied_status");
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}