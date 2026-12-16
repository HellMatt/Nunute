using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Nunute.Services;

public sealed class DiskTelemetryItem
{
    public int Index { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public double ActivityPercent { get; init; }
    public double? TempC { get; init; }
}

public sealed class OverlayTelemetrySnapshot
{
    public double CpuPercent { get; init; }
    public double? CpuTempC { get; init; }

    public double RamPercent { get; init; }
    public double RamUsedGb { get; init; }
    public double RamTotalGb { get; init; }
    public double? RamTempC { get; init; }

    public double GpuPercent { get; init; }
    public double? GpuTempC { get; init; }

    public double Fps { get; init; }

    public string NetAdapterLabel { get; init; } = "Réseau";
    public double NetDownloadKBps { get; init; }
    public double NetUploadKBps { get; init; }

    public List<DiskTelemetryItem> Disks { get; init; } = new();
}

public sealed class OverlayTelemetryService : IDisposable
{
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuBaseline;

    private string? _lastNicId;
    private long _prevBytesReceived;
    private long _prevBytesSent;
    private DateTime _prevNetTimestamp = DateTime.MinValue;

    private readonly string? _nvidiaSmiPath = ResolveNvidiaSmiPath();

    public OverlayTelemetrySnapshot Collect()
    {
        double cpuPct = ReadCpuUsagePercent();
        var (ramPct, ramUsedGb, ramTotalGb) = ReadMemoryUsage();
        var (nicLabel, downKBps, upKBps) = ReadNetworkTraffic();

        var hwSensors = ReadExternalHardwareMonitorSensors();

        double? cpuTemp = hwSensors.CpuTemp ?? ReadAcpiCpuTemp();
        double? ramTemp = hwSensors.RamTemp ?? ReadWmiMemoryTemp();
        var (gpuPct, gpuTemp) = ReadGpuMetrics(hwSensors.GpuLoad, hwSensors.GpuTemp);
        double fps = TryReadRtssFps() ?? hwSensors.Fps ?? 0;
        List<DiskTelemetryItem> disks = ReadAllDisksTelemetry(hwSensors.DiskTempsByIndex);

        return new OverlayTelemetrySnapshot
        {
            CpuPercent = cpuPct,
            CpuTempC = cpuTemp,
            RamPercent = ramPct,
            RamUsedGb = ramUsedGb,
            RamTotalGb = ramTotalGb,
            RamTempC = ramTemp,
            GpuPercent = gpuPct,
            GpuTempC = gpuTemp,
            Fps = fps,
            NetAdapterLabel = nicLabel,
            NetDownloadKBps = downKBps,
            NetUploadKBps = upKBps,
            Disks = disks
        };
    }

    public void Dispose()
    {
        // Aucune ressource native persistante à libérer
    }

    #region Mesure FPS (RTSS Shared Memory sécurisée)

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private static uint GetForegroundProcessId()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return 0;
        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }

    private static double? TryReadRtssFps()
    {
        try
        {
            using var mmf = MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2", MemoryMappedFileRights.Read);
            using var accessor = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);

            uint signature = accessor.ReadUInt32(0);
            if (signature != 0x53535452) // 'RTSS'
                return null;

            uint appEntrySize = accessor.ReadUInt32(8);
            uint appArrOffset = accessor.ReadUInt32(12);
            uint appArrSize = accessor.ReadUInt32(16);

            uint fgPid = GetForegroundProcessId();
            double maxFps = 0;

            for (uint i = 0; i < appArrSize; i++)
            {
                long entryOffset = appArrOffset + (long)i * appEntrySize;
                if (entryOffset + 40 > accessor.Capacity)
                    break;

                uint pid = accessor.ReadUInt32(entryOffset);
                if (pid == 0)
                    continue;

                uint statFlags = accessor.ReadUInt32(entryOffset + 32);
                uint frames = accessor.ReadUInt32(entryOffset + 36);
                uint time0 = accessor.ReadUInt32(entryOffset + 24);
                uint time1 = accessor.ReadUInt32(entryOffset + 28);

                if (time1 > time0 && frames > 0)
                {
                    double fps = frames * 1000.0 / (time1 - time0);
                    if (pid == fgPid)
                        return Math.Round(fps, 0);
                    if (fps > maxFps)
                        maxFps = fps;
                }
                else if (statFlags != 0 && entryOffset + 288 <= accessor.Capacity)
                {
                    uint instantFrameTimeUs = accessor.ReadUInt32(entryOffset + 284);
                    if (instantFrameTimeUs > 0)
                    {
                        double fps = 1_000_000.0 / instantFrameTimeUs;
                        if (pid == fgPid)
                            return Math.Round(fps, 0);
                        if (fps > maxFps)
                            maxFps = fps;
                    }
                }
            }

            return maxFps > 0 ? Math.Round(maxFps, 0) : null;
        }
        catch
        {
            return null;
        }
    }

    #endregion

    #region CPU & RAM

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
        public ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    private double ReadCpuUsagePercent()
    {
        if (!GetSystemTimes(out FILETIME idleFt, out FILETIME kernelFt, out FILETIME userFt))
            return 0;

        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();

        if (!_hasCpuBaseline)
        {
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            _hasCpuBaseline = true;
            return 0;
        }

        ulong idleDiff = idle - _prevIdle;
        ulong kernelDiff = kernel - _prevKernel;
        ulong userDiff = user - _prevUser;

        _prevIdle = idle;
        _prevKernel = kernel;
        _prevUser = user;

        ulong total = kernelDiff + userDiff;
        if (total == 0)
            return 0;

        return Math.Clamp((double)(total - idleDiff) / total * 100.0, 0.0, 100.0);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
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
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private static (double Percent, double UsedGb, double TotalGb) ReadMemoryUsage()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
            return (0, 0, 0);

        double totalGb = status.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
        double usedGb = (status.ullTotalPhys - status.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
        double pct = (double)(status.ullTotalPhys - status.ullAvailPhys) / status.ullTotalPhys * 100.0;
        return (Math.Clamp(pct, 0, 100), usedGb, totalGb);
    }

    #endregion

    #region Réseau (Ethernet / Wi-Fi)

    private (string Label, double DownloadKBps, double UploadKBps) ReadNetworkTraffic()
    {
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n =>
                    n.OperationalStatus == OperationalStatus.Up &&
                    (n.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                     n.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet ||
                     n.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT ||
                     n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) &&
                    !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) &&
                    !n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) &&
                    !n.Description.Contains("Loopback", StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (candidates.Count == 0)
                return ("Hors ligne", 0, 0);

            var activeNic = candidates
                .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                .ThenByDescending(n =>
                {
                    var s = n.GetIPStatistics();
                    return s.BytesReceived + s.BytesSent;
                })
                .First();

            string typeLabel = activeNic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211
                ? "Wi-Fi"
                : "Ethernet";

            var stats = activeNic.GetIPStatistics();
            DateTime now = DateTime.UtcNow;

            if (_lastNicId != activeNic.Id || _prevNetTimestamp == DateTime.MinValue)
            {
                _lastNicId = activeNic.Id;
                _prevBytesReceived = stats.BytesReceived;
                _prevBytesSent = stats.BytesSent;
                _prevNetTimestamp = now;
                return (typeLabel, 0, 0);
            }

            double elapsedSec = (now - _prevNetTimestamp).TotalSeconds;
            if (elapsedSec <= 0.05)
                return (typeLabel, 0, 0);

            double downKBps = Math.Max(0, (stats.BytesReceived - _prevBytesReceived) / 1024.0 / elapsedSec);
            double upKBps = Math.Max(0, (stats.BytesSent - _prevBytesSent) / 1024.0 / elapsedSec);

            _prevBytesReceived = stats.BytesReceived;
            _prevBytesSent = stats.BytesSent;
            _prevNetTimestamp = now;

            return (typeLabel, downKBps, upKBps);
        }
        catch
        {
            return ("Réseau", 0, 0);
        }
    }

    #endregion

    #region Tous les disques (Activité + Température par disque physique)

    private static List<DiskTelemetryItem> ReadAllDisksTelemetry(Dictionary<int, double> externalDiskTemps)
    {
        var result = new List<DiskTelemetryItem>();

        var perfByIndex = new Dictionary<int, (double Percent, string Letters)>();
        try
        {
            using var perfSearcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT Name, PercentDiskTime FROM Win32_PerfFormattedData_PerfDisk_PhysicalDisk");

            foreach (ManagementObject obj in perfSearcher.Get())
            {
                string name = obj["Name"]?.ToString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name) || name.Equals("_Total", StringComparison.OrdinalIgnoreCase))
                    continue;

                int spaceIdx = name.IndexOf(' ');
                string idxPart = spaceIdx > 0 ? name[..spaceIdx] : name;
                if (int.TryParse(idxPart, out int diskIdx))
                {
                    double pct = obj["PercentDiskTime"] is not null
                        ? Math.Clamp(Convert.ToDouble(obj["PercentDiskTime"]), 0.0, 100.0)
                        : 0.0;
                    string letters = spaceIdx > 0 ? name[(spaceIdx + 1)..].Trim() : string.Empty;
                    perfByIndex[diskIdx] = (pct, letters);
                }
            }
        }
        catch { }

        var wmiStorageTemps = ReadWmiPhysicalDiskTemperatures();

        try
        {
            using var driveSearcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT Index, Model FROM Win32_DiskDrive");

            var drives = driveSearcher.Get()
                .Cast<ManagementObject>()
                .Select(d => new
                {
                    Index = Convert.ToInt32(d["Index"] ?? 0),
                    Model = (d["Model"]?.ToString() ?? $"Disque {d["Index"]}").Trim()
                })
                .OrderBy(d => d.Index)
                .ToList();

            foreach (var drv in drives)
            {
                perfByIndex.TryGetValue(drv.Index, out var perf);

                double? temp = null;
                if (externalDiskTemps.TryGetValue(drv.Index, out double extT))
                    temp = extT;
                else
                    temp = ReadPhysicalDriveTemperatureIoctl(drv.Index);

                if (!temp.HasValue && wmiStorageTemps.TryGetValue(drv.Index, out double wmiT))
                    temp = wmiT;

                string label = string.IsNullOrWhiteSpace(perf.Letters)
                    ? $"Disque {drv.Index} — {drv.Model}"
                    : $"Disque {drv.Index} ({perf.Letters}) — {drv.Model}";

                result.Add(new DiskTelemetryItem
                {
                    Index = drv.Index,
                    DisplayName = label,
                    ActivityPercent = perf.Percent,
                    TempC = temp
                });
            }
        }
        catch
        {
            foreach (var kvp in perfByIndex.OrderBy(k => k.Key))
            {
                double? temp = ReadPhysicalDriveTemperatureIoctl(kvp.Key);
                if (!temp.HasValue && wmiStorageTemps.TryGetValue(kvp.Key, out double wmiT))
                    temp = wmiT;

                string label = string.IsNullOrWhiteSpace(kvp.Value.Letters)
                    ? $"Disque {kvp.Key}"
                    : $"Disque {kvp.Key} ({kvp.Value.Letters})";

                result.Add(new DiskTelemetryItem
                {
                    Index = kvp.Key,
                    DisplayName = label,
                    ActivityPercent = kvp.Value.Percent,
                    TempC = temp
                });
            }
        }

        return result;
    }

    private static Dictionary<int, double> ReadWmiPhysicalDiskTemperatures()
    {
        var temps = new Dictionary<int, double>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\Microsoft\Windows\Storage",
                "SELECT DeviceId FROM MSFT_PhysicalDisk");

            foreach (ManagementObject disk in searcher.Get())
            {
                if (!int.TryParse(disk["DeviceId"]?.ToString(), out int idx))
                    continue;

                foreach (ManagementBaseObject rel in disk.GetRelated("MSFT_StorageReliabilityCounter"))
                {
                    if (rel["Temperature"] is not null)
                    {
                        double t = Convert.ToDouble(rel["Temperature"]);
                        if (t > 0 && t < 130)
                        {
                            temps[idx] = t;
                            break;
                        }
                    }
                }
            }
        }
        catch { }
        return temps;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        IntPtr hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    private static double? ReadPhysicalDriveTemperatureIoctl(int diskIndex)
    {
        const uint FILE_SHARE_READ = 0x00000001;
        const uint FILE_SHARE_WRITE = 0x00000002;
        const uint OPEN_EXISTING = 3;
        const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        const uint StorageDeviceTemperatureProperty = 49;

        IntPtr handle = CreateFileW(
            $@"\\.\PhysicalDrive{diskIndex}",
            0,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
            return null;

        IntPtr inBuf = IntPtr.Zero;
        IntPtr outBuf = IntPtr.Zero;

        try
        {
            const int inSize = 12;
            const int outSize = 512;
            inBuf = Marshal.AllocHGlobal(inSize);
            outBuf = Marshal.AllocHGlobal(outSize);

            Marshal.WriteInt32(inBuf, 0, (int)StorageDeviceTemperatureProperty);
            Marshal.WriteInt32(inBuf, 4, 0);
            Marshal.WriteInt32(inBuf, 8, 0);

            if (DeviceIoControl(handle, IOCTL_STORAGE_QUERY_PROPERTY, inBuf, inSize, outBuf, outSize, out uint bytesReturned, IntPtr.Zero)
                && bytesReturned >= 28)
            {
                short infoCount = Marshal.ReadInt16(outBuf, 12);
                short tempC = Marshal.ReadInt16(outBuf, 26);
                if (infoCount >= 1 && tempC > 0 && tempC < 130)
                    return tempC;
            }
        }
        catch { }
        finally
        {
            if (inBuf != IntPtr.Zero) Marshal.FreeHGlobal(inBuf);
            if (outBuf != IntPtr.Zero) Marshal.FreeHGlobal(outBuf);
            CloseHandle(handle);
        }

        return null;
    }

    #endregion

    #region GPU (D3DKMT + NVSMI + WMI)

    private (double LoadPercent, double? TempC) ReadGpuMetrics(double? externalLoad, double? externalTemp)
    {
        double? d3dTemp = ReadD3DKmtGpuTemperature();
        double? temp = externalTemp ?? d3dTemp;
        double? load = externalLoad;

        if ((!temp.HasValue || !load.HasValue) && !string.IsNullOrEmpty(_nvidiaSmiPath))
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = _nvidiaSmiPath,
                    Arguments = "--query-gpu=utilization.gpu,temperature.gpu --format=csv,noheader,nounits",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc is not null)
                {
                    string output = proc.StandardOutput.ReadLine() ?? string.Empty;
                    proc.WaitForExit(350);

                    string[] parts = output.Split(',');
                    if (parts.Length >= 2)
                    {
                        if (!load.HasValue && double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double nvLoad))
                            load = nvLoad;
                        if (!temp.HasValue && double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double nvTemp))
                            temp = nvTemp;
                    }
                }
            }
            catch { }
        }

        double finalLoad = Math.Clamp(load ?? ReadWmiGpuEngineLoad(), 0.0, 100.0);
        return (finalLoad, temp);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ADAPTERINFO
    {
        public uint hAdapter;
        public LUID AdapterLuid;
        public uint NumOfSources;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bPresentMoveRegionsPreferred;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ENUMADAPTERS2
    {
        public uint NumAdapters;
        public IntPtr pAdapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_QUERYADAPTERINFO
    {
        public uint hAdapter;
        public uint Type;
        public IntPtr pPrivateDriverData;
        public uint PrivateDriverDataSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_ADAPTER_PERFDATA
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency;
        public ulong MaxMemoryFrequency;
        public ulong MaxMemoryFrequencyOC;
        public ulong MemoryBandwidth;
        public ulong PCIEBandwidth;
        public uint FanRPM;
        public uint Power;
        public uint Temperature;
        public byte PowerStateOverride;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3DKMT_CLOSEADAPTER
    {
        public uint hAdapter;
    }

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2 pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO pData);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER pData);

    private static double? ReadD3DKmtGpuTemperature()
    {
        const uint KMTQAITYPE_ADAPTERPERFDATA = 62;
        IntPtr adaptersPtr = IntPtr.Zero;
        IntPtr perfPtr = IntPtr.Zero;

        try
        {
            var enumData = new D3DKMT_ENUMADAPTERS2();
            if (D3DKMTEnumAdapters2(ref enumData) != 0 || enumData.NumAdapters == 0)
                return null;

            int infoSize = Marshal.SizeOf<D3DKMT_ADAPTERINFO>();
            adaptersPtr = Marshal.AllocHGlobal(infoSize * (int)enumData.NumAdapters);
            enumData.pAdapters = adaptersPtr;

            if (D3DKMTEnumAdapters2(ref enumData) != 0)
                return null;

            int perfSize = Marshal.SizeOf<D3DKMT_ADAPTER_PERFDATA>();
            perfPtr = Marshal.AllocHGlobal(perfSize);
            double? maxTemp = null;

            for (int i = 0; i < enumData.NumAdapters; i++)
            {
                var adapter = Marshal.PtrToStructure<D3DKMT_ADAPTERINFO>(IntPtr.Add(adaptersPtr, i * infoSize));
                try
                {
                    Marshal.WriteInt32(perfPtr, 0, 0);
                    var query = new D3DKMT_QUERYADAPTERINFO
                    {
                        hAdapter = adapter.hAdapter,
                        Type = KMTQAITYPE_ADAPTERPERFDATA,
                        pPrivateDriverData = perfPtr,
                        PrivateDriverDataSize = (uint)perfSize
                    };

                    if (D3DKMTQueryAdapterInfo(ref query) == 0)
                    {
                        var perf = Marshal.PtrToStructure<D3DKMT_ADAPTER_PERFDATA>(perfPtr);
                        double celsius = perf.Temperature / 10.0;
                        if (celsius > 5 && celsius < 130)
                            maxTemp = maxTemp.HasValue ? Math.Max(maxTemp.Value, celsius) : celsius;
                    }
                }
                finally
                {
                    var close = new D3DKMT_CLOSEADAPTER { hAdapter = adapter.hAdapter };
                    D3DKMTCloseAdapter(ref close);
                }
            }

            return maxTemp;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (adaptersPtr != IntPtr.Zero) Marshal.FreeHGlobal(adaptersPtr);
            if (perfPtr != IntPtr.Zero) Marshal.FreeHGlobal(perfPtr);
        }
    }

    private static double ReadWmiGpuEngineLoad()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine");

            double maxEngine = 0;
            foreach (ManagementObject obj in searcher.Get())
            {
                if (obj["UtilizationPercentage"] is not null)
                {
                    double val = Convert.ToDouble(obj["UtilizationPercentage"]);
                    if (val > maxEngine)
                        maxEngine = val;
                }
            }
            return Math.Clamp(maxEngine, 0.0, 100.0);
        }
        catch
        {
            return 0;
        }
    }

    #endregion

    #region Températures CPU / RAM / Capteurs externes

    private static double? ReadAcpiCpuTemp()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\WMI",
                "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");

            double? maxTemp = null;
            foreach (ManagementObject obj in searcher.Get())
            {
                if (obj["CurrentTemperature"] is not null)
                {
                    double kelvinTenths = Convert.ToDouble(obj["CurrentTemperature"]);
                    double celsius = (kelvinTenths - 2732.0) / 10.0;
                    if (celsius > 5 && celsius < 125)
                        maxTemp = maxTemp.HasValue ? Math.Max(maxTemp.Value, celsius) : celsius;
                }
            }
            return maxTemp;
        }
        catch
        {
            return null;
        }
    }

    private static double? ReadWmiMemoryTemp()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT CurrentReading, Description FROM Win32_TemperatureProbe");

            foreach (ManagementObject obj in searcher.Get())
            {
                string desc = obj["Description"]?.ToString() ?? string.Empty;
                if ((desc.Contains("Memory", StringComparison.OrdinalIgnoreCase) ||
                     desc.Contains("DIMM", StringComparison.OrdinalIgnoreCase) ||
                     desc.Contains("RAM", StringComparison.OrdinalIgnoreCase)) &&
                    obj["CurrentReading"] is not null)
                {
                    double raw = Convert.ToDouble(obj["CurrentReading"]);
                    double celsius = raw > 200 ? raw / 10.0 : raw;
                    if (celsius > 5 && celsius < 115)
                        return celsius;
                }
            }
        }
        catch { }
        return null;
    }

    private static (double? CpuTemp, double? RamTemp, double? GpuLoad, double? GpuTemp, double? Fps, Dictionary<int, double> DiskTempsByIndex) ReadExternalHardwareMonitorSensors()
    {
        var diskTemps = new Dictionary<int, double>();

        foreach (string ns in new[] { @"root\LibreHardwareMonitor", @"root\OpenHardwareMonitor" })
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(ns, "SELECT Name, Identifier, SensorType, Value FROM Sensor");
                using ManagementObjectCollection results = searcher.Get();
                if (results.Count == 0)
                    continue;

                double? cpuTemp = null, ramTemp = null, gpuLoad = null, gpuTemp = null, fps = null;

                foreach (ManagementObject s in results)
                {
                    string id = s["Identifier"]?.ToString() ?? string.Empty;
                    string name = s["Name"]?.ToString() ?? string.Empty;
                    string type = s["SensorType"]?.ToString() ?? string.Empty;
                    if (s["Value"] is null)
                        continue;

                    double val = Convert.ToDouble(s["Value"]);

                    if (type.Equals("Temperature", StringComparison.OrdinalIgnoreCase))
                    {
                        if (id.Contains("cpu", StringComparison.OrdinalIgnoreCase) &&
                            (name.Contains("Package", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("Core", StringComparison.OrdinalIgnoreCase) ||
                             cpuTemp is null))
                        {
                            cpuTemp = Math.Max(cpuTemp ?? val, val);
                        }
                        else if (id.Contains("ram", StringComparison.OrdinalIgnoreCase) ||
                                 name.Contains("Memory", StringComparison.OrdinalIgnoreCase) ||
                                 name.Contains("DIMM", StringComparison.OrdinalIgnoreCase))
                        {
                            ramTemp = Math.Max(ramTemp ?? val, val);
                        }
                        else if (id.Contains("gpu", StringComparison.OrdinalIgnoreCase))
                        {
                            gpuTemp = Math.Max(gpuTemp ?? val, val);
                        }
                        else if (id.Contains("hdd/", StringComparison.OrdinalIgnoreCase) ||
                                 id.Contains("nvme/", StringComparison.OrdinalIgnoreCase))
                        {
                            string[] segments = id.Split('/', StringSplitOptions.RemoveEmptyEntries);
                            if (segments.Length >= 2 && int.TryParse(segments[1], out int dIdx))
                                diskTemps[dIdx] = val;
                        }
                    }
                    else if (type.Equals("Load", StringComparison.OrdinalIgnoreCase) &&
                             id.Contains("gpu", StringComparison.OrdinalIgnoreCase) &&
                             name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                    {
                        gpuLoad = val;
                    }
                    else if (name.Contains("FPS", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("Framerate", StringComparison.OrdinalIgnoreCase))
                    {
                        fps = val;
                    }
                }

                return (cpuTemp, ramTemp, gpuLoad, gpuTemp, fps, diskTemps);
            }
            catch { }
        }

        return (null, null, null, null, null, diskTemps);
    }

    private static string? ResolveNvidiaSmiPath()
    {
        string sysPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
        if (File.Exists(sysPath))
            return sysPath;

        string pfPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe");
        return File.Exists(pfPath) ? pfPath : null;
    }

    #endregion
}