using System.Text.Json.Serialization;

namespace Nunute.Models;

/// <summary>One app entry in apps.json.</summary>
public class AppEntry
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string WingetId { get; set; } = "";

    /// <summary>UI state only — never serialized to apps.json.</summary>
    [JsonIgnore]
    public bool IsChecked { get; set; }
}
