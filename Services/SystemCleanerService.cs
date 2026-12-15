using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Nunute.Services;

public sealed record CleanerScannedEntry(
    string FullPath,
    string CategoryTitle,
    string TargetTitle,
    long SizeBytes,
    DateTime LastModified,
    bool IsDirectory = false)
{
    public string SizeFormatted => SystemInventoryService.FormatBytes(SizeBytes);
    public string ModifiedFormatted => LastModified == DateTime.MinValue
        ? "—"
        : LastModified.ToString("dd/MM/yyyy HH:mm");
}

public sealed class CleanerTargetItem : INotifyPropertyChanged
{
    private bool _isChecked;
    private long _scannedBytes;
    private int _scannedFileCount;

    public string Id { get; init; } = string.Empty;
    public string CategoryId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public bool IsRecommendedByDefault { get; init; }
    public bool IsRecycleBin { get; init; }
    public Func<IEnumerable<string>> PathsResolver { get; init; } = Array.Empty<string>;
    public string SearchPattern { get; init; } = "*";

    public List<CleanerScannedEntry> ScannedEntries { get; } = new();

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked != value)
            {
                _isChecked = value;
                OnPropertyChanged(nameof(IsChecked));
            }
        }
    }

    public long ScannedBytes
    {
        get => _scannedBytes;
        set
        {
            if (_scannedBytes != value)
            {
                _scannedBytes = value;
                OnPropertyChanged(nameof(ScannedBytes));
                OnPropertyChanged(nameof(SizeFormatted));
            }
        }
    }

    public int ScannedFileCount
    {
        get => _scannedFileCount;
        set
        {
            if (_scannedFileCount != value)
            {
                _scannedFileCount = value;
                OnPropertyChanged(nameof(ScannedFileCount));
                OnPropertyChanged(nameof(CountSummary));
            }
        }
    }

    public string SizeFormatted => SystemInventoryService.FormatBytes(ScannedBytes);
    public string CountSummary => ScannedFileCount > 0 ? $"({ScannedFileCount:N0})" : string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class CleanerCategoryGroup : INotifyPropertyChanged
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string IconGlyph { get; init; } = "🧹";
    public ObservableCollection<CleanerTargetItem> Targets { get; } = new();

    public bool? IsGroupChecked
    {
        get
        {
            if (Targets.Count == 0)
                return false;
            int checkedCount = Targets.Count(t => t.IsChecked);
            if (checkedCount == 0)
                return false;
            if (checkedCount == Targets.Count)
                return true;
            return null;
        }
    }

    public long TotalBytes => Targets.Sum(t => t.ScannedBytes);
    public string TotalSizeFormatted => SystemInventoryService.FormatBytes(TotalBytes);

    public void RefreshState()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsGroupChecked)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TotalBytes)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TotalSizeFormatted)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record CleanerExecutionResult(
    long FreedBytes,
    int DeletedFilesCount,
    int SkippedLockedCount);

public class SystemCleanerService
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    public List<CleanerCategoryGroup> CreateDefaultCategories(bool isFrench)
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string userTemp = Path.GetTempPath();

        // 1. Système Windows
        var sysGroup = new CleanerCategoryGroup
        {
            Id = "system",
            Title = isFrench ? "Système Windows" : "Windows System",
            IconGlyph = "🪟"
        };

        sysGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "user_temp",
            CategoryId = sysGroup.Id,
            Title = isFrench ? "Fichiers temporaires utilisateur (%TEMP%)" : "User temporary files (%TEMP%)",
            Description = isFrench ? "Fichiers temporaires créés par les applications de la session." : "Temporary files created by user applications.",
            IsRecommendedByDefault = true,
            IsChecked = true,
            PathsResolver = () => new[] { userTemp }
        });

        sysGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "win_temp",
            CategoryId = sysGroup.Id,
            Title = isFrench ? "Fichiers temporaires Windows (Windows\\Temp)" : "Windows temporary files (Windows\\Temp)",
            Description = isFrench ? "Fichiers temporaires système et d'installation." : "System-wide temporary and installer files.",
            IsRecommendedByDefault = true,
            IsChecked = true,
            PathsResolver = () => new[] { Path.Combine(winDir, "Temp") }
        });

        sysGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "thumb_cache",
            CategoryId = sysGroup.Id,
            Title = isFrench ? "Cache des miniatures & icônes Explorer" : "Explorer thumbnail & icon cache",
            Description = isFrench ? "Bases de miniatures reconstruites automatiquement par Windows." : "Thumbnail databases automatically rebuilt by Windows.",
            IsRecommendedByDefault = true,
            IsChecked = true,
            SearchPattern = "*cache_*.db",
            PathsResolver = () => new[] { Path.Combine(localAppData, "Microsoft", "Windows", "Explorer") }
        });

        sysGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "crash_dumps",
            CategoryId = sysGroup.Id,
            Title = isFrench ? "Rapports d'erreurs & vidages mémoire (WER / Dumps)" : "Error reports & crash dumps (WER / Dumps)",
            Description = isFrench ? "Journaux de plantage d'applications et fichiers Minidump." : "Application crash logs and Minidump files.",
            IsRecommendedByDefault = true,
            IsChecked = true,
            PathsResolver = () => new[]
            {
                Path.Combine(localAppData, "CrashDumps"),
                Path.Combine(winDir, "Minidump"),
                Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportQueue"),
                Path.Combine(programData, "Microsoft", "Windows", "WER", "ReportArchive")
            }
        });

        sysGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "recycle_bin",
            CategoryId = sysGroup.Id,
            Title = isFrench ? "Corbeille Windows" : "Windows Recycle Bin",
            Description = isFrench ? "Vide définitivement le contenu de la Corbeille sur tous les lecteurs." : "Permanently empties the Recycle Bin across all drives.",
            IsRecommendedByDefault = false,
            IsChecked = false,
            IsRecycleBin = true
        });

        // 2. Mises à jour & Installateurs
        var updateGroup = new CleanerCategoryGroup
        {
            Id = "updates",
            Title = isFrench ? "Mises à jour & Installateurs" : "Updates & Installers",
            IconGlyph = "📦"
        };

        updateGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "wu_cache",
            CategoryId = updateGroup.Id,
            Title = isFrench ? "Cache de téléchargement Windows Update" : "Windows Update download cache",
            Description = isFrench ? "Paquets d'installation Windows Update déjà téléchargés." : "Downloaded Windows Update installation packages.",
            IsRecommendedByDefault = true,
            IsChecked = true,
            PathsResolver = () => new[] { Path.Combine(winDir, "SoftwareDistribution", "Download") }
        });

        updateGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "delivery_opt",
            CategoryId = updateGroup.Id,
            Title = isFrench ? "Cache d'optimisation de livraison (Delivery Optimization)" : "Delivery Optimization cache",
            Description = isFrench ? "Cache P2P des mises à jour Windows et Microsoft Store." : "Peer-to-peer update cache for Windows and Microsoft Store.",
            IsRecommendedByDefault = true,
            IsChecked = true,
            PathsResolver = () => new[]
            {
                Path.Combine(winDir, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache")
            }
        });

        updateGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "winget_cache",
            CategoryId = updateGroup.Id,
            Title = isFrench ? "Cache des installateurs WinGet" : "WinGet installers cache",
            Description = isFrench ? "Installateurs .exe/.msi conservés après déploiement WinGet." : "Cached .exe/.msi installers left over from WinGet deployments.",
            IsRecommendedByDefault = true,
            IsChecked = true,
            PathsResolver = () => new[]
            {
                Path.Combine(userTemp, "WinGet"),
                Path.Combine(localAppData, "Packages", "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe", "LocalCache")
            }
        });

        // 3. Navigateurs Web (Caches uniquement — mots de passe, favoris et historique préservés)
        var browserGroup = new CleanerCategoryGroup
        {
            Id = "browsers",
            Title = isFrench ? "Navigateurs Web (Caches)" : "Web Browsers (Caches)",
            IconGlyph = "🌐"
        };

        browserGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "chrome_cache",
            CategoryId = browserGroup.Id,
            Title = isFrench ? "Google Chrome — Cache Web & GPU" : "Google Chrome — Web & GPU Cache",
            Description = isFrench ? "Fichiers mis en cache par Chrome (n'affecte ni les mots de passe ni l'historique)." : "Cached web files (does not touch passwords or history).",
            IsRecommendedByDefault = true,
            IsChecked = true,
            PathsResolver = () => ResolveChromiumProfileCaches(Path.Combine(localAppData, "Google", "Chrome", "User Data"))
        });

        browserGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "edge_cache",
            CategoryId = browserGroup.Id,
            Title = isFrench ? "Microsoft Edge — Cache Web & GPU" : "Microsoft Edge — Web & GPU Cache",
            Description = isFrench ? "Fichiers mis en cache par Edge (n'affecte ni les mots de passe ni l'historique)." : "Cached web files (does not touch passwords or history).",
            IsRecommendedByDefault = true,
            IsChecked = true,
            PathsResolver = () => ResolveChromiumProfileCaches(Path.Combine(localAppData, "Microsoft", "Edge", "User Data"))
        });

        browserGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "firefox_cache",
            CategoryId = browserGroup.Id,
            Title = isFrench ? "Mozilla Firefox — Cache Web (cache2)" : "Mozilla Firefox — Web Cache (cache2)",
            Description = isFrench ? "Cache disque des profils Firefox (n'affecte ni les mots de passe ni les marque-pages)." : "Disk cache for Firefox profiles (does not touch passwords or bookmarks).",
            IsRecommendedByDefault = true,
            IsChecked = true,
            PathsResolver = () => ResolveFirefoxProfileCaches(Path.Combine(localAppData, "Mozilla", "Firefox", "Profiles"))
        });

        browserGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "brave_cache",
            CategoryId = browserGroup.Id,
            Title = isFrench ? "Brave — Cache Web & GPU" : "Brave — Web & GPU Cache",
            Description = isFrench ? "Fichiers mis en cache par Brave." : "Cached web files for Brave Browser.",
            IsRecommendedByDefault = true,
            IsChecked = true,
            PathsResolver = () => ResolveChromiumProfileCaches(Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data"))
        });

        // 4. Journaux & Caches Applications
        var logsGroup = new CleanerCategoryGroup
        {
            Id = "logs_apps",
            Title = isFrench ? "Journaux & Caches Applications" : "Logs & Application Caches",
            IconGlyph = "🧾"
        };

        logsGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "win_logs",
            CategoryId = logsGroup.Id,
            Title = isFrench ? "Journaux Windows anciens (CBS / DISM / Panther)" : "Old Windows logs (CBS / DISM / Panther)",
            Description = isFrench ? "Archives de journaux de maintenance système." : "System maintenance log archives.",
            IsRecommendedByDefault = true,
            IsChecked = true,
            SearchPattern = "*.log;*.cab",
            PathsResolver = () => new[]
            {
                Path.Combine(winDir, "Logs", "CBS"),
                Path.Combine(winDir, "Logs", "DISM"),
                Path.Combine(winDir, "Panther")
            }
        });

        logsGroup.Targets.Add(new CleanerTargetItem
        {
            Id = "teams_cache",
            CategoryId = logsGroup.Id,
            Title = isFrench ? "Cache Microsoft Teams" : "Microsoft Teams Cache",
            Description = isFrench ? "Cache local de l'interface Microsoft Teams." : "Local interface cache for Microsoft Teams.",
            IsRecommendedByDefault = false,
            IsChecked = false,
            PathsResolver = () => new[]
            {
                Path.Combine(roamingAppData, "Microsoft", "Teams", "Cache"),
                Path.Combine(roamingAppData, "Microsoft", "Teams", "Code Cache"),
                Path.Combine(roamingAppData, "Microsoft", "Teams", "GPUCache"),
                Path.Combine(localAppData, "Packages", "MSTeams_8wekyb3d8bbwe", "LocalCache", "Microsoft", "MSTeams", "EBWebView", "Default", "Cache")
            }
        });

        return new List<CleanerCategoryGroup>
        {
            sysGroup,
            updateGroup,
            browserGroup,
            logsGroup
        };
    }

    private static IEnumerable<string> ResolveChromiumProfileCaches(string userDataDir)
    {
        if (!Directory.Exists(userDataDir))
            yield break;

        string[] profileDirs;
        try
        {
            profileDirs = Directory.GetDirectories(userDataDir);
        }
        catch
        {
            yield break;
        }

        string[] cacheSubfolders = { "Cache", "Code Cache", "GPUCache" };
        foreach (string prof in profileDirs)
        {
            string name = Path.GetFileName(prof);
            if (!name.Equals("Default", StringComparison.OrdinalIgnoreCase) &&
                !name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (string sub in cacheSubfolders)
            {
                string full = Path.Combine(prof, sub);
                if (Directory.Exists(full))
                    yield return full;
            }
        }
    }

    private static IEnumerable<string> ResolveFirefoxProfileCaches(string profilesRoot)
    {
        if (!Directory.Exists(profilesRoot))
            yield break;

        string[] profileDirs;
        try
        {
            profileDirs = Directory.GetDirectories(profilesRoot);
        }
        catch
        {
            yield break;
        }

        foreach (string prof in profileDirs)
        {
            string cache2 = Path.Combine(prof, "cache2");
            if (Directory.Exists(cache2))
                yield return cache2;
        }
    }

    public List<string> GetRunningBrowsers()
    {
        var running = new List<string>();
        (string ProcName, string DisplayName)[] browsers =
        {
            ("chrome", "Google Chrome"),
            ("msedge", "Microsoft Edge"),
            ("firefox", "Mozilla Firefox"),
            ("brave", "Brave")
        };

        foreach ((string proc, string display) in browsers)
        {
            try
            {
                if (Process.GetProcessesByName(proc).Length > 0)
                    running.Add(display);
            }
            catch
            {
                // Ignoré
            }
        }

        return running;
    }

    // --- 1. ANALYSE DES FICHIERS NETTOYABLES ---
    public Task AnalyzeAsync(
        IReadOnlyList<CleanerCategoryGroup> categories,
        IProgress<string>? statusProgress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            int totalFilesScanned = 0;

            foreach (CleanerCategoryGroup category in categories)
            {
                foreach (CleanerTargetItem target in category.Targets)
                {
                    ct.ThrowIfCancellationRequested();

                    target.ScannedEntries.Clear();
                    long bytes = 0;
                    int count = 0;

                    if (target.IsRecycleBin)
                    {
                        (long rbBytes, long rbItems) = QueryRecycleBin();
                        bytes = rbBytes;
                        count = (int)Math.Min(int.MaxValue, rbItems);
                        if (rbBytes > 0 || rbItems > 0)
                        {
                            target.ScannedEntries.Add(new CleanerScannedEntry(
                                FullPath: "RecycleBin://AllDrives",
                                CategoryTitle: category.Title,
                                TargetTitle: target.Title,
                                SizeBytes: rbBytes,
                                LastModified: DateTime.Now,
                                IsDirectory: true));
                        }
                    }
                    else
                    {
                        string[] patterns = target.SearchPattern
                            .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);

                        foreach (string rootDir in target.PathsResolver())
                        {
                            ct.ThrowIfCancellationRequested();
                            if (!Directory.Exists(rootDir))
                                continue;

                            ScanDirectoryFiles(
                                new DirectoryInfo(rootDir),
                                patterns,
                                category.Title,
                                target.Title,
                                target.ScannedEntries,
                                ref bytes,
                                ref count,
                                ref totalFilesScanned,
                                statusProgress,
                                ct);
                        }
                    }

                    target.ScannedBytes = bytes;
                    target.ScannedFileCount = count;
                }
            }
        }, ct);
    }

    private static void ScanDirectoryFiles(
        DirectoryInfo dir,
        string[] patterns,
        string categoryTitle,
        string targetTitle,
        List<CleanerScannedEntry> sink,
        ref long totalBytes,
        ref int targetCount,
        ref int globalScanned,
        IProgress<string>? statusProgress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            return;

        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = dir.EnumerateFileSystemInfos();
        }
        catch
        {
            return;
        }

        foreach (FileSystemInfo entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                continue;

            if (entry is DirectoryInfo subDir)
            {
                ScanDirectoryFiles(subDir, patterns, categoryTitle, targetTitle, sink, ref totalBytes, ref targetCount, ref globalScanned, statusProgress, ct);
            }
            else if (entry is FileInfo fi)
            {
                if (!MatchesAnyPattern(fi.Name, patterns))
                    continue;

                long len;
                DateTime mod;
                try
                {
                    len = fi.Length;
                    mod = fi.LastWriteTime;
                }
                catch
                {
                    continue;
                }

                totalBytes += len;
                targetCount++;
                globalScanned++;

                if (globalScanned % 400 == 0)
                    statusProgress?.Report($"Analyse : {globalScanned:N0} fichiers temporaires détectés...");

                if (sink.Count < 4000)
                {
                    sink.Add(new CleanerScannedEntry(
                        FullPath: fi.FullName,
                        CategoryTitle: categoryTitle,
                        TargetTitle: targetTitle,
                        SizeBytes: len,
                        LastModified: mod));
                }
            }
        }
    }

    private static bool MatchesAnyPattern(string fileName, string[] patterns)
    {
        if (patterns.Length == 0)
            return true;

        foreach (string pat in patterns)
        {
            string p = pat.Trim();
            if (p is "*" or "*.*")
                return true;

            if (p.StartsWith("*.", StringComparison.Ordinal))
            {
                string ext = p[1..];
                if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else if (p.StartsWith('*') && p.EndsWith('*') && p.Length > 2)
            {
                string mid = p[1..^1];
                if (fileName.Contains(mid, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else if (string.Equals(fileName, p, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static (long Bytes, long Items) QueryRecycleBin()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            int hr = SHQueryRecycleBinW(null, ref info);
            if (hr == 0)
                return (Math.Max(0, info.i64Size), Math.Max(0, info.i64NumItems));
        }
        catch
        {
            // Ignoré
        }
        return (0, 0);
    }

    // --- 2. NETTOYAGE SÉCURISÉ DES CIBLES COCHÉES ---
    public Task<CleanerExecutionResult> CleanSelectedAsync(
        IReadOnlyList<CleanerCategoryGroup> categories,
        IProgress<string>? statusProgress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            long freedBytes = 0;
            int deletedFiles = 0;
            int skippedLocked = 0;

            foreach (CleanerCategoryGroup category in categories)
            {
                foreach (CleanerTargetItem target in category.Targets.Where(t => t.IsChecked))
                {
                    ct.ThrowIfCancellationRequested();
                    statusProgress?.Report($"Nettoyage : {target.Title}...");

                    if (target.IsRecycleBin)
                    {
                        (long beforeBytes, long beforeItems) = QueryRecycleBin();
                        const uint SHERB_NOCONFIRMATION = 0x00000001;
                        const uint SHERB_NOPROGRESSUI = 0x00000002;
                        const uint SHERB_NOSOUND = 0x00000004;

                        uint res = SHEmptyRecycleBinW(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                        if (res == 0)
                        {
                            freedBytes += beforeBytes;
                            deletedFiles += (int)Math.Min(int.MaxValue, beforeItems);
                            target.ScannedEntries.Clear();
                            target.ScannedBytes = 0;
                            target.ScannedFileCount = 0;
                        }
                        continue;
                    }

                    string[] patterns = target.SearchPattern
                        .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);

                    foreach (string rootDir in target.PathsResolver())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!Directory.Exists(rootDir))
                            continue;

                        DeleteDirectoryContentsSafe(
                            new DirectoryInfo(rootDir),
                            patterns,
                            deleteEmptySubdirs: true,
                            isRoot: true,
                            ref freedBytes,
                            ref deletedFiles,
                            ref skippedLocked,
                            ct);
                    }
                }
            }

            return new CleanerExecutionResult(freedBytes, deletedFiles, skippedLocked);
        }, ct);
    }

    private static void DeleteDirectoryContentsSafe(
        DirectoryInfo dir,
        string[] patterns,
        bool deleteEmptySubdirs,
        bool isRoot,
        ref long freedBytes,
        ref int deletedFiles,
        ref int skippedLocked,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            return;

        FileSystemInfo[] entries;
        try
        {
            entries = dir.GetFileSystemInfos();
        }
        catch
        {
            return;
        }

        foreach (FileSystemInfo entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                continue;

            if (entry is DirectoryInfo subDir)
            {
                DeleteDirectoryContentsSafe(subDir, patterns, deleteEmptySubdirs, isRoot: false, ref freedBytes, ref deletedFiles, ref skippedLocked, ct);
            }
            else if (entry is FileInfo fi)
            {
                if (!MatchesAnyPattern(fi.Name, patterns))
                    continue;

                try
                {
                    long len = fi.Length;
                    if ((fi.Attributes & FileAttributes.ReadOnly) != 0)
                        fi.Attributes &= ~FileAttributes.ReadOnly;

                    fi.Delete();
                    freedBytes += len;
                    deletedFiles++;
                }
                catch
                {
                    // Fichier verrouillé / utilisé par Windows ou un navigateur actif
                    skippedLocked++;
                }
            }
        }

        if (!isRoot && deleteEmptySubdirs)
        {
            try
            {
                if (dir.GetFileSystemInfos().Length == 0)
                    dir.Delete();
            }
            catch
            {
                // Ignoré
            }
        }
    }
}