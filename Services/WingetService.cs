using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Nunute.Models;

namespace Nunute.Services;

public record WingetCommandResult(bool Success, bool Skipped, int ExitCode, string Output);

public class WingetService
{
    private const int ExitCodeNoApplicableUpdate = unchecked((int)0x8A15002B);
    private const int ExitCodeAlreadyInstalled = unchecked((int)0x8A150061);

    public async Task<bool> IsWingetAvailableAsync(CancellationToken ct = default)
    {
        string? version = await GetWingetVersionAsync(ct);
        return !string.IsNullOrWhiteSpace(version);
    }

    public async Task<string?> GetWingetVersionAsync(CancellationToken ct = default)
    {
        try
        {
            string output = await RunTableQueryAsync("--version", ct, timeoutSeconds: 10);
            string clean = output.Trim();
            return string.IsNullOrWhiteSpace(clean) ? null : clean;
        }
        catch
        {
            return null;
        }
    }

    public async Task<List<WingetSearchResult>> GetInstalledAppsAsync(CancellationToken ct = default)
    {
        string output = await RunTableQueryAsync("list --accept-source-agreements", ct, timeoutSeconds: 45);
        return ParseSearchTable(output);
    }

    public Task<List<WingetSearchResult>> GetInstalledPackagesAsync(CancellationToken ct = default)
        => GetInstalledAppsAsync(ct);

    public async Task<List<WingetSearchResult>> GetUpgradableAppsAsync(CancellationToken ct = default)
    {
        string output = await RunTableQueryAsync("upgrade --accept-source-agreements", ct, timeoutSeconds: 45);
        return ParseSearchTable(output);
    }

    public async Task<List<WingetSearchResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new List<WingetSearchResult>();

        string safeQuery = query.Replace("\"", string.Empty).Trim();
        string output = await RunTableQueryAsync(
            $"search \"{safeQuery}\" --accept-source-agreements",
            ct,
            timeoutSeconds: 45);

        return ParseSearchTable(output);
    }

    public Task<WingetCommandResult> InstallAsync(
        AppEntry app,
        bool silent = true,
        Action<string>? onOutput = null,
        CancellationToken ct = default)
    {
        string safeId = app.WingetId.Replace("\"", string.Empty).Trim();
        string silentArg = silent ? " --silent" : string.Empty;
        string args = app.AppendCustomWingetArgs(
            $"install --id \"{safeId}\" --exact{silentArg} --accept-package-agreements --accept-source-agreements");
        return RunStreamingCommandAsync(args, onOutput, ct);
    }

    public Task<WingetCommandResult> InstallAsync(
        string wingetId,
        bool silent = true,
        Action<string>? onOutput = null,
        CancellationToken ct = default)
    {
        string safeId = wingetId.Replace("\"", string.Empty).Trim();
        string silentArg = silent ? " --silent" : string.Empty;
        string args = $"install --id \"{safeId}\" --exact{silentArg} --accept-package-agreements --accept-source-agreements";
        return RunStreamingCommandAsync(args, onOutput, ct);
    }

    public Task<WingetCommandResult> UpgradeAsync(
        AppEntry app,
        bool silent = true,
        Action<string>? onOutput = null,
        CancellationToken ct = default)
    {
        string safeId = app.WingetId.Replace("\"", string.Empty).Trim();
        string silentArg = silent ? " --silent" : string.Empty;
        string args = app.AppendCustomWingetArgs(
            $"upgrade --id \"{safeId}\" --exact{silentArg} --accept-package-agreements --accept-source-agreements");
        return RunStreamingCommandAsync(args, onOutput, ct);
    }

    public Task<WingetCommandResult> UpgradeAsync(
        string wingetId,
        bool silent = true,
        Action<string>? onOutput = null,
        CancellationToken ct = default)
    {
        string safeId = wingetId.Replace("\"", string.Empty).Trim();
        string silentArg = silent ? " --silent" : string.Empty;
        string args = $"upgrade --id \"{safeId}\" --exact{silentArg} --accept-package-agreements --accept-source-agreements";
        return RunStreamingCommandAsync(args, onOutput, ct);
    }

    public Task<WingetCommandResult> UninstallAsync(
        string wingetId,
        bool silent = true,
        Action<string>? onOutput = null,
        CancellationToken ct = default)
    {
        string safeId = wingetId.Replace("\"", string.Empty).Trim();
        string silentArg = silent ? " --silent" : string.Empty;
        string args = $"uninstall --id \"{safeId}\" --exact{silentArg} --accept-source-agreements";
        return RunStreamingCommandAsync(args, onOutput, ct);
    }

    public async Task<bool> UpdateSourcesAsync(
        Action<string>? onOutput = null,
        CancellationToken ct = default)
    {
        var result = await RunStreamingCommandAsync("source update", onOutput, ct);
        return result.Success;
    }

    private static async Task<string> RunTableQueryAsync(
        string arguments,
        CancellationToken ct,
        int timeoutSeconds = 45)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "winget",
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
            return string.Empty;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        string output = await process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        await process.WaitForExitAsync(timeoutCts.Token);
        return output;
    }

    private static async Task<WingetCommandResult> RunStreamingCommandAsync(
        string arguments,
        Action<string>? onOutput,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "winget",
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
            return new WingetCommandResult(false, false, -1, "Impossible de démarrer winget.");

        var fullOutput = new StringBuilder();
        var sync = new object();

        void HandleLine(string? rawLine)
        {
            if (rawLine is null)
                return;

            string cleaned = CleanSpinnerLine(rawLine);
            if (string.IsNullOrWhiteSpace(cleaned))
                return;

            lock (sync)
            {
                fullOutput.AppendLine(cleaned);
            }

            App.Logs.Info(cleaned);
            onOutput?.Invoke(cleaned);
        }

        process.OutputDataReceived += (_, e) => HandleLine(e.Data);
        process.ErrorDataReceived += (_, e) => HandleLine(e.Data);

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignoré si le processus s'est déjà terminé
            }
            throw;
        }

        int code = process.ExitCode;
        bool skipped = code == ExitCodeNoApplicableUpdate || code == ExitCodeAlreadyInstalled;
        bool success = code == 0;

        string outputText;
        lock (sync)
        {
            outputText = fullOutput.ToString();
        }

        return new WingetCommandResult(success, skipped, code, outputText);
    }

    private static string CleanSpinnerLine(string raw)
    {
        string noTrailingCr = raw.TrimEnd('\r');
        int lastCr = noTrailingCr.LastIndexOf('\r');
        string cleaned = lastCr >= 0 ? noTrailingCr[(lastCr + 1)..] : noTrailingCr;
        cleaned = cleaned.Trim();

        if (Regex.IsMatch(cleaned, @"^[\s█▒▓░\-\\|/]+$"))
            return string.Empty;

        return cleaned;
    }

    private static List<WingetSearchResult> ParseSearchTable(string output)
    {
        var results = new List<WingetSearchResult>();
        if (string.IsNullOrWhiteSpace(output))
            return results;

        string[] lines = output
            .Split('\n')
            .Select(raw =>
            {
                string noTrailingCr = raw.TrimEnd('\r');
                int lastCr = noTrailingCr.LastIndexOf('\r');
                string cleaned = lastCr >= 0 ? noTrailingCr[(lastCr + 1)..] : noTrailingCr;
                return cleaned.TrimEnd();
            })
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToArray();

        int sepIndex = Array.FindIndex(lines, l => l.TrimStart().StartsWith("---"));
        if (sepIndex <= 0)
            return results;

        string header = lines[sepIndex - 1];
        Match idMatch = Regex.Match(header, @"(?:^|\s)(ID)(?:\s|$)", RegexOptions.IgnoreCase);
        if (!idMatch.Success)
            return results;

        int idCol = idMatch.Groups[1].Index;
        MatchCollection cols = Regex.Matches(header[idCol..], @"\S+");

        for (int i = sepIndex + 1; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.Length <= idCol)
                continue;

            int actualIdCol = idCol;
            if (actualIdCol > 0 && line[actualIdCol - 1] != ' ')
            {
                int prevSpace = line.LastIndexOf(' ', actualIdCol);
                if (prevSpace >= 0)
                    actualIdCol = prevSpace + 1;
            }

            string name = line[..actualIdCol].Trim();
            string rest = line[actualIdCol..].Trim();
            if (string.IsNullOrEmpty(rest))
                continue;

            string[] tokens = Regex.Split(rest, @"\s{2,}");
            string[] idAndMaybeVer = tokens[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string id = idAndMaybeVer[0].Trim();
            if (string.IsNullOrWhiteSpace(id))
                continue;

            string version = string.Empty;
            string availableVersion = string.Empty;

            if (cols.Count >= 4)
            {
                if (tokens.Length >= 4)
                {
                    version = tokens[1].Trim();
                    availableVersion = tokens[2].Trim();
                }
                else if (tokens.Length == 3)
                {
                    string[] verParts = tokens[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    version = verParts[0].Trim();
                    if (verParts.Length >= 2)
                        availableVersion = verParts[1].Trim();
                }
                else if (tokens.Length == 2)
                {
                    if (idAndMaybeVer.Length >= 2)
                        version = idAndMaybeVer[1].Trim();
                    availableVersion = tokens[1].Trim();
                }
            }
            else if (cols.Count >= 2)
            {
                if (tokens.Length >= 2)
                    version = tokens[1].Trim();
                else if (idAndMaybeVer.Length >= 2)
                    version = idAndMaybeVer[1].Trim();
            }

            string source = cols.Count >= 3 && tokens.Length >= 3
                ? tokens[^1].Trim()
                : "winget";

            results.Add(new WingetSearchResult(name, id, version, source, availableVersion));
        }

        return results;
    }
}