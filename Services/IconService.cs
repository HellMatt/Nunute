using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Nunute.Models;

namespace Nunute.Services;

public class IconService
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;

    [DllImport("shell32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        ref SHFILEINFO psfi,
        uint cbSizeFileInfo,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };
    private readonly string _cacheDir = Path.Combine(AppContext.BaseDirectory, "icons-cache");

    public IconService()
    {
        Directory.CreateDirectory(_cacheDir);
    }

    public void ClearCache()
    {
        try
        {
            if (Directory.Exists(_cacheDir))
            {
                foreach (string file in Directory.GetFiles(_cacheDir, "*.png"))
                    File.Delete(file);
            }
        }
        catch
        {
            // Ignoré
        }
    }

    public Task<ImageSource?> GetIconAsync(AppEntry app) =>
        GetIconForWingetIdAsync(app.WingetId, app.IconPath, app.Name);

    public async Task<ImageSource?> GetIconForWingetIdAsync(
        string wingetId,
        string? customIconPath = null,
        string? displayName = null)
    {
        // 1. Chemin local ou URL explicite configuré
        if (!string.IsNullOrWhiteSpace(customIconPath))
        {
            ImageSource? explicitIcon = await LoadFromExplicitSourceAsync(customIconPath.Trim());
            if (explicitIcon is not null)
                return explicitIcon;
        }

        if (string.IsNullOrWhiteSpace(wingetId))
            return null;

        string cachePath = GetCacheFilePath(wingetId);

        // 2. Cache disque local (.png)
        if (File.Exists(cachePath))
        {
            ImageSource? cached = LoadBitmapFromFile(cachePath);
            if (cached is not null)
                return cached;
        }

        // 3. Extraction depuis le registre Windows (applications installées)
        byte[]? regPng = await Task.Run(() => TryExtractFromRegistry(wingetId, displayName));
        if (regPng is { Length: > 0 })
        {
            await File.WriteAllBytesAsync(cachePath, regPng);
            return LoadBitmapFromBytes(regPng);
        }

        // 4. Favicon depuis l'URL officielle renvoyée par winget show
        byte[]? webPng = await TryFetchFaviconFromWingetShowAsync(wingetId);
        if (webPng is { Length: > 0 })
        {
            await File.WriteAllBytesAsync(cachePath, webPng);
            return LoadBitmapFromBytes(webPng);
        }

        return null;
    }

    private string GetCacheFilePath(string wingetId)
    {
        string safe = Regex.Replace(wingetId, @"[^a-zA-Z0-9._-]", "_");
        return Path.Combine(_cacheDir, $"{safe}.png");
    }

    private static async Task<ImageSource?> LoadFromExplicitSourceAsync(string source)
    {
        try
        {
            if (Uri.TryCreate(source, UriKind.Absolute, out Uri? uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                byte[] bytes = await Http.GetByteArrayAsync(uri);
                return LoadBitmapFromBytes(bytes);
            }

            string resolved = Path.IsPathRooted(source)
                ? source
                : Path.Combine(AppContext.BaseDirectory, source);

            if (!File.Exists(resolved))
                return null;

            if (resolved.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                resolved.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
            {
                byte[]? png = ExtractExeOrIcoToPng(resolved);
                return png is not null ? LoadBitmapFromBytes(png) : null;
            }

            return LoadBitmapFromFile(resolved);
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? TryExtractFromRegistry(string wingetId, string? displayName)
    {
        string[] tokens = wingetId.Split('.', StringSplitOptions.RemoveEmptyEntries);
        string shortId = tokens.Length > 0 ? tokens[^1] : wingetId;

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

                    string regName = appKey.GetValue("DisplayName") as string ?? string.Empty;
                    bool matches =
                        keyName.Contains(wingetId, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(displayName) && regName.Contains(displayName, StringComparison.OrdinalIgnoreCase)) ||
                        (shortId.Length >= 4 && regName.Contains(shortId, StringComparison.OrdinalIgnoreCase));

                    if (!matches)
                        continue;

                    string displayIcon = appKey.GetValue("DisplayIcon") as string ?? string.Empty;
                    string cleanIconPath = CleanRegistryExecutablePath(displayIcon);
                    if (!string.IsNullOrWhiteSpace(cleanIconPath) && File.Exists(cleanIconPath))
                    {
                        byte[]? png = ExtractExeOrIcoToPng(cleanIconPath);
                        if (png is not null)
                            return png;
                    }
                }
            }
        }

        return null;
    }

    private static string CleanRegistryExecutablePath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string trimmed = raw.Trim().Trim('"');
        int comma = trimmed.LastIndexOf(',');
        if (comma > 0 && int.TryParse(trimmed[(comma + 1)..], out _))
            trimmed = trimmed[..comma].Trim().Trim('"');

        return trimmed;
    }

    private static byte[]? ExtractExeOrIcoToPng(string filePath)
    {
        try
        {
            var shinfo = new SHFILEINFO();
            IntPtr res = SHGetFileInfo(
                filePath,
                0,
                ref shinfo,
                (uint)Marshal.SizeOf(shinfo),
                SHGFI_ICON | SHGFI_LARGEICON);

            if (res == IntPtr.Zero || shinfo.hIcon == IntPtr.Zero)
                return null;

            try
            {
                BitmapSource bitmapSource = Imaging.CreateBitmapSourceFromHIcon(
                    shinfo.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmapSource));

                using var ms = new MemoryStream();
                encoder.Save(ms);
                return ms.ToArray();
            }
            finally
            {
                DestroyIcon(shinfo.hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    private static async Task<byte[]?> TryFetchFaviconFromWingetShowAsync(string wingetId)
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

            Match urlMatch = Regex.Match(output, @"https?://[^\s\r\n]+", RegexOptions.IgnoreCase);
            if (!urlMatch.Success || !Uri.TryCreate(urlMatch.Value.Trim(), UriKind.Absolute, out Uri? siteUri))
                return null;

            string host = siteUri.Host;
            string[] faviconEndpoints =
            {
                $"https://www.google.com/s2/favicons?domain={host}&sz=64",
                $"https://icons.duckduckgo.com/ip3/{host}.ico"
            };

            foreach (string endpoint in faviconEndpoints)
            {
                try
                {
                    byte[] data = await Http.GetByteArrayAsync(endpoint);
                    if (data.Length > 100)
                        return data;
                }
                catch
                {
                    // Tente la source suivante
                }
            }
        }
        catch
        {
            // Ignoré en mode hors-ligne
        }

        return null;
    }

    private static ImageSource? LoadBitmapFromFile(string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            return LoadBitmapFromBytes(bytes);
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? LoadBitmapFromBytes(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}