using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Nunute.Controls;
using Nunute.Services;

namespace Nunute;

public partial class QuickOverlayWindow : Window
{
    private static readonly SolidColorBrush ActiveAccentBg = new((Color)ColorConverter.ConvertFromString("#0284C7"));
    private static readonly SolidColorBrush ActiveAccentBorder = new((Color)ColorConverter.ConvertFromString("#0369A1"));
    private static readonly SolidColorBrush DiskDotBrush = new((Color)ColorConverter.ConvertFromString("#EAB308"));
    private static readonly SolidColorBrush CompactDiskLabelBrush = new((Color)ColorConverter.ConvertFromString("#FEF9C3"));
    private static readonly Color DiskLineColor = (Color)ColorConverter.ConvertFromString("#EAB308");

    private static readonly Geometry CollapseIconGeometry = Geometry.Parse("M19,13H5V11H19V13Z");
    private static readonly Geometry ExpandIconGeometry = Geometry.Parse("M19,13H13V19H11V13H5V11H11V5H13V11H19V13Z");

    private static readonly double[] OpacityLevels = [1.0, 0.85, 0.70, 0.55, 0.40];
    private const string HiddenDisksFileName = "nunute-overlay-hidden-disks.json";

    private int _opacityIndex = 0;
    private bool _isCompactMode = false;
    private bool _isRestoringState = true;
    private bool _isChromeVisible = true;
    private List<OverlayComponentConfig> _componentConfigs = OverlaySettingsService.CreateDefaultComponents();
    private readonly HashSet<int> _hiddenDiskIndices = new();

    private readonly DispatcherTimer _chromeAutoHideTimer = new()
    {
        Interval = TimeSpan.FromSeconds(3)
    };

    private sealed class DiskRowUi
    {
        public Border FullBorder { get; init; } = null!;
        public TextBlock FullTitleText { get; init; } = null!;
        public TextBlock FullValueText { get; init; } = null!;
        public SparklineControl FullGraph { get; init; } = null!;

        public Border CompactSquareBorder { get; init; } = null!;
        public TextBlock CompactTitleText { get; init; } = null!;
        public TextBlock CompactPercentText { get; init; } = null!;
        public SparklineControl CompactGraph { get; init; } = null!;
    }

    private readonly Dictionary<int, DiskRowUi> _diskRows = new();
    private readonly OverlayTelemetryService _telemetry = new();
    private readonly CancellationTokenSource _cts = new();

    public QuickOverlayWindow()
    {
        InitializeComponent();
        _chromeAutoHideTimer.Tick += OnChromeAutoHideTick;

        RestoreSavedState();
        _isRestoringState = false;

        OverlaySettingsService.SettingsChanged += OnExternalOverlaySettingsChanged;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                SetChromeVisible(true);
                RestartAutoHideTimerIfNeeded();
            }
            else
            {
                _chromeAutoHideTimer.Stop();
            }
        };

        Activated += (_, _) => ApplyOpacityLevel(OpacityLevels[_opacityIndex]);
        Loaded += (_, _) =>
        {
            _ = PollTelemetryLoopAsync(_cts.Token);
            RestartAutoHideTimerIfNeeded();
        };
        Closing += (_, _) => SaveCurrentState();
        Closed += (_, _) =>
        {
            OverlaySettingsService.SettingsChanged -= OnExternalOverlaySettingsChanged;
            _chromeAutoHideTimer.Stop();
            _cts.Cancel();
            _cts.Dispose();
            _telemetry.Dispose();
        };
    }

    private void OnExternalOverlaySettingsChanged(OverlaySettings updated)
    {
        Dispatcher.Invoke(() =>
        {
            _componentConfigs = updated.Components
                .Select(c => new OverlayComponentConfig { Key = c.Key, IsEnabled = c.IsEnabled })
                .ToList();
            ApplyComponentLayout();
            ApplyDiskVisibilityImmediate();
            UpdateTilesFilterButtonVisual();
        });
    }

    #region Ordre et visibilité des composants

    private bool IsDiskSectionEnabled() =>
        _componentConfigs.FirstOrDefault(c =>
            string.Equals(c.Key, OverlaySettingsService.KeyDisks, StringComparison.OrdinalIgnoreCase))?.IsEnabled ?? true;

    private static string GetOverlayComponentLabel(string key) => key switch
    {
        OverlaySettingsService.KeyCpu => "CPU",
        OverlaySettingsService.KeyRam => "RAM",
        OverlaySettingsService.KeyGpu => "GPU",
        OverlaySettingsService.KeyFps => "FPS",
        OverlaySettingsService.KeyNet => "Réseau (ETH / Wi-Fi)",
        OverlaySettingsService.KeyDisks => "Disques (D0–D3)",
        _ => key
    };

    private void ApplyComponentLayout()
    {
        var fullElements = new Dictionary<string, FrameworkElement>(StringComparer.OrdinalIgnoreCase)
        {
            [OverlaySettingsService.KeyCpu] = FullCpuBlock,
            [OverlaySettingsService.KeyRam] = FullRamBlock,
            [OverlaySettingsService.KeyGpu] = FullGpuBlock,
            [OverlaySettingsService.KeyFps] = FullFpsBlock,
            [OverlaySettingsService.KeyNet] = FullNetBlock,
            [OverlaySettingsService.KeyDisks] = DisksContainerPanel
        };

        var compactElements = new Dictionary<string, FrameworkElement>(StringComparer.OrdinalIgnoreCase)
        {
            [OverlaySettingsService.KeyCpu] = CompactCpuCard,
            [OverlaySettingsService.KeyRam] = CompactRamCard,
            [OverlaySettingsService.KeyGpu] = CompactGpuCard,
            [OverlaySettingsService.KeyFps] = CompactFpsCard,
            [OverlaySettingsService.KeyNet] = CompactNetCard,
            [OverlaySettingsService.KeyDisks] = CompactDisksContainerPanel
        };

        FullTelemetryPanel.Children.Clear();
        CompactTelemetryPanel.Children.Clear();

        var visibleFull = new List<FrameworkElement>();
        var visibleCompact = new List<FrameworkElement>();

        foreach (OverlayComponentConfig cfg in _componentConfigs)
        {
            if (fullElements.TryGetValue(cfg.Key, out FrameworkElement? fullEl))
            {
                fullEl.Visibility = cfg.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
                FullTelemetryPanel.Children.Add(fullEl);
                if (cfg.IsEnabled)
                    visibleFull.Add(fullEl);
            }

            if (compactElements.TryGetValue(cfg.Key, out FrameworkElement? compactEl))
            {
                compactEl.Visibility = cfg.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
                CompactTelemetryPanel.Children.Add(compactEl);
                if (cfg.IsEnabled)
                    visibleCompact.Add(compactEl);
            }
        }

        // Ajuste les marges pour qu'il n'y ait aucun espace vide après le dernier élément visible
        for (int i = 0; i < visibleFull.Count; i++)
        {
            visibleFull[i].Margin = i < visibleFull.Count - 1
                ? new Thickness(0, 0, 0, 6)
                : new Thickness(0);
        }

        for (int i = 0; i < visibleCompact.Count; i++)
        {
            bool isLast = i == visibleCompact.Count - 1;
            if (visibleCompact[i] == CompactDisksContainerPanel)
            {
                CompactDisksContainerPanel.Margin = new Thickness(0);
                UpdateDisksMargins(isDiskSectionLast: isLast);
            }
            else
            {
                visibleCompact[i].Margin = isLast
                    ? new Thickness(0)
                    : new Thickness(0, 0, 5, 0);
            }
        }
    }

    private void UpdateDisksMargins(bool isDiskSectionLast)
    {
        var visibleBorders = CompactDisksContainerPanel.Children
            .OfType<Border>()
            .Where(b => b.Visibility == Visibility.Visible)
            .ToList();

        for (int i = 0; i < visibleBorders.Count; i++)
        {
            bool isVeryLast = isDiskSectionLast && i == visibleBorders.Count - 1;
            visibleBorders[i].Margin = isVeryLast ? new Thickness(0) : new Thickness(0, 0, 5, 0);
        }
    }

    private void ApplyDiskVisibilityImmediate()
    {
        bool diskSectionEnabled = IsDiskSectionEnabled();

        foreach (KeyValuePair<int, DiskRowUi> kvp in _diskRows)
        {
            bool visible = diskSectionEnabled && !_hiddenDiskIndices.Contains(kvp.Key);
            Visibility vis = visible ? Visibility.Visible : Visibility.Collapsed;
            kvp.Value.FullBorder.Visibility = vis;
            kvp.Value.CompactSquareBorder.Visibility = vis;
        }

        var visibleCompact = CompactTelemetryPanel.Children
            .OfType<FrameworkElement>()
            .Where(el => el.Visibility == Visibility.Visible)
            .ToList();
        bool isDiskSectionLast = visibleCompact.Count > 0 && visibleCompact[^1] == CompactDisksContainerPanel;
        UpdateDisksMargins(isDiskSectionLast);
    }

    #endregion

    #region Filtre rapide des carrés et disques individuels

    private Button? TryGetTilesFilterButton() =>
        FindName("TilesFilterBtn") as Button
        ?? FindName("OverlayTilesFilterBtn") as Button;

    private bool IsAnyHeaderMenuOpen() =>
        OpacityBtn.ContextMenu?.IsOpen == true ||
        TryGetTilesFilterButton()?.ContextMenu?.IsOpen == true;

    private void OnOverlayTilesFilterClick(object sender, RoutedEventArgs e) =>
        OnTilesFilterClick(sender, e);

    private void OnTilesFilterClick(object sender, RoutedEventArgs e)
    {
        Button? btn = sender as Button ?? TryGetTilesFilterButton();
        if (btn is null)
            return;

        _chromeAutoHideTimer.Stop();

        var menu = new ContextMenu
        {
            PlacementTarget = btn,
            Placement = PlacementMode.Bottom
        };

        menu.Closed += (_, _) =>
        {
            if (!MainCardBorder.IsMouseOver)
                RestartAutoHideTimerIfNeeded();
        };

        foreach (OverlayComponentConfig cfg in _componentConfigs)
        {
            var item = new MenuItem
            {
                Header = GetOverlayComponentLabel(cfg.Key),
                IsCheckable = true,
                IsChecked = cfg.IsEnabled,
                StaysOpenOnClick = true
            };

            item.Click += (_, _) =>
            {
                cfg.IsEnabled = item.IsChecked;
                ApplyComponentLayout();
                ApplyDiskVisibilityImmediate();
                PersistComponentConfigs();
                UpdateTilesFilterButtonVisual();
            };

            menu.Items.Add(item);
        }

        menu.Items.Add(new Separator());

        var diskIndices = _diskRows.Keys
            .Union(Enumerable.Range(0, 4))
            .Distinct()
            .OrderBy(i => i)
            .ToList();

        foreach (int diskIndex in diskIndices)
        {
            string label = _diskRows.TryGetValue(diskIndex, out DiskRowUi? row)
                ? $"D{diskIndex} — {row.FullTitleText.Text}"
                : $"Disque D{diskIndex}";

            var diskItem = new MenuItem
            {
                Header = label,
                IsCheckable = true,
                IsChecked = !_hiddenDiskIndices.Contains(diskIndex),
                StaysOpenOnClick = true
            };

            diskItem.Click += (_, _) =>
            {
                if (diskItem.IsChecked)
                    _hiddenDiskIndices.Remove(diskIndex);
                else
                    _hiddenDiskIndices.Add(diskIndex);

                SaveHiddenDisks();
                ApplyDiskVisibilityImmediate();
                UpdateTilesFilterButtonVisual();
            };

            menu.Items.Add(diskItem);
        }

        menu.Items.Add(new Separator());

        var hideDisksItem = new MenuItem { Header = "Masquer les disques" };
        hideDisksItem.Click += (_, _) =>
        {
            SetComponentEnabled(OverlaySettingsService.KeyDisks, false);
            menu.IsOpen = false;
        };
        menu.Items.Add(hideDisksItem);

        var showAllItem = new MenuItem { Header = "Tout afficher" };
        showAllItem.Click += (_, _) =>
        {
            foreach (OverlayComponentConfig cfg in _componentConfigs)
                cfg.IsEnabled = true;

            _hiddenDiskIndices.Clear();
            SaveHiddenDisks();
            ApplyComponentLayout();
            ApplyDiskVisibilityImmediate();
            PersistComponentConfigs();
            UpdateTilesFilterButtonVisual();
            menu.IsOpen = false;
        };
        menu.Items.Add(showAllItem);

        btn.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void SetComponentEnabled(string key, bool enabled)
    {
        OverlayComponentConfig? cfg = _componentConfigs.FirstOrDefault(
            c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));
        if (cfg is null)
            return;

        cfg.IsEnabled = enabled;
        ApplyComponentLayout();
        ApplyDiskVisibilityImmediate();
        PersistComponentConfigs();
        UpdateTilesFilterButtonVisual();
    }

    private void PersistComponentConfigs()
    {
        if (_isRestoringState)
            return;

        OverlaySettings state = OverlaySettingsService.Load();
        state.Components = _componentConfigs
            .Select(c => new OverlayComponentConfig { Key = c.Key, IsEnabled = c.IsEnabled })
            .ToList();
        OverlaySettingsService.Save(state, notifyListeners: true);
    }

    private void UpdateTilesFilterButtonVisual()
    {
        Button? filterBtn = TryGetTilesFilterButton();
        if (filterBtn is null)
            return;

        bool hasHidden = _componentConfigs.Any(c => !c.IsEnabled) || _hiddenDiskIndices.Count > 0;
        if (hasHidden)
        {
            filterBtn.Background = ActiveAccentBg;
            filterBtn.BorderBrush = ActiveAccentBorder;
            filterBtn.Foreground = Brushes.White;
            filterBtn.ToolTip = "Certains carrés sont masqués (cliquer pour choisir)";
        }
        else
        {
            filterBtn.SetResourceReference(BackgroundProperty, "ControlBgBrush");
            filterBtn.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
            filterBtn.SetResourceReference(ForegroundProperty, "SecondaryTextBrush");
            filterBtn.ToolTip = "Afficher ou masquer les carrés";
        }
    }

    private static string GetHiddenDisksPath() =>
        System.IO.Path.Combine(AppContext.BaseDirectory, HiddenDisksFileName);

    private void LoadHiddenDisks()
    {
        _hiddenDiskIndices.Clear();
        try
        {
            string path = GetHiddenDisksPath();
            if (!File.Exists(path))
                return;

            int[]? indices = JsonSerializer.Deserialize<int[]>(File.ReadAllText(path));
            if (indices is null)
                return;

            foreach (int idx in indices)
                _hiddenDiskIndices.Add(idx);
        }
        catch
        {
            // Ignoré si le fichier est absent ou illisible
        }
    }

    private void SaveHiddenDisks()
    {
        try
        {
            string json = JsonSerializer.Serialize(_hiddenDiskIndices.OrderBy(i => i).ToArray());
            File.WriteAllText(GetHiddenDisksPath(), json);
        }
        catch
        {
            // Ignoré
        }
    }

    #endregion

    #region Masquage automatique de l'interface après 3 secondes

    private void OnChromeAutoHideTick(object? sender, EventArgs e)
    {
        _chromeAutoHideTimer.Stop();

        if (MainCardBorder.IsMouseOver ||
            IsAnyHeaderMenuOpen() ||
            Mouse.LeftButton == MouseButtonState.Pressed)
        {
            return;
        }

        SetChromeVisible(false);
    }

    private void OnOverlayMouseEnter(object sender, MouseEventArgs e)
    {
        _chromeAutoHideTimer.Stop();
        SetChromeVisible(true);
    }

    private void OnOverlayMouseLeave(object sender, MouseEventArgs e)
    {
        if (IsAnyHeaderMenuOpen())
            return;

        RestartAutoHideTimerIfNeeded();
    }

    private void OnOpacityMenuClosed(object sender, RoutedEventArgs e)
    {
        if (!MainCardBorder.IsMouseOver)
            RestartAutoHideTimerIfNeeded();
    }

    private void RestartAutoHideTimerIfNeeded()
    {
        _chromeAutoHideTimer.Stop();
        if (!MainCardBorder.IsMouseOver && !IsAnyHeaderMenuOpen())
            _chromeAutoHideTimer.Start();
    }

    private void SetChromeVisible(bool visible)
    {
        if (_isChromeVisible == visible)
            return;

        _isChromeVisible = visible;

        if (visible)
        {
            HeaderBar.Visibility = Visibility.Visible;
            MainCardBorder.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
            ApplyOpacityLevel(OpacityLevels[_opacityIndex]);
        }
        else
        {
            HeaderBar.Visibility = Visibility.Hidden;
            MainCardBorder.Background = Brushes.Transparent;
            MainCardBorder.BorderBrush = Brushes.Transparent;
            MainCardShadow.Opacity = 0;
        }
    }

    #endregion

    #region Persistance automatique (Position, Opacité, Mode réduit, Épinglage)

    private void RestoreSavedState()
    {
        OverlaySettings state = OverlaySettingsService.Load();

        _componentConfigs = state.Components;
        LoadHiddenDisks();
        ApplyComponentLayout();
        UpdateTilesFilterButtonVisual();

        _opacityIndex = Math.Clamp(state.OpacityIndex, 0, OpacityLevels.Length - 1);
        ApplyOpacityLevel(OpacityLevels[_opacityIndex]);

        Topmost = state.Topmost;
        UpdatePinButtonVisual();

        ApplyCompactMode(state.IsCompactMode);

        if (state.Left.HasValue && state.Top.HasValue &&
            !double.IsNaN(state.Left.Value) && !double.IsNaN(state.Top.Value))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            (double clampedLeft, double clampedTop) = ClampToVirtualScreen(state.Left.Value, state.Top.Value);
            Left = clampedLeft;
            Top = clampedTop;
        }
    }

    private static (double Left, double Top) ClampToVirtualScreen(double left, double top)
    {
        double vLeft = SystemParameters.VirtualScreenLeft;
        double vTop = SystemParameters.VirtualScreenTop;
        double vRight = vLeft + SystemParameters.VirtualScreenWidth;
        double vBottom = vTop + SystemParameters.VirtualScreenHeight;

        double safeLeft = Math.Clamp(left, vLeft - 20, Math.Max(vLeft, vRight - 80));
        double safeTop = Math.Clamp(top, vTop, Math.Max(vTop, vBottom - 40));
        return (safeLeft, safeTop);
    }

    private void SaveCurrentState()
    {
        if (_isRestoringState)
            return;

        OverlaySettings state = OverlaySettingsService.Load();
        state.Left = Left;
        state.Top = Top;
        state.OpacityIndex = _opacityIndex;
        state.IsCompactMode = _isCompactMode;
        state.Topmost = Topmost;
        OverlaySettingsService.Save(state, notifyListeners: false);
    }

    #endregion

    private async Task PollTelemetryLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!IsVisible)
            {
                await Task.Delay(400, ct);
                continue;
            }

            try
            {
                OverlayTelemetrySnapshot snap = await Task.Run(() => _telemetry.Collect(), ct);
                if (ct.IsCancellationRequested)
                    break;

                UpdateUi(snap);
                await Task.Delay(1000, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(1500, ct);
            }
        }
    }

    private void UpdateUi(OverlayTelemetrySnapshot s)
    {
        // 1. CPU
        string cpuText = $"{s.CpuPercent:F0} %  •  {FormatTemp(s.CpuTempC)}";
        CpuValueText.Text = cpuText;
        CpuGraph.AddSample(s.CpuPercent);

        CompactCpuCard.ToolTip = $"CPU : {cpuText}";
        CompactCpuPercentText.Text = $"{s.CpuPercent:F0}%";
        CompactCpuGraph.AddSample(s.CpuPercent);

        // 2. RAM
        string ramText = $"{s.RamUsedGb:F1} / {s.RamTotalGb:F0} Go ({s.RamPercent:F0} %)  •  {FormatTemp(s.RamTempC)}";
        RamValueText.Text = ramText;
        RamGraph.AddSample(s.RamPercent);

        CompactRamCard.ToolTip = $"RAM : {ramText}";
        CompactRamPercentText.Text = $"{s.RamPercent:F0}%";
        CompactRamGraph.AddSample(s.RamPercent);

        // 3. GPU
        string gpuText = $"{s.GpuPercent:F0} %  •  {FormatTemp(s.GpuTempC)}";
        GpuValueText.Text = gpuText;
        GpuGraph.AddSample(s.GpuPercent);

        CompactGpuCard.ToolTip = $"GPU : {gpuText}";
        CompactGpuPercentText.Text = $"{s.GpuPercent:F0}%";
        CompactGpuGraph.AddSample(s.GpuPercent);

        // 4. FPS
        string fpsText = $"{s.Fps:F0} FPS";
        FpsValueText.Text = fpsText;
        FpsGraph.AddSample(s.Fps);

        CompactFpsCard.ToolTip = $"Affichage : {fpsText}";
        CompactFpsValueText.Text = $"{s.Fps:F0}";
        CompactFpsGraph.AddSample(s.Fps);

        // 5. Réseau (Ethernet / Wi-Fi)
        string netText = $"↓ {FormatSpeed(s.NetDownloadKBps)}   ↑ {FormatSpeed(s.NetUploadKBps)}";
        NetLabelText.Text = s.NetAdapterLabel;
        NetValueText.Text = netText;
        NetGraph.AddSample(s.NetDownloadKBps, s.NetUploadKBps);

        double totalNetKBps = s.NetDownloadKBps + s.NetUploadKBps;
        CompactNetCard.ToolTip = $"{s.NetAdapterLabel} : {netText}";
        CompactNetLabelText.Text = s.NetAdapterLabel == "Wi-Fi" ? "WIFI" : "ETH";
        CompactNetValueText.Text = FormatCompactSpeed(totalNetKBps);
        CompactNetGraph.AddSample(s.NetDownloadKBps, s.NetUploadKBps);

        // 6. Disques physiques
        SyncDiskRows(s.Disks);
    }

    private void SyncDiskRows(List<DiskTelemetryItem> disks)
    {
        var activeIds = disks.Select(d => d.Index).ToHashSet();

        foreach (int oldId in _diskRows.Keys.Where(id => !activeIds.Contains(id)).ToList())
        {
            DisksContainerPanel.Children.Remove(_diskRows[oldId].FullBorder);
            CompactDisksContainerPanel.Children.Remove(_diskRows[oldId].CompactSquareBorder);
            _diskRows.Remove(oldId);
        }

        bool diskSectionEnabled = IsDiskSectionEnabled();
        var visibleDiskItems = disks
            .Where(d => diskSectionEnabled && !_hiddenDiskIndices.Contains(d.Index))
            .ToList();

        var visibleCompact = CompactTelemetryPanel.Children
            .OfType<FrameworkElement>()
            .Where(el => el.Visibility == Visibility.Visible)
            .ToList();
        bool isDiskSectionLast = visibleCompact.Count > 0 && visibleCompact[^1] == CompactDisksContainerPanel;

        for (int i = 0; i < disks.Count; i++)
        {
            DiskTelemetryItem disk = disks[i];
            if (!_diskRows.TryGetValue(disk.Index, out DiskRowUi? row))
            {
                row = CreateDiskRowUi();
                _diskRows[disk.Index] = row;
                DisksContainerPanel.Children.Add(row.FullBorder);
                CompactDisksContainerPanel.Children.Add(row.CompactSquareBorder);
            }

            bool showRow = diskSectionEnabled && !_hiddenDiskIndices.Contains(disk.Index);
            Visibility rowVis = showRow ? Visibility.Visible : Visibility.Collapsed;
            row.FullBorder.Visibility = rowVis;
            row.CompactSquareBorder.Visibility = rowVis;

            int visibleIdx = visibleDiskItems.FindIndex(d => d.Index == disk.Index);
            if (visibleIdx >= 0)
            {
                row.FullBorder.Margin = visibleIdx < visibleDiskItems.Count - 1
                    ? new Thickness(0, 0, 0, 6)
                    : new Thickness(0);

                bool isVeryLast = isDiskSectionLast && visibleIdx == visibleDiskItems.Count - 1;
                row.CompactSquareBorder.Margin = isVeryLast
                    ? new Thickness(0)
                    : new Thickness(0, 0, 5, 0);
            }

            string diskValText = $"{disk.ActivityPercent:F0} %  •  {FormatTemp(disk.TempC)}";

            row.FullTitleText.Text = disk.DisplayName;
            row.FullTitleText.ToolTip = disk.DisplayName;
            row.FullValueText.Text = diskValText;
            row.FullGraph.AddSample(disk.ActivityPercent);

            row.CompactSquareBorder.ToolTip = $"{disk.DisplayName} : {diskValText}";
            row.CompactTitleText.Text = $"D{disk.Index}";
            row.CompactPercentText.Text = $"{disk.ActivityPercent:F0}%";
            row.CompactGraph.AddSample(disk.ActivityPercent);
        }
    }

    private DiskRowUi CreateDiskRowUi()
    {
        var valueText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        valueText.SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
        DockPanel.SetDock(valueText, Dock.Right);

        var titleText = new TextBlock
        {
            FontSize = 11.5,
            FontWeight = FontWeights.Bold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        titleText.SetResourceReference(ForegroundProperty, "PrimaryTextBrush");

        var leftHeader = new DockPanel { LastChildFill = true };
        var dot = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = DiskDotBrush,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(dot, Dock.Left);
        leftHeader.Children.Add(dot);
        leftHeader.Children.Add(titleText);

        var headerDock = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        headerDock.Children.Add(valueText);
        headerDock.Children.Add(leftHeader);

        var fullGraph = new SparklineControl
        {
            Height = 28,
            PrimaryColor = DiskLineColor
        };

        var stack = new StackPanel();
        stack.Children.Add(headerDock);
        stack.Children.Add(fullGraph);

        var fullBorder = new Border
        {
            Style = (Style)FindResource("TelemetryBlockStyle"),
            Child = stack
        };

        var halo = (Effect)FindResource("OverlayTextHaloEffect");

        var compactGraph = new SparklineControl
        {
            PrimaryColor = DiskLineColor
        };

        var compactTitle = new TextBlock
        {
            Text = "D0",
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Foreground = CompactDiskLabelBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 0, 0),
            Effect = halo
        };

        var compactPercent = new TextBlock
        {
            Text = "0%",
            FontSize = 13.5,
            FontWeight = FontWeights.ExtraBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0),
            Effect = halo
        };

        var squareGrid = new Grid();
        squareGrid.Children.Add(compactGraph);
        squareGrid.Children.Add(compactTitle);
        squareGrid.Children.Add(compactPercent);

        var compactBorder = new Border
        {
            Style = (Style)FindResource("CompactSquareCardStyle"),
            Child = squareGrid
        };

        return new DiskRowUi
        {
            FullBorder = fullBorder,
            FullTitleText = titleText,
            FullValueText = valueText,
            FullGraph = fullGraph,
            CompactSquareBorder = compactBorder,
            CompactTitleText = compactTitle,
            CompactPercentText = compactPercent,
            CompactGraph = compactGraph
        };
    }

    private static string FormatTemp(double? tempC) =>
        tempC.HasValue ? $"{tempC.Value:F0} °C" : "N/D";

    private static string FormatSpeed(double kbps)
    {
        if (kbps >= 1024.0)
            return $"{kbps / 1024.0:F2} Mo/s";
        return $"{kbps:F0} Ko/s";
    }

    private static string FormatCompactSpeed(double kbps)
    {
        if (kbps >= 1024.0)
            return $"{kbps / 1024.0:F1}M";
        return $"{kbps:F0}K";
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            _chromeAutoHideTimer.Stop();
            DragMove();
            SaveCurrentState();
            RestartAutoHideTimerIfNeeded();
        }
    }

    private void OnCompactAreaMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            _chromeAutoHideTimer.Stop();
            DragMove();
            SaveCurrentState();
            RestartAutoHideTimerIfNeeded();
            e.Handled = true;
        }
    }

    private void OnCycleOpacityClick(object sender, RoutedEventArgs e)
    {
        _opacityIndex = (_opacityIndex + 1) % OpacityLevels.Length;
        ApplyOpacityLevel(OpacityLevels[_opacityIndex]);
        SaveCurrentState();
    }

    private void OnOpacityRightClick(object sender, MouseButtonEventArgs e)
    {
        if (OpacityBtn.ContextMenu is not null)
        {
            _chromeAutoHideTimer.Stop();
            OpacityBtn.ContextMenu.PlacementTarget = OpacityBtn;
            OpacityBtn.ContextMenu.IsOpen = true;
            e.Handled = true;
        }
    }

    private void OnSelectOpacityMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item &&
            item.Tag is string raw &&
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
        {
            int idx = Array.FindIndex(OpacityLevels, x => Math.Abs(x - val) < 0.01);
            if (idx >= 0)
                _opacityIndex = idx;

            ApplyOpacityLevel(val);
            SaveCurrentState();
        }
    }

    private void ApplyOpacityLevel(double level)
    {
        Opacity = 1.0;

        double clamped = Math.Clamp(level, 0.25, 1.0);
        byte alpha = (byte)Math.Round(clamped * 255);

        Color cardBase = (TryFindResource("CardBgBrush") as SolidColorBrush)?.Color
                         ?? Color.FromRgb(30, 41, 59);
        Color blockBase = (TryFindResource("ControlBgBrush") as SolidColorBrush)?.Color
                          ?? Color.FromRgb(15, 23, 42);

        Resources["OverlayBlockBgBrush"] = new SolidColorBrush(Color.FromArgb(alpha, blockBase.R, blockBase.G, blockBase.B));

        if (_isChromeVisible)
        {
            MainCardBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, cardBase.R, cardBase.G, cardBase.B));
            MainCardShadow.Opacity = 0.45 * clamped;
        }

        int pct = (int)Math.Round(clamped * 100);
        OpacityBtn.ToolTip = $"Opacité du fond : {pct} % (clic gauche pour cycler, clic droit pour choisir)";

        if (pct < 100)
        {
            OpacityBtn.Background = ActiveAccentBg;
            OpacityBtn.BorderBrush = ActiveAccentBorder;
            OpacityBtn.Foreground = Brushes.White;
        }
        else
        {
            OpacityBtn.SetResourceReference(BackgroundProperty, "ControlBgBrush");
            OpacityBtn.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
            OpacityBtn.SetResourceReference(ForegroundProperty, "SecondaryTextBrush");
        }
    }

    private void OnToggleCompactModeClick(object sender, RoutedEventArgs e)
    {
        ApplyCompactMode(!_isCompactMode);
        SaveCurrentState();
    }

    private void ApplyCompactMode(bool isCompact)
    {
        _isCompactMode = isCompact;

        if (_isCompactMode)
        {
            FullTelemetryPanel.Visibility = Visibility.Collapsed;
            CompactTelemetryPanel.Visibility = Visibility.Visible;
            ClearValue(WidthProperty);
            SizeToContent = SizeToContent.WidthAndHeight;
        }
        else
        {
            CompactTelemetryPanel.Visibility = Visibility.Collapsed;
            FullTelemetryPanel.Visibility = Visibility.Visible;
            SizeToContent = SizeToContent.Height;
            Width = 440;
        }

        UpdateCompactButtonVisual();
    }

    private void UpdateCompactButtonVisual()
    {
        if (_isCompactMode)
        {
            CompactToggleIcon.Data = ExpandIconGeometry;
            CompactToggleBtn.Background = ActiveAccentBg;
            CompactToggleBtn.BorderBrush = ActiveAccentBorder;
            CompactToggleBtn.Foreground = Brushes.White;
            CompactToggleBtn.ToolTip = "Développer l'affichage détaillé";
        }
        else
        {
            CompactToggleIcon.Data = CollapseIconGeometry;
            CompactToggleBtn.SetResourceReference(BackgroundProperty, "ControlBgBrush");
            CompactToggleBtn.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
            CompactToggleBtn.SetResourceReference(ForegroundProperty, "SecondaryTextBrush");
            CompactToggleBtn.ToolTip = "Réduire en carrés alignés sur une ligne";
        }
    }

    private void OnTogglePinClick(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        UpdatePinButtonVisual();
        SaveCurrentState();
    }

    private void UpdatePinButtonVisual()
    {
        if (Topmost)
        {
            PinBtn.Background = ActiveAccentBg;
            PinBtn.BorderBrush = ActiveAccentBorder;
            PinBtn.Foreground = Brushes.White;
            PinBtn.ToolTip = "Fenêtre épinglée au premier plan (cliquer pour détacher)";
        }
        else
        {
            PinBtn.SetResourceReference(BackgroundProperty, "ControlBgBrush");
            PinBtn.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
            PinBtn.SetResourceReference(ForegroundProperty, "SecondaryTextBrush");
            PinBtn.ToolTip = "Épingler la fenêtre au premier plan";
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}