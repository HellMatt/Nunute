using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using Nunute.Models;
using Nunute.Services;

namespace Nunute;

public partial class MainWindow : Window
{
    private enum StatusFilter
    {
        All,
        Installed,
        Updates,
        NotInstalled
    }

    private sealed record RuntimePackageItem(string Name, string WingetId, string Scope = "machine");

    private const double TwoColumnMinWidth = 860;

    private static readonly IReadOnlyList<RuntimePackageItem> DotNetRuntimes = new[]
    {
        new RuntimePackageItem(".NET Desktop Runtime 10 (LTS)", "Microsoft.DotNet.DesktopRuntime.10"),
        new RuntimePackageItem(".NET Desktop Runtime 9", "Microsoft.DotNet.DesktopRuntime.9"),
        new RuntimePackageItem(".NET Desktop Runtime 8 (LTS)", "Microsoft.DotNet.DesktopRuntime.8"),
        new RuntimePackageItem(".NET Desktop Runtime 6 (Legacy)", "Microsoft.DotNet.DesktopRuntime.6"),
        new RuntimePackageItem(".NET SDK 8 (LTS)", "Microsoft.DotNet.SDK.8"),
        new RuntimePackageItem(".NET Framework 4.8.1 Developer Pack", "Microsoft.DotNet.Framework.DeveloperPack_4")
    };

    private static readonly IReadOnlyList<RuntimePackageItem> VcppRuntimes = new[]
    {
        new RuntimePackageItem("VC++ 2015–2022 Redistributable (x64)", "Microsoft.VCRedist.2015+.x64"),
        new RuntimePackageItem("VC++ 2015–2022 Redistributable (x86)", "Microsoft.VCRedist.2015+.x86"),
        new RuntimePackageItem("VC++ 2013 Redistributable (x64)", "Microsoft.VCRedist.2013.x64"),
        new RuntimePackageItem("VC++ 2013 Redistributable (x86)", "Microsoft.VCRedist.2013.x86"),
        new RuntimePackageItem("VC++ 2012 Redistributable (x64)", "Microsoft.VCRedist.2012.x64"),
        new RuntimePackageItem("VC++ 2012 Redistributable (x86)", "Microsoft.VCRedist.2012.x86"),
        new RuntimePackageItem("VC++ 2010 Redistributable (x64)", "Microsoft.VCRedist.2010.x64"),
        new RuntimePackageItem("VC++ 2010 Redistributable (x86)", "Microsoft.VCRedist.2010.x86"),
        new RuntimePackageItem("VC++ 2008 Redistributable (x64)", "Microsoft.VCRedist.2008.x64"),
        new RuntimePackageItem("VC++ 2008 Redistributable (x86)", "Microsoft.VCRedist.2008.x86"),
        new RuntimePackageItem("VC++ 2005 Redistributable (x64)", "Microsoft.VCRedist.2005.x64"),
        new RuntimePackageItem("VC++ 2005 Redistributable (x86)", "Microsoft.VCRedist.2005.x86")
    };

    private static readonly IReadOnlyList<RuntimePackageItem> SystemRedistRuntimes = new[]
    {
        new RuntimePackageItem("DirectX End-User Runtime (Jun 2010)", "Microsoft.DirectX"),
        new RuntimePackageItem("Microsoft Edge WebView2 Runtime", "Microsoft.EdgeWebView2Runtime"),
        new RuntimePackageItem("OpenAL (Audio Runtime)", "OpenAL.OpenAL"),
        new RuntimePackageItem("NVIDIA PhysX System Software", "Nvidia.PhysX"),
        new RuntimePackageItem("XNA Framework Redistributable 4.0", "Microsoft.XNARedist")
    };

    private static readonly IReadOnlyList<RuntimePackageItem> JavaRuntimes = new[]
    {
        new RuntimePackageItem("Eclipse Temurin JRE 21 (LTS)", "EclipseAdoptium.Temurin.21.JRE"),
        new RuntimePackageItem("Eclipse Temurin JRE 17 (LTS)", "EclipseAdoptium.Temurin.17.JRE"),
        new RuntimePackageItem("Eclipse Temurin JRE 11 (LTS)", "EclipseAdoptium.Temurin.11.JRE"),
        new RuntimePackageItem("Eclipse Temurin JRE 8 (LTS)", "EclipseAdoptium.Temurin.8.JRE"),
        new RuntimePackageItem("Oracle Java Runtime Environment (JRE 8)", "Oracle.JavaRuntimeEnvironment"),
        new RuntimePackageItem("Microsoft Build of OpenJDK 21", "Microsoft.OpenJDK.21")
    };

    private readonly WingetService _winget = new();
    private readonly IconService _icons = new();
    private readonly AppSizeService _sizes = new();
    private readonly ShortcutService _shortcutsService = new();
	private readonly DebloatService _debloat = new();
	private readonly MaintenanceService _maintenance = new();
	
	private readonly AdvancedService _advanced = new();
	
	private readonly NetworkScannerService _netScanner = new();
    private readonly ObservableCollection<NetworkDeviceNode> _discoveredDevices = new();
    private readonly List<NetworkDeviceNode> _favoriteDevices = new();
    private CancellationTokenSource? _netScanCts;
    private readonly ManualResetEventSlim _netPauseGate = new(true);

    private bool IsNetworkTabActive => NavNetworkBtn?.IsChecked == true;
		
    private List<AdvancedTaskItem> _allAdvancedTasks = new();
    private List<AdvancedCategoryGroup> _currentAdvancedGroups = new();

    private bool IsAdvancedTabActive => NavAdvancedBtn?.IsChecked == true;
	
	private readonly DiskAnalyzerService _diskAnalyzer = new();
    private CancellationTokenSource? _diskScanCts;
    private DiskScanResult? _lastDiskScan;
    private DiskNode? _currentTreemapRoot;

    private bool IsDiskSpaceTabActive => NavDiskSpaceBtn?.IsChecked == true;
	
	private List<DebloatTaskItem> _allDebloatTasks = new();
    private List<DebloatCategoryGroup> _currentDebloatGroups = new(); 
    private List<AppEntry> _allApps = new();
    private List<WebShortcut> _allShortcuts = new();
    private List<WebShortcut> _filteredShortcuts = new();
    private List<CategoryGroup> _currentGroups = new();
    private StatusFilter _statusFilter = StatusFilter.All;
    private CancellationTokenSource? _batchCts;
    private bool _wingetAvailable = true;
    private bool _isBusy;
    private bool _isTwoColumnLayout;
    private int _scanSpinCount;

    private bool IsAppsTabActive => ApplicationsView?.Visibility == Visibility.Visible;
    private bool IsShortcutsTabActive => ShortcutsView?.Visibility == Visibility.Visible;
    private bool IsDebloatTabActive => DebloatView?.Visibility == Visibility.Visible;
    private bool IsToolsTabActive => ToolsView?.Visibility == Visibility.Visible;
	

    public MainWindow()
    {
        InitializeComponent();
		InitializeOverlayHotkey();
        UpdateThemeButtonVisual();
        UpdateAdminStatusVisual();
        UpdateLanguageButtonVisual();

        BindAppsFromConfig();
        BindShortcutsFromService();
        RefreshPresetsCombo();
        RebuildGroups();
        RebuildShortcutsList();
		BindDebloatTasks();
        RebuildDebloatGroups();
		PopulateDiskDriveCombo();
		BindAdvancedTasks();
        RebuildAdvancedGroups();
		InitializeNetworkScanner();
        UpdateFilterCounts();
        StatusText.Text = Res("status_ready");

        Loaded += async (_, _) =>
        {
            _ = CheckAppUpdateBadgeAsync();
            _ = LoadShortcutIconsAsync();
            await VerifyWingetAsync();

            if (!_wingetAvailable)
            {
                await AutoInstallWingetAsync();
            }

            if (_wingetAvailable)
            {
                await ScanAppsAsync();
                await LoadIconsAsync();
                _ = LoadSizesAsync();
                await ExecuteCliAutomationIfRequestedAsync();
            }
            else
            {
                await LoadIconsAsync();
            }
        };
    }

    private string Res(string key) => TryFindResource(key) as string ?? key;

    private void OnNavTabChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || ApplicationsView is null || ShortcutsView is null || DebloatView is null ||
            DiskSpaceView is null || AdvancedView is null || NetworkScanView is null || ToolsView is null || ScriptsView is null)
            return;

        if (!_isBusy && _batchCompletedOk)
            HideBatchProgressBars();

        bool showApps = NavAppsBtn.IsChecked == true;
        bool showDiskSpace = NavDiskSpaceBtn.IsChecked == true;
        bool showAdvanced = NavAdvancedBtn.IsChecked == true;
        bool showNetwork = NavNetworkBtn.IsChecked == true;
        bool showScripts = NavScriptsBtn.IsChecked == true;
        bool showTools = NavToolsBtn.IsChecked == true;

        ApplicationsView.Visibility = showApps ? Visibility.Visible : Visibility.Collapsed;
        DiskSpaceView.Visibility = showDiskSpace ? Visibility.Visible : Visibility.Collapsed;
        AdvancedView.Visibility = showAdvanced ? Visibility.Visible : Visibility.Collapsed;
        NetworkScanView.Visibility = showNetwork ? Visibility.Visible : Visibility.Collapsed;
        ScriptsView.Visibility = showScripts ? Visibility.Visible : Visibility.Collapsed;
        ToolsView.Visibility = showTools ? Visibility.Visible : Visibility.Collapsed;
        CollapseToolSubViews();

        if (showAdvanced)
        {
            RefreshAdvancedLocalization();
        }
        else if (showDiskSpace && DiskDriveCombo.Items.Count == 0)
        {
            PopulateDiskDriveCombo();
        }

        UpdateActionButtons();
    }

    private void BindDebloatTasks()
    {
        _allDebloatTasks = _debloat.Tasks.ToList();
        foreach (DebloatTaskItem task in _allDebloatTasks)
            task.PropertyChanged += OnDebloatTaskPropertyChanged;

        RefreshDebloatLocalization();
        _ = RefreshDebloatAppliedStatesAsync(updateRecommendedSelection: true);
    }
	
	private async Task RefreshDebloatAppliedStatesAsync(bool updateRecommendedSelection = false)
    {
        Dictionary<string, bool> states = await Task.Run(() => _debloat.EvaluateAppliedStates());

        foreach (DebloatTaskItem task in _allDebloatTasks)
        {
            bool applied = states.TryGetValue(task.Id, out bool isApplied) && isApplied;
            task.IsApplied = applied;
            if (updateRecommendedSelection)
                task.IsChecked = task.IncludedInRecommended && !applied;
        }

        foreach (DebloatCategoryGroup group in _currentDebloatGroups)
            group.RefreshState();

        UpdateActionButtons();
    }

    private void RefreshDebloatLocalization()
    {
        foreach (DebloatTaskItem task in _allDebloatTasks)
            task.Title = TryFindResource(task.TitleKey) as string ?? task.DefaultTitle;

        RebuildDebloatGroups();
    }

    private void OnDebloatTaskPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DebloatTaskItem.IsChecked))
        {
            foreach (DebloatCategoryGroup group in _currentDebloatGroups)
                group.RefreshState();

            UpdateActionButtons();
        }
    }

    private string GetDebloatCategoryTitle(DebloatCategory category) => category switch
    {
        DebloatCategory.BloatwareApps => Res("debloat_group_apps"),
        DebloatCategory.PrivacyTelemetry => Res("debloat_group_privacy"),
        DebloatCategory.PerformanceTweaks => Res("debloat_group_perf"),
        DebloatCategory.WorkstationTweaks => Res("debloat_group_workstation"),
        _ => category.ToString()
    };

    private void RebuildDebloatGroups()
    {
        if (LeftDebloatGroups is null || RightDebloatGroups is null)
            return;

        string query = DebloatFilterBox?.Text.Trim() ?? string.Empty;
        IEnumerable<DebloatTaskItem> filtered = _allDebloatTasks;

        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(t =>
                t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Id.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        if (ClearDebloatFilterBtn is not null)
            ClearDebloatFilterBtn.Visibility = string.IsNullOrEmpty(DebloatFilterBox?.Text) ? Visibility.Collapsed : Visibility.Visible;

        var expandedStates = _currentDebloatGroups.ToDictionary(g => g.Category, g => g.IsExpanded);

        _currentDebloatGroups = filtered
            .GroupBy(t => t.Category)
            .OrderBy(g => (int)g.Key)
            .Select(g =>
            {
                var group = new DebloatCategoryGroup
                {
                    Category = g.Key,
                    Title = GetDebloatCategoryTitle(g.Key),
                    Tasks = g.ToList(),
                    IsExpanded = !expandedStates.TryGetValue(g.Key, out bool wasExpanded) || wasExpanded
                };
                group.RefreshState();
                return group;
            })
            .ToList();

        double width = ActualWidth > 0 ? ActualWidth : Width;
        bool useTwoColumns = width >= TwoColumnMinWidth && _currentDebloatGroups.Count > 1;

        if (!useTwoColumns)
        {
            DebloatColumnsGapDef.Width = new GridLength(0);
            DebloatRightColumnDef.Width = new GridLength(0);
            LeftDebloatGroups.ItemsSource = _currentDebloatGroups;
            RightDebloatGroups.ItemsSource = null;
            return;
        }

        DebloatColumnsGapDef.Width = new GridLength(10);
        DebloatRightColumnDef.Width = new GridLength(1, GridUnitType.Star);

        int half = (_currentDebloatGroups.Count + 1) / 2;
        LeftDebloatGroups.ItemsSource = _currentDebloatGroups.Take(half).ToList();
        RightDebloatGroups.ItemsSource = _currentDebloatGroups.Skip(half).ToList();
    }

    private void OnDebloatFilterChanged(object sender, TextChangedEventArgs e) => RebuildDebloatGroups();

    private void OnClearDebloatFilterClick(object sender, RoutedEventArgs e)
    {
        DebloatFilterBox.Clear();
        DebloatFilterBox.Focus();
    }

    private void OnDebloatCategoryCheckBoxClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: DebloatCategoryGroup group })
            group.ToggleAll();
    }

    private void OnDebloatCategoryTitleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DebloatCategoryGroup group })
            group.IsExpanded = !group.IsExpanded;
    }

    private void OnSelectRecommendedDebloatClick(object sender, RoutedEventArgs e)
    {
        foreach (DebloatTaskItem task in _allDebloatTasks)
            task.IsChecked = task.IncludedInRecommended && !task.IsApplied;
    }

    private void OnSelectAllDebloatClick(object sender, RoutedEventArgs e)
    {
        foreach (DebloatCategoryGroup group in _currentDebloatGroups)
        {
            foreach (DebloatTaskItem task in group.Tasks)
                task.IsChecked = true;
        }
    }

    private void OnDeselectAllDebloatClick(object sender, RoutedEventArgs e)
    {
        foreach (DebloatTaskItem task in _allDebloatTasks)
            task.IsChecked = false;
    }

    private void OnCollapseAllDebloatClick(object sender, RoutedEventArgs e)
    {
        foreach (DebloatCategoryGroup group in _currentDebloatGroups)
            group.IsExpanded = false;
    }

    private void OnExpandAllDebloatClick(object sender, RoutedEventArgs e)
    {
        foreach (DebloatCategoryGroup group in _currentDebloatGroups)
            group.IsExpanded = true;
    }

    private async void OnApplyDebloatClick(object sender, RoutedEventArgs e)
    {
        List<DebloatTaskItem> selectedTasks = _allDebloatTasks.Where(t => t.IsChecked).ToList();
        await RunDebloatTasksAsync(selectedTasks);
    }

    private void BindShortcutsFromService()
    {
        foreach (WebShortcut old in _allShortcuts)
            old.PropertyChanged -= OnShortcutPropertyChanged;

        _shortcutsService.Load();
        _shortcutsService.RefreshDesktopStates();
        _allShortcuts = _shortcutsService.Shortcuts.ToList();

        foreach (WebShortcut sc in _allShortcuts)
            sc.PropertyChanged += OnShortcutPropertyChanged;
    }

    private void OnShortcutPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WebShortcut.IsChecked))
            UpdateActionButtons();
    }

    private async Task LoadShortcutIconsAsync()
    {
        using var semaphore = new SemaphoreSlim(3);
        var tasks = _allShortcuts
            .Where(s => s.Icon is null)
            .Select(async sc =>
            {
                await semaphore.WaitAsync();
                try
                {
                    ImageSource icon = await _shortcutsService.GetPreviewIconAsync(sc) ?? CreateFallbackGlobeIcon();
                    if (icon.CanFreeze && !icon.IsFrozen)
                        icon.Freeze();

                    await Dispatcher.InvokeAsync(() => sc.Icon = icon);
                }
                catch
                {
                    ImageSource fallback = CreateFallbackGlobeIcon();
                    await Dispatcher.InvokeAsync(() => sc.Icon = fallback);
                }
                finally
                {
                    semaphore.Release();
                }
            });

        await Task.WhenAll(tasks);
    }

    private static ImageSource CreateFallbackGlobeIcon()
    {
        var group = new DrawingGroup();
        var circle = new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(2, 132, 199)),
            new Pen(new SolidColorBrush(Color.FromRgb(3, 105, 161)), 1),
            new EllipseGeometry(new Point(8, 8), 6.5, 6.5));

        var meridian = new GeometryDrawing(
            null,
            new Pen(new SolidColorBrush(Color.FromRgb(224, 242, 254)), 1.1),
            Geometry.Parse("M 8,1.5 C 5,4.5 5,11.5 8,14.5 M 8,1.5 C 11,4.5 11,11.5 8,14.5 M 1.8,8 L 14.2,8"));

        group.Children.Add(circle);
        group.Children.Add(meridian);

        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }

    private void RebuildShortcutsList()
    {
        if (LeftShortcutsList is null || RightShortcutsList is null)
            return;

        string query = ShortcutFilterBox?.Text.Trim() ?? string.Empty;
        IEnumerable<WebShortcut> items = _allShortcuts;

        if (!string.IsNullOrEmpty(query))
        {
            items = items.Where(s =>
                s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.Url.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        _filteredShortcuts = items
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (ShortcutsEmptyHint is not null)
            ShortcutsEmptyHint.Visibility = _allShortcuts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (ClearShortcutFilterBtn is not null)
            ClearShortcutFilterBtn.Visibility = string.IsNullOrEmpty(ShortcutFilterBox?.Text) ? Visibility.Collapsed : Visibility.Visible;

        double width = ActualWidth > 0 ? ActualWidth : Width;
        bool useTwoColumns = width >= TwoColumnMinWidth && _filteredShortcuts.Count > 1;

        if (!useTwoColumns)
        {
            ShortcutColumnsGapDef.Width = new GridLength(0);
            ShortcutRightColumnDef.Width = new GridLength(0);
            LeftShortcutsList.ItemsSource = _filteredShortcuts;
            RightShortcutsList.ItemsSource = null;
            return;
        }

        ShortcutColumnsGapDef.Width = new GridLength(10);
        ShortcutRightColumnDef.Width = new GridLength(1, GridUnitType.Star);

        int half = (_filteredShortcuts.Count + 1) / 2;
        LeftShortcutsList.ItemsSource = _filteredShortcuts.Take(half).ToList();
        RightShortcutsList.ItemsSource = _filteredShortcuts.Skip(half).ToList();
    }

    private void OnShortcutFilterChanged(object sender, TextChangedEventArgs e) => RebuildShortcutsList();

    private void OnClearShortcutFilterClick(object sender, RoutedEventArgs e)
    {
        ShortcutFilterBox.Clear();
        ShortcutFilterBox.Focus();
    }

    private void OnSelectAllShortcutsClick(object sender, RoutedEventArgs e)
    {
        foreach (WebShortcut sc in _filteredShortcuts)
            sc.IsChecked = true;
    }

    private void OnDeselectAllShortcutsClick(object sender, RoutedEventArgs e)
    {
        foreach (WebShortcut sc in _allShortcuts)
            sc.IsChecked = false;
    }

    private async void OnAddShortcutsToDesktopClick(object sender, RoutedEventArgs e)
    {
        List<WebShortcut> targets = _allShortcuts.Where(s => s.IsChecked).ToList();
        if (targets.Count == 0 || _isBusy)
            return;

        _isBusy = true;
        UpdateActionButtons();
        StartRefreshIconSpin();

        try
        {
            int created = await _shortcutsService.CreateDesktopShortcutsAsync(targets);
            foreach (WebShortcut sc in targets)
                sc.IsChecked = false;

            string doneFmt = Res("shortcuts_added_status");
            StatusText.Text = string.Format(doneFmt, created);
        }
        finally
        {
            StopRefreshIconSpin();
            _isBusy = false;
            UpdateActionButtons();
        }
    }

    private static bool IsRunningAsAdministrator()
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

    private void UpdateAdminStatusVisual()
    {
        bool isAdmin = IsRunningAsAdministrator();
        AdminActiveBadge.Visibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;
        RelaunchAdminBtn.Visibility = isAdmin ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnRelaunchAdminClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
                return;

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            };

            Process.Start(psi);
            Application.Current.Shutdown();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // Annulé par l'utilisateur
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                string.Format(Res("admin_relaunch_error"), ex.Message),
                Res("admin_relaunch_btn"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void BindAppsFromConfig()
    {
        foreach (AppEntry oldApp in _allApps)
            oldApp.PropertyChanged -= OnAppEntryPropertyChanged;

        _allApps = App.Config.Apps.ToList();

        foreach (AppEntry app in _allApps)
            app.PropertyChanged += OnAppEntryPropertyChanged;
    }

    private void OnAppEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppEntry.IsChecked))
        {
            foreach (CategoryGroup group in _currentGroups)
                group.RefreshCheckState();

            UpdateActionButtons();
        }
        else if (e.PropertyName is nameof(AppEntry.SizeBytes) or nameof(AppEntry.Status))
        {
            foreach (CategoryGroup group in _currentGroups)
                group.UpdateCountSummary();

            UpdateActionButtons();
        }
    }

    private void OnCategoryCheckBoxClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: CategoryGroup group })
            group.ToggleAll();
    }

    private void OnCategoryTitleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CategoryGroup group })
            group.IsExpanded = !group.IsExpanded;
    }

    private void OnCollapseAllClick(object sender, RoutedEventArgs e)
    {
        foreach (CategoryGroup group in _currentGroups)
            group.IsExpanded = false;
    }

    private void OnExpandAllClick(object sender, RoutedEventArgs e)
    {
        foreach (CategoryGroup group in _currentGroups)
            group.IsExpanded = true;
    }

    private void StartRefreshIconSpin()
    {
        if (RefreshIconRotate is null)
            return;

        if (++_scanSpinCount > 1)
            return;

        var spin = new DoubleAnimation
        {
            From = 0,
            To = 360,
            Duration = TimeSpan.FromSeconds(1),
            RepeatBehavior = RepeatBehavior.Forever
        };

        RefreshIconRotate.BeginAnimation(RotateTransform.AngleProperty, spin);
    }

    private void StopRefreshIconSpin()
    {
        if (RefreshIconRotate is null)
            return;

        _scanSpinCount = Math.Max(0, _scanSpinCount - 1);
        if (_scanSpinCount > 0)
            return;

        RefreshIconRotate.BeginAnimation(RotateTransform.AngleProperty, null);
        RefreshIconRotate.Angle = 0;
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        if (IsShortcutsTabActive)
        {
            StartRefreshIconSpin();
            try
            {
                BindShortcutsFromService();
                RebuildShortcutsList();
                await LoadShortcutIconsAsync();
                UpdateActionButtons();
                StatusText.Text = Res("status_ready");
            }
            finally
            {
                StopRefreshIconSpin();
            }
            return;
        }
		
		if (IsDebloatTabActive)
        {
            StartRefreshIconSpin();
            StatusText.Text = Res("debloat_scanning_status");
            try
            {
                await RefreshDebloatAppliedStatesAsync(updateRecommendedSelection: false);
                StatusText.Text = Res("status_ready");
            }
            finally
            {
                StopRefreshIconSpin();
            }
            return;
        }
		
		if (IsDiskSpaceTabActive)
        {
            await StartDiskScanAsync();
            return;
        }

        _isBusy = true;
        UpdateActionButtons();

        try
        {
            if (!_wingetAvailable)
                await VerifyWingetAsync();

            if (_wingetAvailable)
            {
                await ScanAppsAsync();
                _ = LoadSizesAsync();
            }
        }
        finally
        {
            _isBusy = false;
            UpdateActionButtons();
        }
    }

    private async Task VerifyWingetAsync()
    {
        _wingetAvailable = await _winget.IsWingetAvailableAsync();
        WingetWarningBanner.Visibility = _wingetAvailable ? Visibility.Collapsed : Visibility.Visible;
        if (!_wingetAvailable && WingetBannerText is not null)
            WingetBannerText.Text = Res("winget_missing_banner");
        UpdateActionButtons();
    }

    private async Task<bool> AutoInstallWingetAsync()
    {
        if (_isBusy)
            return _wingetAvailable;

        _isBusy = true;
        UpdateActionButtons();

        WingetWarningBanner.Visibility = Visibility.Visible;
        WingetBannerText.Text = Res("winget_auto_installing_banner");
        InstallWingetBtn.IsEnabled = false;
        RetryWingetBtn.IsEnabled = false;

        StatusText.Text = Res("winget_auto_installing_banner");
        ActionProgress.IsIndeterminate = true;
        ActionProgress.Visibility = Visibility.Visible;
        LiveLogDrawer.Visibility = Visibility.Visible;
        LiveLogIndicator.Visibility = Visibility.Visible;

        try
        {
            bool installed = await _winget.InstallWingetAutomaticallyAsync(line =>
                Dispatcher.InvokeAsync(() => AppendLiveLog(line)));

            await VerifyWingetAsync();

            if (_wingetAvailable || installed)
            {
                StatusText.Text = Res("winget_auto_install_success");
                return true;
            }

            WingetBannerText.Text = Res("winget_missing_banner");
            StatusText.Text = Res("winget_missing_banner");
            return false;
        }
        finally
        {
            _isBusy = false;
            ActionProgress.IsIndeterminate = false;
            GeneralProgressPanel.Visibility = Visibility.Collapsed;
            LiveLogIndicator.Visibility = Visibility.Collapsed;
            InstallWingetBtn.IsEnabled = true;
            RetryWingetBtn.IsEnabled = true;
            UpdateActionButtons();
        }
    }

    private async void OnInstallWingetClick(object sender, RoutedEventArgs e)
    {
        bool ok = await AutoInstallWingetAsync();
        if (ok)
        {
            await ScanAppsAsync();
            _ = LoadSizesAsync();
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "ms-windows-store://pdp/?ProductId=9NBLGGH4NNS1",
                UseShellExecute = true
            });
        }
        catch
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "https://aka.ms/getwinget",
                UseShellExecute = true
            });
        }
    }

    private async void OnRetryWingetCheckClick(object sender, RoutedEventArgs e)
    {
        await VerifyWingetAsync();
        if (_wingetAvailable)
        {
            await ScanAppsAsync();
            _ = LoadSizesAsync();
        }
    }

    private async Task InstallRuntimePackagesAsync(IReadOnlyList<RuntimePackageItem> packages)
    {
        if (_isBusy || !_wingetAvailable || packages.Count == 0)
            return;

        List<AppEntry> targets = packages
            .Select(p =>
            {
                AppEntry? existing = _allApps.FirstOrDefault(a =>
                    string.Equals(a.WingetId, p.WingetId, StringComparison.OrdinalIgnoreCase));

                if (existing is not null)
                    return existing;

                return new AppEntry
                {
                    Name = p.Name,
                    WingetId = p.WingetId,
                    Scope = p.Scope,
                    Status = WingetStatus.NotInstalled
                };
            })
            .ToList();

        await RunBatchAsync(targets, uninstall: false, silent: true, showSummaryDialog: true);
    }

	private bool EnsureAdminForMaintenance()
    {
        if (IsRunningAsAdministrator())
            return true;

        MessageBoxResult choice = MessageBox.Show(
            this,
            Res("adv_dism_admin_required"),
            Res("adv_postdeploy_header"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (choice == MessageBoxResult.Yes)
            OnRelaunchAdminClick(this, new RoutedEventArgs());

        return false;
    }

    private async Task RunMaintenanceAsync(MaintenanceTaskKind kind)
    {
        if (_isBusy)
            return;

        if (kind == MaintenanceTaskKind.WindowsUpdateScan)
        {
            LiveLogDrawer.Visibility = Visibility.Visible;
            AppendLiveLog($"=== {Res("adv_windows_update")} ===");
            _maintenance.TriggerWindowsUpdateScan(line => AppendLiveLog(line));
            StatusText.Text = Res("adv_wu_triggered");
            return;
        }

        bool needsDism = kind is MaintenanceTaskKind.DismComponentCleanup or MaintenanceTaskKind.FullPostDeploy;
        if (needsDism && !EnsureAdminForMaintenance())
            return;

        if (needsDism)
        {
            MessageBoxResult confirm = MessageBox.Show(
                this,
                Res("adv_dism_confirm"),
                Res("adv_postdeploy_header"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
                return;
        }

        _isBusy = true;
        _batchCts = new CancellationTokenSource();
        CancellationToken ct = _batchCts.Token;

        UpdateActionButtons();
        CancelBatchBtn.Visibility = Visibility.Visible;
        CancelBatchBtn.IsEnabled = true;

        int totalSteps = kind == MaintenanceTaskKind.FullPostDeploy ? 3 : 1;
        ActionProgress.Minimum = 0;
        ActionProgress.Maximum = totalSteps;
        ActionProgress.Value = 0;
        ActionProgress.IsIndeterminate = totalSteps == 1;
        ActionProgress.Visibility = Visibility.Visible;
        LiveLogDrawer.Visibility = Visibility.Visible;
        LiveLogIndicator.Visibility = Visibility.Visible;

        int succeeded = 0;
        bool isAdmin = IsRunningAsAdministrator();
        void OnOutputLine(string line) => Dispatcher.InvokeAsync(() => AppendLiveLog(line));

        try
        {
            if (kind is MaintenanceTaskKind.CleanTempFiles or MaintenanceTaskKind.FullPostDeploy)
            {
                string stepTitle = Res("adv_clean_temp");
                StatusText.Text = string.Format(Res("adv_postdeploy_running"), stepTitle);
                AppendLiveLog($"=== {stepTitle} ===");

                var sw = Stopwatch.StartNew();
                bool ok = await _maintenance.CleanTempFilesAsync(isAdmin, OnOutputLine, ct);
                sw.Stop();

                if (ok)
                    succeeded++;

                App.History.Add(new HistoryEntry
                {
                    Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Action = "Maintenance",
                    AppName = stepTitle,
                    WingetId = "CleanTempFiles",
                    Success = ok,
                    Duration = $"{sw.Elapsed.TotalSeconds:0.0}s"
                });

                if (totalSteps > 1)
                    ActionProgress.Value++;
            }

            if (!ct.IsCancellationRequested &&
                kind is MaintenanceTaskKind.DismComponentCleanup or MaintenanceTaskKind.FullPostDeploy)
            {
                string stepTitle = Res("adv_dism_cleanup");
                StatusText.Text = string.Format(Res("adv_postdeploy_running"), stepTitle);
                AppendLiveLog($"=== {stepTitle} ===");

                var sw = Stopwatch.StartNew();
                bool ok = await _maintenance.RunDismComponentCleanupAsync(OnOutputLine, ct);
                sw.Stop();

                if (ok)
                    succeeded++;

                App.History.Add(new HistoryEntry
                {
                    Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Action = "Maintenance",
                    AppName = stepTitle,
                    WingetId = "DISM.StartComponentCleanup",
                    Success = ok,
                    Duration = $"{sw.Elapsed.TotalSeconds:0.0}s"
                });

                if (totalSteps > 1)
                    ActionProgress.Value++;
            }

            if (!ct.IsCancellationRequested && kind == MaintenanceTaskKind.FullPostDeploy)
            {
                string stepTitle = Res("adv_windows_update");
                StatusText.Text = string.Format(Res("adv_postdeploy_running"), stepTitle);
                AppendLiveLog($"=== {stepTitle} ===");

                _maintenance.TriggerWindowsUpdateScan(OnOutputLine);
                succeeded++;
                ActionProgress.Value++;
            }
        }
        catch (OperationCanceledException)
        {
            App.Logs.Info("[Maintenance] Opération post-déploiement annulée par l'utilisateur.");
        }
        finally
        {
            bool wasCancelled = ct.IsCancellationRequested;
            _batchCts.Dispose();
            _batchCts = null;

            _isBusy = false;
            CancelBatchBtn.Visibility = Visibility.Collapsed;
            ActionProgress.IsIndeterminate = false;
            GeneralProgressPanel.Visibility = Visibility.Collapsed;
            LiveLogIndicator.Visibility = Visibility.Collapsed;

            UpdateActionButtons();
            StatusText.Text = wasCancelled
                ? Res("status_cancelled")
                : string.Format(Res("adv_postdeploy_done"), succeeded, totalSteps);
        }
    }

    private bool EnsureAdminForDebloat()
    {
        if (IsRunningAsAdministrator())
            return true;

        MessageBoxResult choice = MessageBox.Show(
            this,
            Res("debloat_admin_required"),
            Res("debloat_menu_btn"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (choice == MessageBoxResult.Yes)
            OnRelaunchAdminClick(this, new RoutedEventArgs());

        return false;
    }

    private async Task RunDebloatTasksAsync(IReadOnlyList<DebloatTaskItem> tasks)
    {
        if (_isBusy || tasks.Count == 0)
            return;

        if (!EnsureAdminForDebloat())
            return;

        string confirm = FormatRes(
            "debloat_confirm_prompt",
            IsFrench ? "Appliquer les {0} optimisation(s) sélectionnée(s) ?" : "Apply the {0} selected tweak(s)?",
            tasks.Count);
        if (MessageBox.Show(this, confirm, Res("debloat_menu_btn"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        bool createRestorePoint = CreateRestorePointCheckBox?.IsChecked == true;

        _isBusy = true;
        _batchCts = new CancellationTokenSource();
        CancellationToken ct = _batchCts.Token;

        UpdateActionButtons();
        CancelBatchBtn.Visibility = Visibility.Visible;
        CancelBatchBtn.IsEnabled = true;

        int totalDebloatSteps = tasks.Count + (createRestorePoint ? 1 : 0);
        int completedDebloatSteps = 0;
        string debloatBarTitle = IsFrench ? "Optimisation Debloat Windows" : "Windows Debloat Optimization";
        BeginGeneralProgress(debloatBarTitle, totalDebloatSteps, showPerAppBar: false);

        LiveLogDrawer.Visibility = Visibility.Visible;
        LiveLogIndicator.Visibility = Visibility.Visible;

        int succeeded = 0;
        bool abortedByRestorePoint = false;
        void OnOutputLine(string line) => Dispatcher.InvokeAsync(() => AppendLiveLog(line));

        try
        {
            if (createRestorePoint)
            {
                string rpTitle = Res("debloat_creating_restore_point");
                StatusText.Text = rpTitle;
                AppendLiveLog($"=== {rpTitle} ===");
                UpdateGeneralProgress(completedDebloatSteps, totalDebloatSteps, 0.25, $"{debloatBarTitle} — {rpTitle}");

                var rpSw = Stopwatch.StartNew();
                string rpDescription = $"Nunute Debloat ({DateTime.Now:yyyy-MM-dd HH:mm})";
                bool rpOk = await _debloat.CreateSystemRestorePointAsync(rpDescription, OnOutputLine, ct);
                rpSw.Stop();

                completedDebloatSteps++;
                UpdateGeneralProgress(completedDebloatSteps, totalDebloatSteps);

                App.History.Add(new HistoryEntry
                {
                    Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Action = "RestorePoint",
                    AppName = rpDescription,
                    WingetId = "SystemRestore",
                    Success = rpOk,
                    Duration = $"{rpSw.Elapsed.TotalSeconds:0.0}s"
                });

                if (!rpOk)
                {
                    MessageBoxResult proceed = MessageBox.Show(
                        this,
                        Res("debloat_restore_point_failed_prompt"),
                        Res("debloat_menu_btn"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (proceed != MessageBoxResult.Yes)
                    {
                        abortedByRestorePoint = true;
                        return;
                    }
                }
            }

            foreach (DebloatTaskItem task in tasks)
            {
                if (ct.IsCancellationRequested)
                    break;

                string title = TryFindResource(task.TitleKey) as string ?? task.DefaultTitle;
                StatusText.Text = string.Format(Res("debloat_running_status"), title);
                AppendLiveLog($"=== {title} ===");
                UpdateGeneralProgress(completedDebloatSteps, totalDebloatSteps, 0.25, $"{debloatBarTitle} — {title}");

                var sw = Stopwatch.StartNew();
                bool ok = await _debloat.ExecuteTaskAsync(task, OnOutputLine, ct);
                sw.Stop();

                if (ok)
                    succeeded++;

                App.History.Add(new HistoryEntry
                {
                    Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Action = "Debloat",
                    AppName = title,
                    WingetId = task.Id,
                    Success = ok,
                    Duration = $"{sw.Elapsed.TotalSeconds:0.0}s"
                });

                completedDebloatSteps++;
                UpdateGeneralProgress(completedDebloatSteps, totalDebloatSteps);
            }
        }
        catch (OperationCanceledException)
        {
            App.Logs.Info("[Debloat] Opération annulée par l'utilisateur.");
        }
        finally
        {
            bool wasCancelled = ct.IsCancellationRequested || abortedByRestorePoint;
            _batchCts.Dispose();
            _batchCts = null;

            _isBusy = false;
            CancelBatchBtn.Visibility = Visibility.Collapsed;
            LiveLogIndicator.Visibility = Visibility.Collapsed;

            if (_wingetAvailable)
                await ScanAppsAsync();

            await RefreshDebloatAppliedStatesAsync(updateRecommendedSelection: false);
            UpdateActionButtons();

            if (wasCancelled)
            {
                HideBatchProgressBars();
                StatusText.Text = Res("status_cancelled");
            }
            else
            {
                string doneLine = FormatRes(
                    "debloat_done_status",
                    IsFrench ? "Debloat terminé : {0}/{1} tâche(s) réussie(s)." : "Debloat completed: {0}/{1} task(s) succeeded.",
                    succeeded,
                    tasks.Count);
                StatusText.Text = doneLine;
                CompleteGeneralProgressWithOk(doneLine, totalDebloatSteps);
            }
        }
    }
	
    private async void OnRestoreDebloatDefaultsClick(object sender, RoutedEventArgs e)
    {
        await RunRestoreDebloatDefaultsAsync();
    }

    private async Task RunRestoreDebloatDefaultsAsync()
    {
        if (_isBusy)
            return;

        if (!EnsureAdminForDebloat())
            return;

        if (MessageBox.Show(this, Res("debloat_restore_confirm"), Res("debloat_menu_btn"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _isBusy = true;
		await RefreshDebloatAppliedStatesAsync(updateRecommendedSelection: false);
        UpdateActionButtons();
        ActionProgress.IsIndeterminate = true;
        ActionProgress.Visibility = Visibility.Visible;
        LiveLogDrawer.Visibility = Visibility.Visible;
        LiveLogIndicator.Visibility = Visibility.Visible;

        try
        {
            bool ok = await _debloat.RestoreDefaultsAsync(
                line => Dispatcher.InvokeAsync(() => AppendLiveLog(line)),
                CancellationToken.None);

            StatusText.Text = string.Format(Res("debloat_done_status"), ok ? 1 : 0, 1);
        }
        finally
        {
            _isBusy = false;
            ActionProgress.IsIndeterminate = false;
            GeneralProgressPanel.Visibility = Visibility.Collapsed;
            LiveLogIndicator.Visibility = Visibility.Collapsed;
            UpdateActionButtons();
        }
    }

    private async Task ScanAppsAsync()
    {
        if (!_wingetAvailable)
            return;

        StatusText.Text = Res("status_scanning");
        StartRefreshIconSpin();

        try
        {
            List<WingetSearchResult> installedList = await _winget.GetInstalledAppsAsync();
            List<WingetSearchResult> upgradesList = await _winget.GetUpgradableAppsAsync();

            var installedById = installedList
                .Where(x => !string.IsNullOrWhiteSpace(x.WingetId))
                .GroupBy(x => x.WingetId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var upgradesById = upgradesList
                .Where(x => !string.IsNullOrWhiteSpace(x.WingetId))
                .GroupBy(x => x.WingetId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            foreach (AppEntry app in _allApps)
            {
                if (upgradesById.TryGetValue(app.WingetId, out var upg))
                {
                    app.InstalledVersion = !string.IsNullOrWhiteSpace(upg.Version)
                        ? upg.Version
                        : (installedById.TryGetValue(app.WingetId, out var instFallback) ? instFallback.Version : string.Empty);
                    app.AvailableVersion = upg.AvailableVersion;
                    app.Status = WingetStatus.UpdateAvailable;
                }
                else if (installedById.TryGetValue(app.WingetId, out var inst))
                {
                    app.InstalledVersion = inst.Version;
                    app.AvailableVersion = string.Empty;
                    app.Status = WingetStatus.UpToDate;
                }
                else
                {
                    app.InstalledVersion = string.Empty;
                    app.AvailableVersion = string.Empty;
                    app.Status = WingetStatus.NotInstalled;
                }
            }

            UpdateFilterCounts();
            RebuildGroups();
        }
        catch (Exception ex)
        {
            App.Logs.Info($"[Scan] {ex.Message}");
        }
        finally
        {
            StopRefreshIconSpin();
            StatusText.Text = Res("status_ready");
        }
    }

    private async Task LoadIconsAsync()
    {
        using var semaphore = new SemaphoreSlim(2);
        var tasks = _allApps
            .Where(a => a.Icon is null && !string.IsNullOrWhiteSpace(a.WingetId))
            .Select(async app =>
            {
                await semaphore.WaitAsync();
                try
                {
                    ImageSource? icon = await _icons.GetIconAsync(app) ?? CreateFallbackPackageIcon();
                    if (icon.CanFreeze && !icon.IsFrozen)
                        icon.Freeze();

                    await Dispatcher.InvokeAsync(() => app.Icon = icon);
                }
                catch
                {
                    ImageSource fallback = CreateFallbackPackageIcon();
                    await Dispatcher.InvokeAsync(() => app.Icon = fallback);
                }
                finally
                {
                    semaphore.Release();
                }
            });

        await Task.WhenAll(tasks);
    }

    private static ImageSource CreateFallbackPackageIcon()
    {
        var group = new DrawingGroup();

        var boxBody = new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(2, 136, 209)),
            new Pen(new SolidColorBrush(Color.FromRgb(3, 105, 161)), 1),
            Geometry.Parse("M 2,5 L 8,2 L 14,5 L 14,12 L 8,15 L 2,12 Z"));

        var boxTop = new GeometryDrawing(
            new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            null,
            Geometry.Parse("M 2,5 L 8,2 L 14,5 L 8,8 Z"));

        var ribbon = new GeometryDrawing(
            null,
            new Pen(new SolidColorBrush(Color.FromRgb(224, 242, 254)), 1.2),
            Geometry.Parse("M 5,3.5 L 11,6.5 M 8,8 L 8,15"));

        group.Children.Add(boxBody);
        group.Children.Add(boxTop);
        group.Children.Add(ribbon);

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private async Task LoadSizesAsync()
    {
        Dictionary<string, long> installedSnapshot = await Task.Run(() => _sizes.ReadInstalledSizesSnapshot());
        using var semaphore = new SemaphoreSlim(3);

        var tasks = _allApps
            .Where(a => !string.IsNullOrWhiteSpace(a.WingetId))
            .Select(async app =>
            {
                await semaphore.WaitAsync();
                try
                {
                    long? bytes = await _sizes.GetSizeBytesAsync(app, installedSnapshot);
                    await Dispatcher.InvokeAsync(() =>
                    {
                        app.SizeBytes = bytes;
                        bool isFr = string.Equals(App.Language.CurrentLanguage, "fr", StringComparison.OrdinalIgnoreCase);
                        app.SizeText = AppSizeService.FormatSize(bytes, isFr);
                    });
                }
                catch
                {
                    // Ignoré
                }
                finally
                {
                    semaphore.Release();
                }
            });

        await Task.WhenAll(tasks);
        await Dispatcher.InvokeAsync(UpdateActionButtons);
    }

    private void RefreshLocalizedSizeTexts()
    {
        bool isFr = string.Equals(App.Language.CurrentLanguage, "fr", StringComparison.OrdinalIgnoreCase);
        foreach (AppEntry app in _allApps)
            app.SizeText = AppSizeService.FormatSize(app.SizeBytes, isFr);
    }

    private void UpdateFilterCounts()
    {
        if (FilterAllText is null)
            return;

        int total = _allApps.Count;
        int installed = _allApps.Count(a => a.Status is WingetStatus.UpToDate or WingetStatus.UpdateAvailable);
        int updates = _allApps.Count(a => a.Status == WingetStatus.UpdateAvailable);
        int notInstalled = _allApps.Count(a => a.Status == WingetStatus.NotInstalled);

        FilterAllText.Text = $"{Res("filter_status_all")} ({total})";
        FilterInstalledText.Text = $"{Res("filter_status_installed")} ({installed})";
        FilterUpdatesText.Text = $"{Res("filter_status_updates")} ({updates})";
        FilterNotInstalledText.Text = $"{Res("filter_status_not_installed")} ({notInstalled})";
    }

    private void RebuildGroups()
    {
        if (LeftColumnGroups is null)
            return;

        string textQuery = FilterBox?.Text.Trim() ?? string.Empty;

        IEnumerable<AppEntry> filtered = _allApps;
        if (!string.IsNullOrEmpty(textQuery))
        {
            filtered = filtered.Where(a =>
                a.Name.Contains(textQuery, StringComparison.OrdinalIgnoreCase) ||
                a.Category.Contains(textQuery, StringComparison.OrdinalIgnoreCase) ||
                a.WingetId.Contains(textQuery, StringComparison.OrdinalIgnoreCase));
        }

        filtered = _statusFilter switch
        {
            StatusFilter.Installed => filtered.Where(a => a.Status is WingetStatus.UpToDate or WingetStatus.UpdateAvailable),
            StatusFilter.Updates => filtered.Where(a => a.Status == WingetStatus.UpdateAvailable),
            StatusFilter.NotInstalled => filtered.Where(a => a.Status == WingetStatus.NotInstalled),
            _ => filtered
        };

        var expandedStates = _currentGroups.ToDictionary(g => g.Name, g => g.IsExpanded, StringComparer.OrdinalIgnoreCase);

        _currentGroups = filtered
            .GroupBy(a => string.IsNullOrWhiteSpace(a.Category) ? "Other" : a.Category, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var group = new CategoryGroup
                {
                    Name = g.Key,
                    Apps = g.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                    IsExpanded = !expandedStates.TryGetValue(g.Key, out bool wasExpanded) || wasExpanded
                };
                group.RefreshCheckState();
                group.UpdateCountSummary();
                return group;
            })
            .ToList();

        UpdateCategoryColumnsLayout();
        UpdateActionButtons();
        UpdateResetButtonState();
    }

    private void UpdateCategoryColumnsLayout()
    {
        if (LeftColumnGroups is null || RightColumnGroups is null)
            return;

        double width = ActualWidth > 0 ? ActualWidth : Width;
        bool useTwoColumns = width >= TwoColumnMinWidth && _currentGroups.Count > 1;
        _isTwoColumnLayout = useTwoColumns;

        if (!useTwoColumns)
        {
            ColumnsGapDef.Width = new GridLength(0);
            RightColumnDef.Width = new GridLength(0);
            LeftColumnGroups.ItemsSource = _currentGroups;
            RightColumnGroups.ItemsSource = null;
            return;
        }

        ColumnsGapDef.Width = new GridLength(10);
        RightColumnDef.Width = new GridLength(1, GridUnitType.Star);

        var leftList = new List<CategoryGroup>();
        var rightList = new List<CategoryGroup>();
        int leftWeight = 0;
        int rightWeight = 0;

        foreach (CategoryGroup group in _currentGroups)
        {
            int weight = 2 + group.Apps.Count;
            if (leftWeight <= rightWeight)
            {
                leftList.Add(group);
                leftWeight += weight;
            }
            else
            {
                rightList.Add(group);
                rightWeight += weight;
            }
        }

        LeftColumnGroups.ItemsSource = leftList;
        RightColumnGroups.ItemsSource = rightList;
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || !IsInitialized)
            return;

        double width = ActualWidth > 0 ? ActualWidth : Width;
        bool shouldUseTwoColumns = width >= TwoColumnMinWidth && _currentGroups.Count > 1;
        if (shouldUseTwoColumns != _isTwoColumnLayout)
            UpdateCategoryColumnsLayout();

        RebuildShortcutsList();
		RebuildDebloatGroups();
		RebuildAdvancedGroups();
    }

    private void UpdateResetButtonState()
    {
        if (ResetFiltersBtn is null)
            return;

        bool hasText = !string.IsNullOrWhiteSpace(FilterBox?.Text);
        bool hasStatus = _statusFilter != StatusFilter.All;
        ResetFiltersBtn.IsEnabled = hasText || hasStatus;
        if (ClearFilterBtn is not null)
            ClearFilterBtn.Visibility = string.IsNullOrEmpty(FilterBox?.Text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateActionButtons()
    {
        if (DownloadBtn is null || UninstallBtn is null || SelectionCountText is null)
            return;

        if (RefreshBtn is not null)
            RefreshBtn.IsEnabled = !_isBusy;

        // Affichage exclusif des barres d'actions selon l'onglet actif
        if (AppsBottomActions is not null)
            AppsBottomActions.Visibility = IsAppsTabActive ? Visibility.Visible : Visibility.Collapsed;

        if (ShortcutsBottomActions is not null)
            ShortcutsBottomActions.Visibility = IsShortcutsTabActive ? Visibility.Visible : Visibility.Collapsed;

        if (DebloatBottomActions is not null)
            DebloatBottomActions.Visibility = IsDebloatTabActive ? Visibility.Visible : Visibility.Collapsed;

        if (CreateRestorePointCheckBox is not null)
            CreateRestorePointCheckBox.Visibility = IsDebloatTabActive ? Visibility.Visible : Visibility.Collapsed;

        if (AdvancedBottomActions is not null)
            AdvancedBottomActions.Visibility = IsAdvancedTabActive ? Visibility.Visible : Visibility.Collapsed;

        int totalExportableItems =
            _allApps.Count(a => a.IsChecked) +
            _allDebloatTasks.Count(t => t.IsChecked) +
            _allShortcuts.Count(s => s.IsChecked);

        if (ExportPs1Btn is not null)
        {
            ExportPs1Btn.Visibility = (IsAppsTabActive || IsShortcutsTabActive || IsDebloatTabActive)
                ? Visibility.Visible
                : Visibility.Collapsed;
            ExportPs1Btn.IsEnabled = !_isBusy && totalExportableItems > 0;
        }

        if (IsShortcutsTabActive)
        {
            int selectedShortcuts = _allShortcuts.Count(s => s.IsChecked);
            SelectionCountText.Text = FormatRes(
                "shortcuts_selection_count",
                IsFrench ? "{0} raccourci(s) sélectionné(s) sur {1}" : "{0} of {1} shortcut(s) selected",
                selectedShortcuts,
                _allShortcuts.Count);

            if (AddShortcutsBtn is not null)
                AddShortcutsBtn.IsEnabled = !_isBusy && selectedShortcuts > 0;
            return;
        }

        if (IsDebloatTabActive)
        {
            int selectedDebloat = _allDebloatTasks.Count(t => t.IsChecked);
            SelectionCountText.Text = FormatRes(
                "debloat_selection_count",
                IsFrench ? "{0} optimisation(s) sélectionnée(s) sur {1}" : "{0} of {1} tweak(s) selected",
                selectedDebloat,
                _allDebloatTasks.Count);

            if (CreateRestorePointCheckBox is not null)
                CreateRestorePointCheckBox.IsEnabled = !_isBusy;
            if (ApplyDebloatBtn is not null)
                ApplyDebloatBtn.IsEnabled = !_isBusy && selectedDebloat > 0;
            if (RestoreDebloatBtn is not null)
                RestoreDebloatBtn.IsEnabled = !_isBusy;
            return;
        }

        if (IsDiskSpaceTabActive)
        {
            SelectionCountText.Text = _lastDiskScan is not null
                ? $"{_lastDiskScan.TotalFiles:N0} fichiers — {_lastDiskScan.TotalFolders:N0} dossiers"
                : string.Empty;
            return;
        }

        if (IsAdvancedTabActive)
        {
            int selectedAdv = _allAdvancedTasks.Count(t => t.IsChecked);
            SelectionCountText.Text = FormatRes(
                "adv_selection_count",
                IsFrench ? "{0} action(s) sélectionnée(s) sur {1}" : "{0} of {1} action(s) selected",
                selectedAdv,
                _allAdvancedTasks.Count);

            if (ApplyAdvancedBtn is not null)
                ApplyAdvancedBtn.IsEnabled = !_isBusy && selectedAdv > 0;
            return;
        }

        if (IsNetworkTabActive)
        {
            SelectionCountText.Text = $"{_discoveredDevices.Count} périphérique(s) détecté(s) — {_favoriteDevices.Count} favori(s)";
            return;
        }

        if (IsToolsTabActive)
		{
			int count = ToolsCardsGrid?.Children.Count ?? 16;
			SelectionCountText.Text = FormatRes(
				"tools_footer_count",
				IsFrench ? "{0} utilitaires disponibles dans Outils" : "{0} utilities available in Tools",
				count);
			return;
		}

        List<AppEntry> checkedApps = _allApps.Where(a => a.IsChecked).ToList();
        long totalBytes = checkedApps.Where(a => a.SizeBytes is > 0).Sum(a => a.SizeBytes!.Value);
        bool isFr = string.Equals(App.Language.CurrentLanguage, "fr", StringComparison.OrdinalIgnoreCase);

        string baseCount = FormatRes(
            "status_selection_count",
            isFr ? "{0} application(s) sélectionnée(s) sur {1}" : "{0} of {1} app(s) selected",
            checkedApps.Count,
            _allApps.Count);

        if (checkedApps.Count > 0 && totalBytes > 0)
        {
            string sizeSuffixFmt = TryFindResource("main_selection_size_suffix") as string ?? " — {0} requis";
            SelectionCountText.Text = baseCount + string.Format(sizeSuffixFmt, AppSizeService.FormatSize(totalBytes, isFr));
        }
        else
        {
            SelectionCountText.Text = baseCount;
        }

        DownloadBtn.IsEnabled = !_isBusy && _wingetAvailable && checkedApps.Count > 0;
        UninstallBtn.IsEnabled = !_isBusy && _wingetAvailable &&
            checkedApps.Any(a => a.Status is WingetStatus.UpToDate or WingetStatus.UpdateAvailable);
    }
	
	private string FormatRes(string key, string fallbackFormat, params object[] args)
    {
        string pattern = TryFindResource(key) as string ?? fallbackFormat;
        try
        {
            return string.Format(pattern, args);
        }
        catch (FormatException)
        {
            return string.Format(fallbackFormat, args);
        }
    }

    private void OnToggleThemeClick(object sender, RoutedEventArgs e)
    {
        App.Theme.ToggleTheme();
        UpdateThemeButtonVisual();
    }

    private void UpdateThemeButtonVisual()
    {
        if (SunIcon is null || MoonIcon is null || ThemeToggleBtn is null)
            return;

        bool isDark = App.Theme.IsDarkMode;
        SunIcon.Visibility = isDark ? Visibility.Collapsed : Visibility.Visible;
        MoonIcon.Visibility = isDark ? Visibility.Visible : Visibility.Collapsed;

        string key = isDark ? "theme_to_light_tooltip" : "theme_to_dark_tooltip";
        string fallback = isDark ? "Switch to light mode" : "Switch to dark mode";
        ThemeToggleBtn.ToolTip = TryFindResource(key) as string ?? fallback;
    }

    private void RefreshPresetsCombo()
    {
        PresetCombo.ItemsSource = null;
        PresetCombo.ItemsSource = App.Config.Presets;
        if (App.Config.Presets.Count > 0)
            PresetCombo.SelectedIndex = 0;
    }

    private void OnApplyPresetClick(object sender, RoutedEventArgs e)
    {
        if (PresetCombo.SelectedItem is not AppPreset preset)
            return;

        var idSet = preset.WingetIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (AppEntry app in _allApps)
            app.IsChecked = idSet.Contains(app.WingetId);
    }

    private void OnSavePresetClick(object sender, RoutedEventArgs e)
    {
        List<string> selectedIds = _allApps
            .Where(a => a.IsChecked && !string.IsNullOrWhiteSpace(a.WingetId))
            .Select(a => a.WingetId)
            .ToList();

        if (selectedIds.Count == 0)
        {
            MessageBox.Show(this, Res("preset_empty_selection"), Res("preset_prompt_title"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string? name = PromptPresetName(
            Res("preset_prompt_title"),
            Res("preset_prompt_label"),
            (PresetCombo.SelectedItem as AppPreset)?.Name ?? string.Empty);

        if (string.IsNullOrWhiteSpace(name))
            return;

        App.Config.SavePreset(name, selectedIds);
        RefreshPresetsCombo();
        PresetCombo.SelectedItem = App.Config.Presets.FirstOrDefault(p =>
            string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private void OnCapturePcPresetClick(object sender, RoutedEventArgs e)
    {
        List<string> installedIds = _allApps
            .Where(a => a.Status is WingetStatus.UpToDate or WingetStatus.UpdateAvailable &&
                        !string.IsNullOrWhiteSpace(a.WingetId))
            .Select(a => a.WingetId)
            .ToList();

        if (installedIds.Count == 0)
        {
            MessageBox.Show(this, Res("preset_capture_empty"), Res("preset_capture_btn"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        string defaultName = $"PC-{Environment.MachineName}";
        string? name = PromptPresetName(
            Res("preset_capture_btn"),
            Res("preset_prompt_label"),
            defaultName);

        if (string.IsNullOrWhiteSpace(name))
            return;

        App.Config.SavePreset(name, installedIds);
        RefreshPresetsCombo();
        PresetCombo.SelectedItem = App.Config.Presets.FirstOrDefault(p =>
            string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private void OnDeletePresetClick(object sender, RoutedEventArgs e)
    {
        if (PresetCombo.SelectedItem is not AppPreset preset)
            return;

        string msg = string.Format(Res("preset_delete_confirm"), preset.Name);
        if (MessageBox.Show(this, msg, Res("preset_prompt_title"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        App.Config.RemovePreset(preset);
        RefreshPresetsCombo();
    }

    private string? PromptPresetName(string title, string label, string defaultText)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 360,
            Height = 160,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this
        };
        dialog.SetResourceReference(BackgroundProperty, "WindowBgBrush");
        dialog.SetResourceReference(ForegroundProperty, "PrimaryTextBrush");

        var panel = new DockPanel { Margin = new Thickness(14) };

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        DockPanel.SetDock(btnRow, Dock.Bottom);

        var okBtn = new Button
        {
            Content = "OK",
            IsDefault = true,
            MinWidth = 75,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 6, 0)
        };
        okBtn.Click += (_, _) => dialog.DialogResult = true;

        var cancelBtn = new Button
        {
            Content = Res("settings_close_btn"),
            IsCancel = true,
            MinWidth = 75,
            Padding = new Thickness(10, 4, 10, 4)
        };

        btnRow.Children.Add(okBtn);
        btnRow.Children.Add(cancelBtn);
        panel.Children.Add(btnRow);

        var lbl = new TextBlock
        {
            Text = label,
            Margin = new Thickness(0, 0, 0, 6)
        };
        DockPanel.SetDock(lbl, Dock.Top);
        panel.Children.Add(lbl);

        var box = new TextBox
        {
            Text = defaultText,
            Padding = new Thickness(6, 4, 6, 4),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(box);

        dialog.Content = panel;
        dialog.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };

        return dialog.ShowDialog() == true ? box.Text : null;
    }

    private void OnAppContextMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || menu.DataContext is not AppEntry app)
            return;

        foreach (object item in menu.Items)
        {
            if (item is MenuItem { Name: "CtxUninstallItem" } uninstallItem)
            {
                uninstallItem.IsEnabled = !_isBusy && _wingetAvailable &&
                    app.Status is WingetStatus.UpToDate or WingetStatus.UpdateAvailable;
            }
            else if (item is MenuItem menuItem)
            {
                menuItem.IsEnabled = !_isBusy || menuItem.IsCheckable;
            }
        }
    }

    private async void OnContextInstallAppClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || !_wingetAvailable)
            return;

        if (sender is MenuItem { DataContext: AppEntry app })
            await RunBatchAsync(new List<AppEntry> { app }, uninstall: false, silent: true, showSummaryDialog: true);
    }

    private void OnContextCopyIdClick(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: AppEntry app } || string.IsNullOrWhiteSpace(app.WingetId))
            return;

        Clipboard.SetText(app.WingetId);
        StatusText.Text = string.Format(Res("status_id_copied"), app.WingetId);
    }

    private void OnContextToggleIgnoreUpdatesClick(object sender, RoutedEventArgs e)
    {
        App.Config.Save();
    }

    private void OnContextEditAppClick(object sender, RoutedEventArgs e)
    {
        OnSettingsClick(sender, e);
    }

    private void OnFilterTextChanged(object sender, TextChangedEventArgs e)
    {
        ClearFilterBtn.Visibility = string.IsNullOrEmpty(FilterBox.Text) ? Visibility.Collapsed : Visibility.Visible;
        RebuildGroups();
    }

    private void OnFilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            FilterBox.Clear();
            e.Handled = true;
        }
    }

    private void OnClearFilterClick(object sender, RoutedEventArgs e)
    {
        FilterBox.Clear();
        FilterBox.Focus();
    }

    private void OnStatusFilterChanged(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || LeftColumnGroups is null)
            return;

        if (FilterInstalledBtn.IsChecked == true)
            _statusFilter = StatusFilter.Installed;
        else if (FilterUpdatesBtn.IsChecked == true)
            _statusFilter = StatusFilter.Updates;
        else if (FilterNotInstalledBtn.IsChecked == true)
            _statusFilter = StatusFilter.NotInstalled;
        else
            _statusFilter = StatusFilter.All;

        RebuildGroups();
    }

    private void OnResetFiltersClick(object sender, RoutedEventArgs e)
    {
        FilterBox.Clear();
        FilterAllBtn.IsChecked = true;
        _statusFilter = StatusFilter.All;
        RebuildGroups();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {		
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            if (IsShortcutsTabActive)
            {
                ShortcutFilterBox.Focus();
                ShortcutFilterBox.SelectAll();
            }
            else if (IsDebloatTabActive)
            {
                DebloatFilterBox.Focus();
                DebloatFilterBox.SelectAll();
            }
			else if (IsDiskSpaceTabActive)
            {
                DiskFilterBox.Focus();
                DiskFilterBox.SelectAll();
            }
			else if (IsAdvancedTabActive)
			{
				AdvancedFilterBox.Focus();
				AdvancedFilterBox.SelectAll();
			}
			else if (IsNetworkTabActive)
            {
                NetworkFilterBox.Focus();
                NetworkFilterBox.SelectAll();
            }
            else
            {
                FilterBox.Focus();
                FilterBox.SelectAll();
            }
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && !_isBusy)
        {
            e.Handled = true;
            OnRefreshClick(sender, new RoutedEventArgs());
        }
        else if (!IsShortcutsTabActive && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Enter && DownloadBtn.IsEnabled)
        {
            e.Handled = true;
            OnDownloadClick(sender, new RoutedEventArgs());
        }
		else if (IsDebloatTabActive && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Enter && ApplyDebloatBtn.IsEnabled)
        {
            e.Handled = true;
            OnApplyDebloatClick(sender, new RoutedEventArgs());
        }
		else if (IsAdvancedTabActive && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Enter && ApplyAdvancedBtn.IsEnabled)
		{
			e.Handled = true;
			OnApplyAdvancedClick(sender, new RoutedEventArgs());
		}
        else if (!IsShortcutsTabActive && e.Key == Key.Escape && !_isBusy && ResetFiltersBtn.IsEnabled)
        {
            OnResetFiltersClick(sender, e);
            e.Handled = true;
        }
    }

    private void OnSelectUpdatesClick(object sender, RoutedEventArgs e)
    {
        foreach (AppEntry app in _allApps)
            app.IsChecked = app.Status == WingetStatus.UpdateAvailable && !app.IgnoreUpdates;
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (CategoryGroup group in _currentGroups)
        {
            foreach (AppEntry app in group.Apps)
                app.IsChecked = true;
        }
    }

    private void OnDeselectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (AppEntry app in _allApps)
            app.IsChecked = false;
    }

    private bool ConfirmDiskSpaceIfNeeded(List<AppEntry> targets, bool interactive)
    {
        if (!interactive)
            return true;

        long requiredBytes = targets
            .Where(a => a.SizeBytes is > 0)
            .Sum(a => a.SizeBytes!.Value);

        if (requiredBytes <= 0)
            return true;

        try
        {
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var drive = new DriveInfo(sysRoot);
            if (!drive.IsReady)
                return true;

            if (requiredBytes > drive.AvailableFreeSpace)
            {
                bool isFr = string.Equals(App.Language.CurrentLanguage, "fr", StringComparison.OrdinalIgnoreCase);
                string reqStr = AppSizeService.FormatSize(requiredBytes, isFr);
                string freeStr = AppSizeService.FormatSize(drive.AvailableFreeSpace, isFr);
                string msg = string.Format(Res("disk_space_warning_msg"), reqStr, sysRoot, freeStr);

                return MessageBox.Show(
                    this,
                    msg,
                    Res("disk_space_warning_title"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) == MessageBoxResult.Yes;
            }
        }
        catch
        {
            // Ignoré
        }

        return true;
    }

    private async void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        List<AppEntry> targets = _allApps.Where(a => a.IsChecked).ToList();
        if (targets.Count == 0 || _isBusy)
            return;

        if (!ConfirmDiskSpaceIfNeeded(targets, interactive: true))
            return;

        await RunBatchAsync(targets, uninstall: false, silent: true, showSummaryDialog: true);
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private async void OnUninstallClick(object sender, RoutedEventArgs e)
    {
        List<AppEntry> targets = _allApps
            .Where(a => a.IsChecked && a.Status.ToString() is "UpToDate" or "UpdateAvailable")
            .ToList();

        if (targets.Count == 0 || _isBusy)
            return;

        string confirmMsg = IsFrench
            ? $"Voulez-vous désinstaller les {targets.Count} application(s) sélectionnée(s) ?"
            : $"Do you want to uninstall the {targets.Count} selected application(s)?";

        if (MessageBox.Show(this, confirmMsg, Res("app_title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await RunBatchAsync(targets, uninstall: true, silent: true, showSummaryDialog: true);

        var uninstalledTargets = targets
            .Where(a => a.Status.ToString() is not ("UpToDate" or "UpdateAvailable"))
            .Select(a => new UninstalledAppTarget(a.Name))
            .ToList();

        await PromptResidualsCleanupAfterUninstallAsync(uninstalledTargets);
    }

    private async void OnContextUninstallAppClick(object sender, RoutedEventArgs e)
    {
        AppEntry? app = (sender as MenuItem)?.DataContext as AppEntry
                        ?? (sender as MenuItem)?.Tag as AppEntry;

        if (_isBusy || app is null)
            return;

        string confirmMsg = IsFrench
            ? $"Voulez-vous désinstaller « {app.Name} » ?"
            : $"Do you want to uninstall '{app.Name}'?";

        if (MessageBox.Show(this, confirmMsg, Res("app_title"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var targets = new List<AppEntry> { app };
        await RunBatchAsync(targets, uninstall: true, silent: true, showSummaryDialog: true);

        if (app.Status.ToString() is not ("UpToDate" or "UpdateAvailable"))
        {
            await PromptResidualsCleanupAfterUninstallAsync(new[] { new UninstalledAppTarget(app.Name) });
        }
    }

    private async Task PromptResidualsCleanupAfterUninstallAsync(IEnumerable<UninstalledAppTarget> uninstalledApps)
    {
        var targets = uninstalledApps.ToList();
        if (targets.Count == 0)
            return;

        var service = new AppResidualsService();
        List<ResidualCleanupItem> residuals = await service.ScanForUninstalledAppsAsync(targets, IsFrench);
        if (residuals.Count == 0)
            return;

        var win = new ResidualsCleanupWindow(residuals)
        {
            Owner = this
        };
        if (win.ShowDialog() == true)
            StatusText.Text = Res("res_main_updated_status");
    }

    private void OnCancelBatchClick(object sender, RoutedEventArgs e)
    {
        if (_batchCts is null || _batchCts.IsCancellationRequested)
            return;

        CancelBatchBtn.IsEnabled = false;
        StatusText.Text = Res("status_cancelling");
        _batchCts.Cancel();
    }

    private async Task RunBatchAsync(
        List<AppEntry> targets,
        bool uninstall,
        bool silent,
        bool showSummaryDialog)
    {
        _isBusy = true;
        _batchCts = new CancellationTokenSource();
        CancellationToken ct = _batchCts.Token;

        UpdateActionButtons();
        CancelBatchBtn.Visibility = Visibility.Visible;
        CancelBatchBtn.IsEnabled = true;

        string generalTitle = IsFrench ? "Progression générale" : "Overall progress";
        BeginGeneralProgress(generalTitle, targets.Count, showPerAppBar: true);

        LiveLogDrawer.Visibility = Visibility.Visible;
        LiveLogIndicator.Visibility = Visibility.Visible;

        var summary = new BatchSummary();
        int completedCount = 0;
        double currentAppPct = 0.0;

        void OnOutputLine(string line)
        {
            (double? parsedPct, string? phaseHint) = ParseWingetLineProgress(line, IsFrench);
            Dispatcher.InvokeAsync(() =>
            {
                AppendLiveLog(line);

                if (parsedPct.HasValue && parsedPct.Value > currentAppPct)
                {
                    currentAppPct = parsedPct.Value;
                    CurrentAppProgress.Value = currentAppPct;
                    CurrentAppPercentText.Text = $"{currentAppPct:0} %";
                    UpdateGeneralProgress(completedCount, targets.Count, currentAppPct / 100.0);
                }

                if (!string.IsNullOrWhiteSpace(phaseHint))
                    CurrentAppPhaseText.Text = phaseHint;
            });
        }

        try
        {
            for (int i = 0; i < targets.Count; i++)
            {
                AppEntry app = targets[i];

                if (ct.IsCancellationRequested)
                {
                    summary.Cancelled.Add(app.Name);
                    continue;
                }

                bool isUpgrade = !uninstall &&
                    app.Status is WingetStatus.UpToDate or WingetStatus.UpdateAvailable;

                string statusKey = uninstall
                    ? "status_uninstalling"
                    : (isUpgrade ? "status_updating" : "status_installing");

                string stepStatus = string.Format(Res(statusKey), app.Name);
                StatusText.Text = stepStatus;
                app.Status = WingetStatus.Working;

                // Réinitialiser la barre de l'application en cours
                currentAppPct = 5.0;
                CurrentAppProgressTitleText.Text = $"{app.Name} ({i + 1}/{targets.Count})";
                CurrentAppPhaseText.Text = IsFrench ? "Initialisation..." : "Initializing...";
                CurrentAppProgress.Foreground = new SolidColorBrush(Color.FromRgb(14, 165, 233));
                CurrentAppProgress.Value = currentAppPct;
                CurrentAppPercentText.Text = "5 %";
                UpdateGeneralProgress(completedCount, targets.Count, 0.05, $"{generalTitle} — {app.Name}");

                var sw = Stopwatch.StartNew();
                string actionName = uninstall ? "Uninstall" : (isUpgrade ? "Upgrade" : "Install");

                try
                {
                    WingetCommandResult result = uninstall
                        ? await _winget.UninstallAsync(app.WingetId, silent, OnOutputLine, ct)
                        : (isUpgrade
                            ? await _winget.UpgradeAsync(app, silent, OnOutputLine, ct)
                            : await _winget.InstallAsync(app, silent, OnOutputLine, ct));

                    sw.Stop();

                    if (result.Success)
                    {
                        if (uninstall)
                            summary.Uninstalled.Add(app.Name);
                        else if (isUpgrade)
                            summary.Updated.Add(app.Name);
                        else
                            summary.Installed.Add(app.Name);

                        app.IsChecked = false;
                        CurrentAppProgress.Foreground = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                        CurrentAppProgress.Value = 100;
                        CurrentAppPercentText.Text = "OK";
                        CurrentAppPhaseText.Text = "OK";
                    }
                    else if (result.Skipped)
                    {
                        summary.Skipped.Add(app.Name);
                        app.IsChecked = false;
                        CurrentAppProgress.Value = 100;
                        CurrentAppPercentText.Text = "100 %";
                    }
                    else
                    {
                        summary.Failed.Add(app.Name);
                        CurrentAppProgress.Foreground = new SolidColorBrush(Color.FromRgb(239, 68, 68));
                    }

                    App.History.Add(new HistoryEntry
                    {
                        Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                        Action = actionName,
                        AppName = app.Name,
                        WingetId = app.WingetId,
                        Success = result.Success || result.Skipped,
                        Duration = $"{sw.Elapsed.TotalSeconds:0.0}s"
                    });
                }
                catch (OperationCanceledException)
                {
                    sw.Stop();
                    summary.Cancelled.Add(app.Name);
                    App.Logs.Info($"[Annulé] {app.Name}");
                }

                completedCount++;
                UpdateGeneralProgress(completedCount, targets.Count);
            }
        }
        finally
        {
            bool wasCancelled = ct.IsCancellationRequested;
            _batchCts.Dispose();
            _batchCts = null;

            _isBusy = false;
            CancelBatchBtn.Visibility = Visibility.Collapsed;
            LiveLogIndicator.Visibility = Visibility.Collapsed;

            await ScanAppsAsync();
            _ = LoadSizesAsync();
            UpdateActionButtons();

            if (wasCancelled)
            {
                HideBatchProgressBars();
                StatusText.Text = Res("status_cancelled");
            }
            else
            {
                int okCount = summary.Installed.Count + summary.Updated.Count + summary.Uninstalled.Count;
                string summaryLine = string.Format(
                    Res("summary_status_line"),
                    okCount,
                    summary.Skipped.Count,
                    summary.Failed.Count);

                StatusText.Text = summaryLine;
                CompleteGeneralProgressWithOk(
                    IsFrench ? $"Progression générale — {summaryLine}" : $"Overall progress — {summaryLine}",
                    targets.Count);
            }

            if (showSummaryDialog)
                ShowBatchSummaryDialog(summary);
        }
    }

    private void ShowBatchSummaryDialog(BatchSummary summary)
    {
        var sb = new StringBuilder();

        void AppendSection(string titleKey, List<string> items)
        {
            if (items.Count == 0)
                return;

            sb.AppendLine(string.Format(Res(titleKey), items.Count));
            foreach (string item in items)
                sb.AppendLine($"  • {item}");
            sb.AppendLine();
        }

        AppendSection("summary_installed", summary.Installed);
        AppendSection("summary_updated", summary.Updated);
        AppendSection("summary_uninstalled", summary.Uninstalled);
        AppendSection("summary_skipped", summary.Skipped);
        AppendSection("summary_cancelled", summary.Cancelled);
        AppendSection("summary_failed", summary.Failed);

        if (sb.Length > 0)
        {
            MessageBox.Show(
                this,
                sb.ToString().TrimEnd(),
                Res("summary_title"),
                MessageBoxButton.OK,
                summary.Failed.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
    }

    private void AppendLiveLog(string line)
    {
        InlineLiveLogBox.AppendText(line + Environment.NewLine);
        InlineLiveLogBox.ScrollToEnd();
    }

    private void OnLogsMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();

        bool drawerVisible = LiveLogDrawer.Visibility == Visibility.Visible;
        var toggleDrawerItem = new MenuItem
        {
            Header = drawerVisible ? Res("logs_menu_hide_drawer") : Res("logs_menu_show_drawer")
        };
        toggleDrawerItem.Click += (_, _) =>
        {
            LiveLogDrawer.Visibility = drawerVisible ? Visibility.Collapsed : Visibility.Visible;
        };

        var openLogsItem = new MenuItem { Header = Res("logs_menu_open_window") };
        openLogsItem.Click += (_, _) =>
        {
            var win = new LogWindow { Owner = this };
            win.ShowDialog();
        };

        var openHistoryItem = new MenuItem { Header = Res("logs_menu_open_history") };
        openHistoryItem.Click += (_, _) =>
        {
            var win = new LogWindow { Owner = this };
            win.MainTabs.SelectedIndex = 1;
            win.ShowDialog();
        };

        var updateSourcesItem = new MenuItem { Header = Res("logs_menu_update_sources") };
        updateSourcesItem.Click += async (_, _) =>
        {
            if (_isBusy || !_wingetAvailable)
                return;

            _isBusy = true;
            UpdateActionButtons();
            LiveLogDrawer.Visibility = Visibility.Visible;
            LiveLogIndicator.Visibility = Visibility.Visible;
            StatusText.Text = Res("status_updating_sources");

            try
            {
                await _winget.UpdateSourcesAsync(line => Dispatcher.InvokeAsync(() => AppendLiveLog(line)));
                await ScanAppsAsync();
            }
            finally
            {
                _isBusy = false;
                LiveLogIndicator.Visibility = Visibility.Collapsed;
                UpdateActionButtons();
                StatusText.Text = Res("status_ready");
            }
        };

        menu.Items.Add(toggleDrawerItem);
        menu.Items.Add(openLogsItem);
        menu.Items.Add(openHistoryItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(updateSourcesItem);

        LogsMenuBtn.ContextMenu = menu;
        menu.PlacementTarget = LogsMenuBtn;
        menu.IsOpen = true;
    }

    private void OnClearLiveLogClick(object sender, RoutedEventArgs e) => InlineLiveLogBox.Clear();

    private void OnOpenLogWindowClick(object sender, RoutedEventArgs e)
    {
        var win = new LogWindow { Owner = this };
        win.ShowDialog();
    }

    private void OnCloseLiveLogClick(object sender, RoutedEventArgs e) =>
        LiveLogDrawer.Visibility = Visibility.Collapsed;

    private async void OnAboutClick(object sender, RoutedEventArgs e)
    {
        string wingetVersion = _wingetAvailable
            ? (await _winget.GetWingetVersionAsync() ?? Res("winget_missing_short"))
            : Res("winget_missing_short");

        var about = new AboutWindow(_wingetAvailable, wingetVersion) { Owner = this };
        about.ShowDialog();
    }
	
	private void OnLogoClick(object sender, MouseButtonEventArgs e)
    {
        ShowOrFocusQuickOverlay();
        e.Handled = true;
    }
	
	private void OnSystemInfoClick(object sender, RoutedEventArgs e)
    {
        var win = new SystemInfoWindow
        {
            Owner = this
        };
        win.ShowDialog();
    }

    private async void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        var settings = new SettingsWindow(openShortcutsTab: IsShortcutsTabActive) { Owner = this };
        settings.ShowDialog();

        BindAppsFromConfig();
        BindShortcutsFromService();
        RefreshPresetsCombo();
        RebuildGroups();
        RebuildShortcutsList();
        UpdateFilterCounts();

        if (_wingetAvailable)
            await ScanAppsAsync();

        await LoadIconsAsync();
        await LoadShortcutIconsAsync();
        _ = LoadSizesAsync();
    }
	
	private void OnUpdateBadgeRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var settings = new SettingsWindow(openChangelogTab: true)
        {
            Owner = this
        };
        settings.ShowDialog();
    }

    private async Task CheckAppUpdateBadgeAsync()
    {
        try
        {
            var updater = new SelfUpdateService();
            AppUpdateInfo info = await updater.CheckForUpdateAsync();
            if (!info.IsUpdateAvailable)
                return;

            string labelFmt = TryFindResource("main_update_badge") as string ?? "⬆ v{0}";
            string tipFmt = TryFindResource("main_update_badge_tooltip") as string
                            ?? "New version v{0} available on GitHub";

            UpdateBadgeLabel.Text = string.Format(labelFmt, info.LatestVersion);
            UpdateBadgeBtn.ToolTip = string.Format(tipFmt, info.LatestVersion);
            UpdateBadgeBtn.Visibility = Visibility.Visible;

            if (App.Cli?.Silent == true)
                return;

            bool isFr = string.Equals(App.Language.CurrentLanguage, "fr", StringComparison.OrdinalIgnoreCase);
            string sizeSuffix = info.AssetSizeBytes is > 0
                ? $" ({AppSizeService.FormatSize(info.AssetSizeBytes, isFr)})"
                : string.Empty;

            string title = TryFindResource("startup_update_title") as string ?? "Update Available — Nunute";
            string promptFmt = TryFindResource("startup_update_prompt") as string
                               ?? "A new version of Nunute is available: v{0}{1}\nCurrent version: v{2}\n\nDo you want to download and install it now?";

            string prompt = string.Format(promptFmt, info.LatestVersion, sizeSuffix, info.CurrentVersion);

            if (MessageBox.Show(this, prompt, title, MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes)
                return;

            if (!string.IsNullOrWhiteSpace(info.AssetDownloadUrl))
            {
                string wingetVersion = _wingetAvailable
                    ? (await _winget.GetWingetVersionAsync() ?? Res("winget_missing_short"))
                    : Res("winget_missing_short");

                var about = new AboutWindow(_wingetAvailable, wingetVersion, autoInstallUpdate: true)
                {
                    Owner = this
                };
                about.ShowDialog();
            }
            else if (!string.IsNullOrWhiteSpace(info.ReleaseUrl))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = info.ReleaseUrl,
                    UseShellExecute = true
                });
            }
        }
        catch
        {
            // Vérification silencieuse en arrière-plan : ignorer en mode hors-ligne
        }
    }
	
	private bool _batchCompletedOk;

    private static readonly System.Text.RegularExpressions.Regex WingetPercentRegex =
        new(@"\b(\d{1,3})\s*%", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex WingetBytesRegex =
        new(@"(\d+(?:[.,]\d+)?)\s*(KB|Ko|MB|Mo|GB|Go)\s*/\s*(\d+(?:[.,]\d+)?)\s*(KB|Ko|MB|Mo|GB|Go)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static double ConvertToMegabytes(double value, string unit) =>
        unit.ToUpperInvariant() switch
        {
            "KB" or "KO" => value / 1024.0,
            "GB" or "GO" => value * 1024.0,
            _ => value
        };

    private static (double? Percent, string? PhaseHint) ParseWingetLineProgress(string line, bool isFrench)
    {
        if (string.IsNullOrWhiteSpace(line))
            return (null, null);

        // 1. Ratio téléchargé (ex: 18.4 MB / 46.0 MB -> 0 % à 80 %)
        var mBytes = WingetBytesRegex.Match(line);
        if (mBytes.Success &&
            double.TryParse(mBytes.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double curVal) &&
            double.TryParse(mBytes.Groups[3].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double totVal) &&
            totVal > 0)
        {
            double curMb = ConvertToMegabytes(curVal, mBytes.Groups[2].Value);
            double totMb = ConvertToMegabytes(totVal, mBytes.Groups[4].Value);
            double dlRatio = Math.Clamp(curMb / totMb, 0.0, 1.0);
            double mapped = Math.Round(dlRatio * 80.0, 0);
            return (mapped, isFrench
                ? $"Téléchargement ({mBytes.Groups[1].Value} {mBytes.Groups[2].Value} / {mBytes.Groups[3].Value} {mBytes.Groups[4].Value})"
                : $"Downloading ({mBytes.Groups[1].Value} {mBytes.Groups[2].Value} / {mBytes.Groups[3].Value} {mBytes.Groups[4].Value})");
        }

        // 2. Pourcentage explicite WinGet (ex: 65% -> 0 % à 80 %)
        var mPct = WingetPercentRegex.Match(line);
        if (mPct.Success && int.TryParse(mPct.Groups[1].Value, out int rawPct) && rawPct is >= 0 and <= 100)
        {
            double mapped = Math.Round(rawPct * 0.80, 0);
            return (mapped, isFrench ? $"Téléchargement ({rawPct} %)" : $"Downloading ({rawPct}%)");
        }

        // 3. Phases d'installation / désinstallation silencieuse (85 % -> 95 %)
        if (line.Contains("Starting package install", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Installation du package", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Installation en cours", StringComparison.OrdinalIgnoreCase))
        {
            return (88, isFrench ? "Installation en cours..." : "Installing package...");
        }

        if (line.Contains("Starting package uninstall", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Désinstallation", StringComparison.OrdinalIgnoreCase))
        {
            return (70, isFrench ? "Désinstallation en cours..." : "Uninstalling package...");
        }

        if (line.Contains("Successfully installed", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Installé avec succès", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Successfully uninstalled", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("Désinstallé avec succès", StringComparison.OrdinalIgnoreCase))
        {
            return (100, "OK");
        }

        return (null, null);
    }

    private void BeginGeneralProgress(string label, int totalSteps, bool showPerAppBar)
    {
        _batchCompletedOk = false;

        GeneralProgressPanel.Visibility = Visibility.Visible;
		ActionProgress.Visibility = Visibility.Visible;
        GeneralProgressLabelText.Text = label;
        GeneralProgressCounterText.Text = totalSteps > 0 ? $"0 / {totalSteps}" : string.Empty;

        ActionProgress.IsIndeterminate = false;
        ActionProgress.Minimum = 0;
        ActionProgress.Maximum = 100;
        ActionProgress.Value = 0;
        ActionProgress.Foreground = new SolidColorBrush(Color.FromRgb(2, 132, 199));
        GeneralProgressPercentText.Text = "0 %";

        if (showPerAppBar)
        {
            CurrentAppProgressPanel.Visibility = Visibility.Visible;
            CurrentAppProgress.IsIndeterminate = false;
            CurrentAppProgress.Minimum = 0;
            CurrentAppProgress.Maximum = 100;
            CurrentAppProgress.Value = 0;
            CurrentAppProgress.Foreground = new SolidColorBrush(Color.FromRgb(14, 165, 233));
            CurrentAppPercentText.Text = "0 %";
            CurrentAppPhaseText.Text = string.Empty;
        }
        else
        {
            CurrentAppProgressPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateGeneralProgress(int completedSteps, int totalSteps, double currentStepFraction = 0.0, string? activeLabel = null)
    {
        if (!string.IsNullOrWhiteSpace(activeLabel))
            GeneralProgressLabelText.Text = activeLabel;

        GeneralProgressCounterText.Text = $"{Math.Min(completedSteps, totalSteps)} / {totalSteps}";

        double pct = totalSteps > 0
            ? Math.Clamp(((completedSteps + Math.Clamp(currentStepFraction, 0.0, 1.0)) / totalSteps) * 100.0, 0.0, 100.0)
            : 0.0;

        ActionProgress.Value = pct;
        GeneralProgressPercentText.Text = $"{pct:0} %";
    }

    private void CompleteGeneralProgressWithOk(string finalLabel, int totalSteps)
    {
        _batchCompletedOk = true;

        GeneralProgressPanel.Visibility = Visibility.Visible;
		ActionProgress.Visibility = Visibility.Visible;
        GeneralProgressLabelText.Text = finalLabel;
        GeneralProgressCounterText.Text = totalSteps > 0 ? $"{totalSteps} / {totalSteps}" : string.Empty;

        ActionProgress.IsIndeterminate = false;
        ActionProgress.Value = 100;
        ActionProgress.Foreground = new SolidColorBrush(Color.FromRgb(22, 163, 74)); // Vert OK
        GeneralProgressPercentText.Text = "OK";

        if (CurrentAppProgressPanel.Visibility == Visibility.Visible)
        {
            CurrentAppProgress.IsIndeterminate = false;
            CurrentAppProgress.Value = 100;
            CurrentAppProgress.Foreground = new SolidColorBrush(Color.FromRgb(22, 163, 74));
            CurrentAppPercentText.Text = "OK";
            CurrentAppPhaseText.Text = "OK";
        }
    }

    private void HideBatchProgressBars()
    {
        _batchCompletedOk = false;
        if (GeneralProgressPanel is not null)
            GeneralProgressPanel.Visibility = Visibility.Collapsed;
        if (CurrentAppProgressPanel is not null)
            CurrentAppProgressPanel.Visibility = Visibility.Collapsed;
    }

    private void OnUpdateBadgeClick(object sender, RoutedEventArgs e) =>
        OnAboutClick(sender, e);

    private void OnExportPs1Click(object sender, RoutedEventArgs e)
    {
        List<AppEntry> selectedApps = _allApps.Where(a => a.IsChecked).ToList();
        List<DebloatTaskItem> selectedDebloat = _allDebloatTasks.Where(t => t.IsChecked).ToList();
        List<WebShortcut> selectedShortcuts = _allShortcuts.Where(s => s.IsChecked).ToList();

        if (selectedApps.Count == 0 && selectedDebloat.Count == 0 && selectedShortcuts.Count == 0)
            return;

        bool includeRestorePoint = selectedDebloat.Count > 0 && CreateRestorePointCheckBox?.IsChecked == true;

        string baseName = selectedApps.Count > 0 && PresetCombo.SelectedItem is AppPreset preset
            ? preset.Name.Replace(" ", "_")
            : "Nunute-Deploy";

        var dialog = new SaveFileDialog
        {
            Title = Res("main_export_ps1_title"),
            Filter = "Script PowerShell (*.ps1)|*.ps1",
            FileName = $"{baseName}-{DateTime.Now:yyyyMMdd}.ps1"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        string scriptContent = BuildDeploymentPowerShellScript(
            selectedApps,
            selectedDebloat,
            includeRestorePoint,
            selectedShortcuts);

        File.WriteAllText(dialog.FileName, scriptContent, new UTF8Encoding(true));

        StatusText.Text = string.Format(
            Res("main_export_ps1_summary"),
            Path.GetFileName(dialog.FileName),
            selectedApps.Count,
            selectedDebloat.Count,
            selectedShortcuts.Count);
    }

    private string BuildDeploymentPowerShellScript(
        IReadOnlyList<AppEntry> apps,
        IReadOnlyList<DebloatTaskItem> debloatTasks,
        bool includeRestorePoint,
        IReadOnlyList<WebShortcut> shortcuts)
    {
        static string EscapePs(string s) => (s ?? string.Empty).Replace("'", "''");

        var sb = new StringBuilder();
        sb.AppendLine("#Requires -Version 5.1");
        sb.AppendLine($"# Script de déploiement global généré par Nunute le {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"# Contenu : {apps.Count} application(s), {debloatTasks.Count} optimisation(s) Debloat, {shortcuts.Count} raccourci(s) Bureau");
        sb.AppendLine("param(");
        sb.AppendLine("    [switch]$Interactive,");
        sb.AppendLine("    [switch]$SkipDebloat,");
        sb.AppendLine("    [switch]$SkipApps,");
        sb.AppendLine("    [switch]$SkipShortcuts");
        sb.AppendLine(")");
        sb.AppendLine();
        sb.AppendLine("$ErrorActionPreference = 'Continue'");
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine("[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12");
        sb.AppendLine();
        sb.AppendLine("$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)");

        // --- SECTION 1 : POINT DE RESTAURATION & DEBLOAT ---
        if (debloatTasks.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("# ============================================================================");
            sb.AppendLine("# 1. POINT DE RESTAURATION & DEBLOAT WINDOWS");
            sb.AppendLine("# ============================================================================");
            sb.AppendLine("if (-not $SkipDebloat) {");
            sb.AppendLine("    if (-not $isAdmin) {");
            sb.AppendLine("        Write-Warning 'Droits Administrateur absents : certaines tâches Debloat système peuvent être ignorées.'");
            sb.AppendLine("    }");
            sb.AppendLine();

            if (includeRestorePoint)
            {
                sb.AppendLine("    Write-Host '=== Création du point de restauration système ===' -ForegroundColor Cyan");
                sb.AppendLine("    $srReg = 'HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion\\SystemRestore'");
                sb.AppendLine("    try {");
                sb.AppendLine("        Enable-ComputerRestore -Drive $env:SystemDrive -ErrorAction SilentlyContinue");
                sb.AppendLine("        if (Test-Path $srReg) {");
                sb.AppendLine("            Set-ItemProperty -Path $srReg -Name 'SystemRestorePointCreationFrequency' -Value 0 -Type DWord -Force -ErrorAction SilentlyContinue");
                sb.AppendLine("        }");
                sb.AppendLine($"        Checkpoint-Computer -Description 'Nunute Deploy ({DateTime.Now:yyyy-MM-dd HH:mm})' -RestorePointType 'MODIFY_SETTINGS' -ErrorAction Stop");
                sb.AppendLine("        Write-Host 'Point de restauration créé.' -ForegroundColor Green");
                sb.AppendLine("    } catch {");
                sb.AppendLine("        Write-Warning \"Création du point de restauration ignorée : $($_.Exception.Message)\"");
                sb.AppendLine("    } finally {");
                sb.AppendLine("        if (Test-Path $srReg) {");
                sb.AppendLine("            Remove-ItemProperty -Path $srReg -Name 'SystemRestorePointCreationFrequency' -Force -ErrorAction SilentlyContinue");
                sb.AppendLine("        }");
                sb.AppendLine("    }");
                sb.AppendLine();
            }

            sb.AppendLine("    $debloatSteps = @(");
            for (int i = 0; i < debloatTasks.Count; i++)
            {
                DebloatTaskItem task = debloatTasks[i];
                string title = TryFindResource(task.TitleKey) as string ?? task.DefaultTitle;
                string comma = i < debloatTasks.Count - 1 ? "," : string.Empty;

                sb.AppendLine("        @{");
                sb.AppendLine($"            Id = '{EscapePs(task.Id)}'");
                sb.AppendLine($"            Title = '{EscapePs(title)}'");
                sb.AppendLine("            Action = {");
                foreach (string rawLine in task.PowerShellScript.Replace("\r\n", "\n").Split('\n'))
                {
                    sb.AppendLine("                " + rawLine);
                }
                sb.AppendLine("            }");
                sb.AppendLine($"        }}{comma}");
            }
            sb.AppendLine("    )");
            sb.AppendLine();
            sb.AppendLine("    foreach ($step in $debloatSteps) {");
            sb.AppendLine("        Write-Host \"=== Debloat : $($step.Title) ===\" -ForegroundColor Cyan");
            sb.AppendLine("        try {");
            sb.AppendLine("            & $step.Action");
            sb.AppendLine("        } catch {");
            sb.AppendLine("            Write-Warning \"Erreur sur $($step.Id) : $($_.Exception.Message)\"");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");
        }

        // --- SECTION 2 : APPLICATIONS WINGET ---
        if (apps.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("# ============================================================================");
            sb.AppendLine("# 2. INSTALLATION DES APPLICATIONS (WINGET)");
            sb.AppendLine("# ============================================================================");
            sb.AppendLine("function Test-WinGetReady {");
            sb.AppendLine("    $winApps = Join-Path $env:LOCALAPPDATA 'Microsoft\\WindowsApps'");
            sb.AppendLine("    if ((Test-Path $winApps) -and ($env:PATH -notlike \"*$winApps*\")) {");
            sb.AppendLine("        $env:PATH = \"$winApps;$env:PATH\"");
            sb.AppendLine("    }");
            sb.AppendLine("    return [bool](Get-Command winget -ErrorAction SilentlyContinue)");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("function Install-WinGetIfMissing {");
            sb.AppendLine("    if (Test-WinGetReady) { return $true }");
            sb.AppendLine("    Write-Host 'WinGet est absent. Tentative d''installation automatique...' -ForegroundColor Yellow");
            sb.AppendLine("    try {");
            sb.AppendLine("        Add-AppxPackage -RegisterByFamilyName -MainPackage Microsoft.DesktopAppInstaller_8wekyb3d8bbwe -ErrorAction Stop");
            sb.AppendLine("        if (Test-WinGetReady) { return $true }");
            sb.AppendLine("    } catch {}");
            sb.AppendLine("    $tmpDir = Join-Path $env:TEMP ('Nunute-WinGet-' + [guid]::NewGuid().ToString('N'))");
            sb.AppendLine("    New-Item -ItemType Directory -Path $tmpDir -Force | Out-Null");
            sb.AppendLine("    try {");
            sb.AppendLine("        $headers = @{ 'User-Agent' = 'Nunute-Deploy' }");
            sb.AppendLine("        $vcLibs = Join-Path $tmpDir 'Microsoft.VCLibs.x64.14.00.Desktop.appx'");
            sb.AppendLine("        Invoke-WebRequest -Uri 'https://aka.ms/Microsoft.VCLibs.x64.14.00.Desktop.appx' -OutFile $vcLibs -UseBasicParsing");
            sb.AppendLine("        $uiZip = Join-Path $tmpDir 'Microsoft.UI.Xaml.2.8.6.zip'");
            sb.AppendLine("        $uiDir = Join-Path $tmpDir 'uixaml'");
            sb.AppendLine("        Invoke-WebRequest -Uri 'https://www.nuget.org/api/v2/package/Microsoft.UI.Xaml/2.8.6' -OutFile $uiZip -UseBasicParsing");
            sb.AppendLine("        Expand-Archive -Path $uiZip -DestinationPath $uiDir -Force");
            sb.AppendLine("        $uiAppx = Get-ChildItem -Path $uiDir -Filter '*x64*.appx' -Recurse | Select-Object -First 1");
            sb.AppendLine("        $bundleUrl = 'https://aka.ms/getwinget'");
            sb.AppendLine("        try {");
            sb.AppendLine("            $rel = Invoke-RestMethod -Uri 'https://api.github.com/repos/microsoft/winget-cli/releases/latest' -Headers $headers");
            sb.AppendLine("            $asset = $rel.assets | Where-Object { $_.name -like '*.msixbundle' } | Select-Object -First 1");
            sb.AppendLine("            if ($asset -and $asset.browser_download_url) { $bundleUrl = $asset.browser_download_url }");
            sb.AppendLine("        } catch {}");
            sb.AppendLine("        $bundlePath = Join-Path $tmpDir 'Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle'");
            sb.AppendLine("        Invoke-WebRequest -Uri $bundleUrl -OutFile $bundlePath -Headers $headers -UseBasicParsing");
            sb.AppendLine("        try { Add-AppxPackage -Path $vcLibs -ErrorAction SilentlyContinue } catch {}");
            sb.AppendLine("        if ($uiAppx) { try { Add-AppxPackage -Path $uiAppx.FullName -ErrorAction SilentlyContinue } catch {} }");
            sb.AppendLine("        Add-AppxPackage -Path $bundlePath -ForceApplicationShutdown -ErrorAction Stop");
            sb.AppendLine("        Start-Sleep -Seconds 1");
            sb.AppendLine("        if (Test-WinGetReady) { return $true }");
            sb.AppendLine("    } catch {");
            sb.AppendLine("        Write-Host \"Erreur lors de l'installation de WinGet : $($_.Exception.Message)\" -ForegroundColor Red");
            sb.AppendLine("    } finally {");
            sb.AppendLine("        Remove-Item -Path $tmpDir -Recurse -Force -ErrorAction SilentlyContinue");
            sb.AppendLine("    }");
            sb.AppendLine("    return $false");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("if (-not $SkipApps) {");
            sb.AppendLine("    if (-not (Install-WinGetIfMissing)) {");
            sb.AppendLine("        Write-Warning 'WinGet indisponible : installation des applications ignorée.'");
            sb.AppendLine("    } else {");
            sb.AppendLine("        $packages = @(");
            foreach (AppEntry app in apps)
            {
                sb.AppendLine($"            @{{ Name = '{EscapePs(app.Name)}'; Id = '{EscapePs(app.WingetId)}'; Scope = '{EscapePs(app.Scope)}'; Override = '{EscapePs(app.OverrideArgs)}' }}");
            }
            sb.AppendLine("        )");
            sb.AppendLine();
            sb.AppendLine("        $ok = 0; $ko = 0");
			sb.AppendLine("        foreach ($pkg in $packages) {");
			sb.AppendLine("            Write-Host \"=== Installation de $($pkg.Name) ($($pkg.Id)) ===\" -ForegroundColor Cyan");
			sb.AppendLine("            $baseArgs = @('install', '--id', $pkg.Id, '-e', '--accept-package-agreements', '--accept-source-agreements')");
			sb.AppendLine("            if (-not $Interactive) { $baseArgs += '--silent' }");
			sb.AppendLine("            if (-not [string]::IsNullOrWhiteSpace($pkg.Scope)) { $baseArgs += @('--scope', $pkg.Scope) }");
			sb.AppendLine("            if (-not [string]::IsNullOrWhiteSpace($pkg.Override)) { $baseArgs += @('--override', $pkg.Override) }");
			sb.AppendLine("            $wingetArgs = $baseArgs + @('--locale', 'fr-FR')");
			sb.AppendLine("            & winget @wingetArgs");
			sb.AppendLine("            if ($LASTEXITCODE -eq -1978335216) {");
			sb.AppendLine("                Write-Host \"Manifeste fr-FR indisponible pour $($pkg.Name), tentative avec la langue par défaut...\" -ForegroundColor DarkGray");
			sb.AppendLine("                & winget @baseArgs");
			sb.AppendLine("            }");
			sb.AppendLine("            if ($LASTEXITCODE -eq 0 -or $LASTEXITCODE -eq -1978335189 -or $LASTEXITCODE -eq -1978335135) {");
			sb.AppendLine("                $ok++");
			sb.AppendLine("            } else {");
			sb.AppendLine("                Write-Host \"Échec pour $($pkg.Name) (code $LASTEXITCODE)\" -ForegroundColor Yellow");
			sb.AppendLine("                $ko++");
			sb.AppendLine("            }");
			sb.AppendLine("        }");
        }

        // --- SECTION 3 : RACCOURCIS BUREAU ---
        if (shortcuts.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("# ============================================================================");
            sb.AppendLine("# 3. CRÉATION DES RACCOURCIS WEB SUR LE BUREAU");
            sb.AppendLine("# ============================================================================");
            sb.AppendLine("function Save-ShortcutIconFile([string]$Url, [string]$CustomIconUrl, [string]$OutIcoPath) {");
            sb.AppendLine("    try {");
            sb.AppendLine("        $targetUrl = $CustomIconUrl");
            sb.AppendLine("        if ([string]::IsNullOrWhiteSpace($targetUrl) -or -not ($targetUrl -match '^https?://')) {");
            sb.AppendLine("            $uri = [Uri]$Url");
            sb.AppendLine("            $targetUrl = \"https://www.google.com/s2/favicons?domain=$([Uri]::EscapeDataString($uri.Host))&sz=64\"");
            sb.AppendLine("        }");
            sb.AppendLine("        $resp = Invoke-WebRequest -Uri $targetUrl -UseBasicParsing -TimeoutSec 10");
            sb.AppendLine("        [byte[]]$bytes = $resp.Content");
            sb.AppendLine("        if ($null -eq $bytes -or $bytes.Length -lt 16) { return $false }");
            sb.AppendLine("        if ($bytes[0] -eq 0 -and $bytes[1] -eq 0 -and $bytes[2] -eq 1 -and $bytes[3] -eq 0) {");
            sb.AppendLine("            [System.IO.File]::WriteAllBytes($OutIcoPath, $bytes)");
            sb.AppendLine("            return $true");
            sb.AppendLine("        }");
            sb.AppendLine("        $ms = New-Object System.IO.MemoryStream");
            sb.AppendLine("        $bw = New-Object System.IO.BinaryWriter($ms)");
            sb.AppendLine("        $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]1)");
            sb.AppendLine("        $bw.Write([byte]64); $bw.Write([byte]64); $bw.Write([byte]0); $bw.Write([byte]0)");
            sb.AppendLine("        $bw.Write([uint16]1); $bw.Write([uint16]32)");
            sb.AppendLine("        $bw.Write([uint32]$bytes.Length); $bw.Write([uint32]22)");
            sb.AppendLine("        $bw.Write($bytes); $bw.Flush()");
            sb.AppendLine("        [System.IO.File]::WriteAllBytes($OutIcoPath, $ms.ToArray())");
            sb.AppendLine("        $bw.Dispose(); $ms.Dispose()");
            sb.AppendLine("        return $true");
            sb.AppendLine("    } catch { return $false }");
            sb.AppendLine("}");
            sb.AppendLine();
            sb.AppendLine("if (-not $SkipShortcuts) {");
            sb.AppendLine("    $desktopDir = [Environment]::GetFolderPath('DesktopDirectory')");
            sb.AppendLine("    $iconCacheDir = Join-Path $env:LOCALAPPDATA 'Nunute\\shortcut-icons'");
            sb.AppendLine("    New-Item -ItemType Directory -Path $iconCacheDir -Force | Out-Null");
            sb.AppendLine();
            sb.AppendLine("    $shortcuts = @(");
            foreach (WebShortcut sc in shortcuts)
            {
                string normUrl = ShortcutService.NormalizeUrl(sc.Url);
                string customIcon = (sc.IconPath ?? string.Empty).Trim();
                sb.AppendLine($"        @{{ Name = '{EscapePs(sc.Name)}'; Url = '{EscapePs(normUrl)}'; IconUrl = '{EscapePs(customIcon)}' }}");
            }
            sb.AppendLine("    )");
            sb.AppendLine();
            sb.AppendLine("    $invalidChars = [System.IO.Path]::GetInvalidFileNameChars()");
            sb.AppendLine("    foreach ($sc in $shortcuts) {");
            sb.AppendLine("        $safeName = $sc.Name.Trim()");
            sb.AppendLine("        foreach ($c in $invalidChars) { $safeName = $safeName.Replace($c, '-') }");
            sb.AppendLine("        $safeName = $safeName.Trim().TrimEnd('.')");
            sb.AppendLine("        if ([string]::IsNullOrWhiteSpace($safeName)) { $safeName = 'Raccourci' }");
            sb.AppendLine("        $icoPath = Join-Path $iconCacheDir ($safeName + '.ico')");
            sb.AppendLine("        $hasIcon = Save-ShortcutIconFile -Url $sc.Url -CustomIconUrl $sc.IconUrl -OutIcoPath $icoPath");
            sb.AppendLine("        $urlFile = Join-Path $desktopDir ($safeName + '.url')");
            sb.AppendLine("        $lines = @('[InternetShortcut]', \"URL=$($sc.Url)\")");
            sb.AppendLine("        if ($hasIcon -and (Test-Path $icoPath)) {");
            sb.AppendLine("            $lines += 'IconIndex=0'");
            sb.AppendLine("            $lines += \"IconFile=$icoPath\"");
            sb.AppendLine("        }");
            sb.AppendLine("        [System.IO.File]::WriteAllLines($urlFile, $lines, [System.Text.Encoding]::Unicode)");
            sb.AppendLine("        Write-Host \"Raccourci créé : $safeName.url\" -ForegroundColor Green");
            sb.AppendLine("    }");
            sb.AppendLine("}");
        }

        sb.AppendLine();
        sb.AppendLine("Write-Host 'Déploiement Nunute terminé.' -ForegroundColor Cyan");
        return sb.ToString();
    }

    private async Task ExecuteCliAutomationIfRequestedAsync()
    {
        CliOptions cli = App.Cli;
        if (cli is null)
            return;

        List<AppEntry> targets = new();

        if (cli.UpdateAll)
        {
            targets = _allApps
                .Where(a => a.Status == WingetStatus.UpdateAvailable && !a.IgnoreUpdates)
                .ToList();
        }
        else if (!string.IsNullOrWhiteSpace(cli.ProfileName))
        {
            AppPreset? preset = App.Config.Presets.FirstOrDefault(p =>
                string.Equals(p.Name, cli.ProfileName, StringComparison.OrdinalIgnoreCase));

            if (preset is not null)
            {
                var ids = preset.WingetIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
                targets = _allApps.Where(a => ids.Contains(a.WingetId)).ToList();
            }
        }
        else if (cli.InstallIds.Count > 0)
        {
            var requestedIds = cli.InstallIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            targets = _allApps.Where(a => requestedIds.Contains(a.WingetId)).ToList();

            foreach (string id in cli.InstallIds)
            {
                if (!targets.Any(a => string.Equals(a.WingetId, id, StringComparison.OrdinalIgnoreCase)))
                    targets.Add(new AppEntry { Name = id, WingetId = id, Status = WingetStatus.NotInstalled });
            }
        }

        if (targets.Count == 0)
            return;

        foreach (AppEntry app in targets)
            app.IsChecked = true;

        await RunBatchAsync(targets, uninstall: false, silent: cli.Silent, showSummaryDialog: !cli.Silent);
    }
	
	private void UpdateLanguageButtonVisual()
    {
        if (LangBtnLabel is null)
            return;

        LangBtnLabel.Text = $"{App.Language.CurrentLanguage.ToUpperInvariant()} ▾";
    }

    private void OnLanguageMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();

        foreach (string code in App.Language.AvailableLanguages)
        {
            string label = code.Equals("fr", StringComparison.OrdinalIgnoreCase)
                ? "Français (FR)"
                : "English (EN)";

            var item = new MenuItem
            {
                Header = label,
                IsCheckable = true,
                IsChecked = string.Equals(App.Language.CurrentLanguage, code, StringComparison.OrdinalIgnoreCase)
            };

            string targetCode = code;
            item.Click += (_, _) =>
            {
                App.Language.SetLanguage(targetCode);
                UpdateLanguageButtonVisual();
                UpdateThemeButtonVisual();
                RefreshLocalizedSizeTexts();
                UpdateFilterCounts();
				RefreshDebloatLocalization();
				RefreshAdvancedLocalization();
                UpdateActionButtons();
            };

            menu.Items.Add(item);
        }

        LangBtn.ContextMenu = menu;
        menu.PlacementTarget = LangBtn;
        menu.IsOpen = true;
    }
	
	private void PopulateDiskDriveCombo(string? selectPath = null)
    {
        if (DiskDriveCombo is null)
            return;

        bool isFr = App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);
        List<DiskDriveOption> targets = _diskAnalyzer.GetAvailableTargets(isFr);

        if (!string.IsNullOrWhiteSpace(selectPath) &&
            !targets.Any(t => string.Equals(t.RootPath, selectPath, StringComparison.OrdinalIgnoreCase)))
        {
            targets.Insert(0, new DiskDriveOption
            {
                RootPath = selectPath,
                DisplayName = selectPath,
                IsCustomFolder = true
            });
        }

        DiskDriveCombo.ItemsSource = targets;
        if (targets.Count > 0)
        {
            int idx = string.IsNullOrWhiteSpace(selectPath)
                ? 0
                : targets.FindIndex(t => string.Equals(t.RootPath, selectPath, StringComparison.OrdinalIgnoreCase));
            DiskDriveCombo.SelectedIndex = Math.Max(0, idx);
        }
    }

    private async void OnBrowseDiskFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Res("disk_browse_btn")
        };

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return;

        PopulateDiskDriveCombo(dialog.FolderName);
        await StartDiskScanAsync();
    }

    private async void OnAnalyzeDiskClick(object sender, RoutedEventArgs e) =>
        await StartDiskScanAsync();

    private void OnCancelDiskScanClick(object sender, RoutedEventArgs e) =>
        _diskScanCts?.Cancel();

    private async Task StartDiskScanAsync()
    {
        if (_diskScanCts is not null)
            return;

        if (DiskDriveCombo.SelectedItem is not DiskDriveOption target || string.IsNullOrWhiteSpace(target.RootPath))
            return;

        _diskScanCts = new CancellationTokenSource();
        CancellationToken ct = _diskScanCts.Token;

        AnalyzeDiskBtn.IsEnabled = false;
        BrowseDiskFolderBtn.IsEnabled = false;
        DiskDriveCombo.IsEnabled = false;
        CancelDiskScanBtn.Visibility = Visibility.Visible;
        ActionProgress.IsIndeterminate = true;
        ActionProgress.Visibility = Visibility.Visible;
        StartRefreshIconSpin();

        bool isFr = App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);
        var progress = new Progress<DiskScanProgress>(p =>
        {
            StatusText.Text = string.Format(
                Res("disk_scanning_status"),
                p.FilesScanned.ToString("N0"),
                p.FoldersScanned.ToString("N0"),
                SystemInventoryService.FormatBytes(p.BytesScanned));
        });

        try
        {
            DiskScanResult result = await _diskAnalyzer.ScanAsync(target.RootPath, isFr, progress, ct);
            _lastDiskScan = result;

            DiskScannedStatText.Text = $"{SystemInventoryService.FormatBytes(result.ScannedBytes)} ({result.TotalFiles:N0} fichiers)";
            if (result.VolumeTotalBytes > 0)
            {
                long used = Math.Max(0, result.VolumeTotalBytes - result.VolumeFreeBytes);
                double usedPct = used * 100.0 / result.VolumeTotalBytes;
                double freePct = result.VolumeFreeBytes * 100.0 / result.VolumeTotalBytes;

                DiskTotalStatText.Text = SystemInventoryService.FormatBytes(result.VolumeTotalBytes);
                DiskUsedStatText.Text = $"{SystemInventoryService.FormatBytes(used)} ({usedPct:0.0} %)";
                DiskFreeStatText.Text = $"{SystemInventoryService.FormatBytes(result.VolumeFreeBytes)} ({freePct:0.0} %)";
            }
            else
            {
                DiskTotalStatText.Text = "—";
                DiskUsedStatText.Text = "—";
                DiskFreeStatText.Text = "—";
            }

            ApplyDiskFilterAndBind();
            SetTreemapRoot(result.RootNode);

            StatusText.Text = string.Format(
                Res("disk_done_status"),
                result.Elapsed.TotalSeconds,
                result.TotalFiles.ToString("N0"),
                result.TotalFolders.ToString("N0"),
                SystemInventoryService.FormatBytes(result.ScannedBytes));
            UpdateActionButtons();
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = Res("status_cancelled");
        }
        finally
        {
            _diskScanCts.Dispose();
            _diskScanCts = null;

            AnalyzeDiskBtn.IsEnabled = true;
            BrowseDiskFolderBtn.IsEnabled = true;
            DiskDriveCombo.IsEnabled = true;
            CancelDiskScanBtn.Visibility = Visibility.Collapsed;
            ActionProgress.IsIndeterminate = false;
            GeneralProgressPanel.Visibility = Visibility.Collapsed;
            StopRefreshIconSpin();
        }
    }

    private void ApplyDiskFilterAndBind()
    {
        if (_lastDiskScan is null)
            return;

        string query = DiskFilterBox?.Text.Trim() ?? string.Empty;
        if (ClearDiskFilterBtn is not null)
            ClearDiskFilterBtn.Visibility = string.IsNullOrEmpty(DiskFilterBox?.Text) ? Visibility.Collapsed : Visibility.Visible;

        if (string.IsNullOrEmpty(query))
        {
            DiskTreeView.ItemsSource = new[] { _lastDiskScan.RootNode };
            DiskExtensionsList.ItemsSource = _lastDiskScan.Extensions;
            return;
        }

        DiskNode? filteredRoot = FilterDiskNodeRecursive(_lastDiskScan.RootNode, query);
        DiskTreeView.ItemsSource = filteredRoot is not null ? new[] { filteredRoot } : Array.Empty<DiskNode>();
        DiskExtensionsList.ItemsSource = _lastDiskScan.Extensions
            .Where(ext => ext.DisplayExtension.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static DiskNode? FilterDiskNodeRecursive(DiskNode source, string query)
    {
        bool selfMatches = source.Name.Contains(query, StringComparison.OrdinalIgnoreCase);
        var matchingChildren = new List<DiskNode>();

        foreach (DiskNode child in source.Children)
        {
            DiskNode? filteredChild = FilterDiskNodeRecursive(child, query);
            if (filteredChild is not null)
                matchingChildren.Add(filteredChild);
        }

        if (!selfMatches && matchingChildren.Count == 0)
            return null;

        var clone = new DiskNode
        {
            Name = source.Name,
            FullPath = source.FullPath,
            Extension = source.Extension,
            IsDirectory = source.IsDirectory,
            IsAggregatedFilesNode = source.IsAggregatedFilesNode,
            Size = source.Size,
            FileCount = source.FileCount,
            FolderCount = source.FolderCount,
            LastModified = source.LastModified,
            PercentOfParent = source.PercentOfParent,
            AccentColor = source.AccentColor,
            Parent = source.Parent,
            IsExpanded = true
        };

        foreach (DiskNode mc in matchingChildren)
            clone.Children.Add(mc);

        return clone;
    }

    private void OnDiskFilterChanged(object sender, TextChangedEventArgs e) =>
        ApplyDiskFilterAndBind();

    private void OnClearDiskFilterClick(object sender, RoutedEventArgs e)
    {
        DiskFilterBox.Clear();
        DiskFilterBox.Focus();
    }

    private void SetTreemapRoot(DiskNode? node)
    {
        _currentTreemapRoot = node;
        DiskTreemap.RootNode = node;
        TreemapBreadcrumbText.Text = node?.FullPath ?? string.Empty;
        TreemapUpBtn.IsEnabled = node?.Parent is not null;
    }

    private void OnTreemapUpClick(object sender, RoutedEventArgs e)
    {
        if (_currentTreemapRoot?.Parent is not null)
            SetTreemapRoot(_currentTreemapRoot.Parent);
    }

    private void OnDiskExtensionSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DiskExtensionsList.SelectedItem is ExtensionStat extStat)
        {
            DiskTreemap.HighlightedExtension = extStat.Extension;
            ResetExtHighlightBtn.Visibility = Visibility.Visible;
        }
        else
        {
            DiskTreemap.HighlightedExtension = null;
            ResetExtHighlightBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void OnResetExtHighlightClick(object sender, RoutedEventArgs e)
    {
        DiskExtensionsList.SelectedItem = null;
        DiskTreemap.HighlightedExtension = null;
        ResetExtHighlightBtn.Visibility = Visibility.Collapsed;
    }

    private void OnDiskTreeSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is DiskNode node)
        {
            DiskTreemap.SelectedNode = node;
            if (node.IsDirectory && node.Children.Count > 0)
                SetTreemapRoot(node);
        }
    }

    private void OnTreemapNodeClicked(object? sender, DiskNode node)
    {
        ExpandAncestorsAndSelect(node);
    }

    private void OnTreemapNodeDoubleClicked(object? sender, DiskNode node)
    {
        if (node.IsDirectory && node.Children.Count > 0)
            SetTreemapRoot(node);
        else if (node.Parent is not null && node.Parent.IsDirectory)
            SetTreemapRoot(node.Parent);
    }

    private void ExpandAncestorsAndSelect(DiskNode node)
    {
        DiskNode? cursor = node.Parent;
        while (cursor is not null)
        {
            cursor.IsExpanded = true;
            cursor = cursor.Parent;
        }
        node.IsSelected = true;
    }

    private void OnDiskNodeRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DiskNode node })
        {
            e.Handled = true;
            node.IsSelected = true;
            ShowDiskNodeContextMenu(node, sender as UIElement);
        }
    }

    private void OnTreemapNodeContextRequested(object? sender, DiskNode node) =>
        ShowDiskNodeContextMenu(node, DiskTreemap);

    private void ShowDiskNodeContextMenu(DiskNode node, UIElement? target)
    {
        var menu = new ContextMenu();

        var openExplorerItem = new MenuItem { Header = Res("disk_ctx_open_explorer") };
        openExplorerItem.Click += (_, _) =>
        {
            try
            {
                string args = node.IsDirectory
                    ? $"\"{node.FullPath}\""
                    : $"/select,\"{node.FullPath}\"";
                Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
            }
            catch
            {
                // Ignoré
            }
        };
        menu.Items.Add(openExplorerItem);

        var copyPathItem = new MenuItem { Header = Res("disk_ctx_copy_path") };
        copyPathItem.Click += (_, _) => Clipboard.SetText(node.FullPath);
        menu.Items.Add(copyPathItem);

        if (node.IsDirectory && node.Children.Count > 0)
        {
            var zoomItem = new MenuItem { Header = Res("disk_ctx_zoom_treemap") };
            zoomItem.Click += (_, _) => SetTreemapRoot(node);
            menu.Items.Add(zoomItem);
        }

        if (!node.IsAggregatedFilesNode && node.Parent is not null)
        {
            menu.Items.Add(new Separator());
            var deleteItem = new MenuItem { Header = Res("disk_ctx_recycle") };
            deleteItem.Click += async (_, _) =>
            {
                string msg = string.Format(Res("disk_recycle_confirm"), node.FullPath, node.SizeFormatted);
                if (MessageBox.Show(this, msg, Res("disk_menu_btn"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;

                bool ok = await Task.Run(() => DiskAnalyzerService.MoveToRecycleBin(node.FullPath));
                if (ok)
                {
                    StatusText.Text = string.Format(Res("disk_recycle_done"), node.Name);
                    await StartDiskScanAsync();
                }
                else
                {
                    MessageBox.Show(this, Res("disk_recycle_failed"), Res("disk_menu_btn"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
            };
            menu.Items.Add(deleteItem);
        }

        menu.PlacementTarget = target;
        menu.IsOpen = true;
    }
	
	private void BindAdvancedTasks()
    {
        _allAdvancedTasks = _advanced.Tasks.ToList();
        foreach (AdvancedTaskItem task in _allAdvancedTasks)
            task.PropertyChanged += OnAdvancedTaskPropertyChanged;

        RefreshAdvancedLocalization();
    }

    private void RefreshAdvancedLocalization()
    {
        foreach (AdvancedTaskItem task in _allAdvancedTasks)
            task.Title = TryFindResource(task.TitleKey) as string ?? task.DefaultTitle;

        RebuildAdvancedGroups();
    }

    private void OnAdvancedTaskPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AdvancedTaskItem.IsChecked))
        {
            foreach (AdvancedCategoryGroup group in _currentAdvancedGroups)
                group.RefreshState();

            UpdateActionButtons();
        }
    }

    private string GetAdvancedCategoryTitle(AdvancedCategory category) => category switch
    {
        AdvancedCategory.RuntimesAndPrereqs => Res("adv_group_runtimes"),
        AdvancedCategory.PostDeploymentMaintenance => Res("adv_group_maintenance"),
        _ => category.ToString()
    };

    private void RebuildAdvancedGroups()
    {
        if (LeftAdvancedGroups is null || RightAdvancedGroups is null)
            return;

        string query = AdvancedFilterBox?.Text.Trim() ?? string.Empty;
        IEnumerable<AdvancedTaskItem> filtered = _allAdvancedTasks;

        if (!string.IsNullOrEmpty(query))
        {
            filtered = filtered.Where(t =>
                t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(t.WingetId) && t.WingetId.Contains(query, StringComparison.OrdinalIgnoreCase)));
        }

        if (ClearAdvancedFilterBtn is not null)
            ClearAdvancedFilterBtn.Visibility = string.IsNullOrEmpty(AdvancedFilterBox?.Text) ? Visibility.Collapsed : Visibility.Visible;

        var expandedStates = _currentAdvancedGroups.ToDictionary(g => g.Category, g => g.IsExpanded);

        _currentAdvancedGroups = filtered
            .GroupBy(t => t.Category)
            .OrderBy(g => (int)g.Key)
            .Select(g =>
            {
                var group = new AdvancedCategoryGroup
                {
                    Category = g.Key,
                    Title = GetAdvancedCategoryTitle(g.Key),
                    Tasks = g.ToList(),
                    IsExpanded = !expandedStates.TryGetValue(g.Key, out bool wasExpanded) || wasExpanded
                };
                group.RefreshState();
                return group;
            })
            .ToList();

        double width = ActualWidth > 0 ? ActualWidth : Width;
        bool useTwoColumns = width >= TwoColumnMinWidth && _currentAdvancedGroups.Count > 1;

        if (!useTwoColumns)
        {
            AdvancedColumnsGapDef.Width = new GridLength(0);
            AdvancedRightColumnDef.Width = new GridLength(0);
            LeftAdvancedGroups.ItemsSource = _currentAdvancedGroups;
            RightAdvancedGroups.ItemsSource = null;
            return;
        }

        AdvancedColumnsGapDef.Width = new GridLength(10);
        AdvancedRightColumnDef.Width = new GridLength(1, GridUnitType.Star);

        int half = (_currentAdvancedGroups.Count + 1) / 2;
        LeftAdvancedGroups.ItemsSource = _currentAdvancedGroups.Take(half).ToList();
        RightAdvancedGroups.ItemsSource = _currentAdvancedGroups.Skip(half).ToList();
    }

    private void OnAdvancedFilterChanged(object sender, TextChangedEventArgs e) => RebuildAdvancedGroups();

    private void OnClearAdvancedFilterClick(object sender, RoutedEventArgs e)
    {
        AdvancedFilterBox.Clear();
        AdvancedFilterBox.Focus();
    }

    private void OnAdvancedCategoryCheckBoxClick(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: AdvancedCategoryGroup group })
            group.ToggleAll();
    }

    private void OnAdvancedCategoryTitleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AdvancedCategoryGroup group })
            group.IsExpanded = !group.IsExpanded;
    }

    private void OnSelectAllAdvancedClick(object sender, RoutedEventArgs e)
    {
        foreach (AdvancedCategoryGroup group in _currentAdvancedGroups)
        {
            foreach (AdvancedTaskItem task in group.Tasks)
                task.IsChecked = true;
        }
    }

    private void OnDeselectAllAdvancedClick(object sender, RoutedEventArgs e)
    {
        foreach (AdvancedTaskItem task in _allAdvancedTasks)
            task.IsChecked = false;
    }

    private void OnCollapseAllAdvancedClick(object sender, RoutedEventArgs e)
    {
        foreach (AdvancedCategoryGroup group in _currentAdvancedGroups)
            group.IsExpanded = false;
    }

    private void OnExpandAllAdvancedClick(object sender, RoutedEventArgs e)
    {
        foreach (AdvancedCategoryGroup group in _currentAdvancedGroups)
            group.IsExpanded = true;
    }

    private async void OnApplyAdvancedClick(object sender, RoutedEventArgs e)
    {
        List<AdvancedTaskItem> selectedTasks = _allAdvancedTasks.Where(t => t.IsChecked).ToList();
        if (_isBusy || selectedTasks.Count == 0)
            return;

        if (selectedTasks.Any(t => t.RequiresAdmin) && !EnsureAdminForMaintenance())
            return;

        string confirm = FormatRes(
            "adv_confirm_prompt",
            IsFrench ? "Exécuter les {0} action(s) sélectionnée(s) ?" : "Run the {0} selected action(s)?",
            selectedTasks.Count);
        if (MessageBox.Show(this, confirm, Res("adv_menu_btn"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _isBusy = true;
        _batchCts = new CancellationTokenSource();
        CancellationToken ct = _batchCts.Token;

        UpdateActionButtons();
        CancelBatchBtn.Visibility = Visibility.Visible;
        CancelBatchBtn.IsEnabled = true;

        int totalAdvSteps = selectedTasks.Count;
        int completedAdvSteps = 0;
        string advBarTitle = IsFrench ? "Exécution Avancé & Maintenance" : "Advanced & Maintenance Execution";
        BeginGeneralProgress(advBarTitle, totalAdvSteps, showPerAppBar: false);

        LiveLogDrawer.Visibility = Visibility.Visible;
        LiveLogIndicator.Visibility = Visibility.Visible;

        int succeeded = 0;
        bool isAdmin = IsRunningAsAdministrator();
        void OnOutputLine(string line) => Dispatcher.InvokeAsync(() => AppendLiveLog(line));

        try
        {
            foreach (AdvancedTaskItem task in selectedTasks)
            {
                if (ct.IsCancellationRequested)
                    break;

                string title = TryFindResource(task.TitleKey) as string ?? task.DefaultTitle;
                StatusText.Text = string.Format(Res("adv_running_status"), title);
                AppendLiveLog($"=== {title} ===");
                UpdateGeneralProgress(completedAdvSteps, totalAdvSteps, 0.25, $"{advBarTitle} — {title}");

                var sw = Stopwatch.StartNew();
                bool ok = false;

                if (!string.IsNullOrWhiteSpace(task.WingetId))
                {
                    ok = await InstallAdvancedWingetPackageAsync(task.WingetId, OnOutputLine, ct);
                }
                else if (task.MaintenanceKind is MaintenanceTaskKind kind)
                {
                    switch (kind)
                    {
                        case MaintenanceTaskKind.CleanTempFiles:
                            ok = await _maintenance.CleanTempFilesAsync(isAdmin, OnOutputLine, ct);
                            break;
                        case MaintenanceTaskKind.DismComponentCleanup:
                            ok = await _maintenance.RunDismComponentCleanupAsync(OnOutputLine, ct);
                            break;
                        case MaintenanceTaskKind.WindowsUpdateScan:
                            _maintenance.TriggerWindowsUpdateScan(OnOutputLine);
                            ok = true;
                            break;
                    }
                }

                sw.Stop();
                if (ok)
                    succeeded++;

                App.History.Add(new HistoryEntry
                {
                    Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    Action = "Advanced",
                    AppName = title,
                    WingetId = task.WingetId ?? task.Id,
                    Success = ok,
                    Duration = $"{sw.Elapsed.TotalSeconds:0.0}s"
                });

                completedAdvSteps++;
                UpdateGeneralProgress(completedAdvSteps, totalAdvSteps);
            }
        }
        catch (OperationCanceledException)
        {
            App.Logs.Info("[Advanced] Opération annulée par l'utilisateur.");
        }
        finally
        {
            bool wasCancelled = ct.IsCancellationRequested;
            _batchCts.Dispose();
            _batchCts = null;

            _isBusy = false;
            CancelBatchBtn.Visibility = Visibility.Collapsed;
            LiveLogIndicator.Visibility = Visibility.Collapsed;

            if (_wingetAvailable && selectedTasks.Any(t => !string.IsNullOrWhiteSpace(t.WingetId)))
                await ScanAppsAsync();

            UpdateActionButtons();

            if (wasCancelled)
            {
                HideBatchProgressBars();
                StatusText.Text = Res("status_cancelled");
            }
            else
            {
                string doneLine = FormatRes(
                    "adv_done_status",
                    IsFrench ? "Exécution terminée : {0}/{1} action(s) réussie(s)." : "Execution completed: {0}/{1} action(s) succeeded.",
                    succeeded,
                    selectedTasks.Count);
                StatusText.Text = doneLine;
                CompleteGeneralProgressWithOk(doneLine, totalAdvSteps);
            }
        }
    }
	
	private static async Task<bool> InstallAdvancedWingetPackageAsync(
        string wingetId,
        Action<string>? onOutputLine,
        CancellationToken ct)
    {
        int exitCode = await RunSingleAdvancedWingetAsync(wingetId, includeFrenchLocale: true, onOutputLine, ct);

        if (exitCode == -1978335216 && !ct.IsCancellationRequested)
        {
            onOutputLine?.Invoke("[INFO] Aucun manifeste fr-FR dédié, tentative avec la langue par défaut...");
            exitCode = await RunSingleAdvancedWingetAsync(wingetId, includeFrenchLocale: false, onOutputLine, ct);
        }

        // 0 = installé, -1978335189 = aucune mise à jour applicable, -1978335135 = déjà installé
        return exitCode is 0 or -1978335189 or -1978335135;
    }

    private static async Task<int> RunSingleAdvancedWingetAsync(
        string wingetId,
        bool includeFrenchLocale,
        Action<string>? onOutputLine,
        CancellationToken ct)
    {
        string localeArg = includeFrenchLocale ? " --locale fr-FR" : string.Empty;
        var psi = new ProcessStartInfo
        {
            FileName = "winget",
            Arguments = $"install --id \"{wingetId}\" -e --silent{localeArg} --accept-package-agreements --accept-source-agreements",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

        static bool IsSpinnerFrame(string text) =>
            text.Length == 1 && (text[0] is '-' or '\\' or '|' or '/');

        process.OutputDataReceived += (_, e) =>
        {
            string? line = e.Data?.Trim();
            if (!string.IsNullOrWhiteSpace(line) && !IsSpinnerFrame(line))
                onOutputLine?.Invoke(line);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            string? line = e.Data?.Trim();
            if (!string.IsNullOrWhiteSpace(line) && !IsSpinnerFrame(line))
                onOutputLine?.Invoke($"[WARN] {line}");
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(ct);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignoré
            }
            throw;
        }
    }
	
	private void InitializeNetworkScanner()
    {
        if (NetworkRangeBox is null)
            return;

        (string subnetRange, _) = _netScanner.DetectLocalRanges();
        NetworkRangeBox.Text = subnetRange;

        _favoriteDevices.Clear();
        _favoriteDevices.AddRange(_netScanner.LoadFavorites());
        RefreshNetworkTreeBinding();
    }

    private void OnFillLocalSubnetClick(object sender, RoutedEventArgs e)
    {
        (string subnetRange, _) = _netScanner.DetectLocalRanges();
        NetworkRangeBox.Text = subnetRange;
    }

    private void OnFillClassCRangeClick(object sender, RoutedEventArgs e)
    {
        (_, string classCRange) = _netScanner.DetectLocalRanges();
        NetworkRangeBox.Text = classCRange;
    }

    private async void OnNetworkRangeBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _netScanCts is null)
        {
            e.Handled = true;
            await StartNetworkScanAsync();
        }
    }

    private async void OnStartNetScanClick(object sender, RoutedEventArgs e) =>
        await StartNetworkScanAsync();

    private void OnStopNetScanClick(object sender, RoutedEventArgs e)
    {
        _netPauseGate.Set();
        _netScanCts?.Cancel();
    }

    private void OnPauseNetScanClick(object sender, RoutedEventArgs e)
    {
        if (_netScanCts is null)
            return;

        if (_netPauseGate.IsSet)
        {
            _netPauseGate.Reset();
            PauseNetScanBtn.Opacity = 0.65;
        }
        else
        {
            _netPauseGate.Set();
            PauseNetScanBtn.Opacity = 1.0;
        }
    }

    private async Task StartNetworkScanAsync()
    {
        if (_netScanCts is not null)
            return;

        List<System.Net.IPAddress> targets = _netScanner.ParseIpTargets(NetworkRangeBox.Text);
        if (targets.Count == 0)
            return;

        NetResultsSubTab.IsChecked = true;
        _discoveredDevices.Clear();
        RefreshNetworkTreeBinding();

        _netPauseGate.Set();
        _netScanCts = new CancellationTokenSource();
        CancellationToken ct = _netScanCts.Token;

        StartNetScanBtn.Visibility = Visibility.Collapsed;
        StopNetScanBtn.Visibility = Visibility.Visible;
        PauseNetScanBtn.IsEnabled = true;
        PauseNetScanBtn.Opacity = 1.0;
        NetworkRangeBox.IsEnabled = false;

        ActionProgress.Minimum = 0;
        ActionProgress.Maximum = targets.Count;
        ActionProgress.Value = 0;
        ActionProgress.IsIndeterminate = false;
        ActionProgress.Visibility = Visibility.Visible;

        var favLookup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (NetworkDeviceNode fav in _favoriteDevices)
        {
            if (!string.IsNullOrWhiteSpace(fav.IpAddress))
                favLookup.Add(fav.IpAddress);
            if (!string.IsNullOrWhiteSpace(fav.MacAddress))
                favLookup.Add(fav.MacAddress);
        }

        var progress = new Progress<NetworkScanProgress>(p =>
        {
            ActionProgress.Value = p.ScannedCount;
            StatusText.Text = _netPauseGate.IsSet
                ? string.Format(Res("net_scanning_status"), p.ScannedCount, p.TotalCount, p.FoundCount)
                : string.Format(Res("net_paused_status"), p.ScannedCount, p.TotalCount);
        });

        try
        {
            await _netScanner.ScanTargetsAsync(
                targets,
                favLookup,
                _netPauseGate,
                host => Dispatcher.InvokeAsync(() => InsertDiscoveredDeviceSorted(host)),
                progress,
                ct);
        }
        catch (OperationCanceledException)
        {
            // Arrêt manuel
        }
        finally
        {
            bool wasCancelled = ct.IsCancellationRequested;
            _netScanCts.Dispose();
            _netScanCts = null;
            _netPauseGate.Set();

            StartNetScanBtn.Visibility = Visibility.Visible;
            StopNetScanBtn.Visibility = Visibility.Collapsed;
            PauseNetScanBtn.IsEnabled = false;
            PauseNetScanBtn.Opacity = 1.0;
            NetworkRangeBox.IsEnabled = true;
            GeneralProgressPanel.Visibility = Visibility.Collapsed;

            StatusText.Text = wasCancelled
                ? Res("status_cancelled")
                : string.Format(Res("net_done_status"), _discoveredDevices.Count, targets.Count);
            UpdateActionButtons();
        }
    }

    private void InsertDiscoveredDeviceSorted(NetworkDeviceNode device)
    {
        int insertIndex = 0;
        while (insertIndex < _discoveredDevices.Count &&
               _discoveredDevices[insertIndex].IpSortKey < device.IpSortKey)
        {
            insertIndex++;
        }
        _discoveredDevices.Insert(insertIndex, device);

        // Mettre à jour l'état en ligne des favoris correspondants
        NetworkDeviceNode? matchingFav = _favoriteDevices.FirstOrDefault(f =>
            (!string.IsNullOrWhiteSpace(device.MacAddress) && string.Equals(f.MacAddress, device.MacAddress, StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(f.IpAddress, device.IpAddress, StringComparison.OrdinalIgnoreCase));

        if (matchingFav is not null)
        {
            matchingFav.IsOnline = true;
            matchingFav.HostName = device.HostName;
            if (!string.IsNullOrWhiteSpace(device.Vendor))
                matchingFav.Vendor = device.Vendor;
            if (!string.IsNullOrWhiteSpace(device.MacAddress))
                matchingFav.MacAddress = device.MacAddress;
        }

        if (!string.IsNullOrWhiteSpace(NetworkFilterBox?.Text))
            RefreshNetworkTreeBinding();

        UpdateActionButtons();
    }

    private void RefreshNetworkTreeBinding()
    {
        if (NetworkResultsTree is null)
            return;

        bool showFavorites = NetFavoritesSubTab?.IsChecked == true;
        IEnumerable<NetworkDeviceNode> source = showFavorites ? _favoriteDevices : _discoveredDevices;

        string query = NetworkFilterBox?.Text.Trim() ?? string.Empty;
        if (ClearNetworkFilterBtn is not null)
            ClearNetworkFilterBtn.Visibility = string.IsNullOrEmpty(NetworkFilterBox?.Text) ? Visibility.Collapsed : Visibility.Visible;

        if (!string.IsNullOrEmpty(query))
        {
            source = source.Where(d =>
                d.HostName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                d.IpAddress.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                d.Vendor.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                d.MacAddress.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        NetworkResultsTree.ItemsSource = showFavorites ? source.ToList() : (string.IsNullOrEmpty(query) ? _discoveredDevices : source.ToList());
    }

    private void OnNetworkSubTabChanged(object sender, RoutedEventArgs e) =>
        RefreshNetworkTreeBinding();

    private void OnNetworkFilterChanged(object sender, TextChangedEventArgs e) =>
        RefreshNetworkTreeBinding();

    private void OnClearNetworkFilterClick(object sender, RoutedEventArgs e)
    {
        NetworkFilterBox.Clear();
        NetworkFilterBox.Focus();
    }

    private void OnExpandAllNetHostsClick(object sender, RoutedEventArgs e)
    {
        foreach (NetworkDeviceNode d in _discoveredDevices)
            d.IsExpanded = true;
    }

    private void OnCollapseAllNetHostsClick(object sender, RoutedEventArgs e)
    {
        foreach (NetworkDeviceNode d in _discoveredDevices)
            d.IsExpanded = false;
    }

    private void OnToggleFavoriteStarClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NetworkDeviceNode node })
        {
            e.Handled = true;
            ToggleDeviceFavorite(node);
        }
    }

    private void ToggleDeviceFavorite(NetworkDeviceNode device)
    {
        NetworkDeviceNode? existing = _favoriteDevices.FirstOrDefault(f =>
            (!string.IsNullOrWhiteSpace(device.MacAddress) && string.Equals(f.MacAddress, device.MacAddress, StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(f.IpAddress, device.IpAddress, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            _favoriteDevices.Remove(existing);
            device.IsFavorite = false;
        }
        else
        {
            device.IsFavorite = true;
            _favoriteDevices.Add(new NetworkDeviceNode
            {
                IpAddress = device.IpAddress,
                IpSortKey = device.IpSortKey,
                HostName = device.HostName,
                Vendor = device.Vendor,
                MacAddress = device.MacAddress,
                IsOnline = device.IsOnline,
                IsFavorite = true
            });
        }

        _netScanner.SaveFavorites(_favoriteDevices);
        RefreshNetworkTreeBinding();
        UpdateActionButtons();
    }

    private void OnNetworkServiceDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement { Tag: NetworkServiceNode svc })
            return;

        e.Handled = true;
        OpenNetworkService(svc);
    }

    private static void OpenNetworkService(NetworkServiceNode svc)
    {
        try
        {
            switch (svc.Kind)
            {
                case NetworkServiceKind.Http:
                case NetworkServiceKind.Https:
                case NetworkServiceKind.Ftp:
                    Process.Start(new ProcessStartInfo(svc.TargetUriOrPath) { UseShellExecute = true });
                    break;
                case NetworkServiceKind.SmbShare:
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{svc.TargetUriOrPath}\"") { UseShellExecute = true });
                    break;
                case NetworkServiceKind.Rdp:
                    Process.Start(new ProcessStartInfo("mstsc.exe", $"/v:{svc.TargetUriOrPath}") { UseShellExecute = true });
                    break;
                case NetworkServiceKind.Ssh:
                    Process.Start(new ProcessStartInfo("cmd.exe", $"/k ssh {svc.TargetUriOrPath}") { UseShellExecute = true });
                    break;
            }
        }
        catch
        {
            // Ignoré
        }
    }

    private void OnNetworkDeviceDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement { Tag: NetworkDeviceNode device })
            return;

        e.Handled = true;
        NetworkServiceNode? web = device.Services.FirstOrDefault(s => s.Kind is NetworkServiceKind.Http or NetworkServiceKind.Https);
        if (web is not null)
        {
            OpenNetworkService(web);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $@"\\{device.IpAddress}") { UseShellExecute = true });
        }
        catch
        {
            // Ignoré
        }
    }

    private void OnNetworkDeviceRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: NetworkDeviceNode device })
            return;

        e.Handled = true;
        device.IsSelected = true;

        var menu = new ContextMenu();

        foreach (NetworkServiceNode svc in device.Services.Where(s => s.Kind is NetworkServiceKind.Http or NetworkServiceKind.Https))
        {
            var webItem = new MenuItem { Header = string.Format(Res("net_ctx_open_http"), svc.TargetUriOrPath) };
            webItem.Click += (_, _) => OpenNetworkService(svc);
            menu.Items.Add(webItem);
        }

        var sharesItem = new MenuItem { Header = string.Format(Res("net_ctx_open_shares"), device.IpAddress) };
        sharesItem.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $@"\\{device.IpAddress}") { UseShellExecute = true });
            }
            catch { }
        };
        menu.Items.Add(sharesItem);

        var rdpItem = new MenuItem { Header = Res("net_ctx_rdp") };
        rdpItem.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("mstsc.exe", $"/v:{device.IpAddress}") { UseShellExecute = true });
            }
            catch { }
        };
        menu.Items.Add(rdpItem);

        var sshItem = new MenuItem { Header = Res("net_ctx_ssh") };
        sshItem.Click += (_, _) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo("cmd.exe", $"/k ssh {device.IpAddress}") { UseShellExecute = true });
            }
            catch { }
        };
        menu.Items.Add(sshItem);

        if (!string.IsNullOrWhiteSpace(device.MacAddress))
        {
            menu.Items.Add(new Separator());
            var wolItem = new MenuItem { Header = Res("net_ctx_wol") };
            wolItem.Click += async (_, _) =>
            {
                await NetworkScannerService.SendWakeOnLanAsync(device.MacAddress);
                StatusText.Text = string.Format(Res("net_wol_sent"), device.HostName, device.MacAddress);
            };
            menu.Items.Add(wolItem);
        }

        menu.Items.Add(new Separator());

        var copyIpItem = new MenuItem { Header = Res("net_ctx_copy_ip") };
        copyIpItem.Click += (_, _) => Clipboard.SetText(device.IpAddress);
        menu.Items.Add(copyIpItem);

        if (!string.IsNullOrWhiteSpace(device.MacAddress))
        {
            var copyMacItem = new MenuItem { Header = Res("net_ctx_copy_mac") };
            copyMacItem.Click += (_, _) => Clipboard.SetText(device.MacAddress);
            menu.Items.Add(copyMacItem);
        }

        var favItem = new MenuItem { Header = Res("net_ctx_toggle_fav") };
        favItem.Click += (_, _) => ToggleDeviceFavorite(device);
        menu.Items.Add(favItem);

        menu.PlacementTarget = sender as UIElement;
        menu.IsOpen = true;
    }
	
	private void OnNetworkTreeSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is NetworkDeviceNode device)
        {
            PortTestIpBox.Text = device.IpAddress;
        }
        else if (e.NewValue is NetworkServiceNode svc)
        {
            NetworkDeviceNode? owner = _discoveredDevices.FirstOrDefault(d => d.Services.Contains(svc))
                                       ?? _favoriteDevices.FirstOrDefault(d => d.Services.Contains(svc));
            if (owner is not null)
                PortTestIpBox.Text = owner.IpAddress;
        }
    }

    private async void OnPortTestNumberBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await ExecuteSinglePortTestAsync();
        }
    }

    private async void OnTestSinglePortClick(object sender, RoutedEventArgs e) =>
        await ExecuteSinglePortTestAsync();

    private async Task ExecuteSinglePortTestAsync()
    {
        string targetIp = PortTestIpBox.Text.Trim();
        if (!System.Net.IPAddress.TryParse(targetIp, out _) ||
            !int.TryParse(PortTestNumberBox.Text.Trim(), out int port) ||
            port is < 1 or > 65535)
        {
            ShowPortResultBadge(Res("net_invalid_ip_or_port"), isSuccess: false);
            return;
        }

        TestSinglePortBtn.IsEnabled = false;
        ListOpenPortsBtn.IsEnabled = false;
        try
        {
            (bool isOpen, long ms, string serviceLabel) = await _netScanner.TestSinglePortAsync(targetIp, port);
            if (isOpen)
            {
                string svcName = NetworkScannerService.GetWellKnownPortName(port);
                string msg = string.Format(Res("net_port_open_result"), port, svcName, ms);
                ShowPortResultBadge(msg, isSuccess: true);
                StatusText.Text = $"{targetIp} — {msg}";

                NetworkDeviceNode? host = _discoveredDevices.FirstOrDefault(d =>
                    string.Equals(d.IpAddress, targetIp, StringComparison.OrdinalIgnoreCase));
                if (host is not null)
                {
                    if (!host.Services.Any(s => s.Port == port))
                    {
                        host.Services.Add(new NetworkServiceNode
                        {
                            Kind = port switch
                            {
                                80 or 8000 or 8080 or 5000 => NetworkServiceKind.Http,
                                443 or 8443 or 5001 => NetworkServiceKind.Https,
                                21 => NetworkServiceKind.Ftp,
                                3389 => NetworkServiceKind.Rdp,
                                22 => NetworkServiceKind.Ssh,
                                _ => NetworkServiceKind.TcpPort
                            },
                            Port = port,
                            TargetUriOrPath = port switch
                            {
                                80 => $"http://{targetIp}/",
                                443 => $"https://{targetIp}/",
                                8000 or 8080 or 5000 => $"http://{targetIp}:{port}/",
                                8443 or 5001 => $"https://{targetIp}:{port}/",
                                21 => $"ftp://{targetIp}/",
                                _ => targetIp
                            },
                            DisplayText = serviceLabel
                        });
                    }
                    host.IsExpanded = true;
                }
            }
            else
            {
                string msg = string.Format(Res("net_port_closed_result"), port);
                ShowPortResultBadge(msg, isSuccess: false);
                StatusText.Text = $"{targetIp} — {msg}";
            }
        }
        finally
        {
            TestSinglePortBtn.IsEnabled = true;
            ListOpenPortsBtn.IsEnabled = true;
        }
    }
	
	private readonly Dictionary<Type, Window> _openToolWindows = new();

    private void OpenToolWindow<T>(Func<T> factory, Action? onClosed = null) where T : Window
    {
        Type winType = typeof(T);

        if (_openToolWindows.TryGetValue(winType, out Window? existing))
        {
            if (existing.IsLoaded)
            {
                if (existing.WindowState == WindowState.Minimized)
                    existing.WindowState = WindowState.Normal;

                existing.Activate();
                existing.Focus();
                return;
            }

            _openToolWindows.Remove(winType);
        }

        T window = factory();
        // Ne pas définir window.Owner = this : permet à MainWindow de repasser devant
        window.ShowInTaskbar = true;
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        window.Closed += (_, _) =>
        {
            _openToolWindows.Remove(winType);
            onClosed?.Invoke();
        };

        _openToolWindows[winType] = window;
        window.Show();
    }

    private async void OnListOpenPortsClick(object sender, RoutedEventArgs e)
    {
        string targetIp = PortTestIpBox.Text.Trim();
        if (!System.Net.IPAddress.TryParse(targetIp, out _))
        {
            ShowPortResultBadge(Res("net_invalid_ip_or_port"), isSuccess: false);
            return;
        }

        ListOpenPortsBtn.IsEnabled = false;
        TestSinglePortBtn.IsEnabled = false;
        ActionProgress.IsIndeterminate = true;
        ActionProgress.Visibility = Visibility.Visible;
        StatusText.Text = string.Format(Res("net_scanning_ports_status"), targetIp);

        try
        {
            List<NetworkServiceNode> openPorts = await _netScanner.ScanCommonPortsAsync(targetIp);
            if (openPorts.Count == 0)
            {
                string emptyMsg = string.Format(Res("net_ports_none_found"), targetIp);
                ShowPortResultBadge(emptyMsg, isSuccess: false);
                StatusText.Text = emptyMsg;
                return;
            }

            string portsList = string.Join(", ", openPorts.Select(p => p.Port));
            string summary = string.Format(Res("net_ports_found_summary"), targetIp, openPorts.Count, portsList);
            ShowPortResultBadge(summary, isSuccess: true);
            StatusText.Text = summary;

            NetworkDeviceNode? host = _discoveredDevices.FirstOrDefault(d =>
                string.Equals(d.IpAddress, targetIp, StringComparison.OrdinalIgnoreCase));
            if (host is not null)
            {
                foreach (NetworkServiceNode svc in openPorts)
                {
                    if (!host.Services.Any(existing => existing.Port == svc.Port))
                        host.Services.Add(svc);
                }
                host.IsExpanded = true;
            }
        }
        finally
        {
            ListOpenPortsBtn.IsEnabled = true;
            TestSinglePortBtn.IsEnabled = true;
            ActionProgress.IsIndeterminate = false;
            GeneralProgressPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowPortResultBadge(string message, bool isSuccess)
    {
        PortTestResultBadge.Visibility = Visibility.Visible;
        PortTestResultBadge.Background = new SolidColorBrush(isSuccess
            ? Color.FromRgb(20, 83, 45)
            : Color.FromRgb(127, 29, 29));
        PortTestResultText.Foreground = Brushes.White;
        PortTestResultText.Text = message;
    }
	
	private void OnOpenDiskInfoClick(object sender, RoutedEventArgs e)
    {
        string? selectedRoot = (DiskDriveCombo.SelectedItem as DiskDriveOption)?.RootPath;
        var win = new DiskInfoWindow(selectedRoot)
        {
            Owner = this
        };
        win.ShowDialog();
    }

    private void OnOpenDiskBenchmarkClick(object sender, RoutedEventArgs e)
    {
        string? selectedRoot = (DiskDriveCombo.SelectedItem as DiskDriveOption)?.RootPath;
        var win = new DiskBenchmarkWindow(selectedRoot)
        {
            Owner = this
        };
        win.ShowDialog();
    }
	
	private void OnOpenDuplicateFinderClick(object sender, RoutedEventArgs e)
    {
        string? selectedRoot = (DiskDriveCombo.SelectedItem as DiskDriveOption)?.RootPath;
        OpenToolWindow(() => new DuplicateFinderWindow(selectedRoot));
    }

    private void OnOpenEmptyFoldersClick(object sender, RoutedEventArgs e)
    {
        string? selectedRoot = (DiskDriveCombo.SelectedItem as DiskDriveOption)?.RootPath;
        OpenToolWindow(() => new EmptyFoldersWindow(selectedRoot));
    }
	
	private void ShowToolsHub()
    {
        ApplicationsView.Visibility = Visibility.Collapsed;
        AdvancedView.Visibility = Visibility.Collapsed;
        DiskSpaceView.Visibility = Visibility.Collapsed;
        NetworkScanView.Visibility = Visibility.Collapsed;
        if (ScriptsView is not null)
            ScriptsView.Visibility = Visibility.Collapsed;
        ToolsView.Visibility = Visibility.Visible;
        CollapseToolSubViews();
        UpdateActionButtons();
    }

    private void OnNavToolsTileClick(object sender, RoutedEventArgs e)
    {
        if (NavToolsBtn.IsChecked == true && ToolsView.Visibility != Visibility.Visible)
            ShowToolsHub();
    }

    private void OnBackToToolsClick(object sender, RoutedEventArgs e) =>
        ShowToolsHub();

    private void OnOpenToolShortcutsClick(object sender, RoutedEventArgs e)
    {
        OpenToolSubView(ShortcutsView);
        _shortcutsService.RefreshDesktopStates();
        RebuildShortcutsList();
        UpdateActionButtons();
    }

    private void OnOpenToolDebloatClick(object sender, RoutedEventArgs e)
    {
        OpenToolSubView(DebloatView);
        RefreshDebloatLocalization();
        UpdateActionButtons();
    }

    private void OnOpenToolRenamerClick(object sender, RoutedEventArgs e) =>
        OpenToolWindow(() => new RenamerWindow());

    private void OnOpenToolCleanerClick(object sender, RoutedEventArgs e) =>
        OpenToolWindow(() => new CleanerWindow());

    private void OnOpenStartupManagerClick(object sender, RoutedEventArgs e) =>
        OpenToolWindow(() => new StartupManagerWindow());

    private void OnOpenKeysAndWifiClick(object sender, RoutedEventArgs e) =>
        OpenToolWindow(() => new KeysAndWifiWindow());

    private void OnOpenWindowsRepairClick(object sender, RoutedEventArgs e) =>
        OpenToolWindow(() => new WindowsRepairWindow());

    private void OnOpenFullUninstallerClick(object sender, RoutedEventArgs e) =>
        OpenToolWindow(() => new FullUninstallerWindow(), onClosed: () =>
        {
            if (_wingetAvailable)
                _ = ScanAppsAsync();
        });

    private void OnOpenHardwareMonitorClick(object sender, RoutedEventArgs e) =>
        OpenToolWindow(() => new HardwareMonitorWindow());

    private void OnOpenBatteryPowerClick(object sender, RoutedEventArgs e) =>
        OpenToolWindow(() => new BatteryPowerWindow());

    private void OnOpenReliabilityMonitorClick(object sender, RoutedEventArgs e) =>
        OpenToolWindow(() => new ReliabilityWindow());

    private void OnOpenServicesAndTasksClick(object sender, RoutedEventArgs e) =>
        OpenToolWindow(() => new ServicesAndTasksWindow());

    private void OnOpenDriversAndDevicesClick(object sender, RoutedEventArgs e) =>
        OpenToolWindow(() => new DriversAndDevicesWindow());

    private void OnOpenIpProfileSwitcherClick(object sender, RoutedEventArgs e) =>
        OpenToolWindow(() => new IpProfileSwitcherWindow());

	private OptimizationWindow? _optimizationWindow;

	private void OnOpenOptimizationClick(object sender, RoutedEventArgs e)
	{
		if (_optimizationWindow is null || !_optimizationWindow.IsLoaded)
		{
			_optimizationWindow = new OptimizationWindow { Owner = this };
			_optimizationWindow.Closed += (_, _) => _optimizationWindow = null;
			_optimizationWindow.Show();
			return;
		}

		if (_optimizationWindow.WindowState == WindowState.Minimized)
			_optimizationWindow.WindowState = WindowState.Normal;

		_optimizationWindow.Activate();
	}
	
	private void CollapseToolSubViews()
	{
		ShortcutsView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
		DebloatView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
		OptimizationView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
		PrintSpoolerView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
		FileUnlockerView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
		SecurityAuditView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
		LocalAccountsView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
		HardwareTestView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
		ProfileBackupView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
		HashVerifierView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
		PasswordGeneratorView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
		NetworkToolsView?.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
	}

	private void OpenToolSubView(FrameworkElement viewToShow)
    {
        ApplicationsView.Visibility = Visibility.Collapsed;
        DiskSpaceView.Visibility = Visibility.Collapsed;
        AdvancedView.Visibility = Visibility.Collapsed;
        NetworkScanView.Visibility = Visibility.Collapsed;
        if (ScriptsView is not null)
            ScriptsView.Visibility = Visibility.Collapsed;
        ToolsView.Visibility = Visibility.Collapsed;

        CollapseToolSubViews();
        viewToShow.Visibility = Visibility.Visible;

        AppsBottomActions.Visibility = Visibility.Collapsed;
        ShortcutsBottomActions.Visibility = Visibility.Collapsed;
        DebloatBottomActions.Visibility = Visibility.Collapsed;
        AdvancedBottomActions.Visibility = Visibility.Collapsed;
        ExportPs1Btn.Visibility = Visibility.Collapsed;
        CreateRestorePointCheckBox.Visibility = Visibility.Collapsed;
        CancelBatchBtn.Visibility = Visibility.Collapsed;
    }

	private void OnOpenToolOptimizationClick(object sender, RoutedEventArgs e) => OpenToolSubView(OptimizationView);
	private void OnOpenToolSpoolerClick(object sender, RoutedEventArgs e) => OpenToolSubView(PrintSpoolerView);
	private void OnOpenToolFileUnlockerClick(object sender, RoutedEventArgs e) => OpenToolSubView(FileUnlockerView);
	private void OnOpenToolSecurityAuditClick(object sender, RoutedEventArgs e) => OpenToolSubView(SecurityAuditView);
	private void OnOpenToolLocalAccountsClick(object sender, RoutedEventArgs e) => OpenToolSubView(LocalAccountsView);
	private void OnOpenToolHardwareTestClick(object sender, RoutedEventArgs e) => OpenToolSubView(HardwareTestView);
	private void OnOpenToolProfileBackupClick(object sender, RoutedEventArgs e) => OpenToolSubView(ProfileBackupView);
	private void OnOpenToolHashVerifierClick(object sender, RoutedEventArgs e) => OpenToolSubView(HashVerifierView);
	private void OnOpenToolPasswordGeneratorClick(object sender, RoutedEventArgs e) => OpenToolSubView(PasswordGeneratorView);
	private void OnOpenToolNetworkToolsClick(object sender, RoutedEventArgs e) => OpenToolSubView(NetworkToolsView);
}