using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Nunute.Services;

namespace Nunute.Controls;

public partial class NetworkToolsPanel : UserControl
{
    private sealed record PingSample(bool Success, long RttMs, string Status);

    private const int MaxChartSamples = 60;
    private const int MaxPingLogLines = 80;

    private readonly NetworkToolsService _service = new();
    private List<BroadcastTargetOption> _broadcastOptions = new();
    private List<WolHostItem> _savedHosts = new();

    private readonly List<PingSample> _pingHistory = new();
    private readonly List<string> _pingLogLines = new();
    private CancellationTokenSource? _pingCts;
    private CancellationTokenSource? _actionCts;

    private int _pingSent;
    private int _pingReceived;
    private long _pingMin = long.MaxValue;
    private long _pingMax;
    private long _pingSum;
    private long? _lastSuccessRtt;
    private double _jitterSum;
    private int _jitterSamples;

    private bool _isInitialized;
    private bool _initialLoadDone;

    public NetworkToolsPanel()
    {
        InitializeComponent();
        _isInitialized = true;
    }

    #region Cycle de vie & navigation

    private void OnPanelIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
        {
            StopPing();
            return;
        }

        if (_initialLoadDone)
            return;

        _initialLoadDone = true;
        LoadBroadcastOptions();
        LoadSavedWolHosts();
    }

    private void OnPanelUnloaded(object sender, RoutedEventArgs e)
    {
        StopPing();
        _actionCts?.Cancel();
        _actionCts?.Dispose();
        _actionCts = null;
    }

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
            return;

        bool wol = ModeWolRadio.IsChecked == true;
        bool ping = ModePingPortsRadio.IsChecked == true;
        bool dns = ModeDnsRadio.IsChecked == true;

        WolSection.Visibility = wol ? Visibility.Visible : Visibility.Collapsed;
        PingPortsSection.Visibility = ping ? Visibility.Visible : Visibility.Collapsed;
        DnsSection.Visibility = dns ? Visibility.Visible : Visibility.Collapsed;

        if (!ping)
            StopPing();

        StatusText.Text = wol
            ? "Mode Wake-on-LAN : saisissez une adresse MAC ou double-cliquez une machine du carnet."
            : ping
                ? "Mode Ping & Ports TCP : surveillez la latence ou testez l'ouverture de ports."
                : "Mode Comparaison DNS : vérifiez la cohérence entre DNS système et résolveurs publics.";
    }

    #endregion

    #region 1. Wake-on-LAN

    private void LoadBroadcastOptions()
    {
        _broadcastOptions = _service.GetBroadcastOptions();
        WolBroadcastCombo.ItemsSource = _broadcastOptions;
        if (_broadcastOptions.Count > 0)
            WolBroadcastCombo.SelectedIndex = 0;
    }

    private void LoadSavedWolHosts()
    {
        _savedHosts = _service.LoadSavedHosts();
        RefreshWolHostsList();
    }

    private void RefreshWolHostsList()
    {
        WolHostsListBox.ItemsSource = null;
        WolHostsListBox.ItemsSource = _savedHosts;
        WolEmptyHint.Visibility = _savedHosts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DeleteWolHostBtn.IsEnabled = WolHostsListBox.SelectedItem is WolHostItem;
    }

    private void OnRefreshBroadcastsClick(object sender, RoutedEventArgs e)
    {
        LoadBroadcastOptions();
        SetStatus($"{_broadcastOptions.Count - 1} sous-réseau(x) IPv4 actif(s) détecté(s).", "#94A3B8");
    }

    private void OnWolBroadcastSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized || WolBroadcastCombo.SelectedItem is not BroadcastTargetOption opt)
            return;

        WolIpBox.Text = opt.BroadcastAddress;
    }

    private async void OnSendWolClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(WolPortCombo.Text.Trim(), out int port))
        {
            SetStatus("Port UDP invalide (utilisez 9 ou 7).", "#F59E0B");
            return;
        }

        int repeat = 3;
        if (WolRepeatCombo.SelectedItem is ComboBoxItem ri && int.TryParse(ri.Tag?.ToString(), out int parsedRep))
            repeat = parsedRep;

        string? localBind = (WolBroadcastCombo.SelectedItem as BroadcastTargetOption)?.LocalBindAddress;
        string targetIp = WolIpBox.Text.Trim();

        // Si l'utilisateur a modifié manuellement le champ IP, ne pas forcer l'interface de l'option précédente
        if (WolBroadcastCombo.SelectedItem is BroadcastTargetOption sel &&
            !sel.BroadcastAddress.Equals(targetIp, StringComparison.OrdinalIgnoreCase))
        {
            localBind = null;
        }

        WolSendBtn.IsEnabled = false;
        try
        {
            var (ok, msg) = await _service.SendMagicPacketAsync(
                WolMacBox.Text,
                targetIp,
                port,
                repeat,
                localBind,
                CancellationToken.None);

            SetStatus(msg, ok ? "#22C55E" : "#EF4444");
        }
        finally
        {
            WolSendBtn.IsEnabled = true;
        }
    }

    private void OnSaveWolHostClick(object sender, RoutedEventArgs e)
    {
        if (!NetworkToolsService.TryNormalizeMac(WolMacBox.Text, out string canonicalMac, out _))
        {
            SetStatus("Saisissez d'abord une adresse MAC valide avant d'enregistrer.", "#F59E0B");
            return;
        }

        int port = int.TryParse(WolPortCombo.Text.Trim(), out int p) && p is >= 1 and <= 65535 ? p : 9;
        string label = WolLabelBox.Text.Trim();
        if (string.IsNullOrEmpty(label))
            label = canonicalMac;

        string broadcast = string.IsNullOrWhiteSpace(WolIpBox.Text) ? "255.255.255.255" : WolIpBox.Text.Trim();

        int existingIdx = _savedHosts.FindIndex(h => h.MacAddress.Equals(canonicalMac, StringComparison.OrdinalIgnoreCase));
        var entry = new WolHostItem
        {
            Label = label,
            MacAddress = canonicalMac,
            BroadcastAddress = broadcast,
            Port = port
        };

        if (existingIdx >= 0)
            _savedHosts[existingIdx] = entry;
        else
            _savedHosts.Add(entry);

        string? savedPath = _service.SaveHosts(_savedHosts);
        RefreshWolHostsList();

        SetStatus(
            savedPath is not null
                ? $"Machine « {label} » enregistrée ({savedPath})."
                : "Machine ajoutée pour la session, mais impossible d'écrire nunute-wol-hosts.json.",
            savedPath is not null ? "#22C55E" : "#F59E0B");
    }

    private void OnWolHostSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DeleteWolHostBtn.IsEnabled = WolHostsListBox.SelectedItem is WolHostItem;
    }

    private void OnWolHostDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WolHostsListBox.SelectedItem is not WolHostItem host)
            return;

        WolLabelBox.Text = host.Label;
        WolMacBox.Text = host.MacAddress;
        WolIpBox.Text = host.BroadcastAddress;
        WolPortCombo.Text = host.Port.ToString();
        SetStatus($"Paramètres chargés pour « {host.Label} ».", "#94A3B8");
    }

    private async void OnQuickWakeHostClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not WolHostItem host)
            return;

        string? bindIp = _broadcastOptions
            .FirstOrDefault(o => o.BroadcastAddress.Equals(host.BroadcastAddress, StringComparison.OrdinalIgnoreCase))
            ?.LocalBindAddress;

        var (ok, msg) = await _service.SendMagicPacketAsync(
            host.MacAddress,
            host.BroadcastAddress,
            host.Port,
            3,
            bindIp,
            CancellationToken.None);

        SetStatus(ok ? $"{host.Label} : {msg}" : msg, ok ? "#22C55E" : "#EF4444");
    }

    private void OnDeleteWolHostClick(object sender, RoutedEventArgs e)
    {
        if (WolHostsListBox.SelectedItem is not WolHostItem host)
            return;

        _savedHosts.Remove(host);
        _service.SaveHosts(_savedHosts);
        RefreshWolHostsList();
        SetStatus($"Entrée « {host.Label} » supprimée du carnet.", "#94A3B8");
    }

    #endregion

    #region 2. Ping continu & Ports TCP

    private void OnPingHostKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _pingCts is null)
            StartPingLoop();
    }

    private void OnStartPingClick(object sender, RoutedEventArgs e) => StartPingLoop();

    private void OnStopPingClick(object sender, RoutedEventArgs e) => StopPing();

    private async void StartPingLoop()
    {
        if (_pingCts is not null)
            return;

        string host = PingHostBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            SetStatus("Saisissez une adresse IP ou un nom d'hôte.", "#F59E0B");
            return;
        }

        int intervalMs = 1000;
        if (PingIntervalCombo.SelectedItem is ComboBoxItem ii && int.TryParse(ii.Tag?.ToString(), out int parsed))
            intervalMs = parsed;

        ResetPingStats();
        _pingCts = new CancellationTokenSource();
        CancellationToken ct = _pingCts.Token;

        StartPingBtn.Visibility = Visibility.Collapsed;
        StopPingBtn.Visibility = Visibility.Visible;
        PingHostBox.IsEnabled = false;
        PingIntervalCombo.IsEnabled = false;
        SetStatus($"Ping continu actif vers {host}...", "#0284C7");

        try
        {
            while (!ct.IsCancellationRequested)
            {
                _pingSent++;
                var (ok, rtt, status, resolvedIp) = await _service.SendSinglePingAsync(host, 2000, ct);

                if (ok)
                {
                    _pingReceived++;
                    _pingSum += rtt;
                    if (rtt < _pingMin) _pingMin = rtt;
                    if (rtt > _pingMax) _pingMax = rtt;
                    if (_lastSuccessRtt.HasValue)
                    {
                        _jitterSum += Math.Abs(rtt - _lastSuccessRtt.Value);
                        _jitterSamples++;
                    }
                    _lastSuccessRtt = rtt;
                    PingLastText.Text = $"{rtt} ms";
                    AppendPingLog($"[{DateTime.Now:HH:mm:ss}] {resolvedIp ?? host} : {rtt} ms");
                }
                else
                {
                    PingLastText.Text = "Timeout";
                    AppendPingLog($"[{DateTime.Now:HH:mm:ss}] {host} : Échec ({status})");
                }

                _pingHistory.Add(new PingSample(ok, rtt, status));
                if (_pingHistory.Count > MaxChartSamples)
                    _pingHistory.RemoveAt(0);

                UpdatePingStatsUi();
                DrawLatencyChart();

                await Task.Delay(intervalMs, ct);
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("Ping continu arrêté.", "#94A3B8");
        }
        finally
        {
            _pingCts?.Dispose();
            _pingCts = null;
            StartPingBtn.Visibility = Visibility.Visible;
            StopPingBtn.Visibility = Visibility.Collapsed;
            PingHostBox.IsEnabled = true;
            PingIntervalCombo.IsEnabled = true;
        }
    }

    private void StopPing()
    {
        _pingCts?.Cancel();
    }

    private void ResetPingStats()
    {
        _pingSent = 0;
        _pingReceived = 0;
        _pingMin = long.MaxValue;
        _pingMax = 0;
        _pingSum = 0;
        _lastSuccessRtt = null;
        _jitterSum = 0;
        _jitterSamples = 0;
        _pingHistory.Clear();
        _pingLogLines.Clear();
        PingLogBox.Clear();
        UpdatePingStatsUi();
        DrawLatencyChart();
    }

    private void UpdatePingStatsUi()
    {
        PingCountText.Text = $"{_pingSent} / {_pingReceived}";
        double lossPct = _pingSent > 0 ? (_pingSent - _pingReceived) * 100.0 / _pingSent : 0;
        PingLossText.Text = $"{lossPct:F0} %";
        PingLossText.Foreground = BrushFromHex(lossPct == 0 ? "#22C55E" : lossPct < 20 ? "#F59E0B" : "#EF4444");

        if (_pingReceived > 0)
        {
            PingMinMaxText.Text = $"{_pingMin} / {_pingMax} ms";
            PingAvgText.Text = $"{_pingSum / (double)_pingReceived:F1} ms";
        }
        else
        {
            PingMinMaxText.Text = "— / —";
            PingAvgText.Text = "—";
        }

        PingJitterText.Text = _jitterSamples > 0 ? $"{_jitterSum / _jitterSamples:F1} ms" : "—";
    }

    private void AppendPingLog(string line)
    {
        _pingLogLines.Add(line);
        if (_pingLogLines.Count > MaxPingLogLines)
            _pingLogLines.RemoveRange(0, _pingLogLines.Count - MaxPingLogLines);

        PingLogBox.Text = string.Join(Environment.NewLine, _pingLogLines);
        PingLogBox.ScrollToEnd();
    }

    private void OnLatencyChartSizeChanged(object sender, SizeChangedEventArgs e) => DrawLatencyChart();

    private void DrawLatencyChart()
    {
        LatencyChartCanvas.Children.Clear();
        double w = LatencyChartCanvas.ActualWidth;
        double h = LatencyChartCanvas.ActualHeight;
        if (w < 40 || h < 30)
            return;

        const double padLeft = 42;
        const double padRight = 8;
        const double padTop = 10;
        const double padBottom = 10;
        double plotW = Math.Max(10, w - padLeft - padRight);
        double plotH = Math.Max(10, h - padTop - padBottom);

        double maxRtt = 20.0;
        foreach (PingSample s in _pingHistory)
        {
            if (s.Success && s.RttMs > maxRtt)
                maxRtt = s.RttMs;
        }
        maxRtt = Math.Ceiling(maxRtt * 1.15);

        // Repères horizontaux
        Brush gridBrush = BrushFromHex("#334155");
        Brush labelBrush = BrushFromHex("#94A3B8");
        foreach (double frac in new[] { 0.0, 0.5, 1.0 })
        {
            double y = padTop + plotH * (1.0 - frac);
            var gridLine = new System.Windows.Shapes.Line
            {
                X1 = padLeft,
                X2 = padLeft + plotW,
                Y1 = y,
                Y2 = y,
                Stroke = gridBrush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 3 }
            };
            LatencyChartCanvas.Children.Add(gridLine);

            var lbl = new TextBlock
            {
                Text = $"{maxRtt * frac:F0} ms",
                FontSize = 9.5,
                FontFamily = new FontFamily("Consolas"),
                Foreground = labelBrush
            };
            Canvas.SetLeft(lbl, 0);
            Canvas.SetTop(lbl, Math.Max(0, y - 7));
            LatencyChartCanvas.Children.Add(lbl);
        }

        if (_pingHistory.Count == 0)
            return;

        double stepX = MaxChartSamples > 1 ? plotW / (MaxChartSamples - 1) : plotW;
        int startIdx = MaxChartSamples - _pingHistory.Count;
        Brush lineBrush = BrushFromHex("#38BDF8");
        Brush lossBrush = BrushFromHex("#EF4444");

        Point? prevPoint = null;
        for (int i = 0; i < _pingHistory.Count; i++)
        {
            PingSample s = _pingHistory[i];
            double x = padLeft + (startIdx + i) * stepX;

            if (s.Success)
            {
                double y = padTop + plotH * (1.0 - Math.Clamp(s.RttMs / maxRtt, 0, 1));
                var current = new Point(x, y);

                if (prevPoint.HasValue)
                {
                    LatencyChartCanvas.Children.Add(new System.Windows.Shapes.Line
                    {
                        X1 = prevPoint.Value.X,
                        Y1 = prevPoint.Value.Y,
                        X2 = current.X,
                        Y2 = current.Y,
                        Stroke = lineBrush,
                        StrokeThickness = 2
                    });
                }

                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 5,
                    Height = 5,
                    Fill = lineBrush
                };
                Canvas.SetLeft(dot, x - 2.5);
                Canvas.SetTop(dot, y - 2.5);
                LatencyChartCanvas.Children.Add(dot);
                prevPoint = current;
            }
            else
            {
                var errDot = new System.Windows.Shapes.Ellipse
                {
                    Width = 6,
                    Height = 6,
                    Fill = lossBrush
                };
                Canvas.SetLeft(errDot, x - 3);
                Canvas.SetTop(errDot, padTop + plotH - 3);
                LatencyChartCanvas.Children.Add(errDot);
                prevPoint = null;
            }
        }
    }

    private void OnPresetWebPortsClick(object sender, RoutedEventArgs e) =>
        TcpPortsBox.Text = "80,443,8080,8443";

    private void OnPresetAdminPortsClick(object sender, RoutedEventArgs e) =>
        TcpPortsBox.Text = "22,445,3389,5900,5985,5986";

    private void OnPresetPrinterPortsClick(object sender, RoutedEventArgs e) =>
        TcpPortsBox.Text = "80,443,515,631,9100";

    private async void OnTestPortsClick(object sender, RoutedEventArgs e)
    {
        string host = PingHostBox.Text.Trim();
        List<int> ports = NetworkToolsService.ParsePortList(TcpPortsBox.Text);
        if (string.IsNullOrWhiteSpace(host) || ports.Count == 0)
        {
            SetStatus("Indiquez une cible valide et au moins un port TCP (1–65535).", "#F59E0B");
            return;
        }

        TestPortsBtn.IsEnabled = false;
        _actionCts?.Cancel();
        _actionCts = new CancellationTokenSource();
        SetStatus($"Test de {ports.Count} port(s) TCP sur {host}...", "#94A3B8");

        try
        {
            List<TcpPortCheckResult> results = await _service.CheckTcpPortsAsync(host, ports, 2000, _actionCts.Token);
            PortsResultsItems.ItemsSource = results;
            int openCount = results.Count(r => r.IsOpen);
            SetStatus($"Scan TCP terminé sur {host} : {openCount}/{results.Count} port(s) ouvert(s).", openCount > 0 ? "#22C55E" : "#F59E0B");
        }
        catch (OperationCanceledException)
        {
            SetStatus("Test des ports annulé.", "#F59E0B");
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur test TCP : {ex.Message}", "#EF4444");
        }
        finally
        {
            TestPortsBtn.IsEnabled = true;
        }
    }

    #endregion

    #region 3. Comparaison DNS

    private void OnDnsDomainKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            _ = RunDnsCompareAsync();
    }

    private async void OnDnsCompareClick(object sender, RoutedEventArgs e) => await RunDnsCompareAsync();

    private async Task RunDnsCompareAsync()
    {
        string domain = DnsDomainBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(domain))
        {
            SetStatus("Saisissez un nom de domaine à résoudre.", "#F59E0B");
            return;
        }

        DnsCompareBtn.IsEnabled = false;
        _actionCts?.Cancel();
        _actionCts = new CancellationTokenSource();
        SetStatus($"Résolution DNS en parallèle pour {domain}...", "#94A3B8");

        try
        {
            List<DnsCheckResult> results = await _service.CompareDnsAsync(
                domain,
                DnsCustomServerBox.Text,
                _actionCts.Token);

            DnsResultsListBox.ItemsSource = results;

            var okResults = results.Where(r => r.Succeeded).ToList();
            int distinctSets = okResults.Select(r => r.NormalizedKey).Distinct(StringComparer.Ordinal).Count();

            if (okResults.Count == 0)
            {
                DnsSummaryText.Text = $"Aucun résolveur n'a retourné d'adresse IPv4 pour « {domain} ».";
                DnsSummaryText.Foreground = BrushFromHex("#EF4444");
                SetStatus("Échec de la résolution DNS sur tous les serveurs.", "#EF4444");
            }
            else if (distinctSets > 1)
            {
                DnsSummaryText.Text = $"⚠ Réponses divergentes ({distinctSets} jeux d'IP distincts) — possible split-DNS, CDN multi-région ou filtrage local.";
                DnsSummaryText.Foreground = BrushFromHex("#F59E0B");
                SetStatus($"Résolution terminée ({okResults.Count}/{results.Count} OK, réponses divergentes).", "#F59E0B");
            }
            else
            {
                DnsSummaryText.Text = $"✓ Tous les serveurs ayant répondu ({okResults.Count}/{results.Count}) renvoient les mêmes adresses IPv4.";
                DnsSummaryText.Foreground = BrushFromHex("#22C55E");
                SetStatus($"Résolution cohérente pour {domain} ({okResults.Count}/{results.Count} serveurs OK).", "#22C55E");
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("Comparaison DNS annulée.", "#F59E0B");
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur DNS : {ex.Message}", "#EF4444");
        }
        finally
        {
            DnsCompareBtn.IsEnabled = true;
        }
    }

    private async void OnFlushDnsClick(object sender, RoutedEventArgs e)
    {
        FlushDnsBtn.IsEnabled = false;
        try
        {
            var (ok, msg) = await _service.FlushDnsCacheAsync(CancellationToken.None);
            SetStatus(msg, ok ? "#22C55E" : "#EF4444");
        }
        finally
        {
            FlushDnsBtn.IsEnabled = true;
        }
    }

    #endregion

    private void SetStatus(string text, string colorHex)
    {
        StatusText.Text = text;
        StatusText.Foreground = BrushFromHex(colorHex);
    }

    private static Brush BrushFromHex(string hex) =>
        new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
}