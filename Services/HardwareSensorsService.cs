using System.ComponentModel;
using System.Management;
using System.Security.Principal;
using System.Windows.Media;
using LibreHardwareMonitor.Hardware;

namespace Nunute.Services;

public sealed class SensorReadingItem : INotifyPropertyChanged
{
    private string _currentFormatted = "—";
    private string _minFormatted = "—";
    private string _maxFormatted = "—";
    private bool _isAlert;

    public string HardwareName { get; init; } = string.Empty;
    public string HardwareCategory { get; init; } = string.Empty;
    public string SensorName { get; init; } = string.Empty;
    public string SensorTypeLabel { get; init; } = string.Empty;
    public string Unit { get; init; } = string.Empty;
    public float? RawValue { get; set; }
    public float? RawMin { get; set; }
    public float? RawMax { get; set; }

    public string CurrentFormatted
    {
        get => _currentFormatted;
        set
        {
            if (_currentFormatted != value)
            {
                _currentFormatted = value;
                OnPropertyChanged(nameof(CurrentFormatted));
            }
        }
    }

    public string MinFormatted
    {
        get => _minFormatted;
        set
        {
            if (_minFormatted != value)
            {
                _minFormatted = value;
                OnPropertyChanged(nameof(MinFormatted));
            }
        }
    }

    public string MaxFormatted
    {
        get => _maxFormatted;
        set
        {
            if (_maxFormatted != value)
            {
                _maxFormatted = value;
                OnPropertyChanged(nameof(MaxFormatted));
            }
        }
    }

    public bool IsAlert
    {
        get => _isAlert;
        set
        {
            if (_isAlert != value)
            {
                _isAlert = value;
                OnPropertyChanged(nameof(IsAlert));
                OnPropertyChanged(nameof(ValueBrush));
            }
        }
    }

    public Brush ValueBrush => IsAlert
        ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
        : new SolidColorBrush(Color.FromRgb(56, 189, 248));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class HardwareSensorsSnapshot
{
    public List<SensorReadingItem> Sensors { get; init; } = new();
    public float? CpuMaxTempC { get; init; }
    public float? GpuMaxTempC { get; init; }
    public int? MaxFanRpm { get; init; }
    public bool HasZeroRpmFansOnly { get; init; }
    public bool NeedsAdminForFullSensors { get; init; }
}

public sealed class HardwareSensorsService : IDisposable
{
    private Computer? _computer;
    private readonly Dictionary<string, (float Min, float Max)> _sessionMinMax = new(StringComparer.Ordinal);
    private bool _lhmUnavailable;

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

    private void EnsureComputerInitialized()
    {
        if (_computer is not null || _lhmUnavailable)
            return;

        try
        {
            var comp = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMotherboardEnabled = true,
                IsControllerEnabled = true,
                IsMemoryEnabled = true,
                IsStorageEnabled = true,
                IsBatteryEnabled = false,
                IsNetworkEnabled = false
            };
            comp.Open();
            _computer = comp;
        }
        catch
        {
            _lhmUnavailable = true;
        }
    }

    public void ResetMinMax() => _sessionMinMax.Clear();

    public Task<HardwareSensorsSnapshot> ReadSensorsAsync(bool isFrench)
    {
        return Task.Run(() =>
        {
            EnsureComputerInitialized();
            var items = new List<SensorReadingItem>();
            bool isAdmin = IsAdministrator();

            if (_computer is not null)
            {
                try
                {
                    foreach (IHardware hw in _computer.Hardware)
                        CollectHardwareRecursive(hw, items, isFrench);
                }
                catch
                {
                    // Repli WMI ci-dessous
                }
            }

            float? cpuTemp = FindCpuTemperature(items);

            // Compléter avec les zones thermiques ACPI WMI si aucune sonde CPU n'a été lue
            if (!cpuTemp.HasValue)
            {
                CollectWmiFallbackSensors(items, isFrench);
                cpuTemp = FindCpuTemperature(items)
                          ?? items.Where(s => s.Unit == "°C" && s.HardwareName.Contains("ACPI", StringComparison.OrdinalIgnoreCase))
                                  .Select(s => s.RawValue)
                                  .Max();
            }

            float? gpuTemp = items
                .Where(s => s.Unit == "°C" && s.HardwareCategory.Contains("GPU", StringComparison.OrdinalIgnoreCase))
                .Select(s => s.RawValue)
                .Max();

            var fanValues = items
                .Where(s => s.Unit == "RPM" && s.RawValue.HasValue)
                .Select(s => (int)Math.Round(s.RawValue!.Value))
                .ToList();

            int? activeMaxFan = fanValues.Where(v => v > 0).Select(v => (int?)v).Max();
            bool hasZeroFansOnly = !activeMaxFan.HasValue && fanValues.Count > 0;
            bool needsAdmin = !isAdmin && (!cpuTemp.HasValue || !activeMaxFan.HasValue);

            return new HardwareSensorsSnapshot
            {
                Sensors = items,
                CpuMaxTempC = cpuTemp,
                GpuMaxTempC = gpuTemp,
                MaxFanRpm = activeMaxFan,
                HasZeroRpmFansOnly = hasZeroFansOnly,
                NeedsAdminForFullSensors = needsAdmin
            };
        });
    }

    private static float? FindCpuTemperature(IEnumerable<SensorReadingItem> items) =>
        items.Where(s => s.Unit == "°C" &&
                         (s.HardwareCategory.Equals("CPU", StringComparison.OrdinalIgnoreCase) ||
                          s.SensorName.Contains("CPU", StringComparison.OrdinalIgnoreCase)))
             .Select(s => s.RawValue)
             .Max();

    private void CollectHardwareRecursive(IHardware hw, List<SensorReadingItem> sink, bool isFrench)
    {
        hw.Update();

        foreach (ISensor sensor in hw.Sensors)
        {
            if (!sensor.Value.HasValue || float.IsNaN(sensor.Value.Value) || float.IsInfinity(sensor.Value.Value))
                continue;

            if (sensor.SensorType is not (SensorType.Temperature or SensorType.Fan or SensorType.Voltage or SensorType.Clock or SensorType.Power or SensorType.Load))
                continue;

            float val = sensor.Value.Value;
            string key = $"{hw.Identifier}:{sensor.Identifier}";

            if (_sessionMinMax.TryGetValue(key, out (float Min, float Max) existing))
            {
                existing = (Math.Min(existing.Min, val), Math.Max(existing.Max, val));
                _sessionMinMax[key] = existing;
            }
            else
            {
                existing = (sensor.Min ?? val, sensor.Max ?? val);
                _sessionMinMax[key] = existing;
            }

            (string typeLabel, string unit, string format) = GetSensorMetadata(sensor.SensorType, isFrench);
            bool alert = sensor.SensorType == SensorType.Temperature && val >= 88f;

            sink.Add(new SensorReadingItem
            {
                HardwareName = hw.Name,
                HardwareCategory = GetHardwareCategoryLabel(hw.HardwareType, isFrench),
                SensorName = sensor.Name,
                SensorTypeLabel = typeLabel,
                Unit = unit,
                RawValue = val,
                RawMin = existing.Min,
                RawMax = existing.Max,
                CurrentFormatted = $"{val.ToString(format)} {unit}",
                MinFormatted = $"{existing.Min.ToString(format)} {unit}",
                MaxFormatted = $"{existing.Max.ToString(format)} {unit}",
                IsAlert = alert
            });
        }

        foreach (IHardware sub in hw.SubHardware)
            CollectHardwareRecursive(sub, sink, isFrench);
    }

    private void CollectWmiFallbackSensors(List<SensorReadingItem> sink, bool isFrench)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            int idx = 1;
            foreach (ManagementBaseObject obj in searcher.Get())
            {
                if (obj["CurrentTemperature"] is uint rawKelvinTenths && rawKelvinTenths > 2000)
                {
                    float celsius = (rawKelvinTenths / 10.0f) - 273.15f;
                    if (celsius is < -20f or > 140f)
                        continue;

                    string zoneName = obj["InstanceName"]?.ToString() ?? $"Thermal Zone #{idx}";
                    string key = $"acpi:{zoneName}";
                    if (_sessionMinMax.TryGetValue(key, out (float Min, float Max) mm))
                    {
                        mm = (Math.Min(mm.Min, celsius), Math.Max(mm.Max, celsius));
                        _sessionMinMax[key] = mm;
                    }
                    else
                    {
                        mm = (celsius, celsius);
                        _sessionMinMax[key] = mm;
                    }

                    sink.Add(new SensorReadingItem
                    {
                        HardwareName = "ACPI Thermal Zone",
                        HardwareCategory = isFrench ? "Carte mère / ACPI" : "Motherboard / ACPI",
                        SensorName = zoneName,
                        SensorTypeLabel = isFrench ? "Température" : "Temperature",
                        Unit = "°C",
                        RawValue = celsius,
                        RawMin = mm.Min,
                        RawMax = mm.Max,
                        CurrentFormatted = $"{celsius:F1} °C",
                        MinFormatted = $"{mm.Min:F1} °C",
                        MaxFormatted = $"{mm.Max:F1} °C",
                        IsAlert = celsius >= 88f
                    });
                    idx++;
                }
            }
        }
        catch
        {
            // Ignoré
        }
    }

    private static string GetHardwareCategoryLabel(HardwareType type, bool isFrench) =>
        type switch
        {
            HardwareType.Cpu => "CPU",
            HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "GPU",
            HardwareType.Motherboard or HardwareType.SuperIO => isFrench ? "Carte mère" : "Motherboard",
            HardwareType.Memory => isFrench ? "Mémoire RAM" : "Memory",
            HardwareType.Storage => isFrench ? "Stockage" : "Storage",
            HardwareType.Cooler => isFrench ? "Refroidissement" : "Cooler",
            _ => type.ToString()
        };

    private static (string Label, string Unit, string Format) GetSensorMetadata(SensorType type, bool isFrench) =>
        type switch
        {
            SensorType.Temperature => (isFrench ? "Température" : "Temperature", "°C", "F1"),
            SensorType.Fan => (isFrench ? "Ventilateur" : "Fan", "RPM", "F0"),
            SensorType.Voltage => (isFrench ? "Tension" : "Voltage", "V", "F3"),
            SensorType.Clock => (isFrench ? "Fréquence" : "Clock", "MHz", "F0"),
            SensorType.Power => (isFrench ? "Puissance" : "Power", "W", "F1"),
            SensorType.Load => (isFrench ? "Charge" : "Load", "%", "F1"),
            _ => (type.ToString(), string.Empty, "F1")
        };

    public void Dispose()
    {
        try
        {
            _computer?.Close();
        }
        catch
        {
            // Ignoré
        }
        _computer = null;
    }
}