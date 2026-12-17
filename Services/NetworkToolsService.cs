using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Nunute.Services;

public sealed record BroadcastTargetOption(
    string DisplayLabel,
    string BroadcastAddress,
    string? LocalBindAddress);

public sealed class WolHostItem
{
    public string Label { get; init; } = string.Empty;
    public string MacAddress { get; init; } = string.Empty;
    public string BroadcastAddress { get; init; } = "255.255.255.255";
    public int Port { get; init; } = 9;

    public string Subtitle => $"{MacAddress}  •  {BroadcastAddress}:{Port}";
}

public sealed class TcpPortCheckResult
{
    public int Port { get; init; }
    public string ServiceName { get; init; } = "—";
    public bool IsOpen { get; init; }
    public string StatusLabel { get; init; } = string.Empty;
    public string ColorHex { get; init; } = "#94A3B8";
    public long? LatencyMs { get; init; }

    public string LatencyText => LatencyMs.HasValue ? $"{LatencyMs.Value} ms" : "—";
}

public sealed class DnsCheckResult
{
    public string ServerLabel { get; init; } = string.Empty;
    public string ServerIp { get; init; } = string.Empty;
    public bool Succeeded { get; init; }
    public string StatusLabel { get; init; } = string.Empty;
    public string ColorHex { get; init; } = "#94A3B8";
    public List<string> Addresses { get; init; } = new();
    public uint? MinTtlSeconds { get; init; }
    public long LatencyMs { get; init; }

    public string AddressesText => Addresses.Count > 0 ? string.Join(", ", Addresses) : "—";
    public string TtlText => MinTtlSeconds.HasValue ? $"{MinTtlSeconds.Value} s" : "—";
    public string LatencyText => $"{LatencyMs} ms";
    public string NormalizedKey => string.Join('|', Addresses.OrderBy(a => a, StringComparer.Ordinal));
}

public sealed class NetworkToolsService
{
    private const string WolHostsFileName = "nunute-wol-hosts.json";
    private const int DnsPort = 53;
    private const int DnsTimeoutMs = 2500;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly Dictionary<int, string> KnownTcpPorts = new()
    {
        [21] = "FTP",
        [22] = "SSH",
        [23] = "Telnet",
        [25] = "SMTP",
        [53] = "DNS",
        [80] = "HTTP",
        [110] = "POP3",
        [135] = "RPC",
        [139] = "NetBIOS",
        [143] = "IMAP",
        [389] = "LDAP",
        [443] = "HTTPS",
        [445] = "SMB",
        [515] = "LPD",
        [631] = "IPP",
        [993] = "IMAPS",
        [995] = "POP3S",
        [1433] = "SQL Server",
        [3306] = "MySQL/MariaDB",
        [3389] = "RDP",
        [5432] = "PostgreSQL",
        [5900] = "VNC",
        [5985] = "WinRM HTTP",
        [5986] = "WinRM HTTPS",
        [8080] = "HTTP Alt",
        [8443] = "HTTPS Alt",
        [9100] = "RAW JetDirect"
    };

    #region Wake-on-LAN

    public static bool TryNormalizeMac(string rawMac, out string canonicalMac, out byte[] macBytes)
    {
        canonicalMac = string.Empty;
        macBytes = Array.Empty<byte>();

        if (string.IsNullOrWhiteSpace(rawMac))
            return false;

        string hex = Regex.Replace(rawMac.Trim(), @"[:\-\.\s]+", string.Empty);
        if (hex.Length != 12 || !Regex.IsMatch(hex, @"^[0-9A-Fa-f]{12}$"))
            return false;

        macBytes = Convert.FromHexString(hex);
        canonicalMac = string.Join(':', macBytes.Select(b => b.ToString("X2")));
        return true;
    }

    public List<BroadcastTargetOption> GetBroadcastOptions()
    {
        var list = new List<BroadcastTargetOption>
        {
            new("Broadcast global (255.255.255.255)", "255.255.255.255", null)
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                IPInterfaceProperties props = nic.GetIPProperties();
                foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask is null)
                        continue;

                    byte[] ipBytes = ua.Address.GetAddressBytes();
                    byte[] maskBytes = ua.IPv4Mask.GetAddressBytes();
                    if (ipBytes.Length != 4 || maskBytes.Length != 4)
                        continue;

                    if (maskBytes.All(b => b == 0) || maskBytes.All(b => b == 255))
                        continue;

                    byte[] bcBytes = new byte[4];
                    for (int i = 0; i < 4; i++)
                        bcBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);

                    string bcStr = new IPAddress(bcBytes).ToString();
                    string bindStr = ua.Address.ToString();
                    string dedupKey = $"{bcStr}|{bindStr}";
                    if (!seen.Add(dedupKey))
                        continue;

                    list.Add(new BroadcastTargetOption($"{bcStr} — {nic.Name} ({bindStr})", bcStr, bindStr));
                }
            }
        }
        catch { }

        return list;
    }

    public async Task<(bool Ok, string Message)> SendMagicPacketAsync(
        string rawMac,
        string rawBroadcastIp,
        int port,
        int repeatCount,
        string? localBindIp,
        CancellationToken ct)
    {
        if (!TryNormalizeMac(rawMac, out string canonicalMac, out byte[] macBytes))
            return (false, "Adresse MAC invalide (format attendu : AA:BB:CC:DD:EE:FF).");

        if (!IPAddress.TryParse(rawBroadcastIp.Trim(), out IPAddress? targetIp) ||
            targetIp.AddressFamily != AddressFamily.InterNetwork)
        {
            return (false, "Adresse IP / broadcast cible invalide (IPv4 attendue).");
        }

        if (port < 1 || port > 65535)
            return (false, "Port UDP invalide (1 à 65535).");

        int safeRepeat = Math.Clamp(repeatCount, 1, 5);
        byte[] packet = new byte[6 + 16 * 6];
        for (int i = 0; i < 6; i++)
            packet[i] = 0xFF;
        for (int i = 0; i < 16; i++)
            Buffer.BlockCopy(macBytes, 0, packet, 6 + i * 6, 6);

        try
        {
            IPAddress? bindAddr = null;
            if (!string.IsNullOrWhiteSpace(localBindIp) &&
                IPAddress.TryParse(localBindIp, out IPAddress? parsedBind) &&
                parsedBind.AddressFamily == AddressFamily.InterNetwork)
            {
                bindAddr = parsedBind;
            }

            using var udp = bindAddr is not null
                ? new UdpClient(new IPEndPoint(bindAddr, 0))
                : new UdpClient(AddressFamily.InterNetwork);

            udp.EnableBroadcast = true;
            var endpoint = new IPEndPoint(targetIp, port);

            for (int n = 0; n < safeRepeat; n++)
            {
                ct.ThrowIfCancellationRequested();
                await udp.SendAsync(packet, endpoint, ct);
                if (n < safeRepeat - 1)
                    await Task.Delay(120, ct);
            }

            App.Logs.Info($"[Réseau] Wake-on-LAN envoyé ({safeRepeat}x) vers {canonicalMac} via {targetIp}:{port}.");
            return (true, $"{safeRepeat} paquet(s) magique(s) envoyé(s) vers {canonicalMac} ({targetIp}:{port}).");
        }
        catch (OperationCanceledException)
        {
            return (false, "Envoi Wake-on-LAN annulé.");
        }
        catch (Exception ex)
        {
            return (false, $"Échec de l'envoi UDP : {ex.Message}");
        }
    }

    public List<WolHostItem> LoadSavedHosts()
    {
        foreach (string path in GetWolStorageCandidates())
        {
            try
            {
                if (!File.Exists(path))
                    continue;

                string json = File.ReadAllText(path, Encoding.UTF8);
                var items = JsonSerializer.Deserialize<List<WolHostItem>>(json);
                if (items is not null)
                    return items;
            }
            catch { }
        }

        return new List<WolHostItem>();
    }

    public string? SaveHosts(IReadOnlyList<WolHostItem> hosts)
    {
        string json = JsonSerializer.Serialize(hosts, JsonOptions);
        foreach (string path in GetWolStorageCandidates())
        {
            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                File.WriteAllText(path, json, Encoding.UTF8);
                return path;
            }
            catch { }
        }

        return null;
    }

    private static IEnumerable<string> GetWolStorageCandidates()
    {
        yield return Path.Combine(AppContext.BaseDirectory, WolHostsFileName);
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Nunute",
            WolHostsFileName);
    }

    #endregion

    #region Ping & Ports TCP

    public async Task<(bool Success, long RttMs, string StatusText, string? ResolvedIp)> SendSinglePingAsync(
        string host,
        int timeoutMs,
        CancellationToken ct)
    {
        string cleanHost = CleanHostInput(host);
        if (string.IsNullOrWhiteSpace(cleanHost))
            return (false, 0, "Hôte vide", null);

        using var ping = new Ping();
        using CancellationTokenRegistration reg = ct.Register(() =>
        {
            try { ping.SendAsyncCancel(); } catch { }
        });

        try
        {
            PingReply reply = await ping.SendPingAsync(cleanHost, Math.Clamp(timeoutMs, 250, 5000));
            ct.ThrowIfCancellationRequested();

            if (reply.Status == IPStatus.Success)
                return (true, reply.RoundtripTime, "OK", reply.Address?.ToString());

            return (false, 0, reply.Status.ToString(), reply.Address?.ToString());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PingException ex)
        {
            string msg = ex.InnerException?.Message ?? ex.Message;
            return (false, 0, msg, null);
        }
        catch (Exception ex)
        {
            return (false, 0, ex.Message, null);
        }
    }

    public static List<int> ParsePortList(string rawPorts)
    {
        var ports = new List<int>();
        var seen = new HashSet<int>();

        foreach (string token in rawPorts.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(token.Trim(), out int port) && port >= 1 && port <= 65535 && seen.Add(port))
            {
                ports.Add(port);
                if (ports.Count >= 64)
                    break;
            }
        }

        return ports;
    }

    public async Task<List<TcpPortCheckResult>> CheckTcpPortsAsync(
        string host,
        IReadOnlyList<int> ports,
        int timeoutMs,
        CancellationToken ct)
    {
        string cleanHost = CleanHostInput(host);
        if (string.IsNullOrWhiteSpace(cleanHost))
            throw new ArgumentException("Indiquez une adresse IP ou un nom d'hôte.");

        using var gate = new SemaphoreSlim(12);
        var tasks = ports.Select(async port =>
        {
            await gate.WaitAsync(ct);
            try
            {
                return await CheckSingleTcpPortAsync(cleanHost, port, timeoutMs, ct);
            }
            finally
            {
                gate.Release();
            }
        });

        TcpPortCheckResult[] results = await Task.WhenAll(tasks);
        return results.OrderBy(r => r.Port).ToList();
    }

    private static async Task<TcpPortCheckResult> CheckSingleTcpPortAsync(
        string host,
        int port,
        int timeoutMs,
        CancellationToken outerCt)
    {
        KnownTcpPorts.TryGetValue(port, out string? svc);
        var sw = Stopwatch.StartNew();

        using var client = new TcpClient();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        linked.CancelAfter(Math.Clamp(timeoutMs, 300, 6000));

        try
        {
            await client.ConnectAsync(host, port, linked.Token);
            sw.Stop();
            return new TcpPortCheckResult
            {
                Port = port,
                ServiceName = svc ?? "TCP",
                IsOpen = true,
                StatusLabel = "Ouvert",
                ColorHex = "#22C55E",
                LatencyMs = sw.ElapsedMilliseconds
            };
        }
        catch (OperationCanceledException) when (!outerCt.IsCancellationRequested)
        {
            sw.Stop();
            return new TcpPortCheckResult
            {
                Port = port,
                ServiceName = svc ?? "TCP",
                IsOpen = false,
                StatusLabel = "Filtré / Timeout",
                ColorHex = "#F59E0B",
                LatencyMs = sw.ElapsedMilliseconds
            };
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
        {
            sw.Stop();
            return new TcpPortCheckResult
            {
                Port = port,
                ServiceName = svc ?? "TCP",
                IsOpen = false,
                StatusLabel = "Fermé (refusé)",
                ColorHex = "#94A3B8",
                LatencyMs = sw.ElapsedMilliseconds
            };
        }
        catch (SocketException ex)
        {
            sw.Stop();
            return new TcpPortCheckResult
            {
                Port = port,
                ServiceName = svc ?? "TCP",
                IsOpen = false,
                StatusLabel = ex.SocketErrorCode.ToString(),
                ColorHex = "#EF4444",
                LatencyMs = null
            };
        }
    }

    #endregion

    #region Comparaison DNS (RFC 1035 UDP)

    public List<string> GetSystemDnsServers()
    {
        var servers = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (IPAddress dns in nic.GetIPProperties().DnsAddresses)
                {
                    if (dns.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    string s = dns.ToString();
                    if (seen.Add(s))
                        servers.Add(s);
                }
            }
        }
        catch { }

        return servers;
    }

    public async Task<List<DnsCheckResult>> CompareDnsAsync(
        string rawDomain,
        string? customServerIp,
        CancellationToken ct)
    {
        string domain = NormalizeDomainName(rawDomain);
        if (string.IsNullOrWhiteSpace(domain))
            throw new ArgumentException("Nom de domaine invalide.");

        var targets = new List<(string Label, string Ip)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string sysDns in GetSystemDnsServers().Take(2))
        {
            if (seen.Add(sysDns))
                targets.Add(("Système / DHCP", sysDns));
        }

        foreach (var pub in new (string Label, string Ip)[]
        {
            ("Cloudflare", "1.1.1.1"),
            ("Google", "8.8.8.8"),
            ("Quad9", "9.9.9.9")
        })
        {
            if (seen.Add(pub.Ip))
                targets.Add(pub);
        }

        if (!string.IsNullOrWhiteSpace(customServerIp))
        {
            if (IPAddress.TryParse(customServerIp.Trim(), out IPAddress? parsed) &&
                parsed.AddressFamily == AddressFamily.InterNetwork &&
                seen.Add(parsed.ToString()))
            {
                targets.Add(("Personnalisé", parsed.ToString()));
            }
            else if (!seen.Contains(customServerIp.Trim()))
            {
                throw new ArgumentException($"Serveur DNS personnalisé invalide : {customServerIp}");
            }
        }

        var tasks = targets.Select(t => QueryDnsARecordsAsync(t.Label, t.Ip, domain, ct));
        DnsCheckResult[] results = await Task.WhenAll(tasks);
        return results.ToList();
    }

    public async Task<(bool Ok, string Message)> FlushDnsCacheAsync(CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "ipconfig.exe"),
                Arguments = "/flushdns",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc is null)
                return (false, "Impossible d'exécuter ipconfig.exe.");

            await proc.WaitForExitAsync(ct);
            App.Logs.Info($"[Réseau] ipconfig /flushdns exécuté (code {proc.ExitCode}).");

            return proc.ExitCode == 0
                ? (true, "Cache DNS Windows vidé.")
                : (false, $"ipconfig /flushdns a retourné le code {proc.ExitCode}.");
        }
        catch (Exception ex)
        {
            return (false, $"Erreur lors du vidage du cache DNS : {ex.Message}");
        }
    }

    private static async Task<DnsCheckResult> QueryDnsARecordsAsync(
        string serverLabel,
        string serverIp,
        string asciiDomain,
        CancellationToken outerCt)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            byte[] query = BuildDnsQueryPacket(asciiDomain, out ushort txId);
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            var endpoint = new IPEndPoint(IPAddress.Parse(serverIp), DnsPort);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
            timeoutCts.CancelAfter(DnsTimeoutMs);

            await udp.SendAsync(query, endpoint, timeoutCts.Token);
            UdpReceiveResult received = await udp.ReceiveAsync(timeoutCts.Token);
            sw.Stop();

            return ParseDnsResponse(serverLabel, serverIp, received.Buffer, txId, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!outerCt.IsCancellationRequested)
        {
            sw.Stop();
            return new DnsCheckResult
            {
                ServerLabel = serverLabel,
                ServerIp = serverIp,
                Succeeded = false,
                StatusLabel = "Timeout",
                ColorHex = "#F59E0B",
                LatencyMs = sw.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new DnsCheckResult
            {
                ServerLabel = serverLabel,
                ServerIp = serverIp,
                Succeeded = false,
                StatusLabel = ex.GetType().Name,
                ColorHex = "#EF4444",
                LatencyMs = sw.ElapsedMilliseconds
            };
        }
    }

    private static byte[] BuildDnsQueryPacket(string asciiDomain, out ushort txId)
    {
        txId = (ushort)Random.Shared.Next(1, 65535);
        using var ms = new MemoryStream(64);
        using var bw = new BinaryWriter(ms);

        // En-tête DNS (12 octets)
        bw.Write((byte)(txId >> 8));
        bw.Write((byte)(txId & 0xFF));
        bw.Write((byte)0x01); // RD = 1 (récursion demandée)
        bw.Write((byte)0x00);
        bw.Write((byte)0x00); bw.Write((byte)0x01); // QDCOUNT = 1
        bw.Write((byte)0x00); bw.Write((byte)0x00); // ANCOUNT
        bw.Write((byte)0x00); bw.Write((byte)0x00); // NSCOUNT
        bw.Write((byte)0x00); bw.Write((byte)0x00); // ARCOUNT

        foreach (string label in asciiDomain.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            byte[] labelBytes = Encoding.ASCII.GetBytes(label);
            if (labelBytes.Length == 0 || labelBytes.Length > 63)
                throw new ArgumentException($"Segment DNS invalide : {label}");

            bw.Write((byte)labelBytes.Length);
            bw.Write(labelBytes);
        }

        bw.Write((byte)0x00); // Fin de QNAME
        bw.Write((byte)0x00); bw.Write((byte)0x01); // QTYPE = A
        bw.Write((byte)0x00); bw.Write((byte)0x01); // QCLASS = IN

        return ms.ToArray();
    }

    private static DnsCheckResult ParseDnsResponse(
        string serverLabel,
        string serverIp,
        byte[] buf,
        ushort expectedTxId,
        long latencyMs)
    {
        if (buf.Length < 12)
        {
            return new DnsCheckResult
            {
                ServerLabel = serverLabel,
                ServerIp = serverIp,
                Succeeded = false,
                StatusLabel = "Réponse tronquée",
                ColorHex = "#EF4444",
                LatencyMs = latencyMs
            };
        }

        ushort respTxId = ReadUInt16BE(buf, 0);
        if (respTxId != expectedTxId)
        {
            return new DnsCheckResult
            {
                ServerLabel = serverLabel,
                ServerIp = serverIp,
                Succeeded = false,
                StatusLabel = "ID incohérent",
                ColorHex = "#EF4444",
                LatencyMs = latencyMs
            };
        }

        int rcode = buf[3] & 0x0F;
        ushort qdCount = ReadUInt16BE(buf, 4);
        ushort anCount = ReadUInt16BE(buf, 6);

        if (rcode != 0)
        {
            string label = rcode switch
            {
                2 => "SERVFAIL",
                3 => "NXDOMAIN",
                5 => "REFUSED",
                _ => $"RCODE {rcode}"
            };

            return new DnsCheckResult
            {
                ServerLabel = serverLabel,
                ServerIp = serverIp,
                Succeeded = false,
                StatusLabel = label,
                ColorHex = rcode == 3 ? "#F59E0B" : "#EF4444",
                LatencyMs = latencyMs
            };
        }

        int offset = 12;
        for (int q = 0; q < qdCount; q++)
        {
            if (!SkipDnsName(buf, ref offset) || offset + 4 > buf.Length)
                break;
            offset += 4;
        }

        var ips = new List<string>();
        uint? minTtl = null;

        for (int a = 0; a < anCount; a++)
        {
            if (!SkipDnsName(buf, ref offset) || offset + 10 > buf.Length)
                break;

            ushort type = ReadUInt16BE(buf, offset);
            ushort cls = ReadUInt16BE(buf, offset + 2);
            uint ttl = ReadUInt32BE(buf, offset + 4);
            ushort rdLen = ReadUInt16BE(buf, offset + 8);
            offset += 10;

            if (offset + rdLen > buf.Length)
                break;

            if (type == 1 && cls == 1 && rdLen == 4)
            {
                ips.Add(new IPAddress(buf.AsSpan(offset, 4)).ToString());
                minTtl = minTtl.HasValue ? Math.Min(minTtl.Value, ttl) : ttl;
            }

            offset += rdLen;
        }

        if (ips.Count == 0)
        {
            return new DnsCheckResult
            {
                ServerLabel = serverLabel,
                ServerIp = serverIp,
                Succeeded = false,
                StatusLabel = "Aucun enr. A",
                ColorHex = "#F59E0B",
                LatencyMs = latencyMs
            };
        }

        return new DnsCheckResult
        {
            ServerLabel = serverLabel,
            ServerIp = serverIp,
            Succeeded = true,
            StatusLabel = "OK",
            ColorHex = "#22C55E",
            Addresses = ips,
            MinTtlSeconds = minTtl,
            LatencyMs = latencyMs
        };
    }

    private static bool SkipDnsName(byte[] buf, ref int offset)
    {
        int steps = 0;
        while (offset < buf.Length && steps < 128)
        {
            steps++;
            byte len = buf[offset];
            if (len == 0)
            {
                offset++;
                return true;
            }

            if ((len & 0xC0) == 0xC0)
            {
                if (offset + 1 >= buf.Length)
                    return false;
                offset += 2;
                return true;
            }

            if ((len & 0xC0) != 0)
                return false;

            offset += 1 + len;
            if (offset > buf.Length)
                return false;
        }

        return false;
    }

    private static ushort ReadUInt16BE(byte[] buf, int offset) =>
        (ushort)((buf[offset] << 8) | buf[offset + 1]);

    private static uint ReadUInt32BE(byte[] buf, int offset) =>
        ((uint)buf[offset] << 24) |
        ((uint)buf[offset + 1] << 16) |
        ((uint)buf[offset + 2] << 8) |
        buf[offset + 3];

    private static string CleanHostInput(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
            return uri.Host;

        int slashIdx = trimmed.IndexOfAny(['/', '?', '#']);
        if (slashIdx > 0)
            trimmed = trimmed[..slashIdx];

        return trimmed.Trim();
    }

    private static string NormalizeDomainName(string raw)
    {
        string host = CleanHostInput(raw).TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253)
            return string.Empty;

        try
        {
            var idn = new IdnMapping();
            return idn.GetAscii(host);
        }
        catch
        {
            return string.Empty;
        }
    }

    #endregion
}