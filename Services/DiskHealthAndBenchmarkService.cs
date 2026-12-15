using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using Microsoft.Win32.SafeHandles;

namespace Nunute.Services;

public enum DiskHealthLevel
{
    Good,
    Caution,
    Bad,
    Unknown
}

public sealed class SmartAttributeItem
{
    public string IdHex { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Current { get; init; } = "—";
    public string Worst { get; init; } = "—";
    public string Threshold { get; init; } = "—";
    public string RawValueHex { get; init; } = "000000000000";
    public DiskHealthLevel Status { get; init; } = DiskHealthLevel.Good;

    public Brush StatusDotBrush => Status switch
    {
        DiskHealthLevel.Good => new SolidColorBrush(Color.FromRgb(56, 189, 248)),
        DiskHealthLevel.Caution => new SolidColorBrush(Color.FromRgb(250, 204, 21)),
        DiskHealthLevel.Bad => new SolidColorBrush(Color.FromRgb(239, 68, 68)),
        _ => new SolidColorBrush(Color.FromRgb(148, 163, 184))
    };

    public Brush RowBackgroundBrush => Status switch
    {
        DiskHealthLevel.Caution => new SolidColorBrush(Color.FromArgb(42, 234, 179, 8)),
        DiskHealthLevel.Bad => new SolidColorBrush(Color.FromArgb(52, 239, 68, 68)),
        _ => Brushes.Transparent
    };
}

public sealed class PhysicalDiskHealthInfo
{
    public int DiskNumber { get; init; }
    public string Model { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public string SizeFormatted { get; init; } = string.Empty;
    public string DriveLetters { get; init; } = "—";
    public DiskHealthLevel HealthLevel { get; init; } = DiskHealthLevel.Good;
    public string HealthStatusText { get; init; } = "Bon";
    public int HealthPercent { get; init; } = 100;
    public int? TemperatureCelsius { get; init; }
    public string Firmware { get; init; } = "N/A";
    public string SerialNumber { get; init; } = "N/A";
    public string InterfaceType { get; init; } = "N/A";
    public string TransferMode { get; init; } = "N/A";
    public string Standard { get; init; } = "N/A";
    public string Features { get; init; } = "S.M.A.R.T.";
    public string HostReadsFormatted { get; init; } = "—";
    public string HostWritesFormatted { get; init; } = "—";
    public string RotationRateText { get; init; } = "---- (SSD)";
    public string PowerOnCountText { get; init; } = "—";
    public string PowerOnHoursText { get; init; } = "—";

    public IReadOnlyList<SmartAttributeItem> SmartAttributes { get; init; } = Array.Empty<SmartAttributeItem>();
    public IReadOnlyList<string> AlertReasons { get; init; } = Array.Empty<string>();

    public bool HasAlert => HealthLevel is DiskHealthLevel.Caution or DiskHealthLevel.Bad;
    public string AlertSummaryText => AlertReasons.Count > 0
        ? string.Join("  •  ", AlertReasons)
        : string.Empty;

    public string HeaderTitle => $"{Model} : {SizeFormatted}";
    public string TemperatureDisplay => TemperatureCelsius.HasValue ? $"{TemperatureCelsius.Value} °C" : "— °C";
    public string HealthDisplay => HealthLevel == DiskHealthLevel.Good
        ? $"{HealthStatusText}\n{HealthPercent} %"
        : HealthStatusText;

    public Brush BadgeGradientBrush => HealthLevel switch
    {
        DiskHealthLevel.Good => new LinearGradientBrush(
            Color.FromRgb(14, 165, 233),
            Color.FromRgb(3, 105, 161),
            new System.Windows.Point(0, 0),
            new System.Windows.Point(0, 1)),
        DiskHealthLevel.Caution => new LinearGradientBrush(
            Color.FromRgb(250, 204, 21),
            Color.FromRgb(202, 138, 4),
            new System.Windows.Point(0, 0),
            new System.Windows.Point(0, 1)),
        DiskHealthLevel.Bad => new LinearGradientBrush(
            Color.FromRgb(239, 68, 68),
            Color.FromRgb(153, 27, 27),
            new System.Windows.Point(0, 0),
            new System.Windows.Point(0, 1)),
        _ => new LinearGradientBrush(
            Color.FromRgb(100, 116, 139),
            Color.FromRgb(51, 65, 85),
            new System.Windows.Point(0, 0),
            new System.Windows.Point(0, 1))
    };

    public Brush BadgeTextBrush => HealthLevel == DiskHealthLevel.Caution
        ? new SolidColorBrush(Color.FromRgb(15, 23, 42))
        : Brushes.White;

    public Brush TempBadgeBrush => TemperatureCelsius switch
    {
        >= 65 => new LinearGradientBrush(Color.FromRgb(239, 68, 68), Color.FromRgb(153, 27, 27), 90),
        >= 52 => new LinearGradientBrush(Color.FromRgb(250, 204, 21), Color.FromRgb(202, 138, 4), 90),
        _ => new LinearGradientBrush(Color.FromRgb(14, 165, 233), Color.FromRgb(3, 105, 161), 90)
    };

    public string ToClipboardText(bool isFrench)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== {HeaderTitle} ===");
        sb.AppendLine($"{(isFrench ? "État de santé" : "Health Status")} : {HealthStatusText} ({HealthPercent} %)");
        if (HasAlert && AlertReasons.Count > 0)
            sb.AppendLine($"{(isFrench ? "Alerte(s)" : "Alert(s)")}     : {AlertSummaryText}");
        sb.AppendLine($"{(isFrench ? "Température" : "Temperature")}   : {TemperatureDisplay}");
        sb.AppendLine($"Firmware      : {Firmware}");
        sb.AppendLine($"{(isFrench ? "N° de série" : "Serial Number")} : {SerialNumber}");
        sb.AppendLine($"Interface     : {InterfaceType} ({TransferMode})");
        sb.AppendLine($"{(isFrench ? "Lecteurs" : "Drive Letters")} : {DriveLetters}");
        sb.AppendLine($"Standard      : {Standard}");
        sb.AppendLine($"{(isFrench ? "Fonctions" : "Features")}     : {Features}");
        sb.AppendLine($"{(isFrench ? "Lectures hôte" : "Host Reads")} : {HostReadsFormatted} | {(isFrench ? "Écritures hôte" : "Host Writes")} : {HostWritesFormatted}");
        sb.AppendLine($"{(isFrench ? "Allumages" : "Power On Count")} : {PowerOnCountText} | {(isFrench ? "Heures" : "Power On Hours")} : {PowerOnHoursText}");
        sb.AppendLine();
        sb.AppendLine("ID | Attribut | Valeurs brutes");
        foreach (SmartAttributeItem attr in SmartAttributes)
            sb.AppendLine($"{attr.IdHex} | {attr.Name} | {attr.RawValueHex}");
        return sb.ToString().TrimEnd();
    }
}

public enum BenchmarkProfile
{
    Default,
    NvmeSsd,
    FlashMemory
}

public enum BenchmarkTestRow
{
    Seq1MQ8T1,
    Seq1MQ1T1,
    Seq128KQ32T1,
    Rnd4KQ32T1,
    Rnd4KQ32T16,
    Rnd4KQ1T1
}

public sealed record BenchmarkProgressUpdate(
    BenchmarkTestRow CurrentRow,
    bool IsWritePhase,
    int CurrentPass,
    int TotalPasses,
    double CurrentSpeedMBps,
    string StatusText);

public class DiskHealthAndBenchmarkService
{
    private const int FileFlagNoBuffering = 0x20000000;
    private const int PageAlignment = 4096;

    // --- 1. COLLECTE DES INFORMATIONS DISQUES & S.M.A.R.T. ---
    public async Task<List<PhysicalDiskHealthInfo>> CollectPhysicalDisksAsync(bool isFrench)
    {
        const string psScript = """
            $ErrorActionPreference = 'SilentlyContinue'
            [Console]::OutputEncoding = [System.Text.Encoding]::UTF8

            $physDisks  = @(Get-CimInstance -Namespace 'root\Microsoft\Windows\Storage' -ClassName 'MSFT_PhysicalDisk')
            $winDisks   = @(Get-CimInstance -ClassName 'Win32_DiskDrive')
            $smartData  = @(Get-CimInstance -Namespace 'root\WMI' -ClassName 'MSStorageDriver_FailurePredictData')
            $smartStat  = @(Get-CimInstance -Namespace 'root\WMI' -ClassName 'MSStorageDriver_FailurePredictStatus')
            $smartThresh = @(Get-CimInstance -Namespace 'root\WMI' -ClassName 'MSStorageDriver_FailurePredictThresholds')

            $results = foreach ($wd in $winDisks | Sort-Object Index) {
                $idx = [int]$wd.Index
                $pd = $physDisks | Where-Object { [int]$_.DeviceId -eq $idx } | Select-Object -First 1
                $rel = $null
                if ($pd) {
                    $rel = $pd | Get-CimAssociatedInstance -ResultClassName 'MSFT_StorageReliabilityCounter' | Select-Object -First 1
                }

                $letters = @()
                $parts = Get-CimAssociatedInstance -InputObject $wd -ResultClassName 'Win32_DiskPartition'
                foreach ($p in $parts) {
                    $lds = Get-CimAssociatedInstance -InputObject $p -ResultClassName 'Win32_LogicalDisk'
                    foreach ($ld in $lds) {
                        if ($ld.DeviceID) { $letters += $ld.DeviceID }
                    }
                }

                $pnp = $wd.PNPDeviceID
                $sd = $smartData | Where-Object { $_.InstanceName -and $pnp -and $_.InstanceName.StartsWith($pnp, [System.StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
                $ss = $smartStat | Where-Object { $_.InstanceName -and $pnp -and $_.InstanceName.StartsWith($pnp, [System.StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1
                $st = $smartThresh | Where-Object { $_.InstanceName -and $pnp -and $_.InstanceName.StartsWith($pnp, [System.StringComparison]::OrdinalIgnoreCase) } | Select-Object -First 1

                $vendorHex = ''
                if ($sd -and $sd.VendorSpecific) {
                    $vendorHex = ($sd.VendorSpecific | ForEach-Object { $_.ToString('X2') }) -join ''
                }

                $threshHex = ''
                if ($st -and $st.VendorSpecific) {
                    $threshHex = ($st.VendorSpecific | ForEach-Object { $_.ToString('X2') }) -join ''
                }

                [PSCustomObject]@{
                    Index            = $idx
                    Model            = if ($pd -and $pd.FriendlyName) { $pd.FriendlyName } else { $wd.Model }
                    SizeBytes        = if ($pd -and $pd.Size) { [long]$pd.Size } else { [long]$wd.Size }
                    Firmware         = if ($pd -and $pd.FirmwareVersion) { $pd.FirmwareVersion } else { $wd.FirmwareRevision }
                    SerialNumber     = if ($pd -and $pd.SerialNumber) { $pd.SerialNumber.Trim() } else { ($wd.SerialNumber + '').Trim() }
                    BusType          = if ($pd) { [int]$pd.BusType } else { -1 }
                    MediaType        = if ($pd) { [int]$pd.MediaType } else { 0 }
                    SpindleSpeed     = if ($pd) { [int]$pd.SpindleSpeed } else { 0 }
                    HealthStatus     = if ($pd) { [int]$pd.HealthStatus } else { 0 }
                    DriveLetters     = ($letters -join ', ')
                    Temperature      = if ($rel -and $null -ne $rel.Temperature) { [int]$rel.Temperature } else { $null }
                    Wear             = if ($rel -and $null -ne $rel.Wear) { [int]$rel.Wear } else { $null }
                    PowerOnHours     = if ($rel -and $null -ne $rel.PowerOnHours) { [long]$rel.PowerOnHours } else { $null }
                    StartStopCycle   = if ($rel -and $null -ne $rel.StartStopCycleCount) { [long]$rel.StartStopCycleCount } else { $null }
                    ReadErrorsTotal  = if ($rel -and $null -ne $rel.ReadErrorsTotal) { [long]$rel.ReadErrorsTotal } else { $null }
                    WriteErrorsTotal = if ($rel -and $null -ne $rel.WriteErrorsTotal) { [long]$rel.WriteErrorsTotal } else { $null }
                    PredictFailure   = if ($ss) { [bool]$ss.PredictFailure } else { $false }
                    VendorHex        = $vendorHex
                    ThreshHex        = $threshHex
                }
            }

            @($results) | ConvertTo-Json -Depth 3 -Compress
            """;

        var list = new List<PhysicalDiskHealthInfo>();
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

            using var process = Process.Start(psi);
            if (process is null)
                return list;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string json = await process.StandardOutput.ReadToEndAsync(cts.Token);
            await process.WaitForExitAsync(cts.Token);

            if (string.IsNullOrWhiteSpace(json))
                return list;

            using JsonDocument doc = JsonDocument.Parse(json.Trim());
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in doc.RootElement.EnumerateArray())
                    list.Add(ParseDiskElement(item, isFrench));
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                list.Add(ParseDiskElement(doc.RootElement, isFrench));
            }
        }
        catch
        {
            // Repli minimal
        }

        list.Sort((a, b) =>
        {
            bool aHasLetter = !string.IsNullOrWhiteSpace(a.DriveLetters) && a.DriveLetters != "—";
            bool bHasLetter = !string.IsNullOrWhiteSpace(b.DriveLetters) && b.DriveLetters != "—";

            if (aHasLetter && !bHasLetter) return -1;
            if (!aHasLetter && bHasLetter) return 1;

            int cmp = string.Compare(a.DriveLetters, b.DriveLetters, StringComparison.OrdinalIgnoreCase);
            return cmp != 0 ? cmp : string.Compare(a.Model, b.Model, StringComparison.OrdinalIgnoreCase);
        });

        return list;
    }

    private static PhysicalDiskHealthInfo ParseDiskElement(JsonElement el, bool isFrench)
    {
        static string GetStr(JsonElement e, string prop, string def = "") =>
            e.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.String
                ? (v.GetString() ?? def).Trim()
                : def;

        static long? GetLong(JsonElement e, string prop) =>
            e.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l)
                ? l
                : null;

        int index = (int)(GetLong(el, "Index") ?? 0);
        string model = GetStr(el, "Model", $"Disk {index}");
        long sizeBytes = GetLong(el, "SizeBytes") ?? 0;
        string firmware = GetStr(el, "Firmware", "N/A");
        string serial = GetStr(el, "SerialNumber", "N/A");
        int busType = (int)(GetLong(el, "BusType") ?? -1);
        int mediaType = (int)(GetLong(el, "MediaType") ?? 0);
        int spindleSpeed = (int)(GetLong(el, "SpindleSpeed") ?? 0);
        int healthCode = (int)(GetLong(el, "HealthStatus") ?? 0);
        string letters = GetStr(el, "DriveLetters", "—");
        int? temp = (int?)GetLong(el, "Temperature");
        int? wear = (int?)GetLong(el, "Wear");
        long? powerHours = GetLong(el, "PowerOnHours");
        long? powerCycles = GetLong(el, "StartStopCycle");
        long? readErrors = GetLong(el, "ReadErrorsTotal");
        long? writeErrors = GetLong(el, "WriteErrorsTotal");
        bool predictFail = el.TryGetProperty("PredictFailure", out JsonElement pf) && pf.ValueKind == JsonValueKind.True;
        string vendorHex = GetStr(el, "VendorHex");
        string threshHex = GetStr(el, "ThreshHex");

        long? hostReadsBytes = null;
        long? hostWritesBytes = null;

        // 1. Lecture native directe du journal NVMe SMART (Log Page 0x02) via IOCTL_STORAGE_QUERY_PROPERTY
        NvmeSmartLogData? nvmeLog = TryReadNvmeSmartLog(index);
        if (nvmeLog is not null)
        {
            if (nvmeLog.TemperatureCelsius > 0)
                temp = nvmeLog.TemperatureCelsius;
            wear = nvmeLog.PercentageUsed;
            powerCycles = (long)Math.Min(long.MaxValue, nvmeLog.PowerCycles);
            powerHours = (long)Math.Min(long.MaxValue, nvmeLog.PowerOnHours);
            if (nvmeLog.MediaErrors > 0)
                readErrors = (long)Math.Min(long.MaxValue, nvmeLog.MediaErrors);
            if (nvmeLog.CriticalWarning != 0)
                predictFail = true;

            // Chaque unité de données NVMe = 1 000 * 512 octets = 512 000 octets
            if (nvmeLog.DataUnitsRead > 0)
                hostReadsBytes = (long)Math.Min(long.MaxValue / 512000, nvmeLog.DataUnitsRead) * 512000L;
            if (nvmeLog.DataUnitsWritten > 0)
                hostWritesBytes = (long)Math.Min(long.MaxValue / 512000, nvmeLog.DataUnitsWritten) * 512000L;
        }

        // 2. Décodage des attributs S.M.A.R.T. (ATA binaire avec seuils ou NVMe complet)
        List<SmartAttributeItem> smartAttrs;
        if (nvmeLog is not null)
        {
            smartAttrs = BuildDetailedNvmeSmartAttributes(nvmeLog, isFrench);
        }
        else
        {
            smartAttrs = DecodeAtaSmartAttributes(
                vendorHex,
                threshHex,
                isFrench,
                ref temp,
                ref powerHours,
                ref powerCycles,
                ref hostReadsBytes,
                ref hostWritesBytes);

            if (smartAttrs.Count == 0)
            {
                smartAttrs = BuildFallbackNvmeSmartAttributes(
                    temp,
                    wear,
                    powerHours,
                    powerCycles,
                    readErrors,
                    writeErrors,
                    predictFail,
                    isFrench);
            }
        }

        // 3. Évaluation globale de la santé (escalade automatique Bon -> Prudence -> Critique)
        var alertReasons = new List<string>();
        int healthPct = wear.HasValue ? Math.Clamp(100 - wear.Value, 0, 100) : 100;
        DiskHealthLevel level = DiskHealthLevel.Good;

        if (predictFail || healthCode == 2 || healthPct <= 10)
        {
            level = DiskHealthLevel.Bad;
            alertReasons.Add(isFrench ? "Défaillance S.M.A.R.T. imminente signalée" : "Imminent S.M.A.R.T. failure predicted");
        }
        else if (healthCode == 1 || healthPct <= 35)
        {
            level = DiskHealthLevel.Caution;
            alertReasons.Add(isFrench ? $"Usure SSD élevée ({healthPct} % restant)" : $"High SSD wear ({healthPct}% remaining)");
        }

        if (temp is >= 65)
        {
            level = DiskHealthLevel.Bad;
            alertReasons.Add(isFrench ? $"Température critique ({temp} °C)" : $"Critical temperature ({temp} °C)");
        }
        else if (temp is >= 52)
        {
            if (level < DiskHealthLevel.Caution)
                level = DiskHealthLevel.Caution;
            alertReasons.Add(isFrench ? $"Température élevée ({temp} °C)" : $"High temperature ({temp} °C)");
        }

        foreach (SmartAttributeItem attr in smartAttrs)
        {
            if (attr.Status == DiskHealthLevel.Bad)
            {
                level = DiskHealthLevel.Bad;
                alertReasons.Add($"{attr.IdHex} {attr.Name} ({attr.RawValueHex})");
            }
            else if (attr.Status == DiskHealthLevel.Caution)
            {
                if (level < DiskHealthLevel.Caution)
                    level = DiskHealthLevel.Caution;
                alertReasons.Add($"{attr.IdHex} {attr.Name} ({attr.RawValueHex})");
            }
        }

        string healthText = level switch
        {
            DiskHealthLevel.Good => isFrench ? "Bon" : "Good",
            DiskHealthLevel.Caution => isFrench ? "Prudence" : "Caution",
            DiskHealthLevel.Bad => isFrench ? "Critique" : "Bad",
            _ => isFrench ? "Inconnu" : "Unknown"
        };

        (string ifaceName, string transferMode, string standard, string features) = MapBusDetails(busType, mediaType, spindleSpeed);

        bool isSsd = mediaType == 4 || busType == 17 || spindleSpeed == 0;
        string rotationText = isSsd
            ? "---- (SSD)"
            : $"{spindleSpeed} RPM";

        string sizeFormatted = sizeBytes > 0
            ? $"{sizeBytes / 1_000_000_000.0:0.0} GB"
            : "N/A";

        string powerCountText = powerCycles.HasValue
            ? (isFrench ? $"{powerCycles.Value} fois" : $"{powerCycles.Value} count")
            : "—";

        string powerHoursText = powerHours.HasValue
            ? (isFrench ? $"{powerHours.Value} heures" : $"{powerHours.Value} hours")
            : "—";

        string hostReadsText = hostReadsBytes is > 0
            ? $"{hostReadsBytes.Value / 1_000_000_000.0:0} GB"
            : "—";

        string hostWritesText = hostWritesBytes is > 0
            ? $"{hostWritesBytes.Value / 1_000_000_000.0:0} GB"
            : "—";

        return new PhysicalDiskHealthInfo
        {
            DiskNumber = index,
            Model = model,
            SizeBytes = sizeBytes,
            SizeFormatted = sizeFormatted,
            DriveLetters = string.IsNullOrWhiteSpace(letters) ? "—" : letters,
            HealthLevel = level,
            HealthStatusText = healthText,
            HealthPercent = healthPct,
            TemperatureCelsius = temp,
            Firmware = string.IsNullOrWhiteSpace(firmware) ? "N/A" : firmware,
            SerialNumber = string.IsNullOrWhiteSpace(serial) ? "N/A" : serial,
            InterfaceType = ifaceName,
            TransferMode = transferMode,
            Standard = standard,
            Features = features,
            HostReadsFormatted = hostReadsText,
            HostWritesFormatted = hostWritesText,
            RotationRateText = rotationText,
            PowerOnCountText = powerCountText,
            PowerOnHoursText = powerHoursText,
            SmartAttributes = smartAttrs,
            AlertReasons = alertReasons
        };
    }

    // --- Lecture directe du journal NVMe SMART (Log Page 0x02) via Win32 DeviceIoControl ---
    private sealed record NvmeSmartLogData(
        byte CriticalWarning,
        int TemperatureCelsius,
        byte AvailableSpare,
        byte AvailableSpareThreshold,
        byte PercentageUsed,
        ulong DataUnitsRead,
        ulong DataUnitsWritten,
        ulong HostReadCommands,
        ulong HostWriteCommands,
        ulong ControllerBusyTime,
        ulong PowerCycles,
        ulong PowerOnHours,
        ulong UnsafeShutdowns,
        ulong MediaErrors,
        ulong ErrorLogEntries);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        byte[] lpInBuffer,
        int nInBufferSize,
        byte[] lpOutBuffer,
        int nOutBufferSize,
        out int lpBytesReturned,
        IntPtr lpOverlapped);

    private static NvmeSmartLogData? TryReadNvmeSmartLog(int physicalDriveIndex)
    {
        const uint GENERIC_READ = 0x80000000;
        const uint GENERIC_WRITE = 0x40000000;
        const uint FILE_SHARE_READ = 0x00000001;
        const uint FILE_SHARE_WRITE = 0x00000002;
        const uint OPEN_EXISTING = 3;
        const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

        string devicePath = $@"\\.\PhysicalDrive{physicalDriveIndex}";

        // Essayer d'abord avec GENERIC_READ|GENERIC_WRITE (Admin), puis GENERIC_READ, puis 0 (attributs uniquement)
        SafeFileHandle handle = CreateFileW(devicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            handle = CreateFileW(devicePath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        }
        if (handle.IsInvalid)
        {
            handle.Dispose();
            handle = CreateFileW(devicePath, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        }
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        using (handle)
        {
            // Essayer StorageDeviceProtocolSpecificProperty (50) puis StorageAdapterProtocolSpecificProperty (49)
            foreach (int propertyId in new[] { 50, 49 })
            {
                const int headerSize = 48; // 8 (STORAGE_PROPERTY_QUERY) + 40 (STORAGE_PROTOCOL_SPECIFIC_DATA)
                const int logSize = 512;
                byte[] buffer = new byte[headerSize + logSize];

                // STORAGE_PROPERTY_QUERY
                BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(0, 4), propertyId);
                BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4, 4), 0); // PropertyStandardQuery

                // STORAGE_PROTOCOL_SPECIFIC_DATA
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8, 4), 3);   // ProtocolTypeNvme
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12, 4), 2);  // NVMeDataTypeLogPage
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16, 4), 2);  // Log Page 0x02 (SMART / Health)
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(20, 4), 0);  // SubValue
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(24, 4), 40); // ProtocolDataOffset
                BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(28, 4), logSize); // ProtocolDataLength

                if (!DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, buffer, buffer.Length, buffer, buffer.Length, out int returned, IntPtr.Zero))
                    continue;

                if (returned < headerSize + 192)
                    continue;

                uint dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(24, 4));
                int smartStart = 8 + (int)dataOffset;
                if (smartStart < 8 || smartStart + 192 > returned)
                    smartStart = headerSize;

                ReadOnlySpan<byte> smart = buffer.AsSpan(smartStart, Math.Min(logSize, returned - smartStart));

                byte criticalWarning = smart[0];
                ushort tempKelvin = BinaryPrimitives.ReadUInt16LittleEndian(smart.Slice(1, 2));
                int tempCelsius = tempKelvin > 273 ? tempKelvin - 273 : 0;
                byte availSpare = smart[3];
                byte availSpareThresh = smart[4];
                byte pctUsed = smart[5];

                ulong dataUnitsRead = BinaryPrimitives.ReadUInt64LittleEndian(smart.Slice(32, 8));
                ulong dataUnitsWritten = BinaryPrimitives.ReadUInt64LittleEndian(smart.Slice(48, 8));
                ulong hostReadCmds = BinaryPrimitives.ReadUInt64LittleEndian(smart.Slice(64, 8));
                ulong hostWriteCmds = BinaryPrimitives.ReadUInt64LittleEndian(smart.Slice(80, 8));
                ulong busyTime = BinaryPrimitives.ReadUInt64LittleEndian(smart.Slice(96, 8));
                ulong powerCycles = BinaryPrimitives.ReadUInt64LittleEndian(smart.Slice(112, 8));
                ulong powerOnHours = BinaryPrimitives.ReadUInt64LittleEndian(smart.Slice(128, 8));
                ulong unsafeShutdowns = BinaryPrimitives.ReadUInt64LittleEndian(smart.Slice(144, 8));
                ulong mediaErrors = BinaryPrimitives.ReadUInt64LittleEndian(smart.Slice(160, 8));
                ulong errorEntries = BinaryPrimitives.ReadUInt64LittleEndian(smart.Slice(176, 8));

                // Vérifier que les données lues sont cohérentes (température valide ou compteurs non nuls)
                if (tempCelsius is > 0 and < 130 || powerCycles > 0 || powerOnHours > 0)
                {
                    return new NvmeSmartLogData(
                        criticalWarning,
                        tempCelsius,
                        availSpare,
                        availSpareThresh,
                        pctUsed,
                        dataUnitsRead,
                        dataUnitsWritten,
                        hostReadCmds,
                        hostWriteCmds,
                        busyTime,
                        powerCycles,
                        powerOnHours,
                        unsafeShutdowns,
                        mediaErrors,
                        errorEntries);
                }
            }
        }

        return null;
    }

    private static List<SmartAttributeItem> BuildDetailedNvmeSmartAttributes(NvmeSmartLogData log, bool isFrench)
    {
        long tempKelvin = log.TemperatureCelsius > 0 ? log.TemperatureCelsius + 273 : 310;
        DiskHealthLevel spareLevel = log.AvailableSpare <= log.AvailableSpareThreshold
            ? DiskHealthLevel.Bad
            : (log.AvailableSpare <= log.AvailableSpareThreshold + 10 ? DiskHealthLevel.Caution : DiskHealthLevel.Good);

        return new List<SmartAttributeItem>
        {
            new()
            {
                IdHex = "01",
                Name = isFrench ? "Avertissement critique" : "Critical Warning",
                RawValueHex = ((long)log.CriticalWarning).ToString("X12"),
                Status = log.CriticalWarning != 0 ? DiskHealthLevel.Bad : DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "02",
                Name = isFrench ? "Température composite" : "Composite Temperature",
                RawValueHex = tempKelvin.ToString("X12"),
                Status = log.TemperatureCelsius >= 65 ? DiskHealthLevel.Bad : (log.TemperatureCelsius >= 52 ? DiskHealthLevel.Caution : DiskHealthLevel.Good)
            },
            new()
            {
                IdHex = "03",
                Name = isFrench ? "Cellules de rechange disponibles" : "Available Spare",
                RawValueHex = ((long)log.AvailableSpare).ToString("X12"),
                Status = spareLevel
            },
            new()
            {
                IdHex = "04",
                Name = isFrench ? "Seuil de cellules de rechange disponibles" : "Available Spare Threshold",
                RawValueHex = ((long)log.AvailableSpareThreshold).ToString("X12"),
                Status = DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "05",
                Name = isFrench ? "Pourcentage utilisé" : "Percentage Used",
                RawValueHex = ((long)log.PercentageUsed).ToString("X12"),
                Status = log.PercentageUsed >= 90 ? DiskHealthLevel.Bad : (log.PercentageUsed >= 70 ? DiskHealthLevel.Caution : DiskHealthLevel.Good)
            },
            new()
            {
                IdHex = "06",
                Name = isFrench ? "Unités de données lues" : "Data Units Read",
                RawValueHex = log.DataUnitsRead.ToString("X12"),
                Status = DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "07",
                Name = isFrench ? "Unités de données écrites" : "Data Units Written",
                RawValueHex = log.DataUnitsWritten.ToString("X12"),
                Status = DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "08",
                Name = isFrench ? "Commandes de lecture de l'hôte" : "Host Read Commands",
                RawValueHex = log.HostReadCommands.ToString("X12"),
                Status = DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "09",
                Name = isFrench ? "Commandes d'écriture de l'hôte" : "Host Write Commands",
                RawValueHex = log.HostWriteCommands.ToString("X12"),
                Status = DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "0A",
                Name = isFrench ? "Temps occupé du contrôleur" : "Controller Busy Time",
                RawValueHex = log.ControllerBusyTime.ToString("X12"),
                Status = DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "0B",
                Name = isFrench ? "Cycles d'alimentation" : "Power Cycles",
                RawValueHex = log.PowerCycles.ToString("X12"),
                Status = DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "0C",
                Name = isFrench ? "Heures de mise sous tension" : "Power On Hours",
                RawValueHex = log.PowerOnHours.ToString("X12"),
                Status = DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "0D",
                Name = isFrench ? "Arrêts dangereux" : "Unsafe Shutdowns",
                RawValueHex = log.UnsafeShutdowns.ToString("X12"),
                Status = DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "0E",
                Name = isFrench ? "Erreurs d'intégrité des médias et des données" : "Media and Data Integrity Errors",
                RawValueHex = log.MediaErrors.ToString("X12"),
                Status = log.MediaErrors > 0 ? DiskHealthLevel.Caution : DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "0F",
                Name = isFrench ? "Nombre d'entrées du journal d'informations sur les erreurs" : "Number of Error Information Log Entries",
                RawValueHex = log.ErrorLogEntries.ToString("X12"),
                Status = DiskHealthLevel.Good
            }
        };
    }

    private static (string InterfaceName, string TransferMode, string Standard, string Features) MapBusDetails(
        int busType,
        int mediaType,
        int spindleSpeed)
    {
        bool isSsd = mediaType == 4 || busType == 17 || spindleSpeed == 0;
        return busType switch
        {
            17 => ("NVM Express", "PCIe 4.0 x4 | PCIe 4.0 x4", "NVM Express 2.0", "S.M.A.R.T., TRIM, VolatileWriteCache"),
            11 => ("Serial ATA (SATA)", "SATA/600 | SATA/600", "ACS-3 | ATA8-ACS", isSsd ? "S.M.A.R.T., NCQ, TRIM" : "S.M.A.R.T., APM, NCQ"),
            7 => ("USB (UASP / BOT)", "USB 3.x", "USB Mass Storage", "S.M.A.R.T."),
            8 => ("RAID", "RAID Bus", "StorPort RAID", "S.M.A.R.T."),
            10 => ("SAS", "SAS 12Gb/s", "SPC-4", "S.M.A.R.T., NCQ"),
            _ => ("SATA / NVMe", "Auto", "ATA / NVMe", isSsd ? "S.M.A.R.T., TRIM" : "S.M.A.R.T.")
        };
    }

    private static List<SmartAttributeItem> DecodeAtaSmartAttributes(
        string vendorHex,
        string threshHex,
        bool isFrench,
        ref int? temp,
        ref long? powerHours,
        ref long? powerCycles,
        ref long? hostReadsBytes,
        ref long? hostWritesBytes)
    {
        var items = new List<SmartAttributeItem>();
        if (string.IsNullOrWhiteSpace(vendorHex) || vendorHex.Length < 28)
            return items;

        var thresholds = new Dictionary<byte, byte>();
        if (!string.IsNullOrWhiteSpace(threshHex) && threshHex.Length >= 28)
        {
            try
            {
                byte[] tRaw = Convert.FromHexString(threshHex);
                for (int off = 2; off + 12 <= tRaw.Length; off += 12)
                {
                    byte tid = tRaw[off];
                    if (tid != 0x00)
                        thresholds[tid] = tRaw[off + 1];
                }
            }
            catch
            {
                // Ignoré
            }
        }

        try
        {
            byte[] raw = Convert.FromHexString(vendorHex);
            for (int offset = 2; offset + 12 <= raw.Length; offset += 12)
            {
                byte id = raw[offset];
                if (id == 0x00)
                    continue;

                byte current = raw[offset + 3];
                byte worst = raw[offset + 4];
                byte thresh = thresholds.TryGetValue(id, out byte t) ? t : (byte)0;

                long rawValue48 = raw[offset + 5]
                    | ((long)raw[offset + 6] << 8)
                    | ((long)raw[offset + 7] << 16)
                    | ((long)raw[offset + 8] << 24)
                    | ((long)raw[offset + 9] << 32)
                    | ((long)raw[offset + 10] << 40);

                long rawValue32 = raw[offset + 5]
                    | ((long)raw[offset + 6] << 8)
                    | ((long)raw[offset + 7] << 16)
                    | ((long)raw[offset + 8] << 24);

                string rawHex = $"{raw[offset + 10]:X2}{raw[offset + 9]:X2}{raw[offset + 8]:X2}{raw[offset + 7]:X2}{raw[offset + 6]:X2}{raw[offset + 5]:X2}";

                // Extraire les compteurs SATA s'ils ne sont pas déjà renseignés
                if (id == 0x09 && (!powerHours.HasValue || powerHours.Value == 0))
                    powerHours = rawValue32;
                else if (id == 0x0C && (!powerCycles.HasValue || powerCycles.Value == 0))
                    powerCycles = rawValue32;
                else if (id is 0xC2 or 0xBE && (!temp.HasValue || temp.Value == 0) && raw[offset + 5] is > 0 and < 120)
                    temp = raw[offset + 5];
                else if (id == 0xF2 && rawValue48 > 0)
                    hostReadsBytes = rawValue48 * 512L;
                else if (id == 0xF1 && rawValue48 > 0)
                    hostWritesBytes = rawValue48 * 512L;

                DiskHealthLevel st = DiskHealthLevel.Good;

                // Seuil constructeur dépassé
                if (thresh > 0 && current > 0 && current <= thresh)
                {
                    st = DiskHealthLevel.Bad;
                }
                // Attributs critiques de santé HDD/SSD (comme CrystalDiskInfo : 05, C5, C6, BB)
                else if (id is 0x05 or 0xC5 or 0xC6 or 0xBB && rawValue48 > 0)
                {
                    st = DiskHealthLevel.Caution;
                }

                items.Add(new SmartAttributeItem
                {
                    IdHex = id.ToString("X2"),
                    Name = GetAtaSmartAttributeName(id, isFrench),
                    Current = current.ToString(),
                    Worst = worst.ToString(),
                    Threshold = thresh > 0 ? thresh.ToString() : "—",
                    RawValueHex = rawHex,
                    Status = st
                });
            }
        }
        catch
        {
            // Ignoré
        }

        return items;
    }

    private static List<SmartAttributeItem> BuildFallbackNvmeSmartAttributes(
        int? temp,
        int? wear,
        long? powerHours,
        long? powerCycles,
        long? readErrors,
        long? writeErrors,
        bool predictFail,
        bool isFrench)
    {
        int spare = wear.HasValue ? Math.Clamp(100 - wear.Value, 0, 100) : 100;
        long tempKelvin = temp.HasValue ? (temp.Value + 273) : 310;
        long mediaErrors = (readErrors ?? 0) + (writeErrors ?? 0);

        return new List<SmartAttributeItem>
        {
            new()
            {
                IdHex = "01",
                Name = isFrench ? "Avertissement critique" : "Critical Warning",
                RawValueHex = (predictFail ? 1L : 0L).ToString("X12"),
                Status = predictFail ? DiskHealthLevel.Bad : DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "02",
                Name = isFrench ? "Température composite" : "Composite Temperature",
                RawValueHex = tempKelvin.ToString("X12"),
                Status = temp is >= 65 ? DiskHealthLevel.Bad : (temp is >= 52 ? DiskHealthLevel.Caution : DiskHealthLevel.Good)
            },
            new()
            {
                IdHex = "03",
                Name = isFrench ? "Cellules de rechange disponibles" : "Available Spare",
                RawValueHex = ((long)spare).ToString("X12"),
                Status = spare <= 10 ? DiskHealthLevel.Bad : (spare <= 25 ? DiskHealthLevel.Caution : DiskHealthLevel.Good)
            },
            new()
            {
                IdHex = "04",
                Name = isFrench ? "Seuil de cellules de rechange disponibles" : "Available Spare Threshold",
                RawValueHex = 10L.ToString("X12"),
                Status = DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "05",
                Name = isFrench ? "Pourcentage utilisé" : "Percentage Used",
                RawValueHex = ((long)(wear ?? 0)).ToString("X12"),
                Status = (wear ?? 0) >= 90 ? DiskHealthLevel.Bad : ((wear ?? 0) >= 70 ? DiskHealthLevel.Caution : DiskHealthLevel.Good)
            },
            new()
            {
                IdHex = "0B",
                Name = isFrench ? "Cycles d'alimentation" : "Power Cycles",
                RawValueHex = (powerCycles ?? 0).ToString("X12"),
                Status = DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "0C",
                Name = isFrench ? "Heures de mise sous tension" : "Power On Hours",
                RawValueHex = (powerHours ?? 0).ToString("X12"),
                Status = DiskHealthLevel.Good
            },
            new()
            {
                IdHex = "0E",
                Name = isFrench ? "Erreurs d'intégrité des médias et des données" : "Media and Data Integrity Errors",
                RawValueHex = mediaErrors.ToString("X12"),
                Status = mediaErrors > 0 ? DiskHealthLevel.Caution : DiskHealthLevel.Good
            }
        };
    }

    private static string GetAtaSmartAttributeName(byte id, bool isFrench) => id switch
    {
        0x01 => isFrench ? "Taux d'erreurs de lecture" : "Read Error Rate",
        0x03 => isFrench ? "Temps de mise en rotation" : "Spin-Up Time",
        0x04 => isFrench ? "Décompte de cycles marche/arrêt" : "Start/Stop Count",
        0x05 => isFrench ? "Nombre de secteurs réalloués" : "Reallocated Sectors Count",
        0x07 => isFrench ? "Taux d'erreurs d'accès" : "Seek Error Rate",
        0x09 => isFrench ? "Heures de fonctionnement" : "Power-On Hours",
        0x0A => isFrench ? "Nombre d'essais de relance" : "Spin Retry Count",
        0x0C => isFrench ? "Nombre d'allumages" : "Power Cycle Count",
        0xBB => isFrench ? "Erreurs incorrigibles signalées" : "Reported Uncorrectable Errors",
        0xBC => isFrench ? "Délai d'attente de commande" : "Command Timeout",
        0xBE => isFrench ? "Température du flux d'air" : "Airflow Temperature",
        0xC0 => isFrench ? "Arrêts d'urgence (coupure alimentation)" : "Power-Off Retract Count",
        0xC1 => isFrench ? "Cycles de chargement/déchargement" : "Load/Unload Cycle Count",
        0xC2 => isFrench ? "Température" : "Temperature",
        0xC4 => isFrench ? "Nombre d'événements de réallocation" : "Reallocation Event Count",
        0xC5 => isFrench ? "Nombre de secteurs instables" : "Current Pending Sector Count",
        0xC6 => isFrench ? "Nombre total d'erreurs incorrigibles" : "Uncorrectable Sector Count",
        0xC7 => isFrench ? "Taux d'erreurs CRC UltraDMA" : "UltraDMA CRC Error Count",
        0xE7 => isFrench ? "Durée de vie SSD restante" : "SSD Life Left",
        0xF1 => isFrench ? "Total écritures hôte (LBA)" : "Total LBAs Written",
        0xF2 => isFrench ? "Total lectures hôte (LBA)" : "Total LBAs Read",
        _ => isFrench ? $"Attribut S.M.A.R.T. 0x{id:X2}" : $"S.M.A.R.T. Attribute 0x{id:X2}"
    };

    // --- 2. BENCHMARK LECTURE / ÉCRITURE (FAÇON CRYSTALDISKMARK) ---
    public async Task<(double ReadMBps, double WriteMBps)> RunBenchmarkRowAsync(
        string driveRootPath,
        BenchmarkTestRow row,
        BenchmarkProfile profile,
        int passes,
        long fileSizeBytes,
        IProgress<BenchmarkProgressUpdate>? progress,
        CancellationToken ct)
    {
        string root = Path.GetPathRoot(driveRootPath) ?? @"C:\";
        string benchDir = Path.Combine(root, ".nunute-bench-tmp");
        Directory.CreateDirectory(benchDir);
        string testFile = Path.Combine(benchDir, $"bench_{Guid.NewGuid():N}.dat");

        long effectiveFileSize = profile == BenchmarkProfile.FlashMemory
            ? Math.Min(fileSizeBytes, 256L * 1024 * 1024)
            : fileSizeBytes;

        double bestReadMBps = 0;
        double bestWriteMBps = 0;

        try
        {
            progress?.Report(new BenchmarkProgressUpdate(row, IsWritePhase: false, 0, passes, 0, "Préparation du fichier de test..."));
            await PrepareTestFileAsync(testFile, effectiveFileSize, ct);

            for (int pass = 1; pass <= passes; pass++)
            {
                ct.ThrowIfCancellationRequested();

                progress?.Report(new BenchmarkProgressUpdate(row, IsWritePhase: false, pass, passes, bestReadMBps, $"Passe {pass}/{passes} — Lecture..."));
                double readSpeed = await MeasurePhaseAsync(testFile, effectiveFileSize, row, profile, isWrite: false, ct);
                if (readSpeed > bestReadMBps)
                    bestReadMBps = readSpeed;

                progress?.Report(new BenchmarkProgressUpdate(row, IsWritePhase: false, pass, passes, bestReadMBps, $"Passe {pass}/{passes} — Lecture : {bestReadMBps:0.00} MB/s"));

                ct.ThrowIfCancellationRequested();

                progress?.Report(new BenchmarkProgressUpdate(row, IsWritePhase: true, pass, passes, bestWriteMBps, $"Passe {pass}/{passes} — Écriture..."));
                double writeSpeed = await MeasurePhaseAsync(testFile, effectiveFileSize, row, profile, isWrite: true, ct);
                if (writeSpeed > bestWriteMBps)
                    bestWriteMBps = writeSpeed;

                progress?.Report(new BenchmarkProgressUpdate(row, IsWritePhase: true, pass, passes, bestWriteMBps, $"Passe {pass}/{passes} — Écriture : {bestWriteMBps:0.00} MB/s"));
            }

            return (bestReadMBps, bestWriteMBps);
        }
        finally
        {
            try
            {
                if (File.Exists(testFile))
                    File.Delete(testFile);
                if (Directory.Exists(benchDir) && Directory.GetFiles(benchDir).Length == 0)
                    Directory.Delete(benchDir);
            }
            catch
            {
                // Ignoré
            }
        }
    }

    private static Memory<byte> AllocatePageAlignedBuffer(int sizeBytes)
    {
        byte[] pinned = GC.AllocateArray<byte>(sizeBytes + PageAlignment, pinned: true);
        nint addr = Marshal.UnsafeAddrOfPinnedArrayElement(pinned, 0);
        int offset = (int)((PageAlignment - (addr & (PageAlignment - 1))) & (PageAlignment - 1));
        return pinned.AsMemory(offset, sizeBytes);
    }

    private static async Task PrepareTestFileAsync(string filePath, long fileSizeBytes, CancellationToken ct)
    {
        const int chunkSize = 1024 * 1024;
        Memory<byte> buffer = AllocatePageAlignedBuffer(chunkSize);
        Random.Shared.NextBytes(buffer.Span);

        using SafeFileHandle handle = File.OpenHandle(
            filePath,
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.ReadWrite,
            FileOptions.Asynchronous | (FileOptions)FileFlagNoBuffering | FileOptions.WriteThrough,
            preallocationSize: fileSizeBytes);

        long offset = 0;
        while (offset < fileSizeBytes)
        {
            ct.ThrowIfCancellationRequested();
            await RandomAccess.WriteAsync(handle, buffer, offset, ct);
            offset += chunkSize;
        }
    }

    private static async Task<double> MeasurePhaseAsync(
        string filePath,
        long fileSizeBytes,
        BenchmarkTestRow row,
        BenchmarkProfile profile,
        bool isWrite,
        CancellationToken ct)
    {
        (int blockSize, int workerThreads, bool isRandom) = row switch
        {
            BenchmarkTestRow.Seq1MQ8T1 => (1024 * 1024, 8, false),
            BenchmarkTestRow.Seq1MQ1T1 => (1024 * 1024, 1, false),
            BenchmarkTestRow.Seq128KQ32T1 => (128 * 1024, 32, false),
            BenchmarkTestRow.Rnd4KQ32T1 => (4096, 32, true),
            BenchmarkTestRow.Rnd4KQ32T16 => (4096, 32, true),
            BenchmarkTestRow.Rnd4KQ1T1 => (4096, 1, true),
            _ => (1024 * 1024, 1, false)
        };

        Memory<byte>[] buffers = new Memory<byte>[workerThreads];
        for (int i = 0; i < workerThreads; i++)
        {
            buffers[i] = AllocatePageAlignedBuffer(blockSize);
            if (isWrite)
                Random.Shared.NextBytes(buffers[i].Span);
        }

        using SafeFileHandle handle = File.OpenHandle(
            filePath,
            FileMode.Open,
            isWrite ? FileAccess.Write : FileAccess.Read,
            FileShare.ReadWrite,
            FileOptions.Asynchronous | (FileOptions)FileFlagNoBuffering | FileOptions.WriteThrough);

        long totalBlocks = Math.Max(1, fileSizeBytes / blockSize);
        long nextBlockIndex = 0;
        long totalBytesTransferred = 0;

        bool isFlashMode = profile == BenchmarkProfile.FlashMemory;
        TimeSpan maxDuration = isFlashMode
            ? TimeSpan.FromSeconds(1.0)
            : (isRandom ? TimeSpan.FromSeconds(3.2) : TimeSpan.FromSeconds(15.0));

        var sw = Stopwatch.StartNew();

        var workers = new Task[workerThreads];
        for (int q = 0; q < workerThreads; q++)
        {
            int workerId = q;
            workers[q] = Task.Run(async () =>
            {
                Memory<byte> buf = buffers[workerId];
                var rng = new Random(HashCode.Combine(Environment.TickCount, workerId));

                while (!ct.IsCancellationRequested)
                {
                    if (sw.Elapsed >= maxDuration)
                        break;

                    long offset;
                    if (!isRandom)
                    {
                        long idx = Interlocked.Increment(ref nextBlockIndex) - 1;
                        if (idx >= totalBlocks)
                            break;
                        offset = idx * blockSize;
                    }
                    else
                    {
                        long randomBlock = rng.NextInt64(0, totalBlocks);
                        offset = randomBlock * blockSize;
                    }

                    if (isWrite)
                        await RandomAccess.WriteAsync(handle, buf, offset, ct);
                    else
                        await RandomAccess.ReadAsync(handle, buf, offset, ct);

                    Interlocked.Add(ref totalBytesTransferred, blockSize);
                }
            }, ct);
        }

        await Task.WhenAll(workers);
        sw.Stop();

        double seconds = Math.Max(0.001, sw.Elapsed.TotalSeconds);
        return (totalBytesTransferred / (1024.0 * 1024.0)) / seconds;
    }
}