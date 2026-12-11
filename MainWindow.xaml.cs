using System.ComponentModel;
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

    private bool IsShortcutsTabActive => NavShortcutsBtn?.IsChecked == true;

    public MainWindow()
    {
        InitializeComponent();
        UpdateThemeButtonVisual();
        UpdateAdminStatusVisual();
        UpdateLanguageButtonVisual();

        BindAppsFromConfig();
        BindShortcutsFromService();
        RefreshPresetsCombo();
        RebuildGroups();
        RebuildShortcutsList();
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
        if (!IsInitialized || ApplicationsView is null || ShortcutsView is null)
            return;

        bool showShortcuts = NavShortcutsBtn.IsChecked == true;
        ApplicationsView.Visibility = showShortcuts ? Visibility.Collapsed : Visibility.Visible;
        ShortcutsView.Visibility = showShortcuts ? Visibility.Visible : Visibility.Collapsed;

        AppsBottomActions.Visibility = showShortcuts ? Visibility.Collapsed : Visibility.Visible;
        ShortcutsBottomActions.Visibility = showShortcuts ? Visibility.Visible : Visibility.Collapsed;

        if (showShortcuts)
        {
            _shortcutsService.RefreshDesktopStates();
            RebuildShortcutsList();
        }

        UpdateActionButtons();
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
            ActionProgress.Visibility = Visibility.Collapsed;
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

    private void OnAdvancedMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        bool canRun = !_isBusy && _wingetAvailable;

        var allRuntimes = DotNetRuntimes
            .Concat(VcppRuntimes)
            .Concat(SystemRedistRuntimes)
            .Concat(JavaRuntimes)
            .ToList();

        var installEverythingItem = new MenuItem
        {
            Header = string.Format(Res("advanced_install_all"), allRuntimes.Count),
            FontWeight = FontWeights.Bold,
            IsEnabled = canRun
        };
        installEverythingItem.Click += async (_, _) => await InstallRuntimePackagesAsync(allRuntimes);
        menu.Items.Add(installEverythingItem);
        menu.Items.Add(new Separator());

        MenuItem BuildRuntimeSubmenu(string headerKey, IReadOnlyList<RuntimePackageItem> packages)
        {
            var parent = new MenuItem
            {
                Header = Res(headerKey),
                IsEnabled = canRun
            };

            string packFmt = Res("advanced_install_pack");
            var installAllItem = new MenuItem
            {
                Header = string.Format(packFmt, packages.Count),
                FontWeight = FontWeights.SemiBold
            };
            installAllItem.Click += async (_, _) => await InstallRuntimePackagesAsync(packages);
            parent.Items.Add(installAllItem);
            parent.Items.Add(new Separator());

            foreach (RuntimePackageItem pkg in packages)
            {
                var item = new MenuItem
                {
                    Header = pkg.Name,
                    ToolTip = pkg.WingetId
                };
                RuntimePackageItem captured = pkg;
                item.Click += async (_, _) => await InstallRuntimePackagesAsync(new[] { captured });
                parent.Items.Add(item);
            }

            return parent;
        }

        menu.Items.Add(BuildRuntimeSubmenu("advanced_group_dotnet", DotNetRuntimes));
        menu.Items.Add(BuildRuntimeSubmenu("advanced_group_vcpp", VcppRuntimes));
        menu.Items.Add(BuildRuntimeSubmenu("advanced_group_redist", SystemRedistRuntimes));
        menu.Items.Add(BuildRuntimeSubmenu("advanced_group_java", JavaRuntimes));

        AdvancedBtn.ContextMenu = menu;
        menu.PlacementTarget = AdvancedBtn;
        menu.IsOpen = true;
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

        if (IsShortcutsTabActive)
        {
            int selectedShortcuts = _allShortcuts.Count(s => s.IsChecked);
            SelectionCountText.Text = string.Format(
                Res("shortcuts_selection_count"),
                selectedShortcuts,
                _allShortcuts.Count);

            if (AddShortcutsBtn is not null)
                AddShortcutsBtn.IsEnabled = !_isBusy && selectedShortcuts > 0;
            return;
        }

        List<AppEntry> checkedApps = _allApps.Where(a => a.IsChecked).ToList();
        long totalBytes = checkedApps.Where(a => a.SizeBytes is > 0).Sum(a => a.SizeBytes!.Value);
        bool isFr = string.Equals(App.Language.CurrentLanguage, "fr", StringComparison.OrdinalIgnoreCase);

        string baseCount = string.Format(Res("status_selection_count"), checkedApps.Count, _allApps.Count);
        if (checkedApps.Count > 0 && totalBytes > 0)
        {
            string sizeSuffixFmt = TryFindResource("main_selection_size_suffix") as string ?? " — {0} required";
            SelectionCountText.Text = baseCount + string.Format(sizeSuffixFmt, AppSizeService.FormatSize(totalBytes, isFr));
        }
        else
        {
            SelectionCountText.Text = baseCount;
        }

        if (ExportPs1Btn is not null)
            ExportPs1Btn.IsEnabled = !_isBusy && checkedApps.Count > 0;

        DownloadBtn.IsEnabled = !_isBusy && _wingetAvailable && checkedApps.Count > 0;
        UninstallBtn.IsEnabled = !_isBusy && _wingetAvailable &&
            checkedApps.Any(a => a.Status is WingetStatus.UpToDate or WingetStatus.UpdateAvailable);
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

    private async void OnContextUninstallAppClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || !_wingetAvailable)
            return;

        if (sender is not MenuItem { DataContext: AppEntry app })
            return;

        string confirm = string.Format(Res("confirm_uninstall"), 1);
        if (MessageBox.Show(this, confirm, Res("uninstall_btn"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await RunBatchAsync(new List<AppEntry> { app }, uninstall: true, silent: true, showSummaryDialog: true);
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

    private async void OnUninstallClick(object sender, RoutedEventArgs e)
    {
        List<AppEntry> targets = _allApps
            .Where(a => a.IsChecked && a.Status is WingetStatus.UpToDate or WingetStatus.UpdateAvailable)
            .ToList();

        if (targets.Count == 0 || _isBusy)
            return;

        string confirm = string.Format(Res("confirm_uninstall"), targets.Count);
        if (MessageBox.Show(this, confirm, Res("uninstall_btn"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await RunBatchAsync(targets, uninstall: true, silent: true, showSummaryDialog: true);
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

        ActionProgress.Minimum = 0;
        ActionProgress.Maximum = targets.Count;
        ActionProgress.Value = 0;
        ActionProgress.Visibility = Visibility.Visible;
        LiveLogDrawer.Visibility = Visibility.Visible;
        LiveLogIndicator.Visibility = Visibility.Visible;

        var summary = new BatchSummary();

        void OnOutputLine(string line) =>
            Dispatcher.InvokeAsync(() => AppendLiveLog(line));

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

                StatusText.Text = string.Format(Res(statusKey), app.Name);
                app.Status = WingetStatus.Working;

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
                    }
                    else if (result.Skipped)
                    {
                        summary.Skipped.Add(app.Name);
                        app.IsChecked = false;
                    }
                    else
                    {
                        summary.Failed.Add(app.Name);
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

                ActionProgress.Value++;
            }
        }
        finally
        {
            bool wasCancelled = ct.IsCancellationRequested;
            _batchCts.Dispose();
            _batchCts = null;

            _isBusy = false;
            CancelBatchBtn.Visibility = Visibility.Collapsed;
            ActionProgress.Visibility = Visibility.Collapsed;
            LiveLogIndicator.Visibility = Visibility.Collapsed;

            await ScanAppsAsync();
            _ = LoadSizesAsync();
            UpdateActionButtons();

            if (wasCancelled)
            {
                StatusText.Text = Res("status_cancelled");
            }
            else
            {
                int okCount = summary.Installed.Count + summary.Updated.Count + summary.Uninstalled.Count;
                StatusText.Text = string.Format(
                    Res("summary_status_line"),
                    okCount,
                    summary.Skipped.Count,
                    summary.Failed.Count);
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

    private void OnUpdateBadgeClick(object sender, RoutedEventArgs e) =>
        OnAboutClick(sender, e);

    private void OnExportPs1Click(object sender, RoutedEventArgs e)
    {
        var selectedApps = _allApps.Where(a => a.IsChecked).ToList();
        if (selectedApps.Count == 0)
            return;

        string profileName = ((PresetCombo.SelectedItem as AppPreset)?.Name ?? "Nunute")
            .Replace(" ", "_");

        var dialog = new SaveFileDialog
        {
            Title = TryFindResource("main_export_ps1_title") as string ?? "Export PowerShell script",
            Filter = "Script PowerShell (*.ps1)|*.ps1",
            FileName = $"Install-{profileName}-{DateTime.Now:yyyyMMdd}.ps1"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        string scriptContent = BuildDeploymentPowerShellScript(selectedApps);
        File.WriteAllText(dialog.FileName, scriptContent, new UTF8Encoding(true));

        string doneFmt = TryFindResource("main_export_ps1_done") as string ?? "PowerShell script exported: {0}";
        StatusText.Text = string.Format(doneFmt, Path.GetFileName(dialog.FileName));
    }

    private static string BuildDeploymentPowerShellScript(IReadOnlyList<AppEntry> apps)
    {
        static string EscapePs(string s) => s.Replace("'", "''");

        var sb = new StringBuilder();
        sb.AppendLine("#Requires -Version 5.1");
        sb.AppendLine($"# Script de déploiement WinGet généré par Nunute le {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"# Nombre d'applications : {apps.Count}");
        sb.AppendLine("param(");
        sb.AppendLine("    [switch]$Interactive");
        sb.AppendLine(")");
        sb.AppendLine();
        sb.AppendLine("$ErrorActionPreference = 'Continue'");
        sb.AppendLine("$ProgressPreference = 'SilentlyContinue'");
        sb.AppendLine();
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
        sb.AppendLine("        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12");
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
        sb.AppendLine("if (-not (Install-WinGetIfMissing)) {");
        sb.AppendLine("    Write-Host 'Impossible d''installer ou de détecter WinGet sur ce poste.' -ForegroundColor Red");
        sb.AppendLine("    exit 1");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("$packages = @(");

        foreach (AppEntry app in apps)
        {
            sb.AppendLine($"    @{{ Name = '{EscapePs(app.Name)}'; Id = '{EscapePs(app.WingetId)}'; Scope = '{EscapePs(app.Scope)}'; Override = '{EscapePs(app.OverrideArgs)}' }}");
        }

        sb.AppendLine(")");
        sb.AppendLine();
        sb.AppendLine("$ok = 0; $ko = 0");
        sb.AppendLine("foreach ($pkg in $packages) {");
        sb.AppendLine("    Write-Host \"=== Installation de $($pkg.Name) ($($pkg.Id)) ===\" -ForegroundColor Cyan");
        sb.AppendLine("    $wingetArgs = @('install', '--id', $pkg.Id, '-e', '--accept-package-agreements', '--accept-source-agreements')");
        sb.AppendLine("    if (-not $Interactive) { $wingetArgs += '--silent' }");
        sb.AppendLine("    if (-not [string]::IsNullOrWhiteSpace($pkg.Scope)) { $wingetArgs += @('--scope', $pkg.Scope) }");
        sb.AppendLine("    if (-not [string]::IsNullOrWhiteSpace($pkg.Override)) { $wingetArgs += @('--override', $pkg.Override) }");
        sb.AppendLine("    & winget @wingetArgs");
        sb.AppendLine("    if ($LASTEXITCODE -eq 0 -or $LASTEXITCODE -eq -1978335189 -or $LASTEXITCODE -eq -1978335135) {");
        sb.AppendLine("        $ok++");
        sb.AppendLine("    } else {");
        sb.AppendLine("        Write-Host \"Échec pour $($pkg.Name) (code $LASTEXITCODE)\" -ForegroundColor Yellow");
        sb.AppendLine("        $ko++");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();
        sb.AppendLine("Write-Host \"Terminé : $ok réussie(s), $ko en échec.\" -ForegroundColor Green");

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
                UpdateActionButtons();
            };

            menu.Items.Add(item);
        }

        LangBtn.ContextMenu = menu;
        menu.PlacementTarget = LangBtn;
        menu.IsOpen = true;
    }
}