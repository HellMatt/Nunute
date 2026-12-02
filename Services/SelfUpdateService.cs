using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;

namespace Nunute.Services;

public record AppUpdateInfo(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string? AssetDownloadUrl,
    long? AssetSizeBytes);

public class SelfUpdateService
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/HellMatt/Nunute/releases/latest";
    private const string FallbackReleasesPageUrl = "https://github.com/HellMatt/Nunute/releases";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Nunute-Portable-Updater/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static string GetCurrentVersion()
    {
        Version? v = Assembly.GetExecutingAssembly().GetName().Version;
        if (v is null)
            return "1.0.0";

        int build = Math.Max(0, v.Build);
        return $"{v.Major}.{v.Minor}.{build}";
    }

    public static string GetCurrentExecutablePath()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath) &&
            processPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return processPath;
        }

        return Path.Combine(AppContext.BaseDirectory, "Nunute.exe");
    }

    public static void CleanupOldExecutable()
    {
        try
        {
            string oldPath = GetCurrentExecutablePath() + ".old";
            if (File.Exists(oldPath))
                File.Delete(oldPath);
        }
        catch
        {
            // Ignoré si le fichier est encore verrouillé
        }
    }

    public async Task<AppUpdateInfo> CheckForUpdateAsync(CancellationToken ct = default)
    {
        string currentStr = GetCurrentVersion();

        using HttpResponseMessage response = await Http.GetAsync(LatestReleaseApiUrl, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new AppUpdateInfo(
                IsUpdateAvailable: false,
                CurrentVersion: currentStr,
                LatestVersion: currentStr,
                ReleaseUrl: FallbackReleasesPageUrl,
                AssetDownloadUrl: null,
                AssetSizeBytes: null);
        }

        response.EnsureSuccessStatusCode();

        string json = await response.Content.ReadAsStringAsync(ct);
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string tagName = root.TryGetProperty("tag_name", out JsonElement tagEl)
            ? (tagEl.GetString() ?? currentStr)
            : currentStr;

        string latestStr = tagName.Trim().TrimStart('v', 'V');
        string releaseUrl = root.TryGetProperty("html_url", out JsonElement urlEl)
            ? (urlEl.GetString() ?? FallbackReleasesPageUrl)
            : FallbackReleasesPageUrl;

        string? assetUrl = null;
        long? assetSize = null;

        if (root.TryGetProperty("assets", out JsonElement assetsEl) &&
            assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out JsonElement nameEl)
                    ? (nameEl.GetString() ?? string.Empty)
                    : string.Empty;

                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    continue;

                assetUrl = asset.TryGetProperty("browser_download_url", out JsonElement dlEl)
                    ? dlEl.GetString()
                    : null;

                if (asset.TryGetProperty("size", out JsonElement sizeEl) && sizeEl.TryGetInt64(out long sz))
                    assetSize = sz;

                if (name.Equals("Nunute.exe", StringComparison.OrdinalIgnoreCase))
                    break;
            }
        }

        bool updateAvailable = IsRemoteNewer(currentStr, latestStr);

        return new AppUpdateInfo(
            IsUpdateAvailable: updateAvailable,
            CurrentVersion: currentStr,
            LatestVersion: latestStr,
            ReleaseUrl: releaseUrl,
            AssetDownloadUrl: assetUrl,
            AssetSizeBytes: assetSize);
    }

    public async Task DownloadAndApplyUpdateAsync(
        string downloadUrl,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        string targetExePath = GetCurrentExecutablePath();
        string tempExePath = targetExePath + ".tmp";
        string backupExePath = targetExePath + ".old";

        if (File.Exists(tempExePath))
            File.Delete(tempExePath);

        using (var downloadClient = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
        {
            downloadClient.DefaultRequestHeaders.UserAgent.ParseAdd("Nunute-Portable-Updater/1.0");

            using HttpResponseMessage response = await downloadClient.GetAsync(
                downloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                ct);

            response.EnsureSuccessStatusCode();

            long? totalBytes = response.Content.Headers.ContentLength;

            await using Stream networkStream = await response.Content.ReadAsStreamAsync(ct);
            await using var fileStream = new FileStream(
                tempExePath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                useAsync: true);

            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int bytesRead;

            while ((bytesRead = await networkStream.ReadAsync(buffer, ct)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                totalRead += bytesRead;

                if (totalBytes is > 0)
                {
                    double pct = Math.Clamp((double)totalRead / totalBytes.Value * 100.0, 0, 100);
                    progress?.Report(pct);
                }
            }
        }

        // Vérification minimale de validité du fichier téléchargé (> 1 Mo)
        var tempInfo = new FileInfo(tempExePath);
        if (!tempInfo.Exists || tempInfo.Length < 1024 * 1024)
        {
            if (File.Exists(tempExePath))
                File.Delete(tempExePath);

            throw new InvalidOperationException("Le fichier téléchargé est incomplet ou invalide.");
        }

        if (File.Exists(backupExePath))
            File.Delete(backupExePath);

        if (File.Exists(targetExePath))
            File.Move(targetExePath, backupExePath);

        try
        {
            File.Move(tempExePath, targetExePath);
        }
        catch
        {
            if (File.Exists(backupExePath) && !File.Exists(targetExePath))
                File.Move(backupExePath, targetExePath);
            throw;
        }
    }

    public static void RestartApplication()
    {
        string exePath = GetCurrentExecutablePath();
        Process.Start(new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = true
        });
        Application.Current.Shutdown();
    }

    private static bool IsRemoteNewer(string currentVersion, string remoteVersion)
    {
        if (Version.TryParse(NormalizeVersion(currentVersion), out Version? current) &&
            Version.TryParse(NormalizeVersion(remoteVersion), out Version? remote))
        {
            return remote > current;
        }

        return !string.Equals(currentVersion, remoteVersion, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeVersion(string raw)
    {
        string clean = raw.Trim().TrimStart('v', 'V');
        int dash = clean.IndexOf('-');
        if (dash >= 0)
            clean = clean[..dash];

        string[] parts = clean.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            1 => $"{parts[0]}.0.0",
            2 => $"{parts[0]}.{parts[1]}.0",
            _ => clean
        };
    }
}