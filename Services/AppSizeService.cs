using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Nunute.Models;

namespace Nunute.Services;

public class AppSizeService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly ConcurrentDictionary<string, long?> _installerSizeCache = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, long> ReadInstalledSizesSnapshot()
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        RegistryKey[] roots = { Registry.LocalMachine, Registry.CurrentUser };
        string[] subKeys =
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
        };

        foreach (RegistryKey root in roots)
        {
            foreach (string subPath in subKeys)
            {
                using RegistryKey? baseKey = root.OpenSubKey(subPath);
                if (baseKey is null)
                    continue;

                foreach (string keyName in baseKey.GetSubKeyNames())
                {
                    using RegistryKey? appKey = baseKey.OpenSubKey(keyName);
                    if (appKey is null)
                        continue;

                    object? rawSize = appKey.GetValue("EstimatedSize");
                    if (rawSize is not int kb || kb <= 0)
                        continue;

                    long bytes = (long)kb * 1024L;
                    string displayName = appKey.GetValue("DisplayName") as string ?? string.Empty;

                    if (!string.IsNullOrWhiteSpace(keyName))
                        map[keyName] = bytes;

                    if (!string.IsNullOrWhiteSpace(displayName))
                        map[displayName] = bytes;
                }
            }
        }

        return map;
    }

    public async Task<long?> GetSizeBytesAsync(AppEntry app, Dictionary<string, long>? snapshot = null)
    {
        if (snapshot is not null)
        {
            foreach (var kv in snapshot)
            {
                if (kv.Key.Equals(app.WingetId, StringComparison.OrdinalIgnoreCase) ||
                    kv.Key.Equals(app.Name, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(app.Name) && app.Name.Length >= 4 &&
                     kv.Key.Contains(app.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    return kv.Value;
                }
            }
        }

        return await GetSizeBytesByWingetIdAsync(app.WingetId);
    }

    public async Task<long?> GetSizeBytesByWingetIdAsync(string wingetId)
    {
        if (string.IsNullOrWhiteSpace(wingetId))
            return null;

        if (_installerSizeCache.TryGetValue(wingetId, out long? cached))
            return cached;

        long? size = await QueryInstallerContentLengthAsync(wingetId);
        _installerSizeCache[wingetId] = size;
        return size;
    }

    private static async Task<long?> QueryInstallerContentLengthAsync(string wingetId)
    {
        try
        {
            string safeId = wingetId.Replace("\"", string.Empty).Trim();
            var psi = new ProcessStartInfo
            {
                FileName = "winget",
                Arguments = $"show --id \"{safeId}\" --exact --accept-source-agreements",
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process is null)
                return null;

            string output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            Match m = Regex.Match(
                output,
                @"(?:Installer Url|URL du programme d'installation)\s*:\s*(https?://[^\s\r\n]+)",
                RegexOptions.IgnoreCase);

            if (!m.Success)
                return null;

            string url = m.Groups[1].Value.Trim();
            using var headReq = new HttpRequestMessage(HttpMethod.Head, url);
            using HttpResponseMessage headResp = await Http.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead);
            if (headResp.IsSuccessStatusCode && headResp.Content.Headers.ContentLength is > 0)
                return headResp.Content.Headers.ContentLength.Value;

            using var getReq = new HttpRequestMessage(HttpMethod.Get, url);
            using HttpResponseMessage getResp = await Http.SendAsync(getReq, HttpCompletionOption.ResponseHeadersRead);
            if (getResp.IsSuccessStatusCode && getResp.Content.Headers.ContentLength is > 0)
                return getResp.Content.Headers.ContentLength.Value;
        }
        catch
        {
            // Ignoré
        }

        return null;
    }

    public static string FormatSize(long? bytes, bool isFrench)
    {
        if (bytes is null or <= 0)
            return string.Empty;

        CultureInfo culture = isFrench ? CultureInfo.GetCultureInfo("fr-FR") : CultureInfo.InvariantCulture;
        double value = bytes.Value;

        if (value < 1024)
            return $"{value:0} {(isFrench ? "o" : "B")}";

        value /= 1024.0;
        if (value < 1024)
            return $"{value.ToString("0.0", culture)} {(isFrench ? "Ko" : "KB")}";

        value /= 1024.0;
        if (value < 1024)
            return $"{value.ToString("0.0", culture)} {(isFrench ? "Mo" : "MB")}";

        value /= 1024.0;
        return $"{value.ToString("0.00", culture)} {(isFrench ? "Go" : "GB")}";
    }
}
