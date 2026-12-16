using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Nunute.Controls;
using Nunute.Services;

namespace Nunute;

public partial class QuickOverlayWindow : Window
{
    private static readonly SolidColorBrush ActiveAccentBg = new((Color)ColorConverter.ConvertFromString("#0284C7"));
    private static readonly SolidColorBrush ActiveAccentBorder = new((Color)ColorConverter.ConvertFromString("#0369A1"));
    private static readonly SolidColorBrush DiskDotBrush = new((Color)ColorConverter.ConvertFromString("#EAB308"));
    private static readonly Color DiskLineColor = (Color)ColorConverter.ConvertFromString("#EAB308");

    private static readonly double[] OpacityLevels = [1.0, 0.85, 0.70, 0.55, 0.40];
    private int _opacityIndex = 0;

    private sealed class DiskRowUi
    {
        public Border RootBorder { get; init; } = null!;
        public TextBlock TitleText { get; init; } = null!;
        public TextBlock ValueText { get; init; } = null!;
        public SparklineControl Graph { get; init; } = null!;
    }

    private readonly Dictionary<int, DiskRowUi> _diskRows = new();
    private readonly OverlayTelemetryService _telemetry = new();
    private readonly CancellationTokenSource _cts = new();

    public QuickOverlayWindow()
    {
        InitializeComponent();
        ApplyOpacityLevel(OpacityLevels[_opacityIndex]);
        UpdatePinButtonVisual();

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                Close();
        };

        Loaded += (_, _) => _ = PollTelemetryLoopAsync(_cts.Token);
        Closed += (_, _) =>
        {
            _cts.Cancel();
            _cts.Dispose();
        };
    }

    private async Task PollTelemetryLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                OverlayTelemetrySnapshot snap = await Task.Run(() => _telemetry.Collect(), ct);
                if (ct.IsCancellationRequested)
                    break;

                UpdateUi(snap);
                await Task.Delay(1100, ct);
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
        CpuValueText.Text = $"{s.CpuPercent:F0} %  •  {FormatTemp(s.CpuTempC)}";
        CpuGraph.AddSample(s.CpuPercent);

        RamValueText.Text = $"{s.RamUsedGb:F1} / {s.RamTotalGb:F0} Go ({s.RamPercent:F0} %)  •  {FormatTemp(s.RamTempC)}";
        RamGraph.AddSample(s.RamPercent);

        GpuValueText.Text = $"{s.GpuPercent:F0} %  •  {FormatTemp(s.GpuTempC)}";
        GpuGraph.AddSample(s.GpuPercent);

        NetLabelText.Text = s.NetAdapterLabel;
        NetValueText.Text = $"↓ {FormatSpeed(s.NetDownloadKBps)}   ↑ {FormatSpeed(s.NetUploadKBps)}";
        NetGraph.AddSample(s.NetDownloadKBps, s.NetUploadKBps);

        SyncDiskRows(s.Disks);
    }

    private void SyncDiskRows(List<DiskTelemetryItem> disks)
    {
        var activeIds = disks.Select(d => d.Index).ToHashSet();

        foreach (int oldId in _diskRows.Keys.Where(id => !activeIds.Contains(id)).ToList())
        {
            DisksContainerPanel.Children.Remove(_diskRows[oldId].RootBorder);
            _diskRows.Remove(oldId);
        }

        for (int i = 0; i < disks.Count; i++)
        {
            DiskTelemetryItem disk = disks[i];
            if (!_diskRows.TryGetValue(disk.Index, out DiskRowUi? row))
            {
                row = CreateDiskRowUi();
                _diskRows[disk.Index] = row;
                DisksContainerPanel.Children.Add(row.RootBorder);
            }

            row.RootBorder.Margin = i < disks.Count - 1
                ? new Thickness(0, 0, 0, 6)
                : new Thickness(0);

            row.TitleText.Text = disk.DisplayName;
            row.TitleText.ToolTip = disk.DisplayName;
            row.ValueText.Text = $"{disk.ActivityPercent:F0} %  •  {FormatTemp(disk.TempC)}";
            row.Graph.AddSample(disk.ActivityPercent);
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

        var graph = new SparklineControl
        {
            Height = 30,
            PrimaryColor = DiskLineColor
        };

        var stack = new StackPanel();
        stack.Children.Add(headerDock);
        stack.Children.Add(graph);

        var border = new Border
        {
            Style = (Style)FindResource("TelemetryBlockStyle"),
            Child = stack
        };

        return new DiskRowUi
        {
            RootBorder = border,
            TitleText = titleText,
            ValueText = valueText,
            Graph = graph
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

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnCycleOpacityClick(object sender, RoutedEventArgs e)
    {
        _opacityIndex = (_opacityIndex + 1) % OpacityLevels.Length;
        ApplyOpacityLevel(OpacityLevels[_opacityIndex]);
    }

    private void OnOpacityRightClick(object sender, MouseButtonEventArgs e)
    {
        if (OpacityBtn.ContextMenu is not null)
        {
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
        }
    }

    private void ApplyOpacityLevel(double level)
    {
        Opacity = Math.Clamp(level, 0.25, 1.0);
        int pct = (int)Math.Round(Opacity * 100);
        OpacityBtn.ToolTip = $"Opacité : {pct} % (clic gauche pour cycler, clic droit pour choisir)";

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

    private void OnTogglePinClick(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        UpdatePinButtonVisual();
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