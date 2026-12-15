using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Media;

namespace Nunute.Services;

public enum ReliabilityEventCategory
{
    AppCrash,
    WindowsCrash,
    UpdateFailure,
    Other
}

public sealed class ReliabilityRecordEntry
{
    public DateTime TimeGenerated { get; init; }
    public string TimeFormatted => TimeGenerated == DateTime.MinValue ? "—" : TimeGenerated.ToString("dd/MM/yyyy HH:mm");
    public string SourceName { get; init; } = string.Empty;
    public string ProductName { get; init; } = string.Empty;
    public int EventIdentifier { get; init; }
    public string Message { get; init; } = string.Empty;
    public ReliabilityEventCategory Category { get; init; }
    public string CategoryLabel { get; init; } = string.Empty;

    public Brush CategoryBrush => Category switch
    {
        ReliabilityEventCategory.WindowsCrash => new SolidColorBrush(Color.FromRgb(239, 68, 68)),
        ReliabilityEventCategory.AppCrash => new SolidColorBrush(Color.FromRgb(245, 158, 11)),
        ReliabilityEventCategory.UpdateFailure => new SolidColorBrush(Color.FromRgb(56, 189, 248)),
        _ => new SolidColorBrush(Color.FromRgb(148, 163, 184))
    };
}

public sealed class ReliabilitySnapshot
{
    public double LatestStabilityIndex { get; init; }
    public List<ReliabilityRecordEntry> Records { get; init; } = new();
    public int MinidumpCount { get; init; }
    public string MinidumpDirectory { get; init; } = string.Empty;
}

public class ReliabilityMonitorService
{
    public Task<ReliabilitySnapshot> LoadReliabilityAsync(bool isFrench)
    {
        return Task.Run(() =>
        {
            const string psScript = """
                $ErrorActionPreference = 'SilentlyContinue'
                [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
                $metric = Get-CimInstance -ClassName Win32_ReliabilityStabilityMetrics | Sort-Object TimeGenerated -Descending | Select-Object -First 1
                $records = Get-CimInstance -ClassName Win32_ReliabilityRecords | Sort-Object TimeGenerated -Descending | Select-Object -First 250 | ForEach-Object {
                    [PSCustomObject]@{
                        Time = if ($_.TimeGenerated) { $_.TimeGenerated.ToString('o') } else { '' }
                        Source = $_.SourceName
                        Product = $_.ProductName
                        EventId = [int]$_.EventIdentifier
                        Message = $_.Message
                    }
                }
                [PSCustomObject]@{
                    Index = if ($metric) { [double]$metric.SystemStabilityIndex } else { 0.0 }
                    Records = @($records)
                } | ConvertTo-Json -Depth 4 -Compress
                """;

            double index = 0.0;
            var entries = new List<ReliabilityRecordEntry>();

            try
            {
                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psScript));
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };

                using Process? p = Process.Start(psi);
                if (p is not null)
                {
                    string json = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(12000);

                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        using JsonDocument doc = JsonDocument.Parse(json.Trim());
                        JsonElement root = doc.RootElement;
                        if (root.TryGetProperty("Index", out JsonElement idxEl) && idxEl.TryGetDouble(out double d))
                            index = Math.Round(d, 2);

                        if (root.TryGetProperty("Records", out JsonElement recsEl) && recsEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement r in recsEl.EnumerateArray())
                            {
                                string rawTime = r.TryGetProperty("Time", out JsonElement tEl) ? tEl.GetString() ?? string.Empty : string.Empty;
                                _ = DateTime.TryParse(rawTime, out DateTime parsedTime);

                                string source = r.TryGetProperty("Source", out JsonElement sEl) ? sEl.GetString() ?? string.Empty : string.Empty;
                                string product = r.TryGetProperty("Product", out JsonElement pEl) ? pEl.GetString() ?? string.Empty : string.Empty;
                                int eventId = r.TryGetProperty("EventId", out JsonElement eEl) && eEl.TryGetInt32(out int ev) ? ev : 0;
                                string message = r.TryGetProperty("Message", out JsonElement mEl) ? (mEl.GetString() ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim() : string.Empty;

                                (ReliabilityEventCategory cat, string catLabel) = ClassifyRecord(source, eventId, message, isFrench);

                                entries.Add(new ReliabilityRecordEntry
                                {
                                    TimeGenerated = parsedTime,
                                    SourceName = source,
                                    ProductName = string.IsNullOrWhiteSpace(product) ? source : product,
                                    EventIdentifier = eventId,
                                    Message = message,
                                    Category = cat,
                                    CategoryLabel = catLabel
                                });
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignoré
            }

            string dumpDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
            int dumpCount = 0;
            try
            {
                if (Directory.Exists(dumpDir))
                    dumpCount = Directory.EnumerateFiles(dumpDir, "*.dmp").Count();
            }
            catch
            {
                // Ignoré
            }

            return new ReliabilitySnapshot
            {
                LatestStabilityIndex = index,
                Records = entries,
                MinidumpCount = dumpCount,
                MinidumpDirectory = dumpDir
            };
        });
    }

    private static (ReliabilityEventCategory Category, string Label) ClassifyRecord(
        string source,
        int eventId,
        string message,
        bool isFrench)
    {
        if (source.Contains("BugCheck", StringComparison.OrdinalIgnoreCase) ||
            eventId is 1001 or 6008 or 41 ||
            message.Contains("arrêté de manière inattendue", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("shut down unexpectedly", StringComparison.OrdinalIgnoreCase))
        {
            return (ReliabilityEventCategory.WindowsCrash, isFrench ? "Arrêt / BSOD" : "Crash / BSOD");
        }

        if (source.Contains("Application Error", StringComparison.OrdinalIgnoreCase) ||
            source.Contains("Application Hang", StringComparison.OrdinalIgnoreCase) ||
            eventId is 1000 or 1002)
        {
            return (ReliabilityEventCategory.AppCrash, isFrench ? "Plantage App" : "App Crash");
        }

        if (source.Contains("WindowsUpdateClient", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Échec", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Failed", StringComparison.OrdinalIgnoreCase))
        {
            return (ReliabilityEventCategory.UpdateFailure, isFrench ? "Échec MAJ / Inst." : "Update / Setup Fail");
        }

        return (ReliabilityEventCategory.Other, isFrench ? "Information" : "Info");
    }
}