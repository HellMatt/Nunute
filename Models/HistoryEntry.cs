using System.Text.Json.Serialization;

namespace Nunute.Models;

public class HistoryEntry
{
    public string Timestamp { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string AppName { get; set; } = string.Empty;
    public string WingetId { get; set; } = string.Empty;
    public bool Success { get; set; }
    public string Duration { get; set; } = string.Empty;

    [JsonIgnore]
    public string StatusText => Success ? "OK" : "ERROR";
}
