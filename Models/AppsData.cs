namespace Nunute.Models;

/// <summary>Objet racine d'apps.json.</summary>
public class AppsData
{
    /// <summary>Version du schéma du catalogue (pour les futures migrations).</summary>
    public int Version { get; set; } = 1;

    /// <summary>Applications groupées par catégorie.</summary>
    public List<CategoryGroup> Categories { get; set; } = [];
}

/// <summary>Une catégorie du catalogue (ex. « Navigateurs »).</summary>
public class CategoryGroup
{
    /// <summary>Identifiant stable et unique (slug) — sûr pour les références programmatiques.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Nom affiché de la catégorie.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Applications de la catégorie.</summary>
    public List<AppEntry> Apps { get; set; } = [];
}

