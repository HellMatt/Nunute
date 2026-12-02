namespace Nunute.Models;

public class AppPreset
{
    public string Name { get; set; } = string.Empty;
    public List<string> WingetIds { get; set; } = new();

    public override string ToString() => Name;
}
