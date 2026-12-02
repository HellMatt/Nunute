namespace Nunute.Models;

public class CliOptions
{
    public bool ShowHelp { get; set; }
    public bool UpdateAll { get; set; }
    public string? ProfileName { get; set; }
    public List<string> InstallIds { get; set; } = new();
    public bool Silent { get; set; }

    public string? Preset
    {
        get => ProfileName;
        set => ProfileName = value;
    }

    public string? Profile
    {
        get => ProfileName;
        set => ProfileName = value;
    }

    public static CliOptions Parse(string[] args)
    {
        var options = new CliOptions();
        if (args is null || args.Length == 0)
            return options;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i].Trim();
            if (arg.Equals("--help", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-h", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("/?", StringComparison.OrdinalIgnoreCase))
            {
                options.ShowHelp = true;
            }
            else if (arg.Equals("--update-all", StringComparison.OrdinalIgnoreCase))
            {
                options.UpdateAll = true;
            }
            else if (arg.Equals("--silent", StringComparison.OrdinalIgnoreCase) ||
                     arg.Equals("-s", StringComparison.OrdinalIgnoreCase))
            {
                options.Silent = true;
            }
            else if ((arg.Equals("--profile", StringComparison.OrdinalIgnoreCase) ||
                      arg.Equals("--preset", StringComparison.OrdinalIgnoreCase)) &&
                     i + 1 < args.Length)
            {
                options.ProfileName = args[++i].Trim().Trim('"');
            }
            else if (arg.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase) ||
                     arg.StartsWith("--preset=", StringComparison.OrdinalIgnoreCase))
            {
                int eq = arg.IndexOf('=');
                options.ProfileName = arg[(eq + 1)..].Trim().Trim('"');
            }
            else if (arg.Equals("--install", StringComparison.OrdinalIgnoreCase) &&
                     i + 1 < args.Length)
            {
                AddIds(options.InstallIds, args[++i]);
            }
            else if (arg.StartsWith("--install=", StringComparison.OrdinalIgnoreCase))
            {
                int eq = arg.IndexOf('=');
                AddIds(options.InstallIds, arg[(eq + 1)..]);
            }
        }

        return options;
    }

    private static void AddIds(List<string> target, string rawList)
    {
        foreach (string part in rawList.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            string clean = part.Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(clean) &&
                !target.Contains(clean, StringComparer.OrdinalIgnoreCase))
            {
                target.Add(clean);
            }
        }
    }
}
