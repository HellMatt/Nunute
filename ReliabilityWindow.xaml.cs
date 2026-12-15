using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Nunute.Services;

namespace Nunute;

public partial class ReliabilityWindow : Window
{
    private readonly ReliabilityMonitorService _service = new();
    private ReliabilitySnapshot? _snapshot;

    public ReliabilityWindow()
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
        RefreshRelBtn.IsEnabled = false;
        RelStatusText.Text = Res("sysinfo_loading");

        try
        {
            _snapshot = await _service.LoadReliabilityAsync(IsFrench);
            StabilityScoreText.Text = _snapshot.LatestStabilityIndex > 0
                ? string.Format(Res("rel_score_fmt"), _snapshot.LatestStabilityIndex)
                : string.Empty;

            OpenMinidumpsBtn.IsEnabled = Directory.Exists(_snapshot.MinidumpDirectory);
            RelStatusText.Text = string.Format(Res("rel_dumps_status_fmt"), _snapshot.MinidumpCount);
            ApplyFilter();
        }
        finally
        {
            RefreshRelBtn.IsEnabled = true;
        }
    }

    private void ApplyFilter()
    {
        if (!IsInitialized || _snapshot is null)
            return;

        string query = RelSearchBox.Text.Trim();
        string catFilter = (RelCategoryCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";

        IEnumerable<ReliabilityRecordEntry> filtered = _snapshot.Records;
        if (catFilter != "All")
            filtered = filtered.Where(r => r.Category.ToString() == catFilter);

        if (!string.IsNullOrWhiteSpace(query))
        {
            filtered = filtered.Where(r =>
                r.ProductName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.SourceName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Message.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        ReliabilityGrid.ItemsSource = filtered.ToList();
    }

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) => ApplyFilter();
    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnOpenMinidumpsClick(object sender, RoutedEventArgs e)
    {
        if (_snapshot is not null && Directory.Exists(_snapshot.MinidumpDirectory))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_snapshot.MinidumpDirectory}\"") { UseShellExecute = true });
    }

    private void OnCopyReportClick(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null)
            return;

        var sb = new StringBuilder();
        sb.AppendLine($"=== Nunute — Fiabilité Windows ({Environment.MachineName}) | Indice: {_snapshot.LatestStabilityIndex}/10 ===");
        foreach (ReliabilityRecordEntry r in _snapshot.Records.Take(100))
            sb.AppendLine($"[{r.TimeFormatted}] [{r.CategoryLabel}] {r.ProductName} (ID {r.EventIdentifier}) : {r.Message}");

        Clipboard.SetText(sb.ToString().TrimEnd());
        RelStatusText.Text = Res("sysinfo_copied_status");
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) =>
        await LoadDataAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}