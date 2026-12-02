namespace Nunute.Models;

public class BatchSummary
{
    public List<string> Installed { get; } = new();
    public List<string> Updated { get; } = new();
    public List<string> Uninstalled { get; } = new();
    public List<string> Skipped { get; } = new();
    public List<string> Cancelled { get; } = new();
    public List<string> Failed { get; } = new();
}
