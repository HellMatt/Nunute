using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nunute.Services;

namespace Nunute;

public partial class CleanerWindow : Window
{
    private readonly SystemCleanerService _service = new();
    private readonly List<CleanerCategoryGroup> _categories;
    private CancellationTokenSource? _cts;
    private CleanerTargetItem? _filteredTarget;

    public CleanerWindow()
    {
        InitializeComponent();
        _categories = _service.CreateDefaultCategories(IsFrench);
        CleanerCategoriesItems.ItemsSource = _categories;
        Loaded += async (_, _) => await RunAnalyzeAsync();
        Closing += (_, _) => _cts?.Cancel();
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private async void OnAnalyzeCleanerClick(object sender, RoutedEventArgs e) =>
        await RunAnalyzeAsync();

    private void OnCancelCleanerClick(object sender, RoutedEventArgs e) =>
        _cts?.Cancel();

    private async Task RunAnalyzeAsync()
    {
        if (_cts is not null)
            return;

        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        AnalyzeCleanerBtn.IsEnabled = false;
        RunCleanBtn.IsEnabled = false;
        CancelCleanerBtn.Visibility = Visibility.Visible;
        CleanerProgress.Visibility = Visibility.Visible;
        CleanerStatusText.Text = Res("cln_analyzing_status");

        var progress = new Progress<string>(msg => CleanerStatusText.Text = msg);

        try
        {
            await _service.AnalyzeAsync(_categories, progress, ct);
            RefreshCategoriesAndTotals();
            RefreshDetailsGrid();

            long selectedBytes = _categories
                .SelectMany(c => c.Targets)
                .Where(t => t.IsChecked)
                .Sum(t => t.ScannedBytes);
            int selectedFiles = _categories
                .SelectMany(c => c.Targets)
                .Where(t => t.IsChecked)
                .Sum(t => t.ScannedFileCount);

            CleanerStatusText.Text = string.Format(
                Res("cln_analyze_done_status"),
                SystemInventoryService.FormatBytes(selectedBytes),
                selectedFiles);
        }
        catch (OperationCanceledException)
        {
            CleanerStatusText.Text = Res("status_cancelled");
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            AnalyzeCleanerBtn.IsEnabled = true;
            RunCleanBtn.IsEnabled = true;
            CancelCleanerBtn.Visibility = Visibility.Collapsed;
            CleanerProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshCategoriesAndTotals()
    {
        foreach (CleanerCategoryGroup cat in _categories)
            cat.RefreshState();

        long selectedBytes = _categories
            .SelectMany(c => c.Targets)
            .Where(t => t.IsChecked)
            .Sum(t => t.ScannedBytes);

        int selectedCount = _categories
            .SelectMany(c => c.Targets)
            .Count(t => t.IsChecked);

        RunCleanBtn.IsEnabled = selectedCount > 0 && _cts is null;
        CleanerSummaryText.Text = string.Format(
            Res("cln_recoverable_summary"),
            SystemInventoryService.FormatBytes(selectedBytes));
    }

    private void RefreshDetailsGrid()
    {
        if (_filteredTarget is not null)
        {
            CleanerDetailsHeaderText.Text = $"{_filteredTarget.Title} ({_filteredTarget.SizeFormatted})";
            ShowAllDetailsBtn.Visibility = Visibility.Visible;
            CleanerFilesGrid.ItemsSource = _filteredTarget.ScannedEntries
                .OrderByDescending(e => e.SizeBytes)
                .ToList();
        }
        else
        {
            CleanerDetailsHeaderText.Text = Res("cln_details_all_header");
            ShowAllDetailsBtn.Visibility = Visibility.Collapsed;
            CleanerFilesGrid.ItemsSource = _categories
                .SelectMany(c => c.Targets)
                .Where(t => t.IsChecked)
                .SelectMany(t => t.ScannedEntries)
                .OrderByDescending(e => e.SizeBytes)
                .Take(1500)
                .ToList();
        }
    }

    private void OnCategoryCheckBoxClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: CleanerCategoryGroup group })
        {
            bool targetState = group.Targets.Any(t => !t.IsChecked);
            foreach (CleanerTargetItem item in group.Targets)
                item.IsChecked = targetState;

            RefreshCategoriesAndTotals();
            if (_filteredTarget is null)
                RefreshDetailsGrid();
        }
    }

    private void OnTargetCheckBoxClick(object sender, RoutedEventArgs e)
    {
        RefreshCategoriesAndTotals();
        if (_filteredTarget is null)
            RefreshDetailsGrid();
    }

    private void OnTargetRowClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: CleanerTargetItem item })
        {
            _filteredTarget = item;
            RefreshDetailsGrid();
        }
    }

    private void OnShowAllDetailsClick(object sender, RoutedEventArgs e)
    {
        _filteredTarget = null;
        RefreshDetailsGrid();
    }

    private void OnSelectRecommendedClick(object sender, RoutedEventArgs e)
    {
        foreach (CleanerTargetItem item in _categories.SelectMany(c => c.Targets))
            item.IsChecked = item.IsRecommendedByDefault;

        RefreshCategoriesAndTotals();
        RefreshDetailsGrid();
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (CleanerTargetItem item in _categories.SelectMany(c => c.Targets))
            item.IsChecked = true;

        RefreshCategoriesAndTotals();
        RefreshDetailsGrid();
    }

    private void OnDeselectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (CleanerTargetItem item in _categories.SelectMany(c => c.Targets))
            item.IsChecked = false;

        RefreshCategoriesAndTotals();
        RefreshDetailsGrid();
    }

    private async void OnRunCleanClick(object sender, RoutedEventArgs e)
    {
        var checkedTargets = _categories
            .SelectMany(c => c.Targets)
            .Where(t => t.IsChecked)
            .ToList();

        if (checkedTargets.Count == 0 || _cts is not null)
            return;

        // Avertir si un navigateur sélectionné est en cours d'exécution
        bool anyBrowserChecked = checkedTargets.Any(t => t.CategoryId == "browsers");
        if (anyBrowserChecked)
        {
            List<string> runningBrowsers = _service.GetRunningBrowsers();
            if (runningBrowsers.Count > 0)
            {
                string browserWarn = string.Format(
                    Res("cln_browsers_running_warn"),
                    string.Join(", ", runningBrowsers));
                if (MessageBox.Show(this, browserWarn, Res("cln_window_title"), MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes)
                    return;
            }
        }

        long estimatedBytes = checkedTargets.Sum(t => t.ScannedBytes);
        string confirm = string.Format(
            Res("cln_confirm_msg"),
            checkedTargets.Count,
            SystemInventoryService.FormatBytes(estimatedBytes));

        if (MessageBox.Show(this, confirm, Res("cln_window_title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        AnalyzeCleanerBtn.IsEnabled = false;
        RunCleanBtn.IsEnabled = false;
        CancelCleanerBtn.Visibility = Visibility.Visible;
        CleanerProgress.Visibility = Visibility.Visible;

        var progress = new Progress<string>(msg => CleanerStatusText.Text = msg);

        try
        {
            CleanerExecutionResult result = await _service.CleanSelectedAsync(_categories, progress, ct);
            await _service.AnalyzeAsync(_categories, progress, ct);

            RefreshCategoriesAndTotals();
            RefreshDetailsGrid();

            CleanerStatusText.Text = string.Format(
                Res("cln_done_status"),
                SystemInventoryService.FormatBytes(result.FreedBytes),
                result.DeletedFilesCount,
                result.SkippedLockedCount);
        }
        catch (OperationCanceledException)
        {
            CleanerStatusText.Text = Res("status_cancelled");
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            AnalyzeCleanerBtn.IsEnabled = true;
            RunCleanBtn.IsEnabled = _categories.SelectMany(c => c.Targets).Any(t => t.IsChecked);
            CancelCleanerBtn.Visibility = Visibility.Collapsed;
            CleanerProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}