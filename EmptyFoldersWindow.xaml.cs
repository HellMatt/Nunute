using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Nunute.Services;

namespace Nunute;

public partial class EmptyFoldersWindow : Window
{
    private sealed record ScopeItem(string Label, IReadOnlyList<string> Paths)
    {
        public override string ToString() => Label;
    }

    private readonly DiskCleanupToolsService _service = new();
    private CancellationTokenSource? _cts;
    private List<EmptyFolderTreeNode> _roots = new();

    public EmptyFoldersWindow(string? preselectedPath = null)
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

        EmptyTargetCombo.ItemsSource = items;
        if (items.Count > 0)
        {
            int idx = string.IsNullOrWhiteSpace(customPath)
                ? 0
                : items.FindIndex(i => i.Paths.Count == 1 && string.Equals(i.Paths[0], customPath, StringComparison.OrdinalIgnoreCase));
            EmptyTargetCombo.SelectedIndex = Math.Max(0, idx);
        }
    }

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog();
        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            PopulateTargets(dlg.FolderName);
    }

    private async void OnStartScanClick(object sender, RoutedEventArgs e) =>
        await RunScanAsync();

    private async Task RunScanAsync()
    {
        if (_cts is not null || EmptyTargetCombo.SelectedItem is not ScopeItem scope)
            return;

        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        StartEmptyScanBtn.IsEnabled = false;
        CancelEmptyScanBtn.Visibility = Visibility.Visible;
        DeleteEmptySelectedBtn.IsEnabled = false;
        EmptyFoldersTree.ItemsSource = null;

        var progress = new Progress<string>(msg => EmptyStatusText.Text = msg);

        try
        {
            _roots = await _service.BuildEmptyFolderTreeAsync(scope.Paths, progress, ct);
            EmptyFoldersTree.ItemsSource = _roots;
            int totalEmpty = EnumerateAllNodes().Count(n => n.IsEmptyCandidate);
            UpdateSelectionStats();
            EmptyStatusText.Text = string.Format(Res("empty_done_status"), totalEmpty);
        }
        catch (OperationCanceledException)
        {
            EmptyStatusText.Text = Res("status_cancelled");
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            StartEmptyScanBtn.IsEnabled = true;
            CancelEmptyScanBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void OnCancelScanClick(object sender, RoutedEventArgs e) =>
        _cts?.Cancel();

    private IEnumerable<EmptyFolderTreeNode> EnumerateAllNodes()
    {
        static IEnumerable<EmptyFolderTreeNode> Traverse(EmptyFolderTreeNode node)
        {
            yield return node;
            foreach (EmptyFolderTreeNode child in node.Children)
            {
                foreach (EmptyFolderTreeNode desc in Traverse(child))
                    yield return desc;
            }
        }

        foreach (EmptyFolderTreeNode root in _roots)
        {
            foreach (EmptyFolderTreeNode n in Traverse(root))
                yield return n;
        }
    }

    private void UpdateSelectionStats()
    {
        var allCandidates = EnumerateAllNodes().Where(n => n.IsEmptyCandidate).ToList();
        int selectedCount = allCandidates.Count(n => n.IsChecked);

        DeleteEmptySelectedBtn.IsEnabled = selectedCount > 0;
        EmptySummaryText.Text = allCandidates.Count > 0
            ? string.Format(Res("empty_selected_summary"), selectedCount, allCandidates.Count)
            : string.Empty;
    }

    private void OnNodeCheckBoxClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: EmptyFolderTreeNode node })
        {
            PropagateCheckToBranch(node, node.IsChecked);
            if (!node.IsChecked)
                UncheckEmptyAncestors(node);
            UpdateSelectionStats();
        }
    }

    private static void PropagateCheckToBranch(EmptyFolderTreeNode node, bool isChecked)
    {
        if (node.IsEmptyCandidate)
            node.IsChecked = isChecked;

        foreach (EmptyFolderTreeNode child in node.Children)
            PropagateCheckToBranch(child, isChecked);
    }

    private static void UncheckEmptyAncestors(EmptyFolderTreeNode node)
    {
        EmptyFolderTreeNode? current = node.Parent;
        while (current is not null)
        {
            if (current.IsEmptyCandidate)
                current.IsChecked = false;
            current = current.Parent;
        }
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (EmptyFolderTreeNode n in EnumerateAllNodes())
        {
            if (n.IsEmptyCandidate)
                n.IsChecked = true;
        }
        UpdateSelectionStats();
    }

    private void OnDeselectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (EmptyFolderTreeNode n in EnumerateAllNodes())
        {
            if (n.IsEmptyCandidate)
                n.IsChecked = false;
        }
        UpdateSelectionStats();
    }

    private void OnExpandAllClick(object sender, RoutedEventArgs e)
    {
        foreach (EmptyFolderTreeNode n in EnumerateAllNodes())
            n.IsExpanded = true;
    }

    private void OnCollapseAllClick(object sender, RoutedEventArgs e)
    {
        foreach (EmptyFolderTreeNode n in EnumerateAllNodes())
        {
            if (n.Kind != EmptyFolderNodeKind.Root)
                n.IsExpanded = false;
        }
    }

    private void OnNodeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement { Tag: EmptyFolderTreeNode node } && Directory.Exists(node.FullPath))
            OpenFolderInExplorer(node.FullPath);
    }

    private static void OpenFolderInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch
        {
            // Ignoré
        }
    }

    // --- Menu contextuel au clic droit ---
    private void OnTreePreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source is not null && source is not TreeViewItem)
            source = VisualTreeHelper.GetParent(source);

        if (source is TreeViewItem item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void OnTreeContextMenuOpened(object sender, RoutedEventArgs e)
    {
        if (EmptyFoldersTree.SelectedItem is not EmptyFolderTreeNode node)
            return;

        CtxProtectMenuItem.IsEnabled = node.Kind is EmptyFolderNodeKind.Empty or EmptyFolderNodeKind.EmptyHidden or EmptyFolderNodeKind.Protected;
        CtxProtectMenuItem.Header = node.Kind == EmptyFolderNodeKind.Protected
            ? Res("empty_ctx_unprotect")
            : Res("empty_ctx_protect");
    }

    private void OnCtxOpenExplorerClick(object sender, RoutedEventArgs e)
    {
        if (EmptyFoldersTree.SelectedItem is EmptyFolderTreeNode node && Directory.Exists(node.FullPath))
            OpenFolderInExplorer(node.FullPath);
    }

    private async void OnCtxScanOnlyThisClick(object sender, RoutedEventArgs e)
    {
        if (EmptyFoldersTree.SelectedItem is EmptyFolderTreeNode node && Directory.Exists(node.FullPath))
        {
            PopulateTargets(node.FullPath);
            await RunScanAsync();
        }
    }

    private void OnCtxToggleProtectClick(object sender, RoutedEventArgs e)
    {
        if (EmptyFoldersTree.SelectedItem is not EmptyFolderTreeNode node)
            return;

        if (node.Kind == EmptyFolderNodeKind.Protected)
        {
            node.Kind = node.IsHidden ? EmptyFolderNodeKind.EmptyHidden : EmptyFolderNodeKind.Empty;
            node.IsChecked = true;
        }
        else if (node.IsEmptyCandidate)
        {
            node.Kind = EmptyFolderNodeKind.Protected;
            node.IsChecked = false;
            UncheckEmptyAncestors(node);
        }

        UpdateSelectionStats();
    }

    private void OnCtxCheckBranchClick(object sender, RoutedEventArgs e)
    {
        if (EmptyFoldersTree.SelectedItem is EmptyFolderTreeNode node)
        {
            PropagateCheckToBranch(node, true);
            UpdateSelectionStats();
        }
    }

    private void OnCtxUncheckBranchClick(object sender, RoutedEventArgs e)
    {
        if (EmptyFoldersTree.SelectedItem is EmptyFolderTreeNode node)
        {
            PropagateCheckToBranch(node, false);
            UncheckEmptyAncestors(node);
            UpdateSelectionStats();
        }
    }

    // --- Suppression sécurisée de bas en haut vers la Corbeille Windows ---
    private async void OnDeleteSelectedClick(object sender, RoutedEventArgs e)
    {
        var toDelete = EnumerateAllNodes()
            .Where(n => n.IsEmptyCandidate && n.IsChecked)
            .OrderByDescending(n => n.FullPath.Length)
            .ToList();

        if (toDelete.Count == 0)
            return;

        string confirm = string.Format(Res("empty_delete_confirm"), toDelete.Count);
        if (MessageBox.Show(this, confirm, Res("empty_window_title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        DeleteEmptySelectedBtn.IsEnabled = false;
        int deletedCount = 0;

        foreach (EmptyFolderTreeNode folder in toDelete)
        {
            if (!Directory.Exists(folder.FullPath))
            {
                folder.IsChecked = false;
                folder.Kind = EmptyFolderNodeKind.Deleted;
                deletedCount++;
                continue;
            }

            // Sécurité : ne déplacer vers la Corbeille que si le dossier est effectivement vide sur le disque
            bool isActuallyEmpty = await Task.Run(() =>
            {
                try
                {
                    return Directory.GetFileSystemEntries(folder.FullPath).Length == 0;
                }
                catch
                {
                    return false;
                }
            });

            if (!isActuallyEmpty)
            {
                folder.IsChecked = false;
                continue;
            }

            bool ok = await Task.Run(() => DiskAnalyzerService.MoveToRecycleBin(folder.FullPath));
            folder.IsChecked = false;
            if (ok)
            {
                folder.Kind = EmptyFolderNodeKind.Deleted;
                deletedCount++;
            }
            else
            {
                folder.Kind = EmptyFolderNodeKind.Failed;
            }
        }

        foreach (EmptyFolderTreeNode node in EnumerateAllNodes())
            node.RefreshBadge();

        UpdateSelectionStats();
        EmptyStatusText.Text = string.Format(Res("empty_deleted_status"), deletedCount);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}