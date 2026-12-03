using System.IO;
using System.Text;
using Nunute.Models;

namespace Nunute.Services;

public class HistoryService
{
    public string HistoryFilePath { get; } = PortablePaths.GetDataPath("history.log");

    public void Add(HistoryEntry entry)
    {
        PortablePaths.EnsureInitialized();
        string status = entry.Success ? "OK" : "ERROR";
        string line = $"{entry.Timestamp} | {entry.Action} | {entry.AppName} | {entry.WingetId} | {status} | {entry.Duration}";
        File.AppendAllText(HistoryFilePath, line + Environment.NewLine, new UTF8Encoding(false));
    }

    public List<HistoryEntry> LoadAll()
    {
        var list = new List<HistoryEntry>();
        if (!File.Exists(HistoryFilePath))
            return list;

        foreach (string rawLine in File.ReadAllLines(HistoryFilePath, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(rawLine))
                continue;

            string[] parts = rawLine.Split('|').Select(p => p.Trim()).ToArray();
            if (parts.Length >= 6)
            {
                list.Add(new HistoryEntry
                {
                    Timestamp = parts[0],
                    Action = parts[1],
                    AppName = parts[2],
                    WingetId = parts[3],
                    Success = string.Equals(parts[4], "OK", StringComparison.OrdinalIgnoreCase),
                    Duration = parts[5]
                });
            }
        }

        list.Reverse();
        return list;
    }

    public void Clear()
    {
        if (File.Exists(HistoryFilePath))
            File.WriteAllText(HistoryFilePath, string.Empty, new UTF8Encoding(false));
    }
}