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
                        batName = batEl.Element(ns + "Id")?.Value?.Trim() ?? "Battery";
                        manufacturer = batEl.Element(ns + "Manufacturer")?.Value?.Trim() ?? "—";
                        serial = batEl.Element(ns + "SerialNumber")?.Value?.Trim() ?? "—";
                        chemistry = batEl.Element(ns + "Chemistry")?.Value?.Trim() ?? "—";
                        _ = long.TryParse(batEl.Element(ns + "DesignCapacity")?.Value, out designMwh);
                        _ = long.TryParse(batEl.Element(ns + "FullChargeCapacity")?.Value, out fullMwh);
                        _ = int.TryParse(batEl.Element(ns + "CycleCount")?.Value, out cycles);
                    }

                    foreach (XElement entryEl in doc.Descendants(ns + "HistoryEntry").TakeLast(20))
                    {
                        string startDate = entryEl.Attribute("StartDate")?.Value ?? string.Empty;
                        _ = long.TryParse(entryEl.Attribute("FullChargeCapacity")?.Value, out long histFull);
                        _ = long.TryParse(entryEl.Attribute("DesignCapacity")?.Value, out long histDesign);
                        if (histFull > 0)
                            history.Add(new BatteryHistoryEntry(startDate, histFull, histDesign > 0 ? histDesign : designMwh));
                    }
                }
            }
            catch
            {
                // Ignoré
            }
            finally
            {
                try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { }
            }

            int chargePct = 0;
            string statusLabel = isFrench ? "Secteur (PC fixe)" : "AC Power (Desktop)";

            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery");
                foreach (ManagementBaseObject obj in searcher.Get())
                {
                    hasBattery = true;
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
                BatteryName = batName,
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
            // GUID standard Windows "Performances élevées"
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
            p.WaitForExit(6000);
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