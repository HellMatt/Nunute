using System.Windows;
using System.Windows.Controls;
using Nunute.Services;

namespace Nunute;

public partial class ServicesAndTasksWindow : Window
{
    private readonly ServicesAndTasksService _service = new();
    private List<WindowsServiceEntry> _allServices = new();
    private List<ScheduledTaskEntry> _allTasks = new();

    public ServicesAndTasksWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadAllAsync();
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private async Task LoadAllAsync()
    {
        RefreshAllBtn.IsEnabled = false;
        SrvStatusText.Text = Res("sysinfo_loading");

        try
        {
            Task<List<WindowsServiceEntry>> sTask = _service.LoadServicesAsync(IsFrench);
            Task<List<ScheduledTaskEntry>> tTask = _service.LoadScheduledTasksAsync();
            await Task.WhenAll(sTask, tTask);

            _allServices = sTask.Result;
            _allTasks = tTask.Result;

            ApplyServiceFilter();
            ApplyTaskFilter();
            SrvStatusText.Text = string.Format(Res("srv_loaded_summary_fmt"), _allServices.Count, _allTasks.Count);
        }
        finally
        {
            RefreshAllBtn.IsEnabled = true;
        }
    }

    private void ApplyServiceFilter()
    {
        if (!IsInitialized)
            return;

        string query = ServiceSearchBox.Text.Trim();
        string mode = (ServiceFilterCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "AutoStopped";

        IEnumerable<WindowsServiceEntry> filtered = _allServices;
        filtered = mode switch
        {
            "AutoStopped" => filtered.Where(s => s.IsAutoStopped),
            "ThirdParty" => filtered.Where(s => !s.IsMicrosoft),
            _ => filtered
        };

        if (!string.IsNullOrWhiteSpace(query))
        {
            filtered = filtered.Where(s =>
                s.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.PathName.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        ServicesGrid.ItemsSource = filtered.ToList();
        UpdateServiceButtons();
    }

    private void ApplyTaskFilter()
    {
        if (!IsInitialized)
            return;

        string query = TaskSearchBox.Text.Trim();
        bool showMs = ShowMicrosoftTasksCheckBox.IsChecked == true;

        IEnumerable<ScheduledTaskEntry> filtered = _allTasks;
        if (!showMs)
            filtered = filtered.Where(t => !t.IsMicrosoft);

        if (!string.IsNullOrWhiteSpace(query))
        {
            filtered = filtered.Where(t =>
                t.TaskName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.FolderPath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.ActionCommand.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        TasksGrid.ItemsSource = filtered.ToList();
        UpdateTaskButtons();
    }

    private void UpdateServiceButtons()
    {
        var srv = ServicesGrid.SelectedItem as WindowsServiceEntry;
        bool has = srv is not null;
        StartSrvBtn.IsEnabled = has && !srv!.IsRunning;
        StopSrvBtn.IsEnabled = has && srv!.IsRunning;
        RestartSrvBtn.IsEnabled = has && srv!.IsRunning;
        AutoModeSrvBtn.IsEnabled = has;
        ManualModeSrvBtn.IsEnabled = has;
        DisableModeSrvBtn.IsEnabled = has;
    }

    private void UpdateTaskButtons()
    {
        var task = TasksGrid.SelectedItem as ScheduledTaskEntry;
        bool has = task is not null;
        RunTaskBtn.IsEnabled = has && !task!.IsDisabled;
        EnableTaskBtn.IsEnabled = has && task!.IsDisabled;
        DisableTaskBtn.IsEnabled = has && !task!.IsDisabled;
    }

    private void OnServiceFilterChanged(object sender, SelectionChangedEventArgs e) => ApplyServiceFilter();
    private void OnServiceSearchChanged(object sender, TextChangedEventArgs e) => ApplyServiceFilter();
    private void OnServiceSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateServiceButtons();

    private void OnTaskFilterChanged(object sender, RoutedEventArgs e) => ApplyTaskFilter();
    private void OnTaskSearchChanged(object sender, TextChangedEventArgs e) => ApplyTaskFilter();
    private void OnTaskSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateTaskButtons();

    private async Task ExecuteServiceActionAsync(string action)
    {
        if (ServicesGrid.SelectedItem is not WindowsServiceEntry srv)
            return;

        SrvStatusText.Text = $"{srv.DisplayName} ({action})...";
        bool ok = await _service.ControlServiceAsync(srv.Name, action);
        if (!ok)
        {
            SrvStatusText.Text = Res("start_admin_required_err");
            return;
        }

        await LoadAllAsync();
    }

    private async void OnStartServiceClick(object sender, RoutedEventArgs e) => await ExecuteServiceActionAsync("start");
    private async void OnStopServiceClick(object sender, RoutedEventArgs e) => await ExecuteServiceActionAsync("stop");
    private async void OnRestartServiceClick(object sender, RoutedEventArgs e) => await ExecuteServiceActionAsync("restart");
    private async void OnSetAutoServiceClick(object sender, RoutedEventArgs e) => await ExecuteServiceActionAsync("auto");
    private async void OnSetManualServiceClick(object sender, RoutedEventArgs e) => await ExecuteServiceActionAsync("demand");
    private async void OnSetDisabledServiceClick(object sender, RoutedEventArgs e) => await ExecuteServiceActionAsync("disabled");

    private async Task ExecuteTaskActionAsync(string action)
    {
        if (TasksGrid.SelectedItem is not ScheduledTaskEntry task)
            return;

        bool ok = await _service.ControlScheduledTaskAsync(task.TaskFullName, action);
        if (!ok)
        {
            SrvStatusText.Text = Res("start_admin_required_err");
            return;
        }

        await LoadAllAsync();
    }

    private async void OnRunTaskClick(object sender, RoutedEventArgs e) => await ExecuteTaskActionAsync("run");
    private async void OnEnableTaskClick(object sender, RoutedEventArgs e) => await ExecuteTaskActionAsync("enable");
    private async void OnDisableTaskClick(object sender, RoutedEventArgs e) => await ExecuteTaskActionAsync("disable");

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await LoadAllAsync();
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}