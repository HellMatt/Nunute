namespace Nunute.Models;

/// <summary>UI grouping: a category header + the apps in it.</summary>
public class CategoryGroup
{
    public string Name { get; set; } = "";
    public List<AppEntry> Apps { get; set; } = new();
}
