using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Nunute.Services;

public sealed class InstalledSoftwareEntry
{
    public string RegistryKeyPath { get; init; } = string.Empty;
    public bool IsUserScope { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string DisplayVersion { get; init; } = string.Empty;
    public string Publisher { get; init; } = string.Empty;
    public string InstallDateFormatted { get; init; } = string.Empty;
    public long EstimatedBytes { get; init; }
    public string SizeFormatted => EstimatedBytes > 0 ? SystemInventoryService.FormatBytes(EstimatedBytes) : "—";
    public string InstallLocation { get; init; } = string.Empty;
    public string UninstallString { get; init; } = string.Empty;
    public string QuietUninstallString { get; init; } = string.Empty;
    public bool IsSystemOrUpdate { get; init; }
    public ImageSource? Icon { get; init; }

    public bool IsMsi =>
        UninstallString.Contains("msiexec", StringComparison.OrdinalIgnoreCase) &&
        ExtractMsiProductGuid(UninstallString) is not null;

    public bool HasQuietUninstall =>
        !string.IsNullOrWhiteSpace(QuietUninstallString) || IsMsi;

    public string ScopeLabel { get; init; } = string.Empty;

    public static string? ExtractMsiProductGuid(string cmd)
    {
        if (string.IsNullOrWhiteSpace(cmd))
            return null;

        int start = cmd.IndexOf('{');
        int end = start >= 0 ? cmd.IndexOf('}', start) : -1;
        if (start >= 0 && end > start && (end - start) == 37)
            return cmd[start..(end + 1)];

        return null;
    }
}

public sealed class ResidualItemEntry : INotifyPropertyChanged
{
    private bool _isChecked = true;

    public string FullPath { get; init; } = string.Empty;
    public string LocationCategory { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public string SizeFormatted => SystemInventoryService.FormatBytes(SizeBytes);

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

public class FullUninstallerService
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(
        string lpszFile,
        int nIconIndex,
        IntPtr[]? phiconLarge,
        IntPtr[]? phiconSmall,
        uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static readonly HashSet<string> ProtectedFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "System32", "SysWOW64", "Program Files", "Program Files (x86)",
        "Common Files", "ProgramData", "Users", "Public", "Default", "All Users",
        "Microsoft", "WindowsApps", "Temp", "Packages", "NVIDIA Corporation", "Intel", "AMD"
    };

    public Task<List<InstalledSoftwareEntry>> LoadInstalledSoftwareAsync(bool includeUpdatesAndSystem, bool isFrench)
    {
        return Task.Run(() =>
        {
            var list = new List<InstalledSoftwareEntry>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            ReadUninstallHive(list, seenKeys, Registry.LocalMachine,
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                isUserScope: false, includeUpdatesAndSystem, isFrench);

            ReadUninstallHive(list, seenKeys, Registry.LocalMachine,
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
                isUserScope: false, includeUpdatesAndSystem, isFrench);

            ReadUninstallHive(list, seenKeys, Registry.CurrentUser,
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                isUserScope: true, includeUpdatesAndSystem, isFrench);

            return list
                .OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        });
    }

    private static void ReadUninstallHive(
        List<InstalledSoftwareEntry> sink,
        HashSet<string> seenKeys,
        RegistryKey rootHive,
        string uninstallPath,
        bool isUserScope,
        bool includeUpdatesAndSystem,
        bool isFrench)
    {
        try
        {
            using RegistryKey? baseKey = rootHive.OpenSubKey(uninstallPath, writable: false);
            if (baseKey is null)
                return;

            string hivePrefix = isUserScope ? "HKCU" : "HKLM";

            foreach (string subKeyName in baseKey.GetSubKeyNames())
            {
                using RegistryKey? appKey = baseKey.OpenSubKey(subKeyName, writable: false);
                if (appKey is null)
                    continue;

                string displayName = appKey.GetValue("DisplayName")?.ToString()?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(displayName))
                    continue;

                string uninstallStr = appKey.GetValue("UninstallString")?.ToString()?.Trim() ?? string.Empty;
                string quietUninstallStr = appKey.GetValue("QuietUninstallString")?.ToString()?.Trim() ?? string.Empty;

                bool isSysComp = appKey.GetValue("SystemComponent") is int sc && sc == 1;
                string parentKey = appKey.GetValue("ParentKeyName")?.ToString() ?? string.Empty;
                string releaseType = appKey.GetValue("ReleaseType")?.ToString() ?? string.Empty;

                bool isSystemOrUpdate = isSysComp ||
                                        !string.IsNullOrWhiteSpace(parentKey) ||
                                        releaseType.Equals("Update", StringComparison.OrdinalIgnoreCase) ||
                                        releaseType.Equals("Hotfix", StringComparison.OrdinalIgnoreCase) ||
                                        releaseType.Equals("Security Update", StringComparison.OrdinalIgnoreCase);

                if (isSystemOrUpdate && !includeUpdatesAndSystem)
                    continue;

                if (string.IsNullOrWhiteSpace(uninstallStr) && string.IsNullOrWhiteSpace(quietUninstallStr) && !includeUpdatesAndSystem)
                    continue;

                string dedupId = $"{isUserScope}:{displayName}:{appKey.GetValue("DisplayVersion")}";
                if (!seenKeys.Add(dedupId))
                    continue;

                string version = appKey.GetValue("DisplayVersion")?.ToString()?.Trim() ?? string.Empty;
                string publisher = appKey.GetValue("Publisher")?.ToString()?.Trim() ?? string.Empty;
                string installLoc = appKey.GetValue("InstallLocation")?.ToString()?.Trim().Trim('"') ?? string.Empty;
                string rawDate = appKey.GetValue("InstallDate")?.ToString()?.Trim() ?? string.Empty;
                string displayIcon = appKey.GetValue("DisplayIcon")?.ToString()?.Trim() ?? string.Empty;

                long estimatedBytes = 0;
                if (appKey.GetValue("EstimatedSize") is int sizeKb && sizeKb > 0)
                    estimatedBytes = sizeKb * 1024L;

                ImageSource? iconSource = ExtractAppIcon(displayIcon, installLoc);

                sink.Add(new InstalledSoftwareEntry
                {
                    RegistryKeyPath = $@"{hivePrefix}\{uninstallPath}\{subKeyName}",
                    IsUserScope = isUserScope,
                    DisplayName = displayName,
                    DisplayVersion = version,
                    Publisher = publisher,
                    InstallDateFormatted = FormatInstallDate(rawDate),
                    EstimatedBytes = estimatedBytes,
                    InstallLocation = installLoc,
                    UninstallString = uninstallStr,
                    QuietUninstallString = quietUninstallStr,
                    IsSystemOrUpdate = isSystemOrUpdate,
                    Icon = iconSource,
                    ScopeLabel = isUserScope
                        ? (isFrench ? "Utilisateur" : "User")
                        : (isFrench ? "Système" : "System")
                });
            }
        }
        catch
        {
            // Ignoré
        }
    }

    private static string FormatInstallDate(string raw)
    {
        if (raw.Length == 8 && DateTime.TryParseExact(raw, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dt))
            return dt.ToString("dd/MM/yyyy");
        return string.Empty;
    }

    private static ImageSource? ExtractAppIcon(string displayIcon, string installLocation)
    {
        string targetFile = string.Empty;
        int iconIndex = 0;

        if (!string.IsNullOrWhiteSpace(displayIcon))
        {
            string clean = displayIcon.Trim();
            int commaIdx = clean.LastIndexOf(',');
            if (commaIdx > 0 && int.TryParse(clean[(commaIdx + 1)..].Trim(), out int parsedIdx))
            {
                iconIndex = parsedIdx;
                clean = clean[..commaIdx];
            }
            targetFile = clean.Trim().Trim('"');
        }

        if ((string.IsNullOrWhiteSpace(targetFile) || !File.Exists(targetFile)) &&
            !string.IsNullOrWhiteSpace(installLocation) &&
            Directory.Exists(installLocation))
        {
            try
            {
                targetFile = Directory.EnumerateFiles(installLocation, "*.exe").FirstOrDefault() ?? string.Empty;
                iconIndex = 0;
            }
            catch
            {
                // Ignoré
            }
        }

        if (string.IsNullOrWhiteSpace(targetFile) || !File.Exists(targetFile))
            return null;

        try
        {
            var smallIcons = new IntPtr[1];
            uint count = ExtractIconExW(targetFile, iconIndex, null, smallIcons, 1);
            if (count == 0 || smallIcons[0] == IntPtr.Zero)
                return null;

            try
            {
                BitmapSource bmp = Imaging.CreateBitmapSourceFromHIcon(
                    smallIcons[0],
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(16, 16));
                bmp.Freeze();
                return bmp;
            }
            finally
            {
                DestroyIcon(smallIcons[0]);
            }
        }
        catch
        {
            return null;
        }
    }

    // --- EXÉCUTION DE LA DÉSINSTALLATION ---
    public Task<int> RunUninstallerAsync(InstalledSoftwareEntry app, bool silent)
    {
        return Task.Run(() =>
        {
            string rawCmd = silent && !string.IsNullOrWhiteSpace(app.QuietUninstallString)
                ? app.QuietUninstallString
                : app.UninstallString;

            if (string.IsNullOrWhiteSpace(rawCmd))
                return -1;

            // Cas MSI : remplacer /I par /X et ajouter /qn /norestart en mode silencieux
            if (app.IsMsi)
            {
                string? guid = InstalledSoftwareEntry.ExtractMsiProductGuid(rawCmd);
                if (!string.IsNullOrWhiteSpace(guid))
                {
                    string msiArgs = silent ? $"/x {guid} /qn /norestart" : $"/x {guid}";
                    var msiPsi = new ProcessStartInfo
                    {
                        FileName = "msiexec.exe",
                        Arguments = msiArgs,
                        UseShellExecute = true
                    };
                    using Process? msiProc = Process.Start(msiPsi);
                    msiProc?.WaitForExit();
                    return msiProc?.ExitCode ?? -1;
                }
            }

            (string fileName, string arguments) = SplitCommandAndArgs(rawCmd);
            if (string.IsNullOrWhiteSpace(fileName))
                return -1;

            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = true
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
                return -1;

            proc.WaitForExit();
            return proc.ExitCode;
        });
    }

    private static (string FileName, string Arguments) SplitCommandAndArgs(string command)
    {
        string trimmed = Environment.ExpandEnvironmentVariables(command.Trim());
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1)
            {
                string exe = trimmed[1..endQuote];
                string args = trimmed[(endQuote + 1)..].Trim();
                return (exe, args);
            }
        }

        int exeIdx = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exeIdx > 0)
        {
            int end = exeIdx + 4;
            return (trimmed[..end], trimmed[end..].Trim());
        }

        int space = trimmed.IndexOf(' ');
        return space > 0 ? (trimmed[..space], trimmed[(space + 1)..].Trim()) : (trimmed, string.Empty);
    }

    // --- ANALYSE DES DOSSIERS RÉSIDUELS APRÈS DÉSINSTALLATION ---
    public Task<List<ResidualItemEntry>> ScanResidualsAsync(InstalledSoftwareEntry app, bool isFrench)
    {
        return Task.Run(() =>
        {
            var residuals = new List<ResidualItemEntry>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1. Dossier InstallLocation explicite s'il existe encore
            if (!string.IsNullOrWhiteSpace(app.InstallLocation) &&
                Directory.Exists(app.InstallLocation) &&
                IsSafeResidualCandidate(app.InstallLocation))
            {
                AddResidualIfValid(residuals, visited, app.InstallLocation,
                    isFrench ? "Dossier d'installation" : "Install Location");
            }

            // 2. Recherche ciblée dans Program Files, ProgramData et AppData
            string cleanAppName = CleanSearchToken(app.DisplayName);
            string cleanPublisher = CleanSearchToken(app.Publisher);

            if (cleanAppName.Length >= 4 && !ProtectedFolderNames.Contains(cleanAppName))
            {
                (string DirPath, string Label)[] roots =
                {
                    (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files"),
                    (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Program Files (x86)"),
                    (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ProgramData"),
                    (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppData\\Local"),
                    (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppData\\Roaming")
                };

                foreach ((string rootDir, string label) in roots)
                {
                    if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
                        continue;

                    // Dossier direct portant le nom de l'application (ex: AppData\Local\Discord)
                    string directCandidate = Path.Combine(rootDir, cleanAppName);
                    if (Directory.Exists(directCandidate) && IsSafeResidualCandidate(directCandidate))
                        AddResidualIfValid(residuals, visited, directCandidate, label);

                    // Sous-dossier sous le nom de l'éditeur (ex: Program Files\Publisher\AppName)
                    if (cleanPublisher.Length >= 3 && !ProtectedFolderNames.Contains(cleanPublisher))
                    {
                        string pubSubCandidate = Path.Combine(rootDir, cleanPublisher, cleanAppName);
                        if (Directory.Exists(pubSubCandidate) && IsSafeResidualCandidate(pubSubCandidate))
                            AddResidualIfValid(residuals, visited, pubSubCandidate, label);
                    }
                }
            }

            return residuals;
        });
    }

    private static string CleanSearchToken(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        // Retirer un éventuel numéro de version entre parenthèses ou en fin de nom
        string s = raw.Trim();
        int paren = s.IndexOf('(');
        if (paren > 3)
            s = s[..paren].Trim();

        foreach (char invalid in Path.GetInvalidFileNameChars())
            s = s.Replace(invalid.ToString(), string.Empty);

        return s.Trim();
    }

    private static bool IsSafeResidualCandidate(string fullPath)
    {
        string trimmed = fullPath.TrimEnd('\\');
        if (trimmed.Length <= 3) // Racine de lecteur (C:\)
            return false;

        string folderName = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(folderName) || ProtectedFolderNames.Contains(folderName))
            return false;

        return true;
    }

    private static void AddResidualIfValid(
        List<ResidualItemEntry> sink,
        HashSet<string> visited,
        string dirPath,
        string categoryLabel)
    {
        string norm = dirPath.TrimEnd('\\');
        if (!visited.Add(norm))
            return;

        long size = ComputeDirectorySizeSafe(new DirectoryInfo(norm));
        sink.Add(new ResidualItemEntry
        {
            FullPath = norm,
            LocationCategory = categoryLabel,
            SizeBytes = size
        });
    }

    private static long ComputeDirectorySizeSafe(DirectoryInfo dir)
    {
        long total = 0;
        try
        {
            foreach (FileInfo fi in dir.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                try
                {
                    total += fi.Length;
                }
                catch
                {
                    // Ignoré
                }
            }
        }
        catch
        {
            // Ignoré
        }
        return total;
    }

    public bool RemoveOrphanRegistryEntry(InstalledSoftwareEntry app)
    {
        try
        {
            int firstSlash = app.RegistryKeyPath.IndexOf('\\');
            int lastSlash = app.RegistryKeyPath.LastIndexOf('\\');
            if (firstSlash <= 0 || lastSlash <= firstSlash)
                return false;

            string hiveName = app.RegistryKeyPath[..firstSlash];
            string parentPath = app.RegistryKeyPath[(firstSlash + 1)..lastSlash];
            string subKeyName = app.RegistryKeyPath[(lastSlash + 1)..];

            RegistryKey root = hiveName.Equals("HKCU", StringComparison.OrdinalIgnoreCase)
                ? Registry.CurrentUser
                : Registry.LocalMachine;

            using RegistryKey? parentKey = root.OpenSubKey(parentPath, writable: true);
            if (parentKey is null)
                return false;

            parentKey.DeleteSubKeyTree(subKeyName, throwOnMissingSubKey: false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}