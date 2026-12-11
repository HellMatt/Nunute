using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Nunute.Services;

public sealed record DiskVolumeInfo(
    string DriveLetter,
    string Label,
    string FileSystem,
    long TotalBytes,
    long FreeBytes,
    string SizeSummary,
    double UsedPercent);

public sealed record NetworkAdapterInventory(
    string Name,
    string Description,
    string MacAddress,
    string Ipv4Addresses,
    string Gateway,
    string DnsServers,
    string Speed);

public sealed class SystemInventorySnapshot
{
    public string HostName { get; init; } = string.Empty;
    public string DomainOrWorkgroup { get; init; } = string.Empty;
    public string UserName { get; init; } = string.Empty;
    public string OsEdition { get; init; } = string.Empty;
    public string OsDisplayVersion { get; init; } = string.Empty;
    public string OsBuild { get; init; } = string.Empty;
    public string Architecture { get; init; } = string.Empty;
    public string Uptime { get; init; } = string.Empty;

    public string Manufacturer { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public string Motherboard { get; init; } = string.Empty;
    public string SerialNumber { get; init; } = string.Empty;
    public string BiosVersion { get; init; } = string.Empty;
    public string CpuName { get; init; } = string.Empty;
    public string CpuCoresSummary { get; init; } = string.Empty;
    public string RamSummary { get; init; } = string.Empty;
    public string GpuName { get; init; } = string.Empty;

    public IReadOnlyList<DiskVolumeInfo> Disks { get; init; } = Array.Empty<DiskVolumeInfo>();
    public IReadOnlyList<NetworkAdapterInventory> NetworkAdapters { get; init; } = Array.Empty<NetworkAdapterInventory>();

    public string ToClipboardText(bool isFrench)
    {
        var sb = new StringBuilder();
        sb.AppendLine(isFrench
            ? $"=== FICHE D'IDENTITÉ MATÉRIELLE & RÉSEAU — {HostName} ==="
            : $"=== HARDWARE & NETWORK INVENTORY — {HostName} ===");
        sb.AppendLine($"Date : {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine();

        sb.AppendLine(isFrench ? "[SYSTÈME]" : "[SYSTEM]");
        sb.AppendLine($"{(isFrench ? "Nom d'hôte" : "Hostname")}       : {HostName}");
        sb.AppendLine($"{(isFrench ? "Domaine / Groupe" : "Domain / Group")} : {DomainOrWorkgroup}");
        sb.AppendLine($"{(isFrench ? "Session active" : "Active user")}    : {UserName}");
        sb.AppendLine($"OS               : {OsEdition} {OsDisplayVersion} (Build {OsBuild} - {Architecture})");
        sb.AppendLine($"Uptime           : {Uptime}");
        sb.AppendLine();

        sb.AppendLine(isFrench ? "[MATÉRIEL]" : "[HARDWARE]");
        sb.AppendLine($"{(isFrench ? "Fabricant" : "Manufacturer")}     : {Manufacturer}");
        sb.AppendLine($"{(isFrench ? "Modèle" : "Model")}           : {Model}");
        sb.AppendLine($"{(isFrench ? "Carte mère" : "Motherboard")}      : {Motherboard}");
        sb.AppendLine($"{(isFrench ? "N° de série / Tag" : "Serial / Tag")}   : {SerialNumber}");
        sb.AppendLine($"BIOS             : {BiosVersion}");
        sb.AppendLine($"CPU              : {CpuName} ({CpuCoresSummary})");
        sb.AppendLine($"RAM              : {RamSummary}");
        sb.AppendLine($"GPU              : {GpuName}");
        sb.AppendLine();

        sb.AppendLine(isFrench ? "[STOCKAGE]" : "[STORAGE]");
        foreach (DiskVolumeInfo d in Disks)
        {
            string labelPart = string.IsNullOrWhiteSpace(d.Label) ? string.Empty : $" [{d.Label}]";
            sb.AppendLine($"- {d.DriveLetter}{labelPart} ({d.FileSystem}) : {d.SizeSummary} ({d.UsedPercent:0.#}%)");
        }
        sb.AppendLine();

        sb.AppendLine(isFrench ? "[RÉSEAU]" : "[NETWORK]");
        if (NetworkAdapters.Count == 0)
        {
            sb.AppendLine(isFrench ? "- Aucune interface réseau active" : "- No active network adapter");
        }
        else
        {
            foreach (NetworkAdapterInventory nic in NetworkAdapters)
            {
                sb.AppendLine($"- {nic.Name} ({nic.Description}) [{nic.Speed}]");
                sb.AppendLine($"  IPv4 : {nic.Ipv4Addresses} | MAC : {nic.MacAddress}");
                if (!string.IsNullOrWhiteSpace(nic.Gateway))
                    sb.AppendLine($"  GW   : {nic.Gateway} | DNS : {nic.DnsServers}");
            }
        }

        return sb.ToString().TrimEnd();
    }
}

public class SystemInventoryService
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private sealed class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    public async Task<SystemInventorySnapshot> CollectAsync(bool isFrench)
    {
        string hostName = Environment.MachineName;
        string userName = $"{Environment.UserDomainName}\\{Environment.UserName}";
        string arch = RuntimeInformation.OSArchitecture.ToString();
        string uptime = FormatUptime(TimeSpan.FromMilliseconds(Environment.TickCount64), isFrench);

        (string osEdition, string osDisplayVer, string osBuild) = ReadOsInfoFromRegistry();
        string cpuName = ReadCpuNameFromRegistry();
        string cpuCores = isFrench
            ? $"{Environment.ProcessorCount} cœurs logiques"
            : $"{Environment.ProcessorCount} logical cores";

        ulong totalRamBytes = GetTotalPhysicalMemoryBytes();
        string baseRamSummary = totalRamBytes > 0 ? FormatBytes(totalRamBytes) : "N/A";

        // Lecture instantanée depuis le Registre matériel
        RegistryBoardInfo regBoard = ReadBoardAndBiosFromRegistry();
        string regGpu = ReadGpuFromRegistry();

        List<DiskVolumeInfo> disks = CollectDiskVolumes(isFrench);
        List<NetworkAdapterInventory> nics = CollectActiveNetworkAdapters();

        // Complément CIM (N° de série BIOS/Carte mère, barrettes RAM, domaine)
        CimDetails cim = await QueryCimDetailsAsync();

        string manufacturer = FirstValid(regBoard.SystemManufacturer, cim.Manufacturer, regBoard.BoardManufacturer);
        string model = FirstValid(regBoard.SystemProduct, cim.Model, regBoard.BoardProduct);
        string motherboard = BuildMotherboardLabel(
            FirstValid(regBoard.BoardManufacturer, cim.BoardManufacturer),
            FirstValid(regBoard.BoardProduct, cim.BoardProduct));
        string serial = FirstValid(cim.SerialNumber, cim.BoardSerialNumber);
        string bios = FirstValid(regBoard.BiosVersion, cim.BiosVersion);
        string gpu = FirstValid(regGpu, cim.GpuName);

        string finalRam = !string.IsNullOrWhiteSpace(cim.RamDetails)
            ? $"{baseRamSummary} ({cim.RamDetails})"
            : baseRamSummary;

        return new SystemInventorySnapshot
        {
            HostName = hostName,
            DomainOrWorkgroup = !string.IsNullOrWhiteSpace(cim.Domain) ? cim.Domain : Environment.UserDomainName,
            UserName = userName,
            OsEdition = osEdition,
            OsDisplayVersion = osDisplayVer,
            OsBuild = osBuild,
            Architecture = arch,
            Uptime = uptime,
            Manufacturer = Fallback(manufacturer),
            Model = Fallback(model),
            Motherboard = Fallback(motherboard),
            SerialNumber = Fallback(serial),
            BiosVersion = Fallback(bios),
            CpuName = Fallback(cpuName),
            CpuCoresSummary = cpuCores,
            RamSummary = finalRam,
            GpuName = Fallback(gpu),
            Disks = disks,
            NetworkAdapters = nics
        };
    }

    private static bool IsPlaceholderValue(string? val)
    {
        if (string.IsNullOrWhiteSpace(val))
            return true;

        string trimmed = val.Trim();
        return trimmed.Equals("Default string", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("System manufacturer", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("System Product Name", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("System Version", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("Not Specified", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("None", StringComparison.OrdinalIgnoreCase);
    }

    private static string FirstValid(params string?[] candidates)
    {
        foreach (string? c in candidates)
        {
            if (!IsPlaceholderValue(c))
                return c!.Trim();
        }
        return string.Empty;
    }

    private static string BuildMotherboardLabel(string manufacturer, string product)
    {
        if (string.IsNullOrWhiteSpace(manufacturer) && string.IsNullOrWhiteSpace(product))
            return string.Empty;
        if (string.IsNullOrWhiteSpace(manufacturer))
            return product;
        if (string.IsNullOrWhiteSpace(product))
            return manufacturer;
        if (product.StartsWith(manufacturer, StringComparison.OrdinalIgnoreCase))
            return product;
        return $"{manufacturer} {product}";
    }

    private static string Fallback(string? val) =>
        string.IsNullOrWhiteSpace(val) ? "N/A" : val.Trim();

    private sealed record RegistryBoardInfo(
        string SystemManufacturer,
        string SystemProduct,
        string BoardManufacturer,
        string BoardProduct,
        string BiosVersion);

    private static RegistryBoardInfo ReadBoardAndBiosFromRegistry()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            if (key is null)
                return new RegistryBoardInfo(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);

            string sysMan = key.GetValue("SystemManufacturer")?.ToString() ?? string.Empty;
            string sysProd = key.GetValue("SystemProductName")?.ToString() ?? string.Empty;
            string boardMan = key.GetValue("BaseBoardManufacturer")?.ToString() ?? string.Empty;
            string boardProd = key.GetValue("BaseBoardProduct")?.ToString() ?? string.Empty;
            string biosVer = key.GetValue("BIOSVersion")?.ToString() ?? string.Empty;
            string biosDate = key.GetValue("BIOSReleaseDate")?.ToString() ?? string.Empty;

            string fullBios = !string.IsNullOrWhiteSpace(biosVer) && !string.IsNullOrWhiteSpace(biosDate)
                ? $"{biosVer.Trim()} ({biosDate.Trim()})"
                : biosVer.Trim();

            return new RegistryBoardInfo(sysMan, sysProd, boardMan, boardProd, fullBios);
        }
        catch
        {
            return new RegistryBoardInfo(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
        }
    }

    private static string ReadGpuFromRegistry()
    {
        var gpus = new List<string>();
        try
        {
            const string classPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            using RegistryKey? classKey = Registry.LocalMachine.OpenSubKey(classPath);
            if (classKey is null)
                return string.Empty;

            foreach (string subName in classKey.GetSubKeyNames())
            {
                if (subName.Length != 4 || !subName.All(char.IsDigit))
                    continue;

                using RegistryKey? adapterKey = classKey.OpenSubKey(subName);
                if (adapterKey is null)
                    continue;

                string? desc = adapterKey.GetValue("DriverDesc")?.ToString();
                if (string.IsNullOrWhiteSpace(desc))
                    continue;
                if (desc.Contains("Microsoft Basic Display", StringComparison.OrdinalIgnoreCase))
                    continue;

                ulong vramBytes = 0;
                object? qwMem = adapterKey.GetValue("HardwareInformation.qwMemorySize");
                if (qwMem is long lVal && lVal > 0)
                    vramBytes = (ulong)lVal;
                else if (qwMem is byte[] bytes && bytes.Length >= 8)
                    vramBytes = BitConverter.ToUInt64(bytes, 0);
                else if (adapterKey.GetValue("HardwareInformation.MemorySize") is int iVal && iVal > 0)
                    vramBytes = (ulong)(uint)iVal;

                string label = vramBytes > 0
                    ? $"{desc.Trim()} ({FormatBytes(vramBytes)})"
                    : desc.Trim();

                if (!gpus.Contains(label, StringComparer.OrdinalIgnoreCase))
                    gpus.Add(label);
            }
        }
        catch
        {
            // Ignoré
        }
        return string.Join(" / ", gpus);
    }

    private static (string Edition, string DisplayVersion, string Build) ReadOsInfoFromRegistry()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key is null)
                return (Environment.OSVersion.VersionString, string.Empty, Environment.OSVersion.Version.Build.ToString());

            string productName = key.GetValue("ProductName")?.ToString() ?? "Windows";
            string displayVer = key.GetValue("DisplayVersion")?.ToString()
                                ?? key.GetValue("ReleaseId")?.ToString()
                                ?? string.Empty;
            string currentBuild = key.GetValue("CurrentBuild")?.ToString() ?? Environment.OSVersion.Version.Build.ToString();
            string ubr = key.GetValue("UBR")?.ToString() ?? string.Empty;

            if (int.TryParse(currentBuild, out int buildNum) && buildNum >= 22000 &&
                productName.Contains("Windows 10", StringComparison.OrdinalIgnoreCase))
            {
                productName = productName.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase);
            }

            string fullBuild = string.IsNullOrWhiteSpace(ubr) ? currentBuild : $"{currentBuild}.{ubr}";
            return (productName, displayVer, fullBuild);
        }
        catch
        {
            return (Environment.OSVersion.VersionString, string.Empty, Environment.OSVersion.Version.Build.ToString());
        }
    }

    private static string ReadCpuNameFromRegistry()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            string? raw = key?.GetValue("ProcessorNameString")?.ToString();
            if (string.IsNullOrWhiteSpace(raw))
                return "N/A";

            return string.Join(" ", raw.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
        catch
        {
            return "N/A";
        }
    }

    private static ulong GetTotalPhysicalMemoryBytes()
    {
        try
        {
            var status = new MEMORYSTATUSEX();
            return GlobalMemoryStatusEx(status) ? status.ullTotalPhys : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static List<DiskVolumeInfo> CollectDiskVolumes(bool isFrench)
    {
        var list = new List<DiskVolumeInfo>();
        foreach (DriveInfo drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                    continue;

                long total = drive.TotalSize;
                long free = drive.AvailableFreeSpace;
                long used = Math.Max(0, total - free);
                double usedPct = total > 0 ? (used * 100.0 / total) : 0;

                string summary = isFrench
                    ? $"{FormatBytes(free)} libres / {FormatBytes(total)}"
                    : $"{FormatBytes(free)} free / {FormatBytes(total)}";

                list.Add(new DiskVolumeInfo(
                    DriveLetter: drive.Name.TrimEnd('\\'),
                    Label: drive.VolumeLabel,
                    FileSystem: drive.DriveFormat,
                    TotalBytes: total,
                    FreeBytes: free,
                    SizeSummary: summary,
                    UsedPercent: usedPct));
            }
            catch
            {
                // Ignorer lecteur inaccessible
            }
        }
        return list;
    }

    private static List<NetworkAdapterInventory> CollectActiveNetworkAdapters()
    {
        var list = new List<NetworkAdapterInventory>();
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                IPInterfaceProperties ipProps = nic.GetIPProperties();
                List<string> ipv4List = ipProps.UnicastAddresses
                    .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(u => $"{u.Address}/{MaskToPrefix(u.IPv4Mask)}")
                    .ToList();

                if (ipv4List.Count == 0)
                    continue;

                string mac = FormatMac(nic.GetPhysicalAddress().GetAddressBytes());
                string gateways = string.Join(", ", ipProps.GatewayAddresses
                    .Where(g => g.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(g => g.Address.ToString()));
                string dns = string.Join(", ", ipProps.DnsAddresses
                    .Where(d => d.AddressFamily == AddressFamily.InterNetwork)
                    .Select(d => d.ToString()));
                string speed = FormatLinkSpeed(nic.Speed);

                list.Add(new NetworkAdapterInventory(
                    Name: nic.Name,
                    Description: nic.Description,
                    MacAddress: mac,
                    Ipv4Addresses: string.Join(", ", ipv4List),
                    Gateway: gateways,
                    DnsServers: dns,
                    Speed: speed));
            }
        }
        catch
        {
            // Ignoré
        }
        return list;
    }

    private static string FormatMac(byte[] bytes) =>
        bytes.Length == 0 ? "N/A" : string.Join(":", bytes.Select(b => b.ToString("X2")));

    private static int MaskToPrefix(System.Net.IPAddress? mask)
    {
        if (mask is null)
            return 24;
        int bits = 0;
        foreach (byte b in mask.GetAddressBytes())
        {
            byte v = b;
            while (v != 0)
            {
                bits += v & 1;
                v >>= 1;
            }
        }
        return bits;
    }

    private static string FormatLinkSpeed(long bitsPerSecond)
    {
        if (bitsPerSecond <= 0)
            return "N/A";
        if (bitsPerSecond >= 1_000_000_000)
            return $"{bitsPerSecond / 1_000_000_000.0:0.#} Gbps";
        return $"{bitsPerSecond / 1_000_000.0:0.#} Mbps";
    }

    private static string FormatUptime(TimeSpan ts, bool isFrench)
    {
        if (ts.TotalDays >= 1)
            return isFrench ? $"{(int)ts.TotalDays} j {ts.Hours} h {ts.Minutes} min" : $"{(int)ts.TotalDays}d {ts.Hours}h {ts.Minutes}m";
        return isFrench ? $"{ts.Hours} h {ts.Minutes} min" : $"{ts.Hours}h {ts.Minutes}m";
    }

    public static string FormatBytes(ulong bytes)
    {
        string[] units = { "o", "Ko", "Mo", "Go", "To" };
        double val = bytes;
        int idx = 0;
        while (val >= 1024 && idx < units.Length - 1)
        {
            val /= 1024;
            idx++;
        }
        return $"{val:0.#} {units[idx]}";
    }

    public static string FormatBytes(long bytes) =>
        bytes <= 0 ? "0 o" : FormatBytes((ulong)bytes);

    private sealed record CimDetails(
        string Manufacturer,
        string Model,
        string BoardManufacturer,
        string BoardProduct,
        string BoardSerialNumber,
        string Domain,
        string SerialNumber,
        string BiosVersion,
        string GpuName,
        string RamDetails);

    private static async Task<CimDetails> QueryCimDetailsAsync()
    {
        const string psScript = """
            $ErrorActionPreference = 'SilentlyContinue'
            [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
            $cs = Get-CimInstance -ClassName Win32_ComputerSystem | Select-Object -First 1
            $bb = Get-CimInstance -ClassName Win32_BaseBoard | Select-Object -First 1
            $bios = Get-CimInstance -ClassName Win32_BIOS | Select-Object -First 1
            $gpus = @(Get-CimInstance -ClassName Win32_VideoController | Select-Object -ExpandProperty Name)
            $mems = @(Get-CimInstance -ClassName Win32_PhysicalMemory)

            $ramStr = ''
            if ($mems.Count -gt 0) {
                $speed = ($mems | Select-Object -First 1).ConfiguredClockSpeed
                if (-not $speed) { $speed = ($mems | Select-Object -First 1).Speed }
                $speedPart = if ($speed) { " @ $speed MHz" } else { '' }
                $ramStr = "$($mems.Count) barrette(s)$speedPart"
            }

            $obj = [PSCustomObject]@{
                Manufacturer      = if ($cs) { $cs.Manufacturer } else { '' }
                Model             = if ($cs) { $cs.Model } else { '' }
                BoardManufacturer = if ($bb) { $bb.Manufacturer } else { '' }
                BoardProduct      = if ($bb) { $bb.Product } else { '' }
                BoardSerialNumber = if ($bb) { $bb.SerialNumber } else { '' }
                Domain            = if ($cs) { $cs.Domain } else { '' }
                SerialNumber      = if ($bios) { $bios.SerialNumber } else { '' }
                BiosVersion       = if ($bios) { $bios.SMBIOSBIOSVersion } else { '' }
                GpuName           = ($gpus -join ' / ')
                RamDetails        = $ramStr
            }
            $obj | ConvertTo-Json -Compress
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

            using var process = Process.Start(psi);
            if (process is null)
                return new CimDetails(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            string json = await process.StandardOutput.ReadToEndAsync(cts.Token);
            await process.WaitForExitAsync(cts.Token);

            if (string.IsNullOrWhiteSpace(json))
                return new CimDetails(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);

            using JsonDocument doc = JsonDocument.Parse(json.Trim());
            JsonElement root = doc.RootElement;

            static string ReadStr(JsonElement el, string prop) =>
                el.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString() ?? string.Empty
                    : string.Empty;

            return new CimDetails(
                Manufacturer: ReadStr(root, "Manufacturer"),
                Model: ReadStr(root, "Model"),
                BoardManufacturer: ReadStr(root, "BoardManufacturer"),
                BoardProduct: ReadStr(root, "BoardProduct"),
                BoardSerialNumber: ReadStr(root, "BoardSerialNumber"),
                Domain: ReadStr(root, "Domain"),
                SerialNumber: ReadStr(root, "SerialNumber"),
                BiosVersion: ReadStr(root, "BiosVersion"),
                GpuName: ReadStr(root, "GpuName"),
                RamDetails: ReadStr(root, "RamDetails"));
        }
        catch
        {
            return new CimDetails(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty);
        }
    }
}