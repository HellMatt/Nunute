using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nunute.Models;

namespace Nunute.Services;

/// <summary>
/// Loads/saves apps.json (flat array; snake_case keys).
/// Save() is wired to the Settings "auto-find ID" flow in Step 2.
/// </summary>
public class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };

    public string ConfigPath { get; }
    public IReadOnlyList<AppEntry> Apps { get; private set; } = new List<AppEntry>();

    public ConfigService()
    {
        ConfigPath = Path.Combine(AppContext.BaseDirectory, "apps.json");
    }

    public void Load()
    {
        if (!File.Exists(ConfigPath)) return; // keep empty list; no crash, no defaults

        try
        {
            Apps = JsonSerializer.Deserialize<List<AppEntry>>(File.ReadAllText(ConfigPath), JsonOptions)
                   ?? new List<AppEntry>();
        }
        catch (Exception)
        {
            // Malformed config: keep the app alive with an empty list.
            // Step 2's Settings screen can repair it (search & save).
        }
    }

    public void Save(IReadOnlyList<AppEntry> apps)
    {
        Apps = apps;
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(apps, JsonOptions));
    }
}
