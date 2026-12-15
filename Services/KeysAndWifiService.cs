using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Nunute.Services;

public sealed class WindowsLicenseSnapshot
{
    public string Edition { get; init; } = string.Empty;
    public string ProductId { get; init; } = string.Empty;
    public string InstalledProductKey { get; init; } = string.Empty;
    public string OemBiosProductKey { get; init; } = string.Empty;
    public string ActivationStatus { get; init; } = string.Empty;
}

public sealed class WifiProfileEntry : INotifyPropertyChanged
{
    private bool _revealPassword;

    public string Ssid { get; init; } = string.Empty;
    public string Authentication { get; init; } = string.Empty;
    public string Cipher { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
    public bool HasPassword => !string.IsNullOrWhiteSpace(Password);

    public bool RevealPassword
    {
        get => _revealPassword;
        set
        {
            if (_revealPassword != value)
            {
                _revealPassword = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RevealPassword)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayPassword)));
            }
        }
    }

    public string DisplayPassword
    {
        get
        {
            if (!HasPassword)
                return "—";
            return RevealPassword ? Password : new string('•', Math.Clamp(Password.Length, 8, 16));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public class KeysAndWifiService
{
    public async Task<(WindowsLicenseSnapshot License, List<WifiProfileEntry> WifiProfiles)> CollectAllAsync(bool isFrench)
    {
        Task<WindowsLicenseSnapshot> licTask = CollectWindowsLicenseAsync(isFrench);
        Task<List<WifiProfileEntry>> wifiTask = CollectWifiProfilesAsync(isFrench);
        await Task.WhenAll(licTask, wifiTask);
        return (licTask.Result, wifiTask.Result);
    }

    private static async Task<WindowsLicenseSnapshot> CollectWindowsLicenseAsync(bool isFrench)
    {
        string edition = "Windows";
        string productId = "N/A";
        string installedKey = "N/A";

        try
        {
            using RegistryKey? cvKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (cvKey is not null)
            {
                string rawProd = cvKey.GetValue("ProductName")?.ToString() ?? "Windows";
                string build = cvKey.GetValue("CurrentBuild")?.ToString() ?? string.Empty;
                if (int.TryParse(build, out int b) && b >= 22000 && rawProd.Contains("Windows 10", StringComparison.OrdinalIgnoreCase))
                    rawProd = rawProd.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase);

                edition = rawProd;
                productId = cvKey.GetValue("ProductId")?.ToString() ?? "N/A";

                if (cvKey.GetValue("DigitalProductId") is byte[] dpId && dpId.Length >= 67)
                {
                    string decoded = DecodeWindowsProductKey(dpId);
                    if (!string.IsNullOrWhiteSpace(decoded))
                        installedKey = decoded;
                }
            }
        }
        catch
        {
            // Ignoré
        }

        string oemKey = string.Empty;
        string activationText = isFrench ? "Inconnu" : "Unknown";

        const string psScript = """
            $ErrorActionPreference = 'SilentlyContinue'
            [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
            $sls = Get-CimInstance -ClassName SoftwareLicensingService | Select-Object -First 1
            $slp = Get-CimInstance -ClassName SoftwareLicensingProduct | Where-Object { $_.PartialProductKey -and $_.ApplicationID -eq '55c92734-d682-4d71-983e-d6ec3f16059f' } | Select-Object -First 1
            [PSCustomObject]@{
                OemKey = if ($sls) { $sls.OA3xOriginalProductKey } else { '' }
                Status = if ($slp) { [int]$slp.LicenseStatus } else { -1 }
            } | ConvertTo-Json -Compress
            """;

        try
        {
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psScript));
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                string json = await proc.StandardOutput.ReadToEndAsync(cts.Token);
                await proc.WaitForExitAsync(cts.Token);

                if (!string.IsNullOrWhiteSpace(json))
                {
                    using JsonDocument doc = JsonDocument.Parse(json.Trim());
                    JsonElement root = doc.RootElement;
                    if (root.TryGetProperty("OemKey", out JsonElement ok) && ok.ValueKind == JsonValueKind.String)
                        oemKey = (ok.GetString() ?? string.Empty).Trim();

                    int status = root.TryGetProperty("Status", out JsonElement st) && st.TryGetInt32(out int sVal) ? sVal : -1;
                    activationText = status switch
                    {
                        1 => isFrench ? "Activé (Licence valide)" : "Licensed (Activated)",
                        2 => isFrench ? "Période de grâce initiale" : "OOB Grace period",
                        3 => isFrench ? "Période de grâce supplémentaire" : "OOT Grace period",
                        5 => isFrench ? "Notification (Non activé)" : "Notification (Not activated)",
                        _ => isFrench ? "Licence numérique / KMS" : "Digital License / KMS"
                    };
                }
            }
        }
        catch
        {
            // Ignoré
        }

        if (string.IsNullOrWhiteSpace(oemKey))
            oemKey = isFrench ? "Aucune clé OEM BIOS détectée" : "No OEM BIOS key found";

        return new WindowsLicenseSnapshot
        {
            Edition = edition,
            ProductId = productId,
            InstalledProductKey = installedKey,
            OemBiosProductKey = oemKey,
            ActivationStatus = activationText
        };
    }

    private static string DecodeWindowsProductKey(byte[] digitalProductId)
    {
        const string chars = "BCDFGHJKMPQRTVWXY2346789";
        const int keyOffset = 52;

        byte[] id = (byte[])digitalProductId.Clone();
        bool isWin8OrNewer = ((id[66] / 6) & 1) != 0;
        id[66] = (byte)((id[66] & 0xF7) | ((isWin8OrNewer ? 2 : 0) * 4));

        var decodedChars = new char[25];
        int last = 0;

        for (int i = 24; i >= 0; i--)
        {
            int cur = 0;
            for (int j = 14; j >= 0; j--)
            {
                cur *= 256;
                cur = id[j + keyOffset] + cur;
                id[j + keyOffset] = (byte)(cur / 24);
                cur %= 24;
                last = cur;
            }
            decodedChars[i] = chars[cur];
        }

        string keyPart = new(decodedChars);
        if (isWin8OrNewer)
        {
            string head = keyPart[1..(last + 1)];
            string tail = keyPart[(last + 1)..];
            keyPart = head + "N" + tail;
        }

        if (keyPart.Length < 25)
            return string.Empty;

        return $"{keyPart[0..5]}-{keyPart[5..10]}-{keyPart[10..15]}-{keyPart[15..20]}-{keyPart[20..25]}";
    }

    private static Task<List<WifiProfileEntry>> CollectWifiProfilesAsync(bool isFrench)
    {
        return Task.Run(() =>
        {
            var results = new List<WifiProfileEntry>();
            string profilesOutput = RunNetshUtf8("netsh wlan show profiles");
            if (string.IsNullOrWhiteSpace(profilesOutput))
                return results;

            var ssids = new List<string>();
            foreach (string rawLine in profilesOutput.Split('\n'))
            {
                string line = rawLine.Trim();
                // Correspond à "Profil Tous les utilisateurs : MonWifi" ou "All User Profile : MonWifi"
                Match m = Regex.Match(line, @"^(?:Profil Tous les utilisateurs|All User Profile|Profil utilisateur|User Profile)\s*:\s*(.+)$", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    string ssid = m.Groups[1].Value.Trim();
                    if (!string.IsNullOrWhiteSpace(ssid) && !ssids.Contains(ssid, StringComparer.Ordinal))
                        ssids.Add(ssid);
                }
            }

            foreach (string ssid in ssids)
            {
                string escapedSsid = ssid.Replace("\"", "\\\"");
                string detailOutput = RunNetshUtf8($"netsh wlan show profile name=\"{escapedSsid}\" key=clear");

                string auth = isFrench ? "Inconnue" : "Unknown";
                string cipher = "—";
                string password = string.Empty;

                foreach (string rawLine in detailOutput.Split('\n'))
                {
                    string line = rawLine.Trim();
                    int colonIdx = line.IndexOf(':');
                    if (colonIdx <= 0)
                        continue;

                    string key = line[..colonIdx].Trim();
                    string val = line[(colonIdx + 1)..].Trim();

                    if (key.Equals("Authentification", StringComparison.OrdinalIgnoreCase) ||
                        key.Equals("Authentication", StringComparison.OrdinalIgnoreCase))
                    {
                        auth = val;
                    }
                    else if (key.Equals("Chiffrement", StringComparison.OrdinalIgnoreCase) ||
                             key.Equals("Cipher", StringComparison.OrdinalIgnoreCase))
                    {
                        cipher = val;
                    }
                    else if (key.Equals("Contenu de la clé", StringComparison.OrdinalIgnoreCase) ||
                             key.Equals("Key Content", StringComparison.OrdinalIgnoreCase))
                    {
                        password = val;
                    }
                }

                results.Add(new WifiProfileEntry
                {
                    Ssid = ssid,
                    Authentication = auth,
                    Cipher = cipher,
                    Password = password
                });
            }

            return results.OrderBy(w => w.Ssid, StringComparer.OrdinalIgnoreCase).ToList();
        });
    }

    private static string RunNetshUtf8(string netshCommand)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"chcp 65001 >nul && {netshCommand}\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            using var proc = Process.Start(psi);
            if (proc is null)
                return string.Empty;

            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(5000);
            return output;
        }
        catch
        {
            return string.Empty;
        }
    }
}