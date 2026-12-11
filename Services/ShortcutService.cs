using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nunute.Models;

namespace Nunute.Services;

public class ShortcutService
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr ExtractAssociatedIcon(IntPtr hInst, StringBuilder iconPath, ref ushort index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    private readonly string _previewCacheDir = PortablePaths.GetDataPath("icons-cache", "shortcuts");
    private readonly string _localDesktopIconDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Nunute",
        "shortcut-icons");

    public string ShortcutsFilePath { get; } = PortablePaths.GetDataPath("shortcuts.json");

    public List<WebShortcut> Shortcuts { get; private set; } = new();

    static ShortcutService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("Nunute-Portable/1.3");
    }

    public ShortcutService()
    {
        Load();
    }

    public void Load()
    {
        PortablePaths.EnsureInitialized();

        if (!File.Exists(ShortcutsFilePath))
        {
            Shortcuts = CreateDefaultShortcuts();
            Save();
            return;
        }

        try
        {
            string json = File.ReadAllText(ShortcutsFilePath, Encoding.UTF8);
            Shortcuts = JsonSerializer.Deserialize<List<WebShortcut>>(json) ?? new List<WebShortcut>();
        }
        catch
        {
            Shortcuts = new List<WebShortcut>();
        }
    }

    public void Save()
    {
        PortablePaths.EnsureInitialized();
        string json = JsonSerializer.Serialize(Shortcuts, JsonOptions);
        File.WriteAllText(ShortcutsFilePath, json, new UTF8Encoding(false));
    }

    public void ImportFrom(string filePath)
    {
        string json = File.ReadAllText(filePath, Encoding.UTF8);
        var imported = JsonSerializer.Deserialize<List<WebShortcut>>(json);
        if (imported is not null)
        {
            Shortcuts = imported;
            Save();
        }
    }

    public void ExportTo(string filePath)
    {
        string json = JsonSerializer.Serialize(Shortcuts, JsonOptions);
        File.WriteAllText(filePath, json, new UTF8Encoding(false));
    }

    public static string NormalizeUrl(string rawUrl)
    {
        string trimmed = (rawUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return string.Empty;

        if (!trimmed.Contains("://", StringComparison.Ordinal))
            trimmed = "https://" + trimmed;

        return trimmed;
    }

    public string GetDesktopShortcutFilePath(WebShortcut shortcut)
    {
        string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string safeName = SanitizeFileName(shortcut.Name);
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "Raccourci";

        return Path.Combine(desktopDir, $"{safeName}.url");
    }

    public bool IsShortcutOnDesktop(WebShortcut shortcut) =>
        File.Exists(GetDesktopShortcutFilePath(shortcut));

    public void RefreshDesktopStates()
    {
        foreach (WebShortcut shortcut in Shortcuts)
            shortcut.IsOnDesktop = IsShortcutOnDesktop(shortcut);
    }

    public async Task<ImageSource?> GetPreviewIconAsync(WebShortcut shortcut)
    {
        try
        {
            string? icoPath = await EnsureIconFileAsync(shortcut, _previewCacheDir);
            if (!string.IsNullOrWhiteSpace(icoPath) && File.Exists(icoPath))
            {
                await using var fs = new FileStream(icoPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count > 0)
                {
                    BitmapFrame frame = decoder.Frames
                        .OrderByDescending(f => f.PixelWidth)
                        .First();
                    if (frame.CanFreeze)
                        frame.Freeze();
                    return frame;
                }
            }
        }
        catch
        {
            // Repli sur l'icône globe par défaut
        }

        return null;
    }

    public async Task<int> CreateDesktopShortcutsAsync(IEnumerable<WebShortcut> targets)
    {
        Directory.CreateDirectory(_localDesktopIconDir);
        int created = 0;

        foreach (WebShortcut shortcut in targets)
        {
            string url = NormalizeUrl(shortcut.Url);
            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(shortcut.Name))
                continue;

            string? icoFile = await EnsureIconFileAsync(shortcut, _localDesktopIconDir);
            string destUrlPath = GetDesktopShortcutFilePath(shortcut);

            var sb = new StringBuilder();
            sb.AppendLine("[InternetShortcut]");
            sb.AppendLine($"URL={url}");
            if (!string.IsNullOrWhiteSpace(icoFile) && File.Exists(icoFile))
            {
                sb.AppendLine("IconIndex=0");
                sb.AppendLine($"IconFile={icoFile}");
            }

            File.WriteAllText(destUrlPath, sb.ToString(), Encoding.Unicode);
            shortcut.IsOnDesktop = true;
            created++;
        }

        return created;
    }

    private async Task<string?> EnsureIconFileAsync(WebShortcut shortcut, string targetCacheDir)
    {
        Directory.CreateDirectory(targetCacheDir);

        string source = (shortcut.IconPath ?? string.Empty).Trim();
        string normalizedUrl = NormalizeUrl(shortcut.Url);
        string cacheKey = ComputeHash($"{shortcut.Name}|{normalizedUrl}|{source}");
        string cachedIcoPath = Path.Combine(targetCacheDir, $"{cacheKey}.ico");

        if (File.Exists(cachedIcoPath) && new FileInfo(cachedIcoPath).Length > 22)
            return cachedIcoPath;

        byte[]? rawImageBytes = null;

        if (!string.IsNullOrWhiteSpace(source))
        {
            if (Uri.TryCreate(source, UriKind.Absolute, out Uri? webUri) &&
                (webUri.Scheme == Uri.UriSchemeHttp || webUri.Scheme == Uri.UriSchemeHttps))
            {
                rawImageBytes = await TryDownloadBytesAsync(webUri.ToString());
            }
            else
            {
                string localPath = Path.IsPathRooted(source)
                    ? source
                    : Path.Combine(PortablePaths.DataDir, source);

                if (File.Exists(localPath))
                {
                    if (localPath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(localPath, cachedIcoPath, overwrite: true);
                        return cachedIcoPath;
                    }

                    if (localPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        byte[]? exeIcoBytes = ExtractExeIconAsIcoBytes(localPath);
                        if (exeIcoBytes is not null)
                        {
                            await File.WriteAllBytesAsync(cachedIcoPath, exeIcoBytes);
                            return cachedIcoPath;
                        }
                    }

                    rawImageBytes = await File.ReadAllBytesAsync(localPath);
                }
            }
        }

        if (rawImageBytes is null && Uri.TryCreate(normalizedUrl, UriKind.Absolute, out Uri? siteUri))
        {
            string faviconServiceUrl = $"https://www.google.com/s2/favicons?domain={Uri.EscapeDataString(siteUri.Host)}&sz=64";
            rawImageBytes = await TryDownloadBytesAsync(faviconServiceUrl);
        }

        if (rawImageBytes is null || rawImageBytes.Length == 0)
            return null;

        if (IsIcoFormat(rawImageBytes))
        {
            await File.WriteAllBytesAsync(cachedIcoPath, rawImageBytes);
            return cachedIcoPath;
        }

        byte[]? convertedIco = ConvertImageBytesToPngIco(rawImageBytes);
        if (convertedIco is not null)
        {
            await File.WriteAllBytesAsync(cachedIcoPath, convertedIco);
            return cachedIcoPath;
        }

        return null;
    }

    private static byte[]? ExtractExeIconAsIcoBytes(string exePath)
    {
        var pathBuffer = new StringBuilder(Math.Max(260, exePath.Length + 1));
        pathBuffer.Append(exePath);
        ushort index = 0;

        IntPtr hIcon = ExtractAssociatedIcon(IntPtr.Zero, pathBuffer, ref index);
        if (hIcon == IntPtr.Zero)
            return null;

        try
        {
            BitmapSource bitmapSource = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());

            return ConvertBitmapSourceToPngIco(bitmapSource);
        }
        catch
        {
            return null;
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static async Task<byte[]?> TryDownloadBytesAsync(string url)
    {
        try
        {
            using HttpResponseMessage resp = await Http.GetAsync(url);
            if (!resp.IsSuccessStatusCode)
                return null;

            return await resp.Content.ReadAsByteArrayAsync();
        }
        catch
        {
            return null;
        }
    }

    private static bool IsIcoFormat(byte[] data) =>
        data.Length >= 4 && data[0] == 0 && data[1] == 0 && data[2] == 1 && data[3] == 0;

    private static byte[]? ConvertImageBytesToPngIco(byte[] imageBytes)
    {
        try
        {
            using var inputMs = new MemoryStream(imageBytes);
            var decoder = BitmapDecoder.Create(inputMs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
                return null;

            return ConvertBitmapSourceToPngIco(decoder.Frames[0]);
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? ConvertBitmapSourceToPngIco(BitmapSource frame)
    {
        try
        {
            const int targetSize = 64;
            double scaleX = (double)targetSize / Math.Max(1, frame.PixelWidth);
            double scaleY = (double)targetSize / Math.Max(1, frame.PixelHeight);
            var scaled = new TransformedBitmap(frame, new ScaleTransform(scaleX, scaleY));

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(scaled));

            using var pngMs = new MemoryStream();
            encoder.Save(pngMs);
            byte[] pngBytes = pngMs.ToArray();

            using var icoMs = new MemoryStream();
            using var writer = new BinaryWriter(icoMs);

            // ICONDIR (6 octets)
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)1);

            // ICONDIRENTRY (16 octets)
            writer.Write((byte)targetSize);
            writer.Write((byte)targetSize);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write((uint)pngBytes.Length);
            writer.Write((uint)22);

            // Données PNG
            writer.Write(pngBytes);
            writer.Flush();
            return icoMs.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Trim());
        foreach (char c in invalid)
            sb.Replace(c, '-');
        return sb.ToString().Trim().TrimEnd('.');
    }

    private static string ComputeHash(string input)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    private static List<WebShortcut> CreateDefaultShortcuts() => new()
    {
        new WebShortcut { Name = "Google", Url = "https://www.google.fr" },
        new WebShortcut { Name = "Wikipedia", Url = "https://fr.wikipedia.org" }
    };
}