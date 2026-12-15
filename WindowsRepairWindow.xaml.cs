using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using Nunute.Services;

namespace Nunute;

public partial class WindowsRepairWindow : Window
{
    private readonly WindowsRepairService _service = new();
    private readonly List<WindowsRepairCategoryGroup> _categories;
    private CancellationTokenSource? _cts;

    public WindowsRepairWindow()
    {
        InitializeComponent();
        _categories = _service.CreateDefaultCategories(IsFrench);
        RepairCategoriesItems.ItemsSource = _categories;

        if (!IsAdministrator())
            AdminWarningBadge.Visibility = Visibility.Visible;

        UpdateRunButtonState();
        Closing += (_, _) => _cts?.Cancel();
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private static bool IsAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private void AppendConsoleLine(string line)
    {
        Dispatcher.BeginInvoke(() =>
        {
            RepairConsoleBox.AppendText(line + Environment.NewLine);
            RepairConsoleBox.ScrollToEnd();
        });
    }

    private void UpdateRunButtonState()
    {
        foreach (WindowsRepairCategoryGroup cat in _categories)
            cat.RefreshState();

        int count = _categories.SelectMany(c => c.Tasks).Count(t => t.IsChecked);
        RunSelectedRepairBtn.IsEnabled = count > 0 && _cts is null;
    }

    private void OnCategoryCheckBoxClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: WindowsRepairCategoryGroup group })
        {
            bool target = group.Tasks.Any(t => !t.IsChecked);
            foreach (WindowsRepairTaskItem task in group.Tasks)
                task.IsChecked = target;
            UpdateRunButtonState();
        }
    }

    private void OnTaskCheckBoxClick(object sender, RoutedEventArgs e) =>
        UpdateRunButtonState();

    private void OnSelectRecommendedClick(object sender, RoutedEventArgs e)
    {
        foreach (WindowsRepairTaskItem t in _categories.SelectMany(c => c.Tasks))
            t.IsChecked = t.IsRecommended;
        UpdateRunButtonState();
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (WindowsRepairTaskItem t in _categories.SelectMany(c => c.Tasks))
            t.IsChecked = true;
        UpdateRunButtonState();
    }

    private void OnDeselectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (WindowsRepairTaskItem t in _categories.SelectMany(c => c.Tasks))
            t.IsChecked = false;
        UpdateRunButtonState();
    }

    private async void OnRunSingleTaskClick(object sender, RoutedEventArgs e)
    {
        if (_cts is not null || sender is not Button { Tag: WindowsRepairTaskItem task })
            return;

        await ExecuteTasksAsync(new[] { task });
    }

    private async void OnRunSelectedClick(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
            return;

        var selected = _categories
            .SelectMany(c => c.Tasks)
            .Where(t => t.IsChecked)
            .ToList();

        if (selected.Count == 0)
            return;

        await ExecuteTasksAsync(selected);
    }

    private async Task ExecuteTasksAsync(IReadOnlyList<WindowsRepairTaskItem> tasks)
    {
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        RunSelectedRepairBtn.IsEnabled = false;
        CancelRepairBtn.Visibility = Visibility.Visible;
        RepairProgressBar.Visibility = Visibility.Visible;

        int completed = 0;
        int warnings = 0;

        try
        {
            foreach (WindowsRepairTaskItem task in tasks)
            {
                ct.ThrowIfCancellationRequested();

                task.State = RepairTaskExecutionState.Running;
                RepairStatusText.Text = string.Format(Res("rep_running_task_status"), task.Title);

                AppendConsoleLine($"============================================================");
                AppendConsoleLine($"[{DateTime.Now:HH:mm:ss}] {task.Title}");
                AppendConsoleLine($"> {task.CommandPreview}");
                AppendConsoleLine($"============================================================");

                int exitCode = await task.Executor(AppendConsoleLine, ct);

                if (exitCode == 0)
                {
                    task.State = RepairTaskExecutionState.Success;
                    completed++;
                }
                else
                {
                    task.State = RepairTaskExecutionState.WarningOrError;
                    warnings++;
                    AppendConsoleLine($"[Code retour : {exitCode}]");
                }

                AppendConsoleLine(string.Empty);
            }

            RepairStatusText.Text = string.Format(Res("rep_done_status"), completed, warnings);
        }
        catch (OperationCanceledException)
        {
            AppendConsoleLine(IsFrench ? "[Opération annulée par l'utilisateur]" : "[Operation cancelled by user]");
            RepairStatusText.Text = Res("status_cancelled");
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            CancelRepairBtn.Visibility = Visibility.Collapsed;
            RepairProgressBar.Visibility = Visibility.Collapsed;
            UpdateRunButtonState();
        }
    }

    private void OnCancelRepairClick(object sender, RoutedEventArgs e) =>
        _cts?.Cancel();

    private void OnCopyConsoleClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(RepairConsoleBox.Text))
        {
            Clipboard.SetText(RepairConsoleBox.Text);
            RepairStatusText.Text = Res("sysinfo_copied_status");
        }
    }

    private void OnClearConsoleClick(object sender, RoutedEventArgs e) =>
        RepairConsoleBox.Clear();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}