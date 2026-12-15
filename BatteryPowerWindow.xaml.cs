using System.Windows;
using System.Windows.Controls;
using Nunute.Services;

namespace Nunute;

public partial class BatteryPowerWindow : Window
{
    private readonly BatteryPowerService _service = new();
    private BatteryAndPowerReport? _report;
    private bool _suppressSchemeEvent;

    public BatteryPowerWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadReportAsync();
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private async Task LoadReportAsync()
    {
        BatteryDetailsSummaryText.Text = Res("sysinfo_loading");
        _report = await _service.CollectReportAsync(IsFrench);

        if (_report.HasBattery)
        {
            BatteryHealthText.Text = _report.DesignCapacityMwh > 0 ? $"{_report.HealthPercent:F1} %" : "OK";
            BatteryWearText.Text = _report.DesignCapacityMwh > 0 ? $"{_report.WearPercent:F1} %" : "—";
            BatteryCyclesText.Text = _report.CycleCount > 0 ? _report.CycleCount.ToString("N0") : "—";
            BatteryChargeText.Text = $"{_report.ChargePercent} %";

            var metaParts = new[] { _report.Manufacturer, _report.Chemistry }
                .Where(s => !string.IsNullOrWhiteSpace(s) && s != "—")
                .ToArray();
            string metaLabel = metaParts.Length > 0 ? $" ({string.Join(", ", metaParts)})" : string.Empty;
            string capLabel = _report.DesignCapacityMwh > 0
                ? $" — {_report.FullChargeCapacityMwh:N0} / {_report.DesignCapacityMwh:N0} mWh"
                : string.Empty;

            BatteryDetailsSummaryText.Text =
                $"{_report.BatteryName}{metaLabel}{capLabel} — {_report.PowerSourceStatus}";
        }
        else
        {
            BatteryHealthText.Text = "N/A";
            BatteryWearText.Text = "N/A";
            BatteryCyclesText.Text = "N/A";
            BatteryChargeText.Text = Res("bat_desktop_ac");
            BatteryDetailsSummaryText.Text = Res("bat_no_battery_msg");
        }

        BatteryHistoryGrid.ItemsSource = _report.History;

        _suppressSchemeEvent = true;
        PowerSchemesCombo.ItemsSource = _report.PowerSchemes;
        PowerSchemesCombo.SelectedItem = _report.PowerSchemes.FirstOrDefault(s => s.IsActive);
        _suppressSchemeEvent = false;

        HiberStatusText.Text = _report.HibernationEnabled
            ? string.Format(Res("bat_hiber_on_fmt"), SystemInventoryService.FormatBytes(_report.HiberFileBytes))
            : Res("bat_hiber_off");
    }

    private async void OnPowerSchemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSchemeEvent || PowerSchemesCombo.SelectedItem is not PowerSchemeOption opt)
            return;

        await _service.SetActivePowerSchemeAsync(opt.Guid);
    }

    private async void OnActivateHighPerfClick(object sender, RoutedEventArgs e)
    {
        await _service.ActivateHighPerformanceAsync();
        await LoadReportAsync();
    }

    private async void OnToggleHibernationClick(object sender, RoutedEventArgs e)
    {
        if (_report is null)
            return;

        bool target = !_report.HibernationEnabled;
        if (!await _service.SetHibernationEnabledAsync(target))
            MessageBox.Show(this, Res("start_admin_required_err"), Res("bat_window_title"), MessageBoxButton.OK, MessageBoxImage.Warning);

        await LoadReportAsync();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) =>
        await LoadReportAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}