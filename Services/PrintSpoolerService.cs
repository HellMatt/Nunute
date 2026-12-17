using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Nunute.Services;

public enum SpoolerServiceState
{
    Unknown,
    Running,
    Stopped,
    StartPending,
    StopPending,
    Paused
}

public sealed record SpoolerStatusInfo(SpoolerServiceState State, string Label, string ColorHex);

public sealed record SpoolFolderInfo(bool Accessible, int FileCount, long TotalBytes, string FolderPath);

public sealed record SpoolPurgeResult(
    int DeletedCount,
    int SkippedCount,
    long FreedBytes,
    bool SpoolerRestarted,
    string Message);

public sealed class PrinterItem
{
    public string Name { get; init; } = string.Empty;
    public string DriverName { get; init; } = string.Empty;
    public string PortName { get; init; } = string.Empty;
    public string PortAddress { get; init; } = string.Empty;
    public bool IsDefault { get; init; }
    public bool IsShared { get; init; }
    public string ShareName { get; init; } = string.Empty;
    public bool IsNetwork { get; init; }
    public bool WorkOffline { get; init; }
    public string StatusLabel { get; init; } = "Inconnu";
    public string StatusColorHex { get; init; } = "#94A3B8";
    public int JobCount { get; set; }

    public string PortDisplay =>
        !string.IsNullOrWhiteSpace(PortAddress) && !PortName.Contains(PortAddress, StringComparison.OrdinalIgnoreCase)
            ? $"{PortName} ({PortAddress})"
            : PortName;

    public string TypeLabel
    {
        get
        {
            if (IsNetwork) return "Réseau";
            if (!string.IsNullOrWhiteSpace(PortAddress)) return "IP / TCP";
            if (PortName.StartsWith("WSD", StringComparison.OrdinalIgnoreCase)) return "WSD";
            if (PortName.StartsWith("USB", StringComparison.OrdinalIgnoreCase)) return "USB";
            return "Locale / Virtuelle";
        }
    }

    public string BadgesText
    {
        get
        {
            var badges = new List<string>();
            if (IsDefault) badges.Add("Par défaut");
            if (IsShared) badges.Add(string.IsNullOrWhiteSpace(ShareName) ? "Partagée" : $"Partagée : {ShareName}");
            if (WorkOffline) badges.Add("Hors ligne");
            return badges.Count > 0 ? string.Join("  •  ", badges) : string.Empty;
        }
    }

    public string JobsCountText => JobCount == 0
        ? "Aucun travail"
        : JobCount == 1 ? "1 travail" : $"{JobCount} travaux";
}

public sealed class PrintJobItem
{
    public uint JobId { get; init; }
    public string PrinterName { get; init; } = string.Empty;
    public string Document { get; init; } = string.Empty;
    public string Owner { get; init; } = string.Empty;
    public string StatusText { get; init; } = "En attente";
    public uint TotalPages { get; init; }
    public uint PagesPrinted { get; init; }
    public long SizeBytes { get; init; }
    public DateTime? SubmittedAt { get; init; }

    public string PagesText => TotalPages > 0 ? $"{PagesPrinted}/{TotalPages} p." : "—";
    public string SizeFormatted => SizeBytes > 0 ? OptimizationService.FormatBytes(SizeBytes) : "—";
    public string SubmittedText => SubmittedAt.HasValue ? SubmittedAt.Value.ToString("dd/MM HH:mm:ss") : "—";
}

public sealed class PrintSpoolerService
{
    private const string SpoolerServiceName = "spooler";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static string GetSpoolDirectoryPath() =>
        Path.Combine(Environment.SystemDirectory, "spool", "PRINTERS");

    public async Task<SpoolerStatusInfo> GetSpoolerStatusAsync(CancellationToken ct)
    {
        string output = await RunScAsync($"query {SpoolerServiceName}", ct);
        if (string.IsNullOrWhiteSpace(output))
            return new SpoolerStatusInfo(SpoolerServiceState.Unknown, "Indéterminé", "#94A3B8");

        if (Regex.IsMatch(output, @":\s*4\s+RUNNING", RegexOptions.IgnoreCase))
            return new SpoolerStatusInfo(SpoolerServiceState.Running, "En cours d'exécution", "#22C55E");
        if (Regex.IsMatch(output, @":\s*1\s+STOPPED", RegexOptions.IgnoreCase))
            return new SpoolerStatusInfo(SpoolerServiceState.Stopped, "Arrêté", "#EF4444");
        if (Regex.IsMatch(output, @":\s*2\s+START_PENDING", RegexOptions.IgnoreCase))
            return new SpoolerStatusInfo(SpoolerServiceState.StartPending, "Démarrage...", "#F59E0B");
        if (Regex.IsMatch(output, @":\s*3\s+STOP_PENDING", RegexOptions.IgnoreCase))
            return new SpoolerStatusInfo(SpoolerServiceState.StopPending, "Arrêt en cours...", "#F59E0B");
        if (Regex.IsMatch(output, @":\s*7\s+PAUSED", RegexOptions.IgnoreCase))
            return new SpoolerStatusInfo(SpoolerServiceState.Paused, "En pause", "#F59E0B");

        return new SpoolerStatusInfo(SpoolerServiceState.Unknown, "Inconnu", "#94A3B8");
    }

    public async Task<bool> StartSpoolerAsync(CancellationToken ct)
    {
        await RunScAsync($"start {SpoolerServiceName}", ct);
        return await WaitForStateAsync(SpoolerServiceState.Running, TimeSpan.FromSeconds(20), ct);
    }

    public async Task<bool> StopSpoolerAsync(CancellationToken ct)
    {
        await RunScAsync($"stop {SpoolerServiceName}", ct);
        return await WaitForStateAsync(SpoolerServiceState.Stopped, TimeSpan.FromSeconds(25), ct);
    }

    public async Task<bool> RestartSpoolerAsync(Action<string> onStatus, CancellationToken ct)
    {
        onStatus("Arrêt du service spouleur...");
        var current = await GetSpoolerStatusAsync(ct);
        if (current.State != SpoolerServiceState.Stopped)
            await StopSpoolerAsync(ct);

        onStatus("Redémarrage du service spouleur...");
        bool started = await StartSpoolerAsync(ct);
        App.Logs.Info($"[Spouleur] Redémarrage service : {(started ? "OK" : "échec")}.");
        return started;
    }

    public SpoolFolderInfo InspectSpoolFolder()
    {
        string path = GetSpoolDirectoryPath();
        if (!Directory.Exists(path))
            return new SpoolFolderInfo(false, 0, 0, path);

        try
        {
            int count = 0;
            long total = 0;
            foreach (string file in Directory.EnumerateFiles(path))
            {
                try
                {
                    var fi = new FileInfo(file);
                    total += fi.Length;
                    count++;
                }
                catch { }
            }

            return new SpoolFolderInfo(true, count, total, path);
        }
        catch (UnauthorizedAccessException)
        {
            return new SpoolFolderInfo(false, 0, 0, path);
        }
        catch
        {
            return new SpoolFolderInfo(false, 0, 0, path);
        }
    }

    public async Task<SpoolPurgeResult> PurgeSpoolQueueAsync(Action<string> onStatus, CancellationToken ct)
    {
        if (!IsAdministrator())
            return new SpoolPurgeResult(0, 0, 0, false, "Droits administrateur requis pour purger le spouleur.");

        string spoolDir = GetSpoolDirectoryPath();
        int deleted = 0;
        int skipped = 0;
        long freed = 0;
        bool restarted = false;

        try
        {
            onStatus("Arrêt du spouleur d'impression...");
            bool stopped = await StopSpoolerAsync(ct);
            if (!stopped)
                onStatus("Le spouleur met du temps à s'arrêter, tentative de purge des fichiers libres...");

            onStatus("Suppression des fichiers .spl / .shd dans spool\\PRINTERS...");
            if (Directory.Exists(spoolDir))
            {
                await Task.Run(() =>
                {
                    foreach (string file in Directory.EnumerateFiles(spoolDir))
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var fi = new FileInfo(file);
                            long len = fi.Length;
                            fi.Delete();
                            freed += len;
                            deleted++;
                        }
                        catch
                        {
                            skipped++;
                        }
                    }
                }, ct);
            }
        }
        finally
        {
            onStatus("Redémarrage du spouleur d'impression...");
            restarted = await StartSpoolerAsync(CancellationToken.None);
        }

        string msg = $"Purge terminée : {deleted} fichier(s) supprimé(s) ({OptimizationService.FormatBytes(freed)}), {skipped} ignoré(s).";
        if (!restarted)
            msg += " Attention : le service spooler n'a pas confirmé son redémarrage.";

        App.Logs.Info($"[Spouleur] {msg}");
        return new SpoolPurgeResult(deleted, skipped, freed, restarted, msg);
    }

    public Task<(List<PrinterItem> Printers, List<PrintJobItem> Jobs)> LoadPrintersAndJobsAsync(CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var tcpPorts = ReadTcpIpPorts();
            var jobs = ReadPrintJobs();
            var printers = ReadPrinters(tcpPorts, jobs, ct);
            return (printers, jobs);
        }, ct);
    }

    public Task<(bool Ok, string Message)> PrintTestPageAsync(string printerName)
    {
        return InvokePrinterMethodAsync(printerName, "PrintTestPage", "Page de test envoyée");
    }

    public Task<(bool Ok, string Message)> SetDefaultPrinterAsync(string printerName)
    {
        return InvokePrinterMethodAsync(printerName, "SetDefaultPrinter", "Définie comme imprimante par défaut");
    }

    public Task<(bool Ok, string Message)> ControlPrintJobAsync(string printerName, uint jobId, bool cancel, bool pause)
    {
        return Task.Run(() =>
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\CIMV2", "SELECT * FROM Win32_PrintJob");
                foreach (ManagementObject job in searcher.Get())
                {
                    using (job)
                    {
                        uint id = job["JobId"] is not null ? Convert.ToUInt32(job["JobId"]) : 0;
                        string pName = ExtractPrinterNameFromJob(job["Name"]?.ToString() ?? string.Empty);

                        if (id != jobId || !pName.Equals(printerName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (cancel)
                        {
                            job.Delete();
                            App.Logs.Info($"[Spouleur] Travail #{jobId} annulé sur '{printerName}'.");
                            return (true, $"Travail #{jobId} annulé.");
                        }

                        string method = pause ? "Pause" : "Resume";
                        object? ret = job.InvokeMethod(method, null);
                        uint code = ret is not null ? Convert.ToUInt32(ret) : 0;
                        if (code == 0)
                            return (true, pause ? $"Travail #{jobId} mis en pause." : $"Travail #{jobId} repris.");

                        return (false, $"Échec de l'action '{method}' (code WMI : {code}).");
                    }
                }

                return (false, $"Travail #{jobId} introuvable (peut-être déjà terminé).");
            }
            catch (Exception ex)
            {
                return (false, $"Erreur WMI : {ex.Message}");
            }
        });
    }

    public void OpenWindowsPrinterQueue(string printerName)
    {
        StartPrintUi("/o", printerName);
    }

    public void OpenWindowsPrinterProperties(string printerName)
    {
        StartPrintUi("/p", printerName);
    }

    public void OpenWindowsPrintersSettings()
    {
        Process.Start(new ProcessStartInfo("ms-settings:printers") { UseShellExecute = true });
    }

    public Task ExportAsync(string filePath, IReadOnlyList<PrinterItem> printers, IReadOnlyList<PrintJobItem> jobs)
    {
        return Task.Run(() =>
        {
            string ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".csv")
            {
                var sb = new StringBuilder();
                sb.AppendLine("Nom;Statut;ParDefaut;Type;Port;AdresseIP;Pilote;Partagee;NomPartage;HorsLigne;NbTravaux");
                foreach (PrinterItem p in printers)
                {
                    sb.AppendLine(string.Join(';',
                        CsvEscape(p.Name),
                        CsvEscape(p.StatusLabel),
                        p.IsDefault ? "Oui" : "Non",
                        CsvEscape(p.TypeLabel),
                        CsvEscape(p.PortName),
                        CsvEscape(p.PortAddress),
                        CsvEscape(p.DriverName),
                        p.IsShared ? "Oui" : "Non",
                        CsvEscape(p.ShareName),
                        p.WorkOffline ? "Oui" : "Non",
                        p.JobCount.ToString()));
                }

                File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            }
            else
            {
                var payload = new
                {
                    ExportedAt = DateTime.Now,
                    MachineName = Environment.MachineName,
                    Printers = printers,
                    PendingJobs = jobs
                };
                File.WriteAllText(filePath, JsonSerializer.Serialize(payload, JsonOptions), Encoding.UTF8);
            }

            App.Logs.Info($"[Spouleur] Configuration exportée vers : {filePath}");
        });
    }

    private static Dictionary<string, string> ReadTcpIpPorts()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT Name, HostAddress FROM Win32_TCPIPPrinterPort");

            foreach (ManagementObject port in searcher.Get())
            {
                using (port)
                {
                    string name = port["Name"]?.ToString() ?? string.Empty;
                    string host = port["HostAddress"]?.ToString() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(host))
                        map[name] = host;
                }
            }
        }
        catch { }

        return map;
    }

    private static List<PrinterItem> ReadPrinters(
        Dictionary<string, string> tcpPorts,
        List<PrintJobItem> jobs,
        CancellationToken ct)
    {
        var jobCounts = jobs
            .GroupBy(j => j.PrinterName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        var items = new List<PrinterItem>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT Name, DriverName, PortName, Default, Shared, ShareName, Network, WorkOffline, PrinterStatus, DetectedErrorState FROM Win32_Printer");

            foreach (ManagementObject p in searcher.Get())
            {
                ct.ThrowIfCancellationRequested();
                using (p)
                {
                    string name = p["Name"]?.ToString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    string portName = p["PortName"]?.ToString() ?? string.Empty;
                    bool workOffline = p["WorkOffline"] is true;
                    ushort printerStatus = p["PrinterStatus"] is not null ? Convert.ToUInt16(p["PrinterStatus"]) : (ushort)0;
                    ushort errorState = p["DetectedErrorState"] is not null ? Convert.ToUInt16(p["DetectedErrorState"]) : (ushort)0;

                    var (statusLabel, colorHex) = MapPrinterStatus(workOffline, printerStatus, errorState);
                    tcpPorts.TryGetValue(portName, out string? hostAddr);
                    jobCounts.TryGetValue(name, out int jCount);

                    items.Add(new PrinterItem
                    {
                        Name = name,
                        DriverName = p["DriverName"]?.ToString() ?? string.Empty,
                        PortName = portName,
                        PortAddress = hostAddr ?? string.Empty,
                        IsDefault = p["Default"] is true,
                        IsShared = p["Shared"] is true,
                        ShareName = p["ShareName"]?.ToString() ?? string.Empty,
                        IsNetwork = p["Network"] is true,
                        WorkOffline = workOffline,
                        StatusLabel = statusLabel,
                        StatusColorHex = colorHex,
                        JobCount = jCount
                    });
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Logs.Info($"[Spouleur] Erreur lecture imprimantes : {ex.Message}");
        }

        return items
            .OrderByDescending(p => p.IsDefault)
            .ThenByDescending(p => p.JobCount)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<PrintJobItem> ReadPrintJobs()
    {
        var jobs = new List<PrintJobItem>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT JobId, Name, Document, Owner, Status, JobStatus, TotalPages, PagesPrinted, Size, TimeSubmitted FROM Win32_PrintJob");

            foreach (ManagementObject j in searcher.Get())
            {
                using (j)
                {
                    uint jobId = j["JobId"] is not null ? Convert.ToUInt32(j["JobId"]) : 0;
                    string rawName = j["Name"]?.ToString() ?? string.Empty;
                    string printerName = ExtractPrinterNameFromJob(rawName);
                    string jobStatus = j["JobStatus"]?.ToString() ?? string.Empty;
                    string status = j["Status"]?.ToString() ?? string.Empty;

                    DateTime? submitted = null;
                    string? rawTime = j["TimeSubmitted"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(rawTime))
                    {
                        try
                        {
                            submitted = ManagementDateTimeConverter.ToDateTime(rawTime);
                        }
                        catch { }
                    }

                    jobs.Add(new PrintJobItem
                    {
                        JobId = jobId,
                        PrinterName = printerName,
                        Document = j["Document"]?.ToString() ?? "(Sans titre)",
                        Owner = j["Owner"]?.ToString() ?? string.Empty,
                        StatusText = !string.IsNullOrWhiteSpace(jobStatus) ? jobStatus : (!string.IsNullOrWhiteSpace(status) ? status : "En attente"),
                        TotalPages = j["TotalPages"] is not null ? Convert.ToUInt32(j["TotalPages"]) : 0,
                        PagesPrinted = j["PagesPrinted"] is not null ? Convert.ToUInt32(j["PagesPrinted"]) : 0,
                        SizeBytes = j["Size"] is not null ? Convert.ToInt64(j["Size"]) : 0,
                        SubmittedAt = submitted
                    });
                }
            }
        }
        catch (Exception ex)
        {
            App.Logs.Info($"[Spouleur] Erreur lecture travaux : {ex.Message}");
        }

        return jobs
            .OrderBy(j => j.SubmittedAt ?? DateTime.MaxValue)
            .ThenBy(j => j.JobId)
            .ToList();
    }

    private static Task<(bool Ok, string Message)> InvokePrinterMethodAsync(string printerName, string methodName, string successPrefix)
    {
        return Task.Run(() =>
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\CIMV2", "SELECT * FROM Win32_Printer");
                foreach (ManagementObject p in searcher.Get())
                {
                    using (p)
                    {
                        string name = p["Name"]?.ToString() ?? string.Empty;
                        if (!name.Equals(printerName, StringComparison.OrdinalIgnoreCase))
                            continue;

                        object? ret = p.InvokeMethod(methodName, null);
                        uint code = ret is not null ? Convert.ToUInt32(ret) : uint.MaxValue;
                        if (code == 0)
                        {
                            App.Logs.Info($"[Spouleur] {methodName} OK sur '{printerName}'.");
                            return (true, $"{successPrefix} : {printerName}");
                        }

                        return (false, $"Échec de {methodName} (code WMI : {code}).");
                    }
                }

                return (false, $"Imprimante introuvable : {printerName}");
            }
            catch (Exception ex)
            {
                return (false, $"Erreur WMI : {ex.Message}");
            }
        });
    }

    private static (string Label, string ColorHex) MapPrinterStatus(bool workOffline, ushort status, ushort errorState)
    {
        if (workOffline || status == 7 || errorState == 9)
            return ("Hors ligne", "#EF4444");

        return errorState switch
        {
            4 => ("Plus de papier", "#EF4444"),
            6 => ("Plus de toner/encre", "#EF4444"),
            7 => ("Capot ouvert", "#F59E0B"),
            8 => ("Bourrage papier", "#EF4444"),
            10 => ("Intervention requise", "#EF4444"),
            11 => ("Bac de sortie plein", "#F59E0B"),
            3 => ("Papier faible", "#F59E0B"),
            5 => ("Toner/encre faible", "#F59E0B"),
            _ => status switch
            {
                3 => ("Prête", "#22C55E"),
                4 => ("Impression...", "#0EA5E9"),
                5 => ("Préchauffage", "#F59E0B"),
                6 => ("Impression arrêtée", "#EF4444"),
                _ => ("Inactif / Inconnu", "#94A3B8")
            }
        };
    }

    private static string ExtractPrinterNameFromJob(string rawName)
    {
        int idx = rawName.LastIndexOf(',');
        return idx > 0 ? rawName[..idx].Trim() : rawName.Trim();
    }

    private static void StartPrintUi(string flag, string printerName)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "rundll32.exe"),
            UseShellExecute = false
        };
        psi.ArgumentList.Add("printui.dll,PrintUIEntry");
        psi.ArgumentList.Add(flag);
        psi.ArgumentList.Add("/n");
        psi.ArgumentList.Add(printerName);
        Process.Start(psi);
    }

    private async Task<bool> WaitForStateAsync(SpoolerServiceState expected, TimeSpan timeout, CancellationToken ct)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            SpoolerStatusInfo info = await GetSpoolerStatusAsync(ct);
            if (info.State == expected)
                return true;

            await Task.Delay(500, ct);
        }

        return false;
    }

    private static async Task<string> RunScAsync(string arguments, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "sc.exe"),
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start())
                return string.Empty;

            using var ms = new MemoryStream();
            await proc.StandardOutput.BaseStream.CopyToAsync(ms, ct);
            await proc.WaitForExitAsync(ct);

            byte[] data = ms.ToArray();
            return DecodeOemBytes(data, data.Length);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string DecodeOemBytes(byte[] bytes, int count)
    {
        if (count <= 0) return string.Empty;
        try
        {
            uint oemCp = GetOEMCP();
            int charCount = MultiByteToWideChar(oemCp, 0, bytes, count, null, 0);
            if (charCount <= 0)
                return Encoding.UTF8.GetString(bytes, 0, count);

            char[] chars = new char[charCount];
            MultiByteToWideChar(oemCp, 0, bytes, count, chars, charCount);
            return new string(chars);
        }
        catch
        {
            return Encoding.UTF8.GetString(bytes, 0, count);
        }
    }

    private static string CsvEscape(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.IndexOfAny([';', '"', '\r', '\n']) >= 0
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern int MultiByteToWideChar(
		uint codePage,
		uint dwFlags,
		byte[] lpMultiByteStr,
		int cbMultiByte,
		[Out] char[]? lpWideCharStr,
		int cchWideChar);
}