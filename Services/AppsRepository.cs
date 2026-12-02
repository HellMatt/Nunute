using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nunute.Models;

namespace Nunute.Services;

/// <summary>
/// Lit et écrit le catalogue apps.json (JSON ↔ POCO).
/// La donnée utilisateur vit dans %APPDATA%\Nunute\apps.json (hors du répertoire
/// d'installation, donc écriturable et préservée aux rebuilds). Au premier
/// lancement, le fichier est seedé depuis le apps.json livré avec l'application,
/// ou depuis un catalogue intégré si celui-ci est absent.
/// </summary>
public class AppsRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    /// <summary>Chemin absolu du catalogue utilisé par l'application.</summary>
    public string JsonPath { get; }

    public AppsRepository(string? jsonPath = null)
    {
        JsonPath = jsonPath ?? DefaultCatalogPath();
    }

    /// <summary>%APPDATA%\Nunute\apps.json.</summary>
    private static string DefaultCatalogPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Nunute", "apps.json");

    /// <summary>Charge apps.json ; le crée (seed) s'il est absent.</summary>
    public AppsData Load()
    {
        if (!File.Exists(JsonPath))
        {
            var seed = LoadSeed();
            Save(seed);
            return seed;
        }

        var json = File.ReadAllText(JsonPath);
        return JsonSerializer.Deserialize<AppsData>(json, JsonOptions) ?? new AppsData();
    }

    /// <summary>Écrit le catalogue (camelCase, indenté) en créant le répertoire parent si besoin.</summary>
    public void Save(AppsData data)
    {
        var dir = Path.GetDirectoryName(JsonPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(data, JsonOptions);
        File.WriteAllText(JsonPath, json);
    }

    private static AppsData LoadSeed()
    {
        // 1) Le apps.json livré avec l'application (à côté de l'exécutable).
        var bundled = Path.Combine(AppContext.BaseDirectory, "apps.json");
        if (File.Exists(bundled))
        {
            return JsonSerializer.Deserialize<AppsData>(File.ReadAllText(bundled), JsonOptions)
                   ?? new AppsData();
        }

        // 2) Sinon, un catalogue minimal intégré.
        return CreateDefaultCatalog();
    }

    private static AppsData CreateDefaultCatalog() => new()
    {
        Version = 1,
        Categories =
        [
            new CategoryGroup
            {
                Id = "browsers",
                Name = "Navigateurs",
                Apps =
                [
                    new AppEntry { Name = "Google Chrome", WingetId = "Google.Chrome" },
                    new AppEntry { Name = "Mozilla Firefox", WingetId = "Mozilla.Firefox" }
                ]
            }
        ]
    };
}
