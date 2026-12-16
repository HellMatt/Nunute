using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Nunute.Services;

public sealed class OverlayComponentConfig
{
    public string Key { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
}

public sealed class OverlaySettings
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public int OpacityIndex { get; set; } = 0;
    public bool IsCompactMode { get; set; } = false;
    public bool Topmost { get; set; } = true;

    public List<OverlayComponentConfig> Components { get; set; } = new();

    public bool HotkeyEnabled { get; set; } = true;
    public uint HotkeyModifiers { get; set; } = 0x0002 | 0x0001; // Ctrl + Alt
    public uint HotkeyVirtualKey { get; set; } = 0x4F;          // O
    public string HotkeyDisplay { get; set; } = "Ctrl + Alt + O";
}

public sealed record OverlayComponentMetadata(
    string Key,
    string Title,
    string Description,
    string AccentHex);

public static class OverlaySettingsService
{
    public const string KeyCpu = "CPU";
    public const string KeyRam = "RAM";
    public const string KeyGpu = "GPU";
    public const string KeyFps = "FPS";
    public const string KeyNet = "NET";
    public const string KeyDisks = "DISKS";

    public static readonly IReadOnlyList<OverlayComponentMetadata> AllComponentMetadata =
    [
        new(KeyCpu,   "CPU",               "Charge globale du processeur et température",      "#38BDF8"),
        new(KeyRam,   "RAM",               "Mémoire vive utilisée (Go / %) et température",   "#A855F7"),
        new(KeyGpu,   "GPU",               "Charge de la carte graphique et température",    "#F97316"),
        new(KeyFps,   "FPS",               "Images par seconde (RTSS / capteurs matériels)", "#22C55E"),
        new(KeyNet,   "Réseau (ETH/Wi-Fi)","Débit descendant et montant en temps réel",      "#06B6D4"),
        new(KeyDisks, "Disques physiques", "Activité (%) et température de chaque disque",   "#EAB308")
    ];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static event Action<OverlaySettings>? SettingsChanged;

    public static string GetSettingsFilePath()
    {
        string portablePath = System.IO.Path.Combine(AppContext.BaseDirectory, "nunute-overlay.json");
        try
        {
            string testDir = AppContext.BaseDirectory;
            if (Directory.Exists(testDir))
            {
                if (File.Exists(portablePath))
                {
                    using FileStream fs = File.Open(portablePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                    return portablePath;
                }

                string probe = System.IO.Path.Combine(testDir, $".probe_{Guid.NewGuid():N}.tmp");
                File.WriteAllText(probe, string.Empty);
                File.Delete(probe);
                return portablePath;
            }
        }
        catch
        {
            // Support en lecture seule : repli dans AppData\Local\Nunute
        }

        string appDataDir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Nunute");
        Directory.CreateDirectory(appDataDir);
        return System.IO.Path.Combine(appDataDir, "nunute-overlay.json");
    }

    public static bool HasSavedFile()
    {
        try
        {
            return File.Exists(GetSettingsFilePath());
        }
        catch
        {
            return false;
        }
    }

    public static OverlaySettings Load()
    {
        OverlaySettings settings;
        try
        {
            string path = GetSettingsFilePath();
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                settings = JsonSerializer.Deserialize<OverlaySettings>(json) ?? new OverlaySettings();
            }
            else
            {
                settings = new OverlaySettings();
            }
        }
        catch
        {
            settings = new OverlaySettings();
        }

        Normalize(settings);
        return settings;
    }

    public static void Save(OverlaySettings settings, bool notifyListeners = true)
    {
        Normalize(settings);
        try
        {
            string path = GetSettingsFilePath();
            string json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(path, json);
        }
        catch
        {
            // Ne jamais bloquer l'interface en cas d'échec disque
        }

        if (notifyListeners)
            SettingsChanged?.Invoke(settings);
    }

    public static List<OverlayComponentConfig> CreateDefaultComponents() =>
        AllComponentMetadata
            .Select(m => new OverlayComponentConfig { Key = m.Key, IsEnabled = true })
            .ToList();

    public static void Normalize(OverlaySettings settings)
    {
        settings.Components ??= new List<OverlayComponentConfig>();

        var validKeys = AllComponentMetadata.Select(m => m.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleaned = new List<OverlayComponentConfig>();

        foreach (OverlayComponentConfig item in settings.Components)
        {
            if (string.IsNullOrWhiteSpace(item.Key) || !validKeys.Contains(item.Key))
                continue;

            string canonicalKey = AllComponentMetadata
                .First(m => m.Key.Equals(item.Key, StringComparison.OrdinalIgnoreCase))
                .Key;

            if (seen.Add(canonicalKey))
            {
                cleaned.Add(new OverlayComponentConfig
                {
                    Key = canonicalKey,
                    IsEnabled = item.IsEnabled
                });
            }
        }

        foreach (OverlayComponentMetadata meta in AllComponentMetadata)
        {
            if (seen.Add(meta.Key))
            {
                cleaned.Add(new OverlayComponentConfig
                {
                    Key = meta.Key,
                    IsEnabled = true
                });
            }
        }

        // Garantit qu'au moins un composant reste affiché
        if (!cleaned.Any(c => c.IsEnabled) && cleaned.Count > 0)
            cleaned[0].IsEnabled = true;

        settings.Components = cleaned;
    }
}