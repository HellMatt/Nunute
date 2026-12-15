using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nunute.Services;

public sealed record BatteryHistoryEntry(
    string PeriodLabel,
    long FullChargeMwh,
    long DesignCapacityMwh)
{
    public double HealthPercent => DesignCapacityMwh > 0
        ? Math.Round(FullChargeMwh * 100.0 / DesignCapacityMwh, 1)
        : 0;
    public string HealthFormatted => $"{HealthPercent:F1} %";
}

public sealed record PowerSchemeOption(
    string Guid,
    string Name,
    bool IsActive);

public sealed class BatteryAndPowerReport
{
    public bool HasBattery { get; init; }
    public string BatteryName { get; init; } = string.Empty;
    public string Manufacturer { get; init; } = string.Empty;
    public string Chemistry { get; init; } = string.Empty;
    public string SerialNumber { get; init; } = string.Empty;
    public int ChargePercent { get; init; }
    public string PowerSourceStatus { get; init; } = string.Empty;
    public long DesignCapacityMwh { get; init; }
    public long FullChargeCapacityMwh { get; init; }
    public int CycleCount { get; init; }
    public double HealthPercent => DesignCapacityMwh > 0
        ? Math.Clamp(Math.Round(FullChargeCapacityMwh * 100.0 / DesignCapacityMwh, 1), 0, 100)
        : 0;
    public double WearPercent => Math.Max(0, Math.Round(100.0 - HealthPercent, 1));
    public List<BatteryHistoryEntry> History { get; init; } = new();
    public List<PowerSchemeOption> PowerSchemes { get; init; } = new();
    public bool HibernationEnabled { get; init; }
    public long HiberFileBytes { get; init; }
}

public class BatteryPowerService
{
    static BatteryPowerService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public Task<BatteryAndPowerReport> CollectReportAsync(bool isFrench)
    {
        return Task.Run(() =>
        {
            string tempXml = Path.Combine(Path.GetTempPath(), $"nunute_bat_{Guid.NewGuid():N}.xml");
            bool hasBattery = false;
            string batName = string.Empty;
            string manufacturer = string.Empty;
            string chemistry = string.Empty;
            string serial = string.Empty;
            long designMwh = 0;
            long fullMwh = 0;
            int cycles = 0;
            var history = new List<BatteryHistoryEntry>();

            // 1. Rapport officiel Windows (powercfg /batteryreport /xml)
            try
            {
                RunProcessCapture($"powercfg.exe /batteryreport /xml /output \"{tempXml}\"");
                if (File.Exists(tempXml))
                {
                    XDocument doc = XDocument.Load(tempXml);
                    XNamespace ns = doc.Root?.GetDefaultNamespace() ?? XNamespace.None;

                    XElement? batEl = doc.Descendants(ns + "Battery").FirstOrDefault();
                    if (batEl is not null)
                    {
                        hasBattery = true;
                        batName = (batEl.Element(ns + "Id")?.Value ?? batEl.Element(ns + "Name")?.Value ?? string.Empty).Trim();
                        manufacturer = (batEl.Element(ns + "Manufacturer")?.Value ?? string.Empty).Trim();
                        serial = (batEl.Element(ns + "SerialNumber")?.Value ?? string.Empty).Trim();
                        chemistry = (batEl.Element(ns + "Chemistry")?.Value ?? string.Empty).Trim();
                        _ = long.TryParse(batEl.Element(ns + "DesignCapacity")?.Value, out designMwh);
                        _ = long.TryParse(batEl.Element(ns + "FullChargeCapacity")?.Value, out fullMwh);
                        _ = int.TryParse(batEl.Element(ns + "CycleCount")?.Value, out cycles);
                    }

                    foreach (XElement entryEl in doc.Descendants(ns + "HistoryEntry").TakeLast(25))
                    {
                        string startDate = (entryEl.Attribute("StartDate")?.Value ?? entryEl.Element(ns + "StartDate")?.Value ?? string.Empty).Trim();
                        string rawFull = entryEl.Attribute("FullChargeCapacity")?.Value ?? entryEl.Element(ns + "FullChargeCapacity")?.Value ?? "0";
                        string rawDesign = entryEl.Attribute("DesignCapacity")?.Value ?? entryEl.Element(ns + "DesignCapacity")?.Value ?? "0";

                        _ = long.TryParse(rawFull, out long histFull);
                        _ = long.TryParse(rawDesign, out long histDesign);
                        if (histFull > 0)
                            history.Add(new BatteryHistoryEntry(startDate, histFull, histDesign > 0 ? histDesign : designMwh));
                    }
                }
            }
            catch
            {
                // Repli WMI ci-dessous
            }
            finally
            {
                try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { }
            }

            // 2. Complément / repli matériel direct via root\WMI (capacités & cycles ACPI)
            QueryRootWmiBattery(
                ref hasBattery,
                ref batName,
                ref manufacturer,
                ref serial,
                ref designMwh,
                ref fullMwh,
                ref cycles);

            // 3. État de charge en temps réel via Win32_Battery
            int chargePct = 0;
            string statusLabel = isFrench ? "Secteur (PC fixe)" : "AC Power (Desktop)";

            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery");
                foreach (ManagementBaseObject obj in searcher.Get())
                {
                    hasBattery = true;
                    if (string.IsNullOrWhiteSpace(batName))
                        batName = obj["Name"]?.ToString()?.Trim() ?? "Battery";

                    if (obj["EstimatedChargeRemaining"] is ushort rem)
                        chargePct = Math.Min(100, (int)rem);

                    ushort st = obj["BatteryStatus"] is ushort s ? s : (ushort)0;
                    statusLabel = st switch
                    {
                        1 => isFrench ? "Sur batterie (décharge)" : "On battery (discharging)",
                        2 => isFrench ? "Branché sur secteur" : "Plugged in (AC)",
                        3 => isFrench ? "Complètement chargée" : "Fully charged",
                        6 or 7 or 8 or 9 => isFrench ? "En charge" : "Charging",
                        _ => isFrench ? "Batterie détectée" : "Battery detected"
                    };
                    break;
                }
            }
            catch
            {
                // Ignoré
            }

            List<PowerSchemeOption> schemes = QueryPowerSchemes();
            string sysDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            string hiberFile = Path.Combine(sysDrive, "hiberfil.sys");
            long hiberBytes = 0;
            bool hiberEnabled = false;
            try
            {
                var fi = new FileInfo(hiberFile);
                if (fi.Exists)
                {
                    hiberEnabled = true;
                    hiberBytes = fi.Length;
                }
            }
            catch
            {
                // Ignoré
            }

            return new BatteryAndPowerReport
            {
                HasBattery = hasBattery,
                BatteryName = string.IsNullOrWhiteSpace(batName) ? "Battery" : batName,
                Manufacturer = manufacturer,
                Chemistry = chemistry,
                SerialNumber = serial,
                ChargePercent = chargePct,
                PowerSourceStatus = statusLabel,
                DesignCapacityMwh = designMwh,
                FullChargeCapacityMwh = fullMwh,
                CycleCount = cycles,
                History = history.AsEnumerable().Reverse().ToList(),
                PowerSchemes = schemes,
                HibernationEnabled = hiberEnabled,
                HiberFileBytes = hiberBytes
            };
        });
    }

    private static void QueryRootWmiBattery(
        ref bool hasBattery,
        ref string batName,
        ref string manufacturer,
        ref string serial,
        ref long designMwh,
        ref long fullMwh,
        ref int cycles)
    {
        try
        {
            if (designMwh <= 0 || string.IsNullOrWhiteSpace(manufacturer))
            {
                using var staticSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT DeviceName, ManufactureName, SerialNumber, DesignedCapacity FROM BatteryStaticData");
                foreach (ManagementBaseObject obj in staticSearcher.Get())
                {
                    hasBattery = true;
                    if (designMwh <= 0 && obj["DesignedCapacity"] is uint dc && dc > 0)
                        designMwh = dc;
                    if (string.IsNullOrWhiteSpace(batName))
                        batName = obj["DeviceName"]?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(manufacturer))
                        manufacturer = obj["ManufactureName"]?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(serial))
                        serial = obj["SerialNumber"]?.ToString()?.Trim() ?? string.Empty;
                    break;
                }
            }

            if (fullMwh <= 0)
            {
                using var fullSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity");
                foreach (ManagementBaseObject obj in fullSearcher.Get())
                {
                    if (obj["FullChargedCapacity"] is uint fc && fc > 0)
                    {
                        hasBattery = true;
                        fullMwh = fc;
                        break;
                    }
                }
            }

            if (cycles <= 0)
            {
                using var cycleSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CycleCount FROM BatteryCycleCount");
                foreach (ManagementBaseObject obj in cycleSearcher.Get())
                {
                    if (obj["CycleCount"] is uint cc && cc > 0)
                    {
                        cycles = (int)cc;
                        break;
                    }
                }
            }
        }
        catch
        {
            // Ignoré si non exposé par le pilote ACPI
        }
    }

    private static List<PowerSchemeOption> QueryPowerSchemes()
    {
        var list = new List<PowerSchemeOption>();
        string output = RunProcessCapture("powercfg.exe /list");
        foreach (string rawLine in output.Split('\n'))
        {
            Match m = Regex.Match(rawLine, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s*\((.+?)\)(\s*\*)?");
            if (m.Success)
            {
                list.Add(new PowerSchemeOption(
                    Guid: m.Groups[1].Value,
                    Name: m.Groups[2].Value.Trim(),
                    IsActive: m.Groups[3].Success));
            }
        }
        return list;
    }

    public Task<bool> SetActivePowerSchemeAsync(string schemeGuid) =>
        Task.Run(() => RunProcessExitCode($"powercfg.exe /setactive {schemeGuid}") == 0);

    public Task<bool> ActivateHighPerformanceAsync() =>
        Task.Run(() =>
        {
            const string highPerfGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
            if (RunProcessExitCode($"powercfg.exe /setactive {highPerfGuid}") == 0)
                return true;

            RunProcessExitCode($"powercfg.exe -duplicatescheme {highPerfGuid}");
            return RunProcessExitCode($"powercfg.exe /setactive {highPerfGuid}") == 0;
        });

    public Task<bool> SetHibernationEnabledAsync(bool enable) =>
        Task.Run(() => RunProcessExitCode($"powercfg.exe -h {(enable ? "on" : "off")}") == 0);

    private static string RunProcessCapture(string command)
    {
        try
        {
            int oem = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {command}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.GetEncoding(oem)
            };
            using Process? p = Process.Start(psi);
            if (p is null)
                return string.Empty;
            string text = p.StandardOutput.ReadToEnd();
            p.WaitForExit(8000);
            return text;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static int RunProcessExitCode(string command)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {command}",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using Process? p = Process.Start(psi);
            if (p is null)
                return -1;
            p.WaitForExit(6000);
            return p.ExitCode;
        }
        catch
        {
            return -1;
        }
    }
}