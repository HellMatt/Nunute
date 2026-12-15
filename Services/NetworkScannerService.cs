using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace Nunute.Services;

public enum NetworkServiceKind
{
    Http,
    Https,
    Ftp,
    SmbShare,
    Rdp,
    Ssh,
    TcpPort
}

public sealed class NetworkServiceNode
{
    public NetworkServiceKind Kind { get; init; }
    public string DisplayText { get; init; } = string.Empty;
    public string TargetUriOrPath { get; init; } = string.Empty;
    public int Port { get; init; }

    public string IconGlyph => Kind switch
    {
        NetworkServiceKind.Http or NetworkServiceKind.Https => "🌐",
        NetworkServiceKind.Ftp => "📡",
        NetworkServiceKind.SmbShare => "📁",
        NetworkServiceKind.Rdp => "🖥️",
        NetworkServiceKind.Ssh => "⌨️",
        NetworkServiceKind.TcpPort => "🔌",
        _ => "🔹"
    };

    public Brush IconBrush => Kind switch
    {
        NetworkServiceKind.SmbShare => new SolidColorBrush(Color.FromRgb(234, 179, 8)),
        NetworkServiceKind.Http or NetworkServiceKind.Https => new SolidColorBrush(Color.FromRgb(56, 189, 248)),
        _ => new SolidColorBrush(Color.FromRgb(148, 163, 184))
    };
}

public sealed class NetworkDeviceNode : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _isSelected;
    private bool _isFavorite;
    private string _hostName = string.Empty;
    private string _vendor = string.Empty;
    private string _macAddress = string.Empty;

    public string IpAddress { get; init; } = string.Empty;
    public uint IpSortKey { get; init; }
    public bool IsOnline { get; set; } = true;
    public long RoundtripMs { get; set; }

    public string HostName
    {
        get => string.IsNullOrWhiteSpace(_hostName) ? IpAddress : _hostName;
        set
        {
            if (_hostName != value)
            {
                _hostName = value;
                OnPropertyChanged(nameof(HostName));
            }
        }
    }

    public string Vendor
    {
        get => _vendor;
        set
        {
            if (_vendor != value)
            {
                _vendor = value;
                OnPropertyChanged(nameof(Vendor));
            }
        }
    }

    public string MacAddress
    {
        get => _macAddress;
        set
        {
            if (_macAddress != value)
            {
                _macAddress = value;
                OnPropertyChanged(nameof(MacAddress));
            }
        }
    }

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite != value)
            {
                _isFavorite = value;
                OnPropertyChanged(nameof(IsFavorite));
                OnPropertyChanged(nameof(FavoriteGlyph));
            }
        }
    }

    public string FavoriteGlyph => IsFavorite ? "★" : "☆";
    public Brush StatusBrush => IsOnline
        ? new SolidColorBrush(Color.FromRgb(14, 165, 233))
        : new SolidColorBrush(Color.FromRgb(100, 116, 139));

    public ObservableCollection<NetworkServiceNode> Services { get; } = new();

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded != value)
            {
                _isExpanded = value;
                OnPropertyChanged(nameof(IsExpanded));
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                OnPropertyChanged(nameof(IsSelected));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed record NetworkScanProgress(
    int ScannedCount,
    int TotalCount,
    int FoundCount,
    string CurrentIp);

public class NetworkScannerService
{
    private static readonly HttpClient SharedHttpClient = CreateInsecureHttpClient();
    private readonly string _favoritesFilePath;

    public NetworkScannerService()
    {
        string dataDir = Path.Combine(AppContext.BaseDirectory, "data");
        Directory.CreateDirectory(dataDir);
        _favoritesFilePath = Path.Combine(dataDir, "network-favorites.json");
    }

    private static HttpClient CreateInsecureHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 3,
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        };
        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMilliseconds(1400)
        };
    }

    public (string SubnetRange, string ClassCRange) DetectLocalRanges()
    {
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                IPInterfaceProperties ipProps = nic.GetIPProperties();
                if (ipProps.GatewayAddresses.All(g => g.Address.AddressFamily != AddressFamily.InterNetwork))
                    continue;

                UnicastIPAddressInformation? ipv4 = ipProps.UnicastAddresses
                    .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);

                if (ipv4 is null)
                    continue;

                byte[] ipBytes = ipv4.Address.GetAddressBytes();
                byte[] maskBytes = ipv4.IPv4Mask?.GetAddressBytes() ?? new byte[] { 255, 255, 255, 0 };

                uint ipUint = BytesToUint(ipBytes);
                uint maskUint = BytesToUint(maskBytes);
                uint network = ipUint & maskUint;
                uint broadcast = network | ~maskUint;

                uint start = network + 1;
                uint end = broadcast > network + 1 ? broadcast - 1 : broadcast;
                if (end - start > 1024)
                    end = start + 253;

                string subnetRange = $"{UintToIp(start)}-{UintToIp(end).Split('.')[3]}";
                if (!UintToIp(start).StartsWith($"{ipBytes[0]}.{ipBytes[1]}.{ipBytes[2]}."))
                    subnetRange = $"{UintToIp(start)}-{UintToIp(end)}";

                string classCRange = $"{ipBytes[0]}.{ipBytes[1]}.{ipBytes[2]}.1-254";
                return (subnetRange, classCRange);
            }
        }
        catch
        {
            // Repli par défaut
        }

        return ("192.168.1.1-254", "192.168.1.1-254");
    }

    public List<IPAddress> ParseIpTargets(string input, int maxHosts = 4096)
    {
        var results = new List<IPAddress>();
        var seen = new HashSet<uint>();

        if (string.IsNullOrWhiteSpace(input))
            return results;

        foreach (string rawPart in input.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (results.Count >= maxHosts)
                break;

            // Format CIDR : 192.168.210.0/24
            if (rawPart.Contains('/'))
            {
                string[] cidr = rawPart.Split('/');
                if (cidr.Length == 2 &&
                    IPAddress.TryParse(cidr[0].Trim(), out IPAddress? baseIp) &&
                    baseIp.AddressFamily == AddressFamily.InterNetwork &&
                    int.TryParse(cidr[1].Trim(), out int prefix) &&
                    prefix is >= 16 and <= 32)
                {
                    uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
                    uint net = BytesToUint(baseIp.GetAddressBytes()) & mask;
                    uint bcast = net | ~mask;
                    uint first = prefix >= 31 ? net : net + 1;
                    uint last = prefix >= 31 ? bcast : bcast - 1;

                    for (uint cur = first; cur <= last && results.Count < maxHosts; cur++)
                    {
                        if (seen.Add(cur))
                            results.Add(new IPAddress(UintToBytes(cur)));
                    }
                }
                continue;
            }

            // Format plage : 192.168.210.1-254 ou 192.168.210.1-192.168.210.254
            if (rawPart.Contains('-'))
            {
                string[] bounds = rawPart.Split('-', 2, StringSplitOptions.TrimEntries);
                if (IPAddress.TryParse(bounds[0], out IPAddress? startIp) &&
                    startIp.AddressFamily == AddressFamily.InterNetwork)
                {
                    uint startUint = BytesToUint(startIp.GetAddressBytes());
                    uint endUint = startUint;

                    if (byte.TryParse(bounds[1], out byte lastOctet))
                    {
                        byte[] b = startIp.GetAddressBytes();
                        b[3] = lastOctet;
                        endUint = BytesToUint(b);
                    }
                    else if (IPAddress.TryParse(bounds[1], out IPAddress? endIp) &&
                             endIp.AddressFamily == AddressFamily.InterNetwork)
                    {
                        endUint = BytesToUint(endIp.GetAddressBytes());
                    }

                    if (endUint < startUint)
                        (startUint, endUint) = (endUint, startUint);

                    for (uint cur = startUint; cur <= endUint && results.Count < maxHosts; cur++)
                    {
                        if (seen.Add(cur))
                            results.Add(new IPAddress(UintToBytes(cur)));
                    }
                }
                continue;
            }

            // IP unique
            if (IPAddress.TryParse(rawPart, out IPAddress? singleIp) &&
                singleIp.AddressFamily == AddressFamily.InterNetwork)
            {
                uint u = BytesToUint(singleIp.GetAddressBytes());
                if (seen.Add(u))
                    results.Add(singleIp);
            }
        }

        return results;
    }

    public async Task ScanTargetsAsync(
        IReadOnlyList<IPAddress> targets,
        HashSet<string> favoriteIpsOrMacs,
        ManualResetEventSlim pauseGate,
        Action<NetworkDeviceNode> onHostDiscovered,
        IProgress<NetworkScanProgress>? progress,
        CancellationToken ct)
    {
        int total = targets.Count;
        int scanned = 0;
        int found = 0;

        using var semaphore = new SemaphoreSlim(64);
        var tasks = new List<Task>(total);

        foreach (IPAddress ip in targets)
        {
            await semaphore.WaitAsync(ct);

            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    pauseGate.Wait(ct);
                    ct.ThrowIfCancellationRequested();

                    NetworkDeviceNode? device = await ProbeSingleHostAsync(ip, favoriteIpsOrMacs, ct);
                    int curScanned = Interlocked.Increment(ref scanned);

                    if (device is not null)
                    {
                        int curFound = Interlocked.Increment(ref found);
                        onHostDiscovered(device);
                        progress?.Report(new NetworkScanProgress(curScanned, total, curFound, device.IpAddress));
                    }
                    else if (curScanned % 5 == 0 || curScanned == total)
                    {
                        progress?.Report(new NetworkScanProgress(curScanned, total, Volatile.Read(ref found), ip.ToString()));
                    }
                }
                catch (OperationCanceledException)
                {
                    // Annulation normale
                }
                finally
                {
                    semaphore.Release();
                }
            }, ct));
        }

        await Task.WhenAll(tasks);
    }

    private static async Task<NetworkDeviceNode?> ProbeSingleHostAsync(
        IPAddress ip,
        HashSet<string> favoriteIpsOrMacs,
        CancellationToken ct)
    {
        string ipStr = ip.ToString();
        bool pingOk = false;
        long rtt = 0;

        try
        {
            using var ping = new Ping();
            PingReply reply = await ping.SendPingAsync(ip, 450);
            if (reply.Status == IPStatus.Success)
            {
                pingOk = true;
                rtt = reply.RoundtripTime;
            }
        }
        catch
        {
            // Ignoré
        }

        // Requête ARP directe sur le sous-réseau local (détecte les PC Windows même avec pare-feu ICMP actif)
        string mac = ResolveMacViaArp(ip);
        bool hasMac = !string.IsNullOrEmpty(mac);

        // Si ni Ping ni ARP ne répondent, tester rapidement 2 ports courants (pour hôtes routés)
        bool tcpAlive = false;
        if (!pingOk && !hasMac)
        {
            tcpAlive = await IsTcpPortOpenAsync(ip, 80, 260, ct) ||
                       await IsTcpPortOpenAsync(ip, 445, 260, ct);
        }

        if (!pingOk && !hasMac && !tcpAlive)
            return null;

        string vendor = hasMac ? LookupMacVendor(mac) : string.Empty;
        string hostName = await ResolveHostNameAsync(ip);

        bool isFav = favoriteIpsOrMacs.Contains(ipStr) ||
                     (hasMac && favoriteIpsOrMacs.Contains(mac));

        var node = new NetworkDeviceNode
        {
            IpAddress = ipStr,
            IpSortKey = BytesToUint(ip.GetAddressBytes()),
            IsOnline = true,
            RoundtripMs = rtt,
            HostName = hostName,
            Vendor = vendor,
            MacAddress = mac,
            IsFavorite = isFav
        };

        // Découverte des services (HTTP/HTTPS, FTP, partages SMB, RDP, SSH)
        await DiscoverHostServicesAsync(node, ip, ct);
        return node;
    }

    private static async Task<string> ResolveHostNameAsync(IPAddress ip)
    {
        try
        {
            Task<IPHostEntry> dnsTask = Dns.GetHostEntryAsync(ip);
            Task completed = await Task.WhenAny(dnsTask, Task.Delay(750));
            if (completed == dnsTask)
            {
                string host = (await dnsTask).HostName;
                if (!string.IsNullOrWhiteSpace(host))
                {
                    int dotIdx = host.IndexOf('.');
                    return dotIdx > 0 ? host[..dotIdx] : host;
                }
            }
        }
        catch
        {
            // Non résolu
        }
        return ip.ToString();
    }

    private static async Task DiscoverHostServicesAsync(
        NetworkDeviceNode node,
        IPAddress ip,
        CancellationToken ct)
    {
        string ipStr = ip.ToString();

        // 1. Sondes HTTP / HTTPS (ports standards + NAS Synology/QNAP/imprimantes)
        int[] httpPorts = { 80, 443, 8080, 8443, 5000, 5001 };
        foreach (int port in httpPorts)
        {
            if (ct.IsCancellationRequested)
                return;

            if (!await IsTcpPortOpenAsync(ip, port, 280, ct))
                continue;

            bool isHttps = port is 443 or 8443 or 5001;
            string scheme = isHttps ? "https" : "http";
            string url = (port is 80 or 443)
                ? $"{scheme}://{ipStr}/"
                : $"{scheme}://{ipStr}:{port}/";

            string label = await FetchHttpBannerAsync(url, isHttps, port);
            node.Services.Add(new NetworkServiceNode
            {
                Kind = isHttps ? NetworkServiceKind.Https : NetworkServiceKind.Http,
                DisplayText = label,
                TargetUriOrPath = url,
                Port = port
            });
        }

        // 2. FTP (port 21)
        if (await IsTcpPortOpenAsync(ip, 21, 250, ct))
        {
            node.Services.Add(new NetworkServiceNode
            {
                Kind = NetworkServiceKind.Ftp,
                DisplayText = "FTP (ftp)",
                TargetUriOrPath = $"ftp://{ipStr}/",
                Port = 21
            });
        }

        // 3. Partages SMB (port 445 + NetShareEnum)
        if (await IsTcpPortOpenAsync(ip, 445, 280, ct))
        {
            List<string> shares = EnumerateSmbShares(ipStr);
            foreach (string share in shares)
            {
                node.Services.Add(new NetworkServiceNode
                {
                    Kind = NetworkServiceKind.SmbShare,
                    DisplayText = share,
                    TargetUriOrPath = $@"\\{ipStr}\{share}",
                    Port = 445
                });
            }
        }

        // 4. Bureau à distance RDP (port 3389)
        if (await IsTcpPortOpenAsync(ip, 3389, 250, ct))
        {
            node.Services.Add(new NetworkServiceNode
            {
                Kind = NetworkServiceKind.Rdp,
                DisplayText = "Bureau à distance (RDP)",
                TargetUriOrPath = ipStr,
                Port = 3389
            });
        }

        // 5. SSH (port 22)
        if (await IsTcpPortOpenAsync(ip, 22, 250, ct))
        {
            node.Services.Add(new NetworkServiceNode
            {
                Kind = NetworkServiceKind.Ssh,
                DisplayText = "SSH (port 22)",
                TargetUriOrPath = ipStr,
                Port = 22
            });
        }
    }

    private static async Task<bool> IsTcpPortOpenAsync(IPAddress ip, int port, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            await client.ConnectAsync(ip, port, timeoutCts.Token);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string> FetchHttpBannerAsync(string url, bool isHttps, int port)
    {
        string proto = isHttps ? "HTTPS" : "HTTP";
        string portSuffix = (port is 80 or 443) ? string.Empty : $" :{port}";
        try
        {
            using HttpResponseMessage resp = await SharedHttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            string server = resp.Headers.Server.ToString().Trim();
            string html = await resp.Content.ReadAsStringAsync();

            string title = string.Empty;
            Match m = Regex.Match(html, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (m.Success)
            {
                title = WebUtility.HtmlDecode(m.Groups[1].Value).Replace("\r", " ").Replace("\n", " ").Trim();
                if (title.Length > 65)
                    title = title[..65] + "...";
            }

            if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(server))
                return $"{proto}{portSuffix}, {title} ({server})";
            if (!string.IsNullOrWhiteSpace(title))
                return $"{proto}{portSuffix}, {title}";
            if (!string.IsNullOrWhiteSpace(server))
                return $"{proto}{portSuffix}, {server}";
        }
        catch
        {
            // Ignoré
        }
        return $"{proto}{portSuffix}";
    }
	
	private static readonly (int Port, string Name)[] CommonPortsCatalog =
    {
        (21, "FTP"),
        (22, "SSH"),
        (23, "Telnet"),
        (25, "SMTP"),
        (53, "DNS"),
        (80, "HTTP"),
        (110, "POP3"),
        (135, "RPC Windows"),
        (139, "NetBIOS"),
        (143, "IMAP"),
        (443, "HTTPS"),
        (445, "SMB / Partage Windows"),
        (515, "LPD (Impression)"),
        (548, "AFP"),
        (554, "RTSP (Flux vidéo)"),
        (587, "SMTP (Submission)"),
        (631, "IPP / CUPS (Impression)"),
        (993, "IMAPS"),
        (995, "POP3S"),
        (1433, "Microsoft SQL Server"),
        (1723, "PPTP VPN"),
        (3306, "MySQL / MariaDB"),
        (3389, "RDP (Bureau à distance)"),
        (5000, "HTTP (Synology / Web)"),
        (5001, "HTTPS (Synology / Web)"),
        (5432, "PostgreSQL"),
        (5900, "VNC"),
        (8000, "HTTP Alternatif"),
        (8080, "HTTP Proxy / Web"),
        (8443, "HTTPS Alternatif"),
        (9100, "JetDirect (Impression RAW)")
    };

    public static string GetWellKnownPortName(int port)
    {
        foreach ((int p, string name) in CommonPortsCatalog)
        {
            if (p == port)
                return name;
        }
        return "TCP";
    }

    public async Task<(bool IsOpen, long ElapsedMs, string ServiceLabel)> TestSinglePortAsync(
        string ipAddress,
        int port,
        int timeoutMs = 900,
        CancellationToken ct = default)
    {
        if (!IPAddress.TryParse(ipAddress.Trim(), out IPAddress? ip))
            return (false, 0, string.Empty);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool open = await IsTcpPortOpenAsync(ip, port, timeoutMs, ct);
        sw.Stop();

        if (!open)
            return (false, sw.ElapsedMilliseconds, string.Empty);

        string serviceName = GetWellKnownPortName(port);
        return (true, sw.ElapsedMilliseconds, $"Port {port} ({serviceName})");
    }

    public async Task<List<NetworkServiceNode>> ScanCommonPortsAsync(
        string ipAddress,
        CancellationToken ct = default)
    {
        var discovered = new List<NetworkServiceNode>();
        if (!IPAddress.TryParse(ipAddress.Trim(), out IPAddress? ip))
            return discovered;

        string ipStr = ip.ToString();
        using var semaphore = new SemaphoreSlim(20);
        var lockObj = new object();

        var tasks = CommonPortsCatalog.Select(async entry =>
        {
            await semaphore.WaitAsync(ct);
            try
            {
                if (!await IsTcpPortOpenAsync(ip, entry.Port, 400, ct))
                    return;

                NetworkServiceNode svc = entry.Port switch
                {
                    80 or 8000 or 8080 or 5000 => new NetworkServiceNode
                    {
                        Kind = NetworkServiceKind.Http,
                        Port = entry.Port,
                        TargetUriOrPath = entry.Port == 80 ? $"http://{ipStr}/" : $"http://{ipStr}:{entry.Port}/",
                        DisplayText = await FetchHttpBannerAsync(
                            entry.Port == 80 ? $"http://{ipStr}/" : $"http://{ipStr}:{entry.Port}/",
                            isHttps: false,
                            entry.Port)
                    },
                    443 or 8443 or 5001 => new NetworkServiceNode
                    {
                        Kind = NetworkServiceKind.Https,
                        Port = entry.Port,
                        TargetUriOrPath = entry.Port == 443 ? $"https://{ipStr}/" : $"https://{ipStr}:{entry.Port}/",
                        DisplayText = await FetchHttpBannerAsync(
                            entry.Port == 443 ? $"https://{ipStr}/" : $"https://{ipStr}:{entry.Port}/",
                            isHttps: true,
                            entry.Port)
                    },
                    21 => new NetworkServiceNode
                    {
                        Kind = NetworkServiceKind.Ftp,
                        Port = 21,
                        TargetUriOrPath = $"ftp://{ipStr}/",
                        DisplayText = "Port 21 — FTP (ftp)"
                    },
                    3389 => new NetworkServiceNode
                    {
                        Kind = NetworkServiceKind.Rdp,
                        Port = 3389,
                        TargetUriOrPath = ipStr,
                        DisplayText = "Port 3389 — Bureau à distance (RDP)"
                    },
                    22 => new NetworkServiceNode
                    {
                        Kind = NetworkServiceKind.Ssh,
                        Port = 22,
                        TargetUriOrPath = ipStr,
                        DisplayText = "Port 22 — SSH"
                    },
                    _ => new NetworkServiceNode
                    {
                        Kind = NetworkServiceKind.TcpPort,
                        Port = entry.Port,
                        TargetUriOrPath = ipStr,
                        DisplayText = $"Port {entry.Port} — {entry.Name}"
                    }
                };

                lock (lockObj)
                {
                    discovered.Add(svc);
                }
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);
        discovered.Sort((a, b) => a.Port.CompareTo(b.Port));
        return discovered;
    }

    // --- P/Invoke ARP (iphlpapi.dll) ---
    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(uint destIp, uint srcIp, byte[] macAddr, ref uint physicalAddrLen);

    private static string ResolveMacViaArp(IPAddress ip)
    {
        try
        {
            byte[] addrBytes = ip.GetAddressBytes();
            uint destIp = BitConverter.ToUInt32(addrBytes, 0);
            byte[] mac = new byte[6];
            uint len = (uint)mac.Length;

            if (SendARP(destIp, 0, mac, ref len) == 0 && len == 6)
            {
                if (mac.All(b => b == 0))
                    return string.Empty;
                return string.Join(":", mac.Select(b => b.ToString("X2")));
            }
        }
        catch
        {
            // Ignoré
        }
        return string.Empty;
    }

    // --- P/Invoke Partages SMB (netapi32.dll) ---
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHARE_INFO_1
    {
        public string shi1_netname;
        public uint shi1_type;
        public string shi1_remark;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetShareEnum(
        string servername,
        int level,
        out IntPtr bufptr,
        uint prefmaxlen,
        out uint entriesread,
        out uint totalentries,
        ref uint resume_handle);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    private static List<string> EnumerateSmbShares(string ipAddress)
    {
        var shares = new List<string>();
        IntPtr bufPtr = IntPtr.Zero;
        uint resumeHandle = 0;

        try
        {
            int status = NetShareEnum($@"\\{ipAddress}", 1, out bufPtr, 0xFFFFFFFF, out uint read, out _, ref resumeHandle);
            if (status == 0 && bufPtr != IntPtr.Zero)
            {
                int structSize = Marshal.SizeOf<SHARE_INFO_1>();
                IntPtr current = bufPtr;

                for (int i = 0; i < read; i++)
                {
                    SHARE_INFO_1 info = Marshal.PtrToStructure<SHARE_INFO_1>(current);
                    // shi1_type == 0 => Disque partagé (hors partages cachés ADMIN$, C$, IPC$)
                    if ((info.shi1_type & 0xFFFF) == 0 &&
                        !string.IsNullOrWhiteSpace(info.shi1_netname) &&
                        !info.shi1_netname.EndsWith('$'))
                    {
                        shares.Add(info.shi1_netname);
                    }
                    current = IntPtr.Add(current, structSize);
                }
            }
        }
        catch
        {
            // Accès anonyme refusé par l'hôte
        }
        finally
        {
            if (bufPtr != IntPtr.Zero)
                NetApiBufferFree(bufPtr);
        }

        return shares;
    }

    // --- Wake-on-LAN (paquet magique UDP) ---
    public static async Task SendWakeOnLanAsync(string macAddress)
    {
        string clean = new(macAddress.Where(Uri.IsHexDigit).ToArray());
        if (clean.Length != 12)
            throw new ArgumentException("Adresse MAC invalide.");

        byte[] macBytes = Enumerable.Range(0, 6)
            .Select(i => Convert.ToByte(clean.Substring(i * 2, 2), 16))
            .ToArray();

        byte[] packet = new byte[6 + 16 * 6];
        for (int i = 0; i < 6; i++)
            packet[i] = 0xFF;
        for (int i = 1; i <= 16; i++)
            Buffer.BlockCopy(macBytes, 0, packet, i * 6, 6);

        using var udp = new UdpClient { EnableBroadcast = true };
        await udp.SendAsync(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 9));
    }

    // --- Persistance des Favoris ---
    public List<NetworkDeviceNode> LoadFavorites()
    {
        try
        {
            if (!File.Exists(_favoritesFilePath))
                return new List<NetworkDeviceNode>();

            string json = File.ReadAllText(_favoritesFilePath);
            List<FavoriteDeviceDto>? items = JsonSerializer.Deserialize<List<FavoriteDeviceDto>>(json);
            if (items is null)
                return new List<NetworkDeviceNode>();

            return items.Select(dto => new NetworkDeviceNode
            {
                IpAddress = dto.IpAddress,
                IpSortKey = IPAddress.TryParse(dto.IpAddress, out IPAddress? ip) ? BytesToUint(ip.GetAddressBytes()) : 0,
                HostName = dto.HostName,
                Vendor = dto.Vendor,
                MacAddress = dto.MacAddress,
                IsOnline = false,
                IsFavorite = true
            }).ToList();
        }
        catch
        {
            return new List<NetworkDeviceNode>();
        }
    }

    public void SaveFavorites(IEnumerable<NetworkDeviceNode> favorites)
    {
        try
        {
            var dtos = favorites.Select(f => new FavoriteDeviceDto(
                f.IpAddress,
                f.HostName,
                f.Vendor,
                f.MacAddress)).ToList();

            string json = JsonSerializer.Serialize(dtos, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_favoritesFilePath, json);
        }
        catch
        {
            // Ignoré
        }
    }

    private sealed record FavoriteDeviceDto(
        string IpAddress,
        string HostName,
        string Vendor,
        string MacAddress);

    // --- Base Fabricants MAC (OUI courants en parc informatique) ---
    private static readonly Dictionary<string, string> OuiVendors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["90:09:D0"] = "Synology Incorporated",
        ["00:11:32"] = "Synology Incorporated",
        ["24:5E:BE"] = "QNAP Systems, Inc.",
        ["00:08:9B"] = "ICP Electronics Inc.",
        ["80:5E:0C"] = "YEALINK(XIAMEN) NETWORK TECHNOLOGY CO.,LTD.",
        ["00:15:65"] = "YEALINK(XIAMEN) NETWORK TECHNOLOGY CO.,LTD.",
        ["00:80:91"] = "TOKYO ELECTRIC CO.,LTD",
        ["18:EF:3A"] = "Sichuan AI-Link Technology Co., Ltd.",
        ["FC:9D:05"] = "ASUSTek COMPUTER INC.",
        ["00:50:56"] = "VMware, Inc.",
        ["00:0C:29"] = "VMware, Inc.",
        ["00:15:5D"] = "Microsoft Corporation (Hyper-V)",
        ["52:54:00"] = "QEMU / KVM Virtual NIC",
        ["08:00:27"] = "Oracle VirtualBox",
        ["B8:27:EB"] = "Raspberry Pi Foundation",
        ["DC:A6:32"] = "Raspberry Pi Trading Ltd",
        ["E4:5F:01"] = "Raspberry Pi Trading Ltd",
        ["00:09:0F"] = "Fortinet, Inc.",
        ["70:4C:A5"] = "Fortinet, Inc.",
        ["90:6C:AC"] = "Fortinet, Inc.",
        ["24:A4:3C"] = "Ubiquiti Inc",
        ["74:83:C2"] = "Ubiquiti Inc",
        ["F0:9F:C2"] = "Ubiquiti Inc",
        ["18:E8:29"] = "Ubiquiti Inc",
        ["58:D3:49"] = "Ruckus Wireless",
        ["2C:C5:D3"] = "Ruckus Wireless",
        ["00:1A:1E"] = "Aruba, a Hewlett Packard Enterprise Company",
        ["20:4C:03"] = "Aruba, a Hewlett Packard Enterprise Company",
        ["94:B4:0F"] = "Aruba, a Hewlett Packard Enterprise Company",
        ["F4:CE:46"] = "Hewlett Packard",
        ["3C:D9:2B"] = "Hewlett Packard",
        ["D4:C9:EF"] = "Hewlett Packard",
        ["00:14:22"] = "Dell Inc.",
        ["18:03:73"] = "Dell Inc.",
        ["F8:BC:12"] = "Dell Inc.",
        ["B0:83:FE"] = "Dell Inc.",
        ["28:D2:44"] = "Lenovo",
        ["54:EE:75"] = "Lenovo",
        ["98:FA:9B"] = "Lenovo",
        ["00:1B:21"] = "Intel Corporate",
        ["3C:97:0E"] = "Intel Corporate",
        ["8C:EC:4B"] = "Dell / Intel Corporate",
        ["00:E0:4C"] = "Realtek Semiconductor Corp.",
        ["52:54:0A"] = "Realtek Semiconductor Corp.",
        ["30:9C:23"] = "Micro-Star INTL CO., LTD. (MSI)",
        ["D8:5E:D3"] = "GIGA-BYTE TECHNOLOGY CO.,LTD.",
        ["00:1E:58"] = "D-Link Corporation",
        ["1C:7E:E5"] = "D-Link International",
        ["50:C7:BF"] = "TP-Link Corporation Limited",
        ["98:DA:C4"] = "TP-Link Corporation Limited",
        ["C0:06:C3"] = "TP-Link Corporation Limited",
        ["14:0C:76"] = "Freebox SAS",
        ["34:27:92"] = "Freebox SAS",
        ["68:A3:78"] = "Freebox SAS",
        ["E4:9E:12"] = "Freebox SAS",
        ["00:1B:63"] = "Apple, Inc.",
        ["3C:15:C2"] = "Apple, Inc.",
        ["F0:18:98"] = "Apple, Inc.",
        ["AC:CC:8E"] = "Axis Communications AB",
        ["00:40:8C"] = "Axis Communications AB",
        ["44:19:B6"] = "Hangzhou Hikvision Digital Technology Co.,Ltd.",
        ["C0:56:E3"] = "Hangzhou Hikvision Digital Technology Co.,Ltd.",
        ["00:1E:8F"] = "Canon Inc.",
        ["00:80:77"] = "Brother Industries, LTD.",
        ["30:05:5C"] = "Brother Industries, LTD.",
        ["00:26:AB"] = "Seiko Epson Corporation",
        ["44:D2:44"] = "Seiko Epson Corporation",
        ["00:00:74"] = "Ricoh Company, Ltd.",
        ["00:17:C8"] = "Kyocera Display Corporation",
        ["00:00:AA"] = "Xerox Corporation",
        ["00:20:6B"] = "Konica Minolta Holdings, Inc."
    };

    private static string LookupMacVendor(string macAddress)
    {
        if (macAddress.Length < 8)
            return string.Empty;

        string prefix = macAddress[..8];
        return OuiVendors.TryGetValue(prefix, out string? vendor) ? vendor : string.Empty;
    }

    private static uint BytesToUint(byte[] bytes) =>
        ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];

    private static byte[] UintToBytes(uint val) => new[]
    {
        (byte)(val >> 24),
        (byte)(val >> 16),
        (byte)(val >> 8),
        (byte)val
    };

    private static string UintToIp(uint val) => new IPAddress(UintToBytes(val)).ToString();
}