using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text.Json;

namespace Nunute.Services;

public sealed class NetworkAdapterSummary
{
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string MacAddress { get; init; } = string.Empty;
    public bool IsUp { get; init; }
    public bool IsDhcpEnabled { get; init; }
    public string CurrentIp { get; init; } = "—";
    public string CurrentMask { get; init; } = "—";
    public string CurrentGateway { get; init; } = "—";
    public string CurrentPrimaryDns { get; init; } = "—";
    public string CurrentSecondaryDns { get; init; } = string.Empty;
    public string DisplayTitle { get; init; } = string.Empty;

    public string CurrentDnsDisplay => string.IsNullOrWhiteSpace(CurrentSecondaryDns)
        ? CurrentPrimaryDns
        : $"{CurrentPrimaryDns}, {CurrentSecondaryDns}";
}

public sealed class SavedIpProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ProfileName { get; set; } = string.Empty;
    public string IpAddress { get; set; } = string.Empty;
    public string SubnetMask { get; set; } = "255.255.255.0";
    public string Gateway { get; set; } = string.Empty;
    public string PrimaryDns { get; set; } = string.Empty;
    public string SecondaryDns { get; set; } = string.Empty;

    public string DnsSummary => string.IsNullOrWhiteSpace(SecondaryDns)
        ? (string.IsNullOrWhiteSpace(PrimaryDns) ? "—" : PrimaryDns)
        : $"{PrimaryDns} / {SecondaryDns}";
}

public class IpProfileSwitcherService
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true
    };

    public static bool IsAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static string ResolveProfilesFilePath()
    {
        // Privilégier le stockage portable à côté de Nunute.exe (clé USB)
        string portablePath = Path.Combine(AppContext.BaseDirectory, "ip-profiles.json");
        try
        {
            if (File.Exists(portablePath))
                return portablePath;

            string probe = Path.Combine(AppContext.BaseDirectory, $".write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
            return portablePath;
        }
        catch
        {
            string appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Nunute");
            Directory.CreateDirectory(appDataDir);
            return Path.Combine(appDataDir, "ip-profiles.json");
        }
    }

    public List<SavedIpProfile> LoadProfiles()
    {
        string path = ResolveProfilesFilePath();
        try
        {
            if (!File.Exists(path))
                return new List<SavedIpProfile>();

            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<List<SavedIpProfile>>(json, JsonOpts) ?? new List<SavedIpProfile>();
        }
        catch
        {
            return new List<SavedIpProfile>();
        }
    }

    public void SaveProfiles(IEnumerable<SavedIpProfile> profiles)
    {
        string path = ResolveProfilesFilePath();
        string json = JsonSerializer.Serialize(profiles.ToList(), JsonOpts);
        File.WriteAllText(path, json);
    }

    public Task<List<NetworkAdapterSummary>> GetNetworkAdaptersAsync(bool isFrench)
    {
        return Task.Run(() =>
        {
            var result = new List<NetworkAdapterSummary>();

            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet))
                    continue;

                if (nic.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) &&
                    nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                IPInterfaceProperties ipProps = nic.GetIPProperties();
                IPv4InterfaceProperties? ipv4Props = null;
                try { ipv4Props = ipProps.GetIPv4Properties(); } catch { }

                UnicastIPAddressInformation? unicast = ipProps.UnicastAddresses
                    .FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);

                string ip = unicast?.Address.ToString() ?? "—";
                string mask = unicast?.IPv4Mask?.ToString() ?? "—";

                GatewayIPAddressInformation? gwInfo = ipProps.GatewayAddresses
                    .FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork);
                string gw = gwInfo?.Address.ToString() ?? "—";

                var dnsList = ipProps.DnsAddresses
                    .Where(d => d.AddressFamily == AddressFamily.InterNetwork)
                    .Select(d => d.ToString())
                    .ToList();

                string dns1 = dnsList.Count > 0 ? dnsList[0] : "—";
                string dns2 = dnsList.Count > 1 ? dnsList[1] : string.Empty;

                string macRaw = nic.GetPhysicalAddress().ToString();
                string mac = macRaw.Length == 12
                    ? string.Join(":", Enumerable.Range(0, 6).Select(i => macRaw.Substring(i * 2, 2)))
                    : "—";

                bool isUp = nic.OperationalStatus == OperationalStatus.Up;
                string statusText = isUp
                    ? (isFrench ? "Connecté" : "Connected")
                    : (isFrench ? "Déconnecté" : "Disconnected");

                result.Add(new NetworkAdapterSummary
                {
                    Name = nic.Name,
                    Description = nic.Description,
                    MacAddress = mac,
                    IsUp = isUp,
                    IsDhcpEnabled = ipv4Props?.IsDhcpEnabled ?? false,
                    CurrentIp = ip,
                    CurrentMask = mask,
                    CurrentGateway = gw,
                    CurrentPrimaryDns = dns1,
                    CurrentSecondaryDns = dns2,
                    DisplayTitle = $"{nic.Name} — {nic.Description} [{statusText}]"
                });
            }

            return result
                .OrderByDescending(a => a.IsUp)
                .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        });
    }

    public Task<(bool Success, string ErrorMessage)> ApplyStaticProfileAsync(
        string interfaceName,
        SavedIpProfile profile,
        bool isFrench)
    {
        return Task.Run(() =>
        {
            string iface = interfaceName.Replace("\"", "\\\"");
            var commands = new List<string>();

            if (!string.IsNullOrWhiteSpace(profile.Gateway))
                commands.Add($"netsh interface ip set address name=\"{iface}\" source=static addr={profile.IpAddress} mask={profile.SubnetMask} gateway={profile.Gateway} gwmetric=1");
            else
                commands.Add($"netsh interface ip set address name=\"{iface}\" source=static addr={profile.IpAddress} mask={profile.SubnetMask}");

            if (!string.IsNullOrWhiteSpace(profile.PrimaryDns))
            {
                commands.Add($"netsh interface ip set dns name=\"{iface}\" source=static addr={profile.PrimaryDns} register=primary");
                if (!string.IsNullOrWhiteSpace(profile.SecondaryDns))
                    commands.Add($"netsh interface ip add dns name=\"{iface}\" addr={profile.SecondaryDns} index=2");
            }
            else
            {
                commands.Add($"netsh interface ip set dns name=\"{iface}\" source=dhcp");
            }

            return ExecuteNetshBatch(commands, isFrench);
        });
    }

    public Task<(bool Success, string ErrorMessage)> ApplyDhcpAsync(
        string interfaceName,
        bool isFrench)
    {
        return Task.Run(() =>
        {
            string iface = interfaceName.Replace("\"", "\\\"");
            var commands = new List<string>
            {
                $"netsh interface ip set address name=\"{iface}\" source=dhcp",
                $"netsh interface ip set dns name=\"{iface}\" source=dhcp"
            };

            return ExecuteNetshBatch(commands, isFrench);
        });
    }

    private static (bool Success, string ErrorMessage) ExecuteNetshBatch(List<string> commands, bool isFrench)
    {
        string joined = string.Join(" && ", commands);
        try
        {
            if (IsAdministrator())
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c {joined}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using Process? proc = Process.Start(psi);
                if (proc is null)
                    return (false, "cmd.exe introuvable.");

                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit(10000);

                if (proc.ExitCode != 0)
                {
                    string err = !string.IsNullOrWhiteSpace(stderr) ? stderr.Trim() : stdout.Trim();
                    return (false, string.IsNullOrWhiteSpace(err) ? $"Erreur netsh ({proc.ExitCode})" : err);
                }

                return (true, string.Empty);
            }
            else
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c {joined}",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using Process? proc = Process.Start(psi);
                if (proc is null)
                    return (false, isFrench ? "Élévation UAC annulée." : "UAC elevation cancelled.");

                proc.WaitForExit(15000);
                return proc.ExitCode == 0
                    ? (true, string.Empty)
                    : (false, isFrench ? $"Échec de la configuration IP (code {proc.ExitCode})." : $"IP configuration failed (exit code {proc.ExitCode}).");
            }
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<string> TestConnectivityAsync(string gatewayIp, bool isFrench)
    {
        using var ping = new Ping();
        var results = new List<string>();

        if (!string.IsNullOrWhiteSpace(gatewayIp) && gatewayIp != "—" && IPAddress.TryParse(gatewayIp, out _))
        {
            try
            {
                PingReply gwReply = await ping.SendPingAsync(gatewayIp, 1500);
                results.Add(gwReply.Status == IPStatus.Success
                    ? (isFrench ? $"Passerelle ({gatewayIp}) : OK ({gwReply.RoundtripTime} ms)" : $"Gateway ({gatewayIp}): OK ({gwReply.RoundtripTime} ms)")
                    : (isFrench ? $"Passerelle ({gatewayIp}) : Échec ({gwReply.Status})" : $"Gateway ({gatewayIp}): Failed ({gwReply.Status})"));
            }
            catch
            {
                results.Add(isFrench ? $"Passerelle ({gatewayIp}) : Injoignable" : $"Gateway ({gatewayIp}): Unreachable");
            }
        }

        try
        {
            PingReply wanReply = await ping.SendPingAsync("1.1.1.1", 1500);
            results.Add(wanReply.Status == IPStatus.Success
                ? $"Internet (1.1.1.1) : OK ({wanReply.RoundtripTime} ms)"
                : $"Internet (1.1.1.1) : {wanReply.Status}");
        }
        catch
        {
            results.Add(isFrench ? "Internet (1.1.1.1) : Hors ligne" : "Internet (1.1.1.1): Offline");
        }

        return string.Join("   |   ", results);
    }
}