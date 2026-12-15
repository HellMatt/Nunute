using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Nunute.Services;

namespace Nunute;

public partial class DiskBenchmarkWindow : Window
{
    private sealed record DriveBenchItem(string RootPath, string DisplayText)
    {
        public override string ToString() => DisplayText;
    }

    private readonly DiskHealthAndBenchmarkService _service = new();
    private CancellationTokenSource? _cts;

    private readonly double[] _readScores = new double[4];
    private readonly double[] _writeScores = new double[4];

    public DiskBenchmarkWindow(string? preselectedDriveRoot = null)
    {
        InitializeComponent();
        PopulateDrives(preselectedDriveRoot);
        ApplyProfileLabels();
        Closing += (_, _) => _cts?.Cancel();
    }

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private bool IsGbUnit =>
        (UnitCombo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "GB";

    private BenchmarkProfile SelectedProfile =>
        (ProfileCombo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() switch
        {
            "NvmeSsd" => BenchmarkProfile.NvmeSsd,
            "FlashMemory" => BenchmarkProfile.FlashMemory,
            _ => BenchmarkProfile.Default
        };

    private BenchmarkTestRow[] GetActiveRowTypes() => SelectedProfile switch
    {
        BenchmarkProfile.NvmeSsd => new[]
        {
            BenchmarkTestRow.Seq1MQ8T1,
            BenchmarkTestRow.Seq128KQ32T1,
            BenchmarkTestRow.Rnd4KQ32T16,
            BenchmarkTestRow.Rnd4KQ1T1
        },
        _ => new[]
        {
            BenchmarkTestRow.Seq1MQ8T1,
            BenchmarkTestRow.Seq1MQ1T1,
            BenchmarkTestRow.Rnd4KQ32T1,
            BenchmarkTestRow.Rnd4KQ1T1
        }
    };

    private void OnProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsInitialized)
            return;

        Array.Clear(_readScores);
        Array.Clear(_writeScores);
        ApplyProfileLabels();
        RefreshAllScoreLabels();
    }

    private void ApplyProfileLabels()
    {
        if (RunAllBtnLabel is null)
            return;

        BenchmarkProfile profile = SelectedProfile;
        RunAllBtnLabel.Text = profile == BenchmarkProfile.FlashMemory ? "All\n1sec" : "All";
        RunAllBtnLabel.FontSize = profile == BenchmarkProfile.FlashMemory ? 13.5 : 16.5;

        if (profile == BenchmarkProfile.NvmeSsd)
        {
            Row1Label.Text = "SEQ1M\nQ8T1";
            Row2Label.Text = "SEQ128K\nQ32T1";
            Row3Label.Text = "RND4K\nQ32T16";
            Row4Label.Text = "RND4K\nQ1T1";
        }
        else
        {
            Row1Label.Text = "SEQ1M\nQ8T1";
            Row2Label.Text = "SEQ1M\nQ1T1";
            Row3Label.Text = "RND4K\nQ32T1";
            Row4Label.Text = "RND4K\nQ1T1";
        }
    }

    private void PopulateDrives(string? preselectedRoot)
    {
        var items = new List<DriveBenchItem>();
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable))
                    continue;

                long total = d.TotalSize;
                long used = Math.Max(0, total - d.AvailableFreeSpace);
                int pct = total > 0 ? (int)Math.Round(used * 100.0 / total) : 0;
                double usedGiB = used / (1024.0 * 1024.0 * 1024.0);
                double totalGiB = total / (1024.0 * 1024.0 * 1024.0);
                string letter = d.Name.TrimEnd('\\');

                items.Add(new DriveBenchItem(
                    d.Name,
                    $"{letter} {pct}% ({usedGiB:0}/{totalGiB:0} GiB)"));
            }
            catch
            {
                // Ignoré
            }
        }

        BenchDriveCombo.ItemsSource = items;
        if (items.Count > 0)
        {
            int idx = string.IsNullOrWhiteSpace(preselectedRoot)
                ? 0
                : items.FindIndex(i => string.Equals(i.RootPath, Path.GetPathRoot(preselectedRoot), StringComparison.OrdinalIgnoreCase));
            BenchDriveCombo.SelectedIndex = Math.Max(0, idx);
        }
    }

    private void OnUnitSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReadHeaderText is null || WriteHeaderText is null)
            return;

        string unit = IsGbUnit ? "GB/s" : "MB/s";
        ReadHeaderText.Text = $"Read ({unit})";
        WriteHeaderText.Text = $"Write ({unit})";
        RefreshAllScoreLabels();
    }

    private string FormatSpeed(double mbps)
    {
        double val = IsGbUnit ? (mbps / 1000.0) : mbps;
        return val.ToString("0.00");
    }

    private void RefreshAllScoreLabels()
    {
        Row1ReadText.Text = FormatSpeed(_readScores[0]);
        Row1WriteText.Text = FormatSpeed(_writeScores[0]);
        Row2ReadText.Text = FormatSpeed(_readScores[1]);
        Row2WriteText.Text = FormatSpeed(_writeScores[1]);
        Row3ReadText.Text = FormatSpeed(_readScores[2]);
        Row3WriteText.Text = FormatSpeed(_writeScores[2]);
        Row4ReadText.Text = FormatSpeed(_readScores[3]);
        Row4WriteText.Text = FormatSpeed(_writeScores[3]);
    }

    private async void OnRunAllClick(object sender, RoutedEventArgs e) =>
        await ExecuteBenchmarkIndicesAsync(new[] { 0, 1, 2, 3 });

    private async void OnRunSingleRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out int rowIdx))
            await ExecuteBenchmarkIndicesAsync(new[] { rowIdx });
    }

    private void OnStopBenchClick(object sender, RoutedEventArgs e) =>
        _cts?.Cancel();

    private async Task ExecuteBenchmarkIndicesAsync(IReadOnlyList<int> rowIndices)
    {
        if (_cts is not null || BenchDriveCombo.SelectedItem is not DriveBenchItem drive)
            return;

        int passes = int.TryParse((PassesCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int p) ? p : 3;
        long fileSize = long.TryParse((FileSizeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out long s) ? s : 1073741824L;
        BenchmarkProfile profile = SelectedProfile;
        BenchmarkTestRow[] activeTypes = GetActiveRowTypes();

        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        SetUiRunning(true);

        try
        {
            foreach (int idx in rowIndices)
            {
                if (ct.IsCancellationRequested)
                    break;

                BenchmarkTestRow rowType = activeTypes[idx];
                var progress = new Progress<BenchmarkProgressUpdate>(u =>
                {
                    BenchStatusText.Text = $"{u.CurrentRow} — {u.StatusText}";
                    if (u.CurrentSpeedMBps > 0)
                    {
                        if (u.IsWritePhase) _writeScores[idx] = u.CurrentSpeedMBps;
                        else _readScores[idx] = u.CurrentSpeedMBps;
                        RefreshAllScoreLabels();
                    }
                });

                (double r, double w) = await _service.RunBenchmarkRowAsync(
                    drive.RootPath,
                    rowType,
                    profile,
                    passes,
                    fileSize,
                    progress,
                    ct);

                _readScores[idx] = r;
                _writeScores[idx] = w;
                RefreshAllScoreLabels();
            }

            BenchStatusText.Text = ct.IsCancellationRequested
                ? Res("status_cancelled")
                : Res("bench_done_status");
        }
        catch (OperationCanceledException)
        {
            BenchStatusText.Text = Res("status_cancelled");
        }
        catch (Exception ex)
        {
            BenchStatusText.Text = ex.Message;
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetUiRunning(false);
        }
    }

    private void SetUiRunning(bool running)
    {
        RunAllBenchBtn.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        StopBenchBtn.Visibility = running ? Visibility.Visible : Visibility.Collapsed;

        BtnRow1.IsEnabled = !running;
        BtnRow2.IsEnabled = !running;
        BtnRow3.IsEnabled = !running;
        BtnRow4.IsEnabled = !running;
        PassesCombo.IsEnabled = !running;
        FileSizeCombo.IsEnabled = !running;
        ProfileCombo.IsEnabled = !running;
        BenchDriveCombo.IsEnabled = !running;
    }

    private void OnCopyBenchClick(object sender, RoutedEventArgs e)
    {
        string unit = IsGbUnit ? "GB/s" : "MB/s";
        string driveLabel = (BenchDriveCombo.SelectedItem as DriveBenchItem)?.DisplayText ?? "Disk";
        string profileLabel = (ProfileCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Default";
        string[] names =
        {
            Row1Label.Text.Replace('\n', ' '),
            Row2Label.Text.Replace('\n', ' '),
            Row3Label.Text.Replace('\n', ' '),
            Row4Label.Text.Replace('\n', ' ')
        };

        var sb = new StringBuilder();
        sb.AppendLine($"=== Nunute Disk Benchmark — {driveLabel} [{profileLabel}] ({unit}) ===");
        for (int i = 0; i < 4; i++)
            sb.AppendLine($"{names[i],-14} : Read {FormatSpeed(_readScores[i])} {unit} | Write {FormatSpeed(_writeScores[i])} {unit}");

        Clipboard.SetText(sb.ToString().TrimEnd());
        BenchStatusText.Text = Res("sysinfo_copied_status");
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}