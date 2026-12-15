using System.ComponentModel;
using System.IO;
using Microsoft.Win32;

namespace Nunute.Services;

public enum ResidualKind
{
    Folder,
    RegistryKey
}

public sealed class ResidualCleanupItem : INotifyPropertyChanged
{
    private bool _isChecked = true;

    public ResidualKind Kind { get; init; }
    public string AppName { get; init; } = string.Empty;
    public string LocationLabel { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public long SizeBytes { get; init; }

    public string KindGlyph => Kind == ResidualKind.Folder ? "📁" : "🗝️";

    public string SizeFormatted => Kind == ResidualKind.RegistryKey
        ? "Registre"
        : SystemInventoryService.FormatBytes(SizeBytes);

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked != value)
            {
                _isChecked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record UninstalledAppTarget(string DisplayName, string Publisher = "");

public class AppResidualsService
{
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "System32", "SysWOW64", "Program Files", "Program Files (x86)",
        "Common Files", "ProgramData", "Users", "Public", "Default", "All Users",
        "Microsoft", "Windows NT", "WindowsApps", "Temp", "Packages", "Classes",
        "Policies", "Clients", "RegisteredApplications", "WOW6432Node", "ODBC",
        "Intel", "AMD", "NVIDIA", "NVIDIA Corporation", "Realtek", "Google", "Mozilla",
        "Apple", "Adobe", "Valve", "Steam", "Nunute"
    };

    public Task<List<ResidualCleanupItem>> ScanForUninstalledAppsAsync(
        IEnumerable<UninstalledAppTarget> uninstalledApps,
        bool isFrench)
    {
        return Task.Run(() =>
        {
            var results = new List<ResidualCleanupItem>();
            var visitedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visitedRegKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (UninstalledAppTarget app in uninstalledApps)
            {
                string cleanApp = CleanToken(app.DisplayName);
                string cleanPub = CleanToken(app.Publisher);

                if (cleanApp.Length < 4 || ProtectedNames.Contains(cleanApp))
                    continue;

                ScanFoldersForApp(results, visitedFolders, app.DisplayName, cleanApp, cleanPub, isFrench);
                ScanRegistryForApp(results, visitedRegKeys, app.DisplayName, cleanApp, cleanPub, isFrench);
            }

            return results;
        });
    }

    private static void ScanFoldersForApp(
        List<ResidualCleanupItem> sink,
        HashSet<string> visited,
        string displayName,
        string cleanApp,
        string cleanPub,
        bool isFrench)
    {
        (string RootPath, string Label)[] folderRoots =
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files"),
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Program Files (x86)"),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ProgramData"),
            (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppData\\Local"),
            (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppData\\Roaming")
        };

        foreach ((string root, string label) in folderRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                continue;

            // 1. Dossier direct <Root>\<AppName>
            string directDir = Path.Combine(root, cleanApp);
            if (Directory.Exists(directDir) && IsSafeFolderTarget(directDir))
                AddFolderItem(sink, visited, displayName, label, directDir);

            // 2. Sous-dossier éditeur <Root>\<Publisher>\<AppName>
            if (cleanPub.Length >= 3 && !ProtectedNames.Contains(cleanPub))
            {
                string subDir = Path.Combine(root, cleanPub, cleanApp);
                if (Directory.Exists(subDir) && IsSafeFolderTarget(subDir))
                    AddFolderItem(sink, visited, displayName, label, subDir);
            }
        }
    }

    private static void ScanRegistryForApp(
        List<ResidualCleanupItem> sink,
        HashSet<string> visited,
        string displayName,
        string cleanApp,
        string cleanPub,
        bool isFrench)
    {
        (RegistryKey Hive, string HivePrefix, string BasePath)[] softwareRoots =
        {
            (Registry.CurrentUser, "HKCU", @"Software"),
            (Registry.LocalMachine, "HKLM", @"SOFTWARE"),
            (Registry.LocalMachine, "HKLM", @"SOFTWARE\WOW6432Node")
        };

        foreach ((RegistryKey hive, string prefix, string basePath) in softwareRoots)
        {
            // Clé directe HKCU\Software\<AppName> ou HKLM\SOFTWARE\<AppName>
            string directSubPath = $@"{basePath}\{cleanApp}";
            if (RegistryKeyExists(hive, directSubPath))
                AddRegistryItem(sink, visited, displayName, isFrench ? "Registre Logiciel" : "Software Registry", $@"{prefix}\{directSubPath}");

            // Sous-clé éditeur HKCU\Software\<Publisher>\<AppName>
            if (cleanPub.Length >= 3 && !ProtectedNames.Contains(cleanPub))
            {
                string vendorAppSubPath = $@"{basePath}\{cleanPub}\{cleanApp}";
                if (RegistryKeyExists(hive, vendorAppSubPath))
                    AddRegistryItem(sink, visited, displayName, isFrench ? "Registre Éditeur" : "Vendor Registry", $@"{prefix}\{vendorAppSubPath}");
            }
        }

        // Entrées résiduelles dans Uninstall
        (RegistryKey Hive, string HivePrefix, string UninstallPath)[] uninstallRoots =
        {
            (Registry.LocalMachine, "HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, "HKLM", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, "HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        };

        foreach ((RegistryKey hive, string prefix, string uninstPath) in uninstallRoots)
        {
            try
            {
                using RegistryKey? baseKey = hive.OpenSubKey(uninstPath, writable: false);
                if (baseKey is null)
                    continue;

                foreach (string subName in baseKey.GetSubKeyNames())
                {
                    using RegistryKey? entryKey = baseKey.OpenSubKey(subName, writable: false);
                    string regDisplayName = entryKey?.GetValue("DisplayName")?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(regDisplayName))
                        continue;

                    if (regDisplayName.Equals(displayName, StringComparison.OrdinalIgnoreCase) ||
                        CleanToken(regDisplayName).Equals(cleanApp, StringComparison.OrdinalIgnoreCase))
                    {
                        AddRegistryItem(
                            sink,
                            visited,
                            displayName,
                            isFrench ? "Registre Désinstallation" : "Uninstall Registry",
                            $@"{prefix}\{uninstPath}\{subName}");
                    }
                }
            }
            catch
            {
                // Ignoré
            }
        }
    }

    private static bool RegistryKeyExists(RegistryKey hive, string subKeyPath)
    {
        try
        {
            using RegistryKey? key = hive.OpenSubKey(subKeyPath, writable: false);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    private static void AddFolderItem(
        List<ResidualCleanupItem> sink,
        HashSet<string> visited,
        string appName,
        string label,
        string path)
    {
        string norm = path.TrimEnd('\\');
        if (!visited.Add(norm))
            return;

        long size = 0;
        try
        {
            foreach (FileInfo fi in new DirectoryInfo(norm).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                try { size += fi.Length; } catch { }
            }
        }
        catch
        {
            // Ignoré
        }

        sink.Add(new ResidualCleanupItem
        {
            Kind = ResidualKind.Folder,
            AppName = appName,
            LocationLabel = label,
            FullPath = norm,
            SizeBytes = size
        });
    }

    private static void AddRegistryItem(
        List<ResidualCleanupItem> sink,
        HashSet<string> visited,
        string appName,
        string label,
        string fullRegPath)
    {
        if (!visited.Add(fullRegPath))
            return;

        sink.Add(new ResidualCleanupItem
        {
            Kind = ResidualKind.RegistryKey,
            AppName = appName,
            LocationLabel = label,
            FullPath = fullRegPath,
            SizeBytes = 0
        });
    }

    private static bool IsSafeFolderTarget(string path)
    {
        string trimmed = path.TrimEnd('\\');
        if (trimmed.Length <= 3)
            return false;

        string folderName = Path.GetFileName(trimmed);
        return !string.IsNullOrWhiteSpace(folderName) && !ProtectedNames.Contains(folderName);
    }

    private static string CleanToken(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string s = raw.Trim();
        int paren = s.IndexOf('(');
        if (paren > 3)
            s = s[..paren].Trim();

        // Retirer un suffixe de version éventuel (ex: "VLC media player 3.0.21" -> "VLC media player")
        string[] parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1 && parts[^1].All(c => char.IsDigit(c) || c == '.'))
            s = string.Join(' ', parts[..^1]);

        foreach (char invalid in Path.GetInvalidFileNameChars())
            s = s.Replace(invalid.ToString(), string.Empty);

        return s.Trim();
    }

    public Task<(int DeletedFolders, int DeletedRegKeys, int Errors)> CleanSelectedAsync(
        IEnumerable<ResidualCleanupItem> items)
    {
        return Task.Run(() =>
        {
            int foldersDeleted = 0;
            int regKeysDeleted = 0;
            int errors = 0;

            foreach (ResidualCleanupItem item in items.Where(i => i.IsChecked))
            {
                if (item.Kind == ResidualKind.Folder)
                {
                    if (!Directory.Exists(item.FullPath))
                    {
                        foldersDeleted++;
                        continue;
                    }

                    string? parentDir = Path.GetDirectoryName(item.FullPath);
                    if (DiskAnalyzerService.MoveToRecycleBin(item.FullPath))
                    {
                        foldersDeleted++;
                        TryRemoveEmptyVendorFolder(parentDir);
                    }
                    else
                    {
                        errors++;
                    }
                }
                else
                {
                    if (DeleteRegistryTree(item.FullPath))
                        regKeysDeleted++;
                    else
                        errors++;
                }
            }

            return (foldersDeleted, regKeysDeleted, errors);
        });
    }

    private static void TryRemoveEmptyVendorFolder(string? parentDir)
    {
        if (string.IsNullOrWhiteSpace(parentDir) || !Directory.Exists(parentDir))
            return;

        string name = Path.GetFileName(parentDir.TrimEnd('\\'));
        if (string.IsNullOrWhiteSpace(name) || ProtectedNames.Contains(name))
            return;

        try
        {
            if (Directory.GetFileSystemEntries(parentDir).Length == 0)
                Directory.Delete(parentDir);
        }
        catch
        {
            // Ignoré
        }
    }

    private static bool DeleteRegistryTree(string fullRegPath)
    {
        try
        {
            int firstSlash = fullRegPath.IndexOf('\\');
            int lastSlash = fullRegPath.LastIndexOf('\\');
            if (firstSlash <= 0 || lastSlash <= firstSlash)
                return false;

            string hiveName = fullRegPath[..firstSlash];
            string parentPath = fullRegPath[(firstSlash + 1)..lastSlash];
            string targetSubKey = fullRegPath[(lastSlash + 1)..];

            if (ProtectedNames.Contains(targetSubKey))
                return false;

            RegistryKey hive = hiveName.Equals("HKCU", StringComparison.OrdinalIgnoreCase)
                ? Registry.CurrentUser
                : Registry.LocalMachine;

            using RegistryKey? parentKey = hive.OpenSubKey(parentPath, writable: true);
            if (parentKey is null)
                return false;

            parentKey.DeleteSubKeyTree(targetSubKey, throwOnMissingSubKey: false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}