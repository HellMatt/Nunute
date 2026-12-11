using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Nunute.Models;

namespace Nunute.Services;

public record WingetCommandResult(bool Success, bool Skipped, int ExitCode, string Output);

public class WingetService
{
    private const int ExitCodeNoApplicableUpdate = unchecked((int)0x8A15002B);
    private const int ExitCodeAlreadyInstalled = unchecked((int)0x8A150061);

    private const string WingetLatestReleaseApi = "https://api.github.com/repos/microsoft/winget-cli/releases/latest";
    private const string WingetFallbackBundleUrl = "https://aka.ms/getwinget";
    private const string VcLibsX64Url = "https://aka.ms/Microsoft.VCLibs.x64.14.00.Desktop.appx";
    private const string UiXamlNugetUrl = "https://www.nuget.org/api/v2/package/Microsoft.UI.Xaml/2.8.6";

    public async Task<bool> IsWingetAvailableAsync(CancellationToken ct = default)
    {
        string? version = await GetWingetVersionAsync(ct);
        return !string.IsNullOrWhiteSpace(version);
    }
	
	private static string BuildInstallArguments(
        AppEntry app,
        bool interactive,
        bool includeFrenchLocale)
    {
        var args = new List<string>
        {
            "install",
            "--id", $"\"{app.WingetId}\"",
            "-e",
            "--accept-package-agreements",
            "--accept-source-agreements"
        };

        if (includeFrenchLocale)
            args.Add("--locale fr-FR");

        if (!interactive)
            args.Add("--silent");

        if (!string.IsNullOrWhiteSpace(app.Scope))
        {
            args.Add("--scope");
            args.Add($"\"{app.Scope.Trim()}\"");
        }

        if (!string.IsNullOrWhiteSpace(app.OverrideArgs))
        {
            args.Add("--override");
            args.Add($"\"{app.OverrideArgs.Trim()}\"");
        }

        return string.Join(" ", args);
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

    public async Task<bool> InstallWingetAutomaticallyAsync(
        Action<string>? onOutput = null,
        CancellationToken ct = default)
    {
        void Log(string msg)
        {
            App.Logs.Info(msg);
            onOutput?.Invoke(msg);
        }

        // 1. Tentative rapide hors-ligne (si DesktopAppInstaller est déjà préinstallé sur l'image Windows)
        Log("[WinGet Setup] Vérification d'un paquet système préinstallé...");
        int regCode = await RunPowerShellCommandAsync(
            "Add-AppxPackage -RegisterByFamilyName -MainPackage Microsoft.DesktopAppInstaller_8wekyb3d8bbwe -ErrorAction Stop",
            onOutput,
            ct);

        if (regCode == 0 && await IsWingetAvailableAsync(ct))
        {
            Log("[WinGet Setup] WinGet enregistré avec succès depuis le système.");
            return true;
        }

        // 2. Téléchargement autonome des dépendances + Microsoft.DesktopAppInstaller.msixbundle
        string tempDir = Path.Combine(Path.GetTempPath(), $"Nunute-WingetSetup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(4) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Nunute-Portable/1.0");

            string vcLibsPath = Path.Combine(tempDir, "Microsoft.VCLibs.x64.14.00.Desktop.appx");
            Log("[WinGet Setup] Téléchargement de Microsoft.VCLibs (x64)...");
            await DownloadFileAsync(http, VcLibsX64Url, vcLibsPath, ct);

            string uiXamlZipPath = Path.Combine(tempDir, "Microsoft.UI.Xaml.2.8.6.zip");
            string uiXamlExtractDir = Path.Combine(tempDir, "uixaml");
            Log("[WinGet Setup] Téléchargement de Microsoft.UI.Xaml 2.8...");
            await DownloadFileAsync(http, UiXamlNugetUrl, uiXamlZipPath, ct);

            ZipFile.ExtractToDirectory(uiXamlZipPath, uiXamlExtractDir, overwriteFiles: true);
            string? uiXamlAppxPath = Directory
                .EnumerateFiles(uiXamlExtractDir, "*x64*.appx", SearchOption.AllDirectories)
                .FirstOrDefault();

            string msixBundleUrl = await ResolveLatestWingetBundleUrlAsync(http, ct);
            string msixBundlePath = Path.Combine(tempDir, "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle");
            Log("[WinGet Setup] Téléchargement de Microsoft.DesktopAppInstaller (.msixbundle)...");
            await DownloadFileAsync(http, msixBundleUrl, msixBundlePath, ct);

            Log("[WinGet Setup] Installation des paquets AppX via PowerShell...");
            var psBuilder = new StringBuilder();
            psBuilder.AppendLine("$ErrorActionPreference = 'Stop'");
            psBuilder.AppendLine($"try {{ Add-AppxPackage -Path '{EscapePsPath(vcLibsPath)}' -ErrorAction SilentlyContinue }} catch {{}}");
            if (!string.IsNullOrWhiteSpace(uiXamlAppxPath))
                psBuilder.AppendLine($"try {{ Add-AppxPackage -Path '{EscapePsPath(uiXamlAppxPath)}' -ErrorAction SilentlyContinue }} catch {{}}");
            psBuilder.AppendLine($"Add-AppxPackage -Path '{EscapePsPath(msixBundlePath)}' -ForceApplicationShutdown -ErrorAction Stop");

            int installCode = await RunPowerShellCommandAsync(psBuilder.ToString(), onOutput, ct);
            if (installCode != 0)
            {
                Log($"[WinGet Setup] Échec Add-AppxPackage (code {installCode}).");
                return false;
            }

            await Task.Delay(1200, ct);
            bool available = await IsWingetAvailableAsync(ct);
            Log(available
                ? "[WinGet Setup] WinGet est maintenant installé et opérationnel."
                : "[WinGet Setup] Paquet installé mais commande winget non encore détectée.");

            return available;
        }
        catch (Exception ex)
        {
            Log($"[WinGet Setup] Erreur : {ex.Message}");
            return false;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
                // Ignoré
            }
        }
    }

    private static string EscapePsPath(string path) => path.Replace("'", "''");

    private static async Task<string> ResolveLatestWingetBundleUrlAsync(HttpClient http, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, WingetLatestReleaseApi);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using HttpResponseMessage resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return WingetFallbackBundleUrl;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("assets", out JsonElement assets) &&
                assets.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assets.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out JsonElement nameEl)
                        ? (nameEl.GetString() ?? string.Empty)
                        : string.Empty;

                    if (name.EndsWith(".msixbundle", StringComparison.OrdinalIgnoreCase) &&
                        asset.TryGetProperty("browser_download_url", out JsonElement urlEl))
                    {
                        string? url = urlEl.GetString();
                        if (!string.IsNullOrWhiteSpace(url))
                            return url;
                    }
                }
            }
        }
        catch
        {
            // Repli sur aka.ms/getwinget
        }

        return WingetFallbackBundleUrl;
    }

    private static async Task DownloadFileAsync(
        HttpClient http,
        string url,
        string destinationPath,
        CancellationToken ct)
    {
        using HttpResponseMessage response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        await using Stream input = await response.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await input.CopyToAsync(output, ct);
    }

    private static async Task<int> RunPowerShellCommandAsync(
        string script,
        Action<string>? onOutput,
        CancellationToken ct)
    {
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
            return -1;

        void Handle(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;
            string clean = line.Trim();
            App.Logs.Info(clean);
            onOutput?.Invoke(clean);
        }

        process.OutputDataReceived += (_, e) => Handle(e.Data);
        process.ErrorDataReceived += (_, e) => Handle(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        await process.WaitForExitAsync(ct);
        return process.ExitCode;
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

    public async Task<WingetCommandResult> InstallAsync(
        AppEntry app,
        bool silent = true,
        Action<string>? onOutput = null,
        CancellationToken ct = default)
    {
        string safeId = app.WingetId.Replace("\"", string.Empty).Trim();
        string silentArg = silent ? " --silent" : string.Empty;
        string baseArgs = app.AppendCustomWingetArgs(
            $"install --id \"{safeId}\" --exact{silentArg} --accept-package-agreements --accept-source-agreements");

        if (baseArgs.Contains("--locale", StringComparison.OrdinalIgnoreCase))
            return await RunStreamingCommandAsync(baseArgs, onOutput, ct);

        WingetCommandResult result = await RunStreamingCommandAsync($"{baseArgs} --locale fr-FR", onOutput, ct);
        if (!result.Success && result.ExitCode == -1978335216 && !ct.IsCancellationRequested)
        {
            onOutput?.Invoke("[INFO] Aucun manifeste fr-FR dédié, tentative avec la langue par défaut...");
            result = await RunStreamingCommandAsync(baseArgs, onOutput, ct);
        }

        return result;
    }

    public async Task<WingetCommandResult> InstallAsync(
        string wingetId,
        bool silent = true,
        Action<string>? onOutput = null,
        CancellationToken ct = default)
    {
        string safeId = wingetId.Replace("\"", string.Empty).Trim();
        string silentArg = silent ? " --silent" : string.Empty;
        string baseArgs = $"install --id \"{safeId}\" --exact{silentArg} --accept-package-agreements --accept-source-agreements";

        WingetCommandResult result = await RunStreamingCommandAsync($"{baseArgs} --locale fr-FR", onOutput, ct);
        if (!result.Success && result.ExitCode == -1978335216 && !ct.IsCancellationRequested)
        {
            onOutput?.Invoke("[INFO] Aucun manifeste fr-FR dédié, tentative avec la langue par défaut...");
            result = await RunStreamingCommandAsync(baseArgs, onOutput, ct);
        }

        return result;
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