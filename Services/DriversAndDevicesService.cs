using System.Diagnostics;
using System.IO;
using System.Management;
using System.Security.Principal;
using System.Text;
using System.Windows.Media;

namespace Nunute.Services;

public sealed class PnpDeviceEntry
{
    public string Name { get; init; } = string.Empty;
    public string DeviceId { get; init; } = string.Empty;
    public string PrimaryHardwareId { get; init; } = string.Empty;
    public string Manufacturer { get; init; } = string.Empty;
    public string PnpClass { get; init; } = string.Empty;
    public int ErrorCode { get; init; }
    public string StatusLabel { get; init; } = string.Empty;
    public bool HasError => ErrorCode != 0;

    public Brush StatusBrush => HasError
        ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
        : new SolidColorBrush(Color.FromRgb(34, 197, 94));
}

public sealed class SignedDriverEntry
{
    public string DeviceName { get; init; } = string.Empty;
    public string DriverVersion { get; init; } = string.Empty;
    public string DriverDateFormatted { get; init; } = string.Empty;
    public string ProviderName { get; init; } = string.Empty;
    public string DeviceClass { get; init; } = string.Empty;
    public string InfName { get; init; } = string.Empty;
    public bool IsThirdParty { get; init; }
}

public sealed class DriversAndDevicesSnapshot
{
    public List<PnpDeviceEntry> Devices { get; init; } = new();
    public List<SignedDriverEntry> Drivers { get; init; } = new();
    public int ErrorDevicesCount => Devices.Count(d => d.HasError);
    public int ThirdPartyDriversCount => Drivers.Count(d => d.IsThirdParty);
}

public class DriversAndDevicesService
{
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

    public Task<DriversAndDevicesSnapshot> LoadSnapshotAsync(bool isFrench)
    {
        return Task.Run(() =>
        {
            List<PnpDeviceEntry> devices = QueryPnpDevices(isFrench);
            List<SignedDriverEntry> drivers = QuerySignedDrivers();

            return new DriversAndDevicesSnapshot
            {
                Devices = devices,
                Drivers = drivers
            };
        });
    }

    private static List<PnpDeviceEntry> QueryPnpDevices(bool isFrench)
    {
        var list = new List<PnpDeviceEntry>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, DeviceID, HardwareID, Manufacturer, PNPClass, ConfigManagerErrorCode FROM Win32_PnPEntity");

            foreach (ManagementBaseObject obj in searcher.Get())
            {
                string name = obj["Name"]?.ToString()?.Trim() ?? string.Empty;
                string devId = obj["DeviceID"]?.ToString()?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(devId))
                    continue;

                if (string.IsNullOrWhiteSpace(name))
                    name = devId;

                int errCode = 0;
                if (obj["ConfigManagerErrorCode"] is uint rawCode)
                    errCode = (int)rawCode;

                string hwId = devId;
                if (obj["HardwareID"] is string[] hwIds && hwIds.Length > 0 && !string.IsNullOrWhiteSpace(hwIds[0]))
                    hwId = hwIds[0].Trim();

                string manufacturer = obj["Manufacturer"]?.ToString()?.Trim() ?? "—";
                string pnpClass = obj["PNPClass"]?.ToString()?.Trim() ?? "—";

                list.Add(new PnpDeviceEntry
                {
                    Name = name,
                    DeviceId = devId,
                    PrimaryHardwareId = hwId,
                    Manufacturer = string.IsNullOrWhiteSpace(manufacturer) ? "—" : manufacturer,
                    PnpClass = string.IsNullOrWhiteSpace(pnpClass) ? "—" : pnpClass,
                    ErrorCode = errCode,
                    StatusLabel = FormatDeviceError(errCode, isFrench)
                });
            }
        }
        catch
        {
            // Ignoré
        }

        return list
            .OrderByDescending(d => d.HasError)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<SignedDriverEntry> QuerySignedDrivers()
    {
        var list = new List<SignedDriverEntry>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT DeviceName, DriverVersion, DriverDate, DriverProviderName, DeviceClass, InfName FROM Win32_PnPSignedDriver");

            foreach (ManagementBaseObject obj in searcher.Get())
            {
                string devName = obj["DeviceName"]?.ToString()?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(devName))
                    continue;

                string provider = obj["DriverProviderName"]?.ToString()?.Trim() ?? "—";
                string version = obj["DriverVersion"]?.ToString()?.Trim() ?? "—";
                string devClass = obj["DeviceClass"]?.ToString()?.Trim() ?? "—";
                string infName = obj["InfName"]?.ToString()?.Trim() ?? "—";
                string rawDate = obj["DriverDate"]?.ToString() ?? string.Empty;

                string formattedDate = "—";
                if (rawDate.Length >= 8)
                {
                    try
                    {
                        DateTime dt = ManagementDateTimeConverter.ToDateTime(rawDate);
                        formattedDate = dt.ToString("dd/MM/yyyy");
                    }
                    catch
                    {
                        formattedDate = $"{rawDate[6..8]}/{rawDate[4..6]}/{rawDate[0..4]}";
                    }
                }

                bool isThirdParty = !string.IsNullOrWhiteSpace(provider) &&
                                    provider != "—" &&
                                    !provider.Equals("Microsoft", StringComparison.OrdinalIgnoreCase);

                list.Add(new SignedDriverEntry
                {
                    DeviceName = devName,
                    DriverVersion = version,
                    DriverDateFormatted = formattedDate,
                    ProviderName = provider,
                    DeviceClass = devClass,
                    InfName = infName,
                    IsThirdParty = isThirdParty
                });
            }
        }
        catch
        {
            // Ignoré
        }

        return list
            .OrderByDescending(d => d.IsThirdParty)
            .ThenBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string FormatDeviceError(int code, bool isFrench)
    {
        if (code == 0)
            return isFrench ? "OK (Fonctionnel)" : "OK (Working)";

        string detail = code switch
        {
            1 => isFrench ? "Mal configuré" : "Not configured correctly",
            3 => isFrench ? "Pilote corrompu" : "Driver corrupted",
            10 => isFrench ? "Impossible de démarrer" : "Cannot start",
            12 => isFrench ? "Conflit de ressources" : "Resource conflict",
            14 => isFrench ? "Redémarrage requis" : "Restart required",
            18 => isFrench ? "Réinstaller les pilotes" : "Reinstall drivers",
            19 => isFrench ? "Erreur Registre" : "Registry failure",
            22 => isFrench ? "Périphérique désactivé" : "Device disabled",
            24 => isFrench ? "Périphérique absent" : "Device not present",
            28 => isFrench ? "Pilotes non installés" : "Drivers not installed",
            31 => isFrench ? "Ne fonctionne pas" : "Not working properly",
            39 => isFrench ? "Pilote introuvable/corrompu" : "Driver missing/corrupt",
            43 => isFrench ? "Arrêté (erreur matériel)" : "Stopped (hardware error)",
            45 => isFrench ? "Non connecté" : "Not connected",
            52 => isFrench ? "Signature pilote invalide" : "Invalid driver signature",
            _ => isFrench ? "Erreur périphérique" : "Device error"
        };

        return $"Code {code} — {detail}";
    }

    public Task<(bool Success, int ExportedCount, string Message)> ExportAllDriversAsync(
        string destinationFolder,
        bool isFrench,
        CancellationToken ct)
    {
        return Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(destinationFolder);
                string cleanDest = destinationFolder.TrimEnd('\\');

                if (IsAdministrator())
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "pnputil.exe",
                        Arguments = $"/export-driver * \"{cleanDest}\"",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        StandardOutputEncoding = Encoding.UTF8
                    };

                    using Process? proc = Process.Start(psi);
                    if (proc is null)
                        return (false, 0, "pnputil.exe introuvable.");

                    using CancellationTokenRegistration reg = ct.Register(() =>
                    {
                        try { if (!proc.HasExited) proc.Kill(true); } catch { }
                    });

                    await proc.WaitForExitAsync(ct);
                    int infCount = Directory.EnumerateFiles(cleanDest, "*.inf", SearchOption.AllDirectories).Count();
                    bool ok = proc.ExitCode == 0 || infCount > 0;
                    return (ok, infCount, ok
                        ? (isFrench ? $"{infCount} package(s) de pilotes exporté(s)." : $"{infCount} driver package(s) exported.")
                        : (isFrench ? $"Échec pnputil (code {proc.ExitCode})." : $"pnputil failed (exit code {proc.ExitCode})."));
                }
                else
                {
                    // Élévation UAC requise pour pnputil /export-driver
                    var psi = new ProcessStartInfo
                    {
                        FileName = "pnputil.exe",
                        Arguments = $"/export-driver * \"{cleanDest}\"",
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };

                    using Process? proc = Process.Start(psi);
                    if (proc is null)
                        return (false, 0, isFrench ? "Élévation UAC annulée." : "UAC elevation cancelled.");

                    await proc.WaitForExitAsync(ct);
                    int infCount = Directory.EnumerateFiles(cleanDest, "*.inf", SearchOption.AllDirectories).Count();
                    bool ok = proc.ExitCode == 0 || infCount > 0;
                    return (ok, infCount, ok
                        ? (isFrench ? $"{infCount} package(s) de pilotes exporté(s)." : $"{infCount} driver package(s) exported.")
                        : (isFrench ? $"Échec pnputil (code {proc.ExitCode})." : $"pnputil failed (exit code {proc.ExitCode})."));
                }
            }
            catch (OperationCanceledException)
            {
                return (false, 0, isFrench ? "Exportation annulée." : "Export cancelled.");
            }
            catch (Exception ex)
            {
                return (false, 0, ex.Message);
            }
        }, ct);
    }
}