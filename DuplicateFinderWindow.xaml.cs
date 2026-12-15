using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Nunute.Services;

namespace Nunute;

public partial class DuplicateFinderWindow : Window
{
    private sealed record ScopeItem(string Label, IReadOnlyList<string> Paths)
    {
        public override string ToString() => Label;
    }

    private readonly DiskCleanupToolsService _service = new();
    private CancellationTokenSource? _cts;
    private List<DuplicateFileGroup> _groups = new();

    public DuplicateFinderWindow(string? preselectedPath = null)
    {
        InitializeComponent();
        PopulateTargets(preselectedPath);
        Closing += (_, _) => _cts?.Cancel();
    }

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private void PopulateTargets(string? customPath)
    {
        var items = new List<ScopeItem>();
        var fixedRoots = new List<string>();

        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            if (d.IsReady && d.DriveType == DriveType.Fixed)
            {
                fixedRoots.Add(d.Name);
                items.Add(new ScopeItem($"[{d.Name.TrimEnd('\\')}] {d.VolumeLabel}", new[] { d.Name }));
            }
        }

        if (fixedRoots.Count > 1)
            items.Insert(0, new ScopeItem(Res("dup_all_drives_opt"), fixedRoots));

        if (!string.IsNullOrWhiteSpace(customPath) &&
            !items.Any(i => i.Paths.Count == 1 && string.Equals(i.Paths[0], customPath, StringComparison.OrdinalIgnoreCase)))
        {
            items.Insert(0, new ScopeItem(customPath, new[] { customPath }));
        }

        DupTargetCombo.ItemsSource = items;
        if (items.Count > 0)
        {
            int idx = string.IsNullOrWhiteSpace(customPath)
                ? 0
                : items.FindIndex(i => i.Paths.Count == 1 && string.Equals(i.Paths[0], customPath, StringComparison.OrdinalIgnoreCase));
            DupTargetCombo.SelectedIndex = Math.Max(0, idx);
        }
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog();
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            PopulateTargets(dlg.FolderName);
    }

    private async void OnStartScanClick(object sender, RoutedEventArgs e)
    {
        if (_cts is not null || DupTargetCombo.SelectedItem is not ScopeItem scope)
            return;

        long minSize = long.TryParse((MinSizeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out long m) ? m : 102400;

        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        StartDupScanBtn.IsEnabled = false;
        CancelDupScanBtn.Visibility = Visibility.Visible;
        DeleteDupSelectedBtn.IsEnabled = false;
        DuplicateGroupsList.ItemsSource = null;

        var progress = new Progress<string>(msg => DupStatusText.Text = msg);

        try
        {
            _groups = await _service.FindDuplicatesAsync(scope.Paths, minSize, progress, ct);
            DuplicateGroupsList.ItemsSource = _groups;
            UpdateSelectionStats();
            DupStatusText.Text = string.Format(Res("dup_done_status"), _groups.Count);
        }
        catch (OperationCanceledException)
        {
            DupStatusText.Text = Res("status_cancelled");
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            StartDupScanBtn.IsEnabled = true;
            CancelDupScanBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void OnCancelScanClick(object sender, RoutedEventArgs e) =>
        _cts?.Cancel();

    private void UpdateSelectionStats()
    {
        var selected = _groups
            .SelectMany(g => g.Files)
            .Where(f => f.IsSelectedForDeletion)
            .ToList();

        long totalBytes = selected.Sum(f => f.SizeBytes);
        DeleteDupSelectedBtn.IsEnabled = selected.Count > 0;
        DupSummaryText.Text = selected.Count > 0
            ? string.Format(Res("dup_selected_summary"), selected.Count, SystemInventoryService.FormatBytes(totalBytes))
            : string.Empty;
    }

    private void OnFileCheckChanged(object sender, RoutedEventArgs e) =>
        UpdateSelectionStats();

    private void OnSelectDuplicatesOnlyClick(object sender, RoutedEventArgs e)
    {
        foreach (DuplicateFileGroup group in _groups)
        {
            foreach (DuplicateFileEntry file in group.Files)
                file.IsSelectedForDeletion = !file.IsOriginalKept;
        }
        UpdateSelectionStats();
    }

    private void OnDeselectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (DuplicateFileGroup group in _groups)
        {
            foreach (DuplicateFileEntry file in group.Files)
                file.IsSelectedForDeletion = false;
        }
        UpdateSelectionStats();
    }

    private void OnDuplicateRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement { Tag: DuplicateFileEntry entry })
            return;

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{entry.FullPath}\"") { UseShellExecute = true });
        }
        catch
        {
            // Ignoré
        }
    }

    private async void OnDeleteSelectedClick(object sender, RoutedEventArgs e)
    {
        var toDelete = _groups
            .SelectMany(g => g.Files)
            .Where(f => f.IsSelectedForDeletion)
            .ToList();

        if (toDelete.Count == 0)
            return;

        long totalBytes = toDelete.Sum(f => f.SizeBytes);
        string confirm = string.Format(Res("dup_delete_confirm"), toDelete.Count, SystemInventoryService.FormatBytes(totalBytes));
        if (MessageBox.Show(this, confirm, Res("dup_window_title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        DeleteDupSelectedBtn.IsEnabled = false;
        int deletedCount = 0;

        await Task.Run(() =>
        {
            foreach (DuplicateFileEntry entry in toDelete)
            {
                if (DiskAnalyzerService.MoveToRecycleBin(entry.FullPath))
                    Interlocked.Increment(ref deletedCount);
            }
        });

        // Retirer les fichiers supprimés des groupes et supprimer les groupes devenus uniques
        var keptGroups = new List<DuplicateFileGroup>();
        foreach (DuplicateFileGroup group in _groups)
        {
            var remaining = group.Files.Where(f => File.Exists(f.FullPath)).ToList();
            if (remaining.Count >= 2)
            {
                group.Files.Clear();
                foreach (DuplicateFileEntry rem in remaining)
                    group.Files.Add(rem);
                keptGroups.Add(group);
            }
        }

        _groups = keptGroups;
        DuplicateGroupsList.ItemsSource = null;
        DuplicateGroupsList.ItemsSource = _groups;
        UpdateSelectionStats();
        DupStatusText.Text = string.Format(Res("dup_deleted_status"), deletedCount);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}