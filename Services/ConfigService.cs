using System.IO;
using System.Text;
using System.Text.Json;
using Nunute.Models;

namespace Nunute.Services;

public class ConfigService
{
    private sealed class ConfigDocument
    {
        public string Language { get; set; } = "fr";
        public bool IsDarkMode { get; set; }
        public List<AppPreset> Presets { get; set; } = new();
        public List<AppEntry> Apps { get; set; } = new();
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string ConfigFilePath { get; } = Path.Combine(AppContext.BaseDirectory, "apps.json");
	// Remplacer AppContext.BaseDirectory par PortablePaths.DataDir
	private readonly string _configPath = PortablePaths.GetDataPath("apps.json");
	private readonly string _presetsPath = PortablePaths.GetDataPath("presets.json");

    public string Language { get; set; } = "fr";
    public bool IsDarkMode { get; set; }
    public List<AppEntry> Apps { get; private set; } = new();
    public List<AppPreset> Presets { get; private set; } = new();

    public void Load()
    {
        if (!File.Exists(ConfigFilePath))
        {
            SeedDefaults();
            Save();
            return;
        }

        try
        {
            string json = File.ReadAllText(ConfigFilePath, Encoding.UTF8);
            var doc = JsonSerializer.Deserialize<ConfigDocument>(json, JsonOptions);
            if (doc is null)
            {
                SeedDefaults();
                Save();
                return;
            }

            Language = string.IsNullOrWhiteSpace(doc.Language) ? "fr" : doc.Language;
            IsDarkMode = doc.IsDarkMode;
            Apps = doc.Apps ?? new List<AppEntry>();
            Presets = doc.Presets ?? new List<AppPreset>();
        }
        catch
        {
            SeedDefaults();
        }
    }

    public void Save()
    {
        var doc = new ConfigDocument
        {
            Language = Language,
            IsDarkMode = IsDarkMode,
            Presets = Presets,
            Apps = Apps
        };

        string json = JsonSerializer.Serialize(doc, JsonOptions);
        File.WriteAllText(ConfigFilePath, json, new UTF8Encoding(false));
    }

    public void SavePreset(string name, List<string> wingetIds)
    {
        string cleanName = name.Trim();
        if (string.IsNullOrWhiteSpace(cleanName))
            return;

        AppPreset? existing = Presets.FirstOrDefault(p =>
            string.Equals(p.Name, cleanName, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            existing.Name = cleanName;
            existing.WingetIds = wingetIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        else
        {
            Presets.Add(new AppPreset
            {
                Name = cleanName,
                WingetIds = wingetIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            });
        }

        Save();
    }

    public void RemovePreset(AppPreset preset)
    {
        Presets.Remove(preset);
        Save();
    }

    public void ExportTo(string filePath)
    {
        var doc = new ConfigDocument
        {
            Language = Language,
            IsDarkMode = IsDarkMode,
            Presets = Presets,
            Apps = Apps
        };
        string json = JsonSerializer.Serialize(doc, JsonOptions);
        File.WriteAllText(filePath, json, new UTF8Encoding(false));
    }

    public void ImportFrom(string filePath)
    {
        string json = File.ReadAllText(filePath, Encoding.UTF8);
        var doc = JsonSerializer.Deserialize<ConfigDocument>(json, JsonOptions);
        if (doc is null)
            return;

        if (doc.Apps is { Count: > 0 })
            Apps = doc.Apps;

        if (doc.Presets is { Count: > 0 })
            Presets = doc.Presets;

        Save();
    }

    private void SeedDefaults()
    {
        Language = "fr";
        IsDarkMode = false;

        Apps = new List<AppEntry>
        {
            new() { Name = "Google Chrome", WingetId = "Google.Chrome", Category = "Browsers" },
            new() { Name = "Mozilla Firefox", WingetId = "Mozilla.Firefox", Category = "Browsers" },
            new() { Name = "VLC media player", WingetId = "VideoLAN.VLC", Category = "Media" },
            new() { Name = "7-Zip", WingetId = "7zip.7zip", Category = "Utilities" },
            new() { Name = "Notepad++", WingetId = "Notepad++.Notepad++", Category = "Development" },
            new() { Name = "Visual Studio Code", WingetId = "Microsoft.VisualStudioCode", Category = "Development" },
            new() { Name = "Git", WingetId = "Git.Git", Category = "Development" },
            new() { Name = "KeePassXC", WingetId = "KeePassXCTeam.KeePassXC", Category = "Security" },
            new() { Name = "SumatraPDF", WingetId = "SumatraPDF.SumatraPDF", Category = "Utilities" },
            new() { Name = "Microsoft PowerToys", WingetId = "Microsoft.PowerToys", Category = "Utilities" }
        };

        Presets = new List<AppPreset>
        {
            new()
            {
                Name = "Essentiels",
                WingetIds = new List<string>
                {
                    "Mozilla.Firefox",
                    "VideoLAN.VLC",
                    "7zip.7zip",
                    "Notepad++.Notepad++",
                    "SumatraPDF.SumatraPDF"
                }
            },
            new()
            {
                Name = "Développement",
                WingetIds = new List<string>
                {
                    "Microsoft.VisualStudioCode",
                    "Git.Git",
                    "Notepad++.Notepad++",
                    "7zip.7zip"
                }
            }
        };
    }
}
