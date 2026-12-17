using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Nunute.Services;

public enum RestoreConflictMode
{
    SkipExisting,
    OverwriteIfNewer,
    OverwriteAll
}

public sealed class UserProfileTarget
{
    public string Sid { get; init; } = string.Empty;
    public string UserName { get; init; } = string.Empty;
    public string ProfilePath { get; init; } = string.Empty;
    public bool IsCurrentUser { get; init; }

    public string DisplayLabel => IsCurrentUser
        ? $"{UserName} — {ProfilePath} (session actuelle)"
        : $"{UserName} — {ProfilePath}";
}

public sealed class BackupItemEntry : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private bool _isScanned;
    private long _estimatedBytes;
    private long _estimatedFiles;
    private int _skippedCloudCount;
    private string _scanNote = string.Empty;

    public string Id { get; init; } = string.Empty;
    public string Category { get; init; } = "Dossier"; // Dossier | Navigateur | Inventaire
    public string Kind { get; init; } = "Folder";      // Folder | ChromiumBookmarks | FirefoxBookmarks | Printers | InstalledApps
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string FolderKey { get; init; } = string.Empty;       // desktop, documents, pictures...
    public string BrowserName { get; init; } = string.Empty;     // Chrome, Edge, Brave, Firefox
    public string BrowserSubProfile { get; init; } = string.Empty;
    public string SourcePath { get; init; } = string.Empty;
    public string RelativeBackupPath { get; init; } = string.Empty;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public bool IsScanned
    {
        get => _isScanned;
        set
        {
            if (_isScanned == value) return;
            _isScanned = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeLabel));
        }
    }

    public long EstimatedBytes
    {
        get => _estimatedBytes;
        set
        {
            if (_estimatedBytes == value) return;
            _estimatedBytes = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeLabel));
        }
    }

    public long EstimatedFiles
    {
        get => _estimatedFiles;
        set
        {
            if (_estimatedFiles == value) return;
            _estimatedFiles = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeLabel));
        }
    }

    public int SkippedCloudCount
    {
        get => _skippedCloudCount;
        set
        {
            if (_skippedCloudCount == value) return;
            _skippedCloudCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeLabel));
        }
    }

    public string ScanNote
    {
        get => _scanNote;
        set
        {
            if (_scanNote == value) return;
            _scanNote = value;
            OnPropertyChanged();
        }
    }

    public string SizeLabel
    {
        get
        {
            if (Kind is "Printers" or "InstalledApps")
                return "Export auto";

            if (!IsScanned)
                return "Non analysé";

            string baseText = $"{OptimizationService.FormatBytes(EstimatedBytes)} ({EstimatedFiles})";
            return SkippedCloudCount > 0 ? $"{baseText} • {SkippedCloudCount} cloud ignoré(s)" : baseText;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
}

public sealed class BackupManifestItem
{
    public string Id { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string FolderKey { get; set; } = string.Empty;
    public string BrowserName { get; set; } = string.Empty;
    public string BrowserSubProfile { get; set; } = string.Empty;
    public string RelativeBackupPath { get; set; } = string.Empty;
    public long FileCount { get; set; }
    public long TotalBytes { get; set; }
    public int SkippedCount { get; set; }
}

public sealed class ProfileBackupManifest
{
    public int SchemaVersion { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string SourceMachineName { get; set; } = Environment.MachineName;
    public string SourceUserName { get; set; } = string.Empty;
    public string SourceProfilePath { get; set; } = string.Empty;
    public List<BackupManifestItem> Items { get; set; } = new();
    public List<string> Notes { get; set; } = new();
}

public sealed class RestoreItemEntry : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public BackupManifestItem ManifestItem { get; init; } = new();
    public bool CanRestoreFiles => ManifestItem.Kind is "Folder" or "ChromiumBookmarks" or "FirefoxBookmarks";
    public string Title => ManifestItem.Title;
    public string Category => ManifestItem.Category;
    public string DetailsLine => CanRestoreFiles
        ? $"{OptimizationService.FormatBytes(ManifestItem.TotalBytes)}  •  {ManifestItem.FileCount} fichier(s)" +
          (ManifestItem.SkippedCount > 0 ? $"  •  {ManifestItem.SkippedCount} ignoré(s) à la sauvegarde" : string.Empty)
        : "Fichier de référence (à consulter dans la sauvegarde)";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
}

public sealed record BackupProgressInfo(
    string CurrentAction,
    long CopiedFiles,
    long CopiedBytes,
    long? TotalExpectedBytes,
    string CurrentRelativePath);

public sealed record BackupOperationResult(
    bool Succeeded,
    bool WasCancelled,
    string OutputFolder,
    long CopiedFiles,
    long CopiedBytes,
    int SkippedCount,
    int ErrorCount,
    List<string> Notes);

public sealed class ProfileBackupService
{
    public const string ManifestFileName = "nunute-profile-backup.json";
    private const string ProfileListKeyPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";
    private const string DownloadsFolderGuid = "{374DE290-123F-4565-9164-39C4925E467B}";

    private const FileAttributes CloudRecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes CloudRecallOnDataAccess = (FileAttributes)0x00400000;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static string GetCurrentUserSid()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public List<UserProfileTarget> GetAvailableProfiles()
    {
        var list = new List<UserProfileTarget>();
        string currentSid = GetCurrentUserSid();
        string currentPath = NormalizePath(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using RegistryKey? profileList = hklm.OpenSubKey(ProfileListKeyPath, writable: false);
            if (profileList is not null)
            {
                foreach (string subKeyName in profileList.GetSubKeyNames())
                {
                    if (subKeyName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (subKeyName is "S-1-5-18" or "S-1-5-19" or "S-1-5-20")
                        continue;

                    using RegistryKey? pk = profileList.OpenSubKey(subKeyName, writable: false);
                    string rawPath = pk?.GetValue("ProfileImagePath", string.Empty)?.ToString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(rawPath))
                        continue;

                    string expanded = NormalizePath(Environment.ExpandEnvironmentVariables(rawPath));
                    if (string.IsNullOrEmpty(expanded) || !Directory.Exists(expanded) || !seenPaths.Add(expanded))
                        continue;

                    bool isCurrent = (!string.IsNullOrEmpty(currentSid) && subKeyName.Equals(currentSid, StringComparison.OrdinalIgnoreCase))
                                     || expanded.Equals(currentPath, StringComparison.OrdinalIgnoreCase);

                    list.Add(new UserProfileTarget
                    {
                        Sid = subKeyName,
                        UserName = Path.GetFileName(expanded),
                        ProfilePath = expanded,
                        IsCurrentUser = isCurrent
                    });
                }
            }
        }
        catch
        {
            // Repli sur la session courante uniquement
        }

        if (!string.IsNullOrEmpty(currentPath) && Directory.Exists(currentPath) && seenPaths.Add(currentPath))
        {
            list.Add(new UserProfileTarget
            {
                Sid = currentSid,
                UserName = Path.GetFileName(currentPath),
                ProfilePath = currentPath,
                IsCurrentUser = true
            });
        }

        return list
            .OrderByDescending(p => p.IsCurrentUser)
            .ThenBy(p => p.UserName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<BackupItemEntry> DiscoverBackupItems(UserProfileTarget profile)
    {
        var items = new List<BackupItemEntry>();
        var addedFolderPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddFolder(string key, string title, string description, string path, bool defaultSelected)
        {
            string norm = NormalizePath(path);
            if (string.IsNullOrEmpty(norm) || !Directory.Exists(norm) || !addedFolderPaths.Add(norm))
                return;

            items.Add(new BackupItemEntry
            {
                Id = $"folder_{key}",
                Category = "Dossier",
                Kind = "Folder",
                Title = title,
                Description = $"{description} ({norm})",
                FolderKey = key,
                SourcePath = norm,
                RelativeBackupPath = Path.Combine("Folders", key),
                IsSelected = defaultSelected
            });
        }

        // 1. Dossiers utilisateur (prend en compte les redirections / OneDrive pour la session active)
        TryAddFolder("desktop", "Bureau", "Fichiers et raccourcis du bureau", ResolveSourceFolder(profile, "desktop"), true);
        TryAddFolder("documents", "Documents", "Documents personnels", ResolveSourceFolder(profile, "documents"), true);
        TryAddFolder("pictures", "Images", "Photos et captures d'écran", ResolveSourceFolder(profile, "pictures"), true);
        TryAddFolder("downloads", "Téléchargements", "Fichiers téléchargés", ResolveSourceFolder(profile, "downloads"), false);
        TryAddFolder("music", "Musique", "Bibliothèque audio", ResolveSourceFolder(profile, "music"), false);
        TryAddFolder("videos", "Vidéos", "Bibliothèque vidéo", ResolveSourceFolder(profile, "videos"), false);
        TryAddFolder("favorites", "Favoris Windows / IE", "Dossier Favorites", ResolveSourceFolder(profile, "favorites"), true);
        TryAddFolder("links", "Liens rapides", "Dossier Links de l'Explorateur", ResolveSourceFolder(profile, "links"), false);

        // 2. Favoris navigateurs Chromium (Chrome, Edge, Brave)
        DiscoverChromiumBookmarks(profile.ProfilePath, "Chrome", @"AppData\Local\Google\Chrome\User Data", items);
        DiscoverChromiumBookmarks(profile.ProfilePath, "Edge", @"AppData\Local\Microsoft\Edge\User Data", items);
        DiscoverChromiumBookmarks(profile.ProfilePath, "Brave", @"AppData\Local\BraveSoftware\Brave-Browser\User Data", items);

        // 3. Favoris Mozilla Firefox (places.sqlite + dernier jsonlz4 de bookmarkbackups)
        DiscoverFirefoxBookmarks(profile.ProfilePath, items);

        // 4. Exports système de référence
        items.Add(new BackupItemEntry
        {
            Id = "meta_printers",
            Category = "Inventaire",
            Kind = "Printers",
            Title = "Liste des imprimantes (ports IP, pilotes)",
            Description = "Exporte System\\printers.json et printers.txt pour reconfigurer facilement le nouveau poste.",
            RelativeBackupPath = Path.Combine("System", "printers.json"),
            IsSelected = true
        });

        items.Add(new BackupItemEntry
        {
            Id = "meta_installed_apps",
            Category = "Inventaire",
            Kind = "InstalledApps",
            Title = "Inventaire des logiciels installés (CSV)",
            Description = "Exporte System\\installed-apps.csv depuis les clés Uninstall Windows (64/32 bits).",
            RelativeBackupPath = Path.Combine("System", "installed-apps.csv"),
            IsSelected = true
        });

        return items;
    }

    public Task ScanItemSizesAsync(IEnumerable<BackupItemEntry> items, bool skipCloudPlaceholders, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            foreach (BackupItemEntry item in items)
            {
                ct.ThrowIfCancellationRequested();

                if (item.Kind is "Printers" or "InstalledApps")
                {
                    item.IsScanned = true;
                    continue;
                }

                long bytes = 0;
                long files = 0;
                int skippedCloud = 0;

                if (item.Kind == "Folder")
                {
                    foreach (string f in EnumerateRegularFiles(item.SourcePath, skipCloudPlaceholders, ref skippedCloud, ct))
                    {
                        try
                        {
                            bytes += new FileInfo(f).Length;
                            files++;
                        }
                        catch { }
                    }
                }
                else if (item.Kind == "ChromiumBookmarks")
                {
                    foreach (string candidate in GetChromiumBookmarkFiles(item.SourcePath))
                    {
                        try
                        {
                            bytes += new FileInfo(candidate).Length;
                            files++;
                        }
                        catch { }
                    }
                }
                else if (item.Kind == "FirefoxBookmarks")
                {
                    foreach (string candidate in GetFirefoxBookmarkFiles(item.SourcePath))
                    {
                        try
                        {
                            bytes += new FileInfo(candidate).Length;
                            files++;
                        }
                        catch { }
                    }
                }

                item.EstimatedBytes = bytes;
                item.EstimatedFiles = files;
                item.SkippedCloudCount = skippedCloud;
                item.IsScanned = true;
            }
        }, ct);
    }

    public static long? GetDestinationFreeBytes(string destinationPath)
    {
        try
        {
            string? root = Path.GetPathRoot(Path.GetFullPath(destinationPath));
            if (string.IsNullOrEmpty(root))
                return null;

            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : null;
        }
        catch
        {
            return null;
        }
    }

    public static List<string> GetRunningBrowsers()
    {
        var names = new (string Proc, string Label)[]
        {
            ("chrome", "Google Chrome"),
            ("msedge", "Microsoft Edge"),
            ("brave", "Brave"),
            ("firefox", "Mozilla Firefox")
        };

        var running = new List<string>();
        foreach (var (procName, label) in names)
        {
            Process[] procs = Process.GetProcessesByName(procName);
            if (procs.Length > 0)
                running.Add(label);

            foreach (Process p in procs)
                p.Dispose();
        }

        return running;
    }

    public Task<BackupOperationResult> RunBackupAsync(
        UserProfileTarget profile,
        IReadOnlyList<BackupItemEntry> selectedItems,
        string destinationRoot,
        bool skipCloudPlaceholders,
        IProgress<BackupProgressInfo>? progress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            string safeUser = SanitizeFileName(profile.UserName);
            string backupDir = Path.Combine(
                Path.GetFullPath(destinationRoot),
                $"NunuteBackup_{safeUser}_{DateTime.Now:yyyyMMdd_HHmmss}");

            Directory.CreateDirectory(backupDir);

            long? expectedBytes = selectedItems.All(i => i.IsScanned)
                ? selectedItems.Where(i => i.Kind is not ("Printers" or "InstalledApps")).Sum(i => i.EstimatedBytes)
                : null;

            long copiedFiles = 0;
            long copiedBytes = 0;
            int skippedCount = 0;
            int errorCount = 0;
            var notes = new List<string>();
            var reportLines = new List<string>
            {
                $"Rapport de sauvegarde profil Nunute — {DateTime.Now:dd/MM/yyyy HH:mm:ss}",
                $"Machine source : {Environment.MachineName}",
                $"Profil source  : {profile.UserName} ({profile.ProfilePath})",
                $"Destination    : {backupDir}",
                string.Empty
            };

            var manifest = new ProfileBackupManifest
            {
                CreatedAt = DateTime.Now,
                SourceMachineName = Environment.MachineName,
                SourceUserName = profile.UserName,
                SourceProfilePath = profile.ProfilePath
            };

            long lastReportTick = 0;
            void ReportThrottled(string action, string relPath, bool force = false)
            {
                long now = Environment.TickCount64;
                if (!force && now - lastReportTick < 80)
                    return;

                lastReportTick = now;
                progress?.Report(new BackupProgressInfo(action, copiedFiles, copiedBytes, expectedBytes, relPath));
            }

            bool wasCancelled = false;
            try
            {
                foreach (BackupItemEntry item in selectedItems)
                {
                    ct.ThrowIfCancellationRequested();

                    long itemFiles = 0;
                    long itemBytes = 0;
                    int itemSkipped = 0;

                    if (item.Kind == "Folder")
                    {
                        string destFolder = Path.Combine(backupDir, item.RelativeBackupPath);
                        Directory.CreateDirectory(destFolder);
                        ReportThrottled($"Sauvegarde : {item.Title}", item.SourcePath, force: true);

                        int cloudSkipped = 0;
                        foreach (string srcFile in EnumerateRegularFiles(item.SourcePath, skipCloudPlaceholders, ref cloudSkipped, ct))
                        {
                            ct.ThrowIfCancellationRequested();
                            string rel = Path.GetRelativePath(item.SourcePath, srcFile);
                            string dstFile = Path.Combine(destFolder, rel);

                            try
                            {
                                long written = CopySingleFile(srcFile, dstFile, RestoreConflictMode.OverwriteAll, createBakBeforeOverwrite: false, ct);
                                itemFiles++;
                                itemBytes += written;
                                copiedFiles++;
                                copiedBytes += written;
                                ReportThrottled($"Sauvegarde : {item.Title}", rel);
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                itemSkipped++;
                                errorCount++;
                                reportLines.Add($"[Échec] {item.Title}\\{rel} : {ex.Message}");
                            }
                        }

                        if (cloudSkipped > 0)
                        {
                            itemSkipped += cloudSkipped;
                            skippedCount += cloudSkipped;
                            string note = $"{item.Title} : {cloudSkipped} fichier(s) cloud OneDrive non téléchargé(s) ignoré(s).";
                            notes.Add(note);
                            reportLines.Add($"[Cloud] {note}");
                        }
                    }
                    else if (item.Kind is "ChromiumBookmarks" or "FirefoxBookmarks")
                    {
                        string destFolder = Path.Combine(backupDir, item.RelativeBackupPath);
                        Directory.CreateDirectory(destFolder);
                        ReportThrottled($"Sauvegarde : {item.Title}", item.BrowserName, force: true);

                        List<string> srcFiles = item.Kind == "ChromiumBookmarks"
                            ? GetChromiumBookmarkFiles(item.SourcePath)
                            : GetFirefoxBookmarkFiles(item.SourcePath);

                        foreach (string srcFile in srcFiles)
                        {
                            ct.ThrowIfCancellationRequested();
                            string rel = Path.GetRelativePath(item.SourcePath, srcFile);
                            string dstFile = Path.Combine(destFolder, rel);
                            try
                            {
                                long written = CopySingleFile(srcFile, dstFile, RestoreConflictMode.OverwriteAll, createBakBeforeOverwrite: false, ct);
                                itemFiles++;
                                itemBytes += written;
                                copiedFiles++;
                                copiedBytes += written;
                                ReportThrottled($"Sauvegarde : {item.Title}", rel);
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                itemSkipped++;
                                errorCount++;
                                reportLines.Add($"[Échec] {item.Title}\\{rel} : {ex.Message}");
                            }
                        }
                    }
                    else if (item.Kind == "Printers")
                    {
                        ReportThrottled("Export des imprimantes...", "System\\printers.json", force: true);
                        string sysDir = Path.Combine(backupDir, "System");
                        Directory.CreateDirectory(sysDir);
                        int pCount = ExportPrintersMetadata(sysDir);
                        itemFiles = 2;
                        copiedFiles += 2;
                        notes.Add($"{pCount} imprimante(s) exportée(s) dans System\\printers.txt / printers.json.");
                    }
                    else if (item.Kind == "InstalledApps")
                    {
                        ReportThrottled("Inventaire des logiciels installés...", "System\\installed-apps.csv", force: true);
                        string sysDir = Path.Combine(backupDir, "System");
                        Directory.CreateDirectory(sysDir);
                        int aCount = ExportInstalledAppsMetadata(sysDir, profile.IsCurrentUser);
                        itemFiles = 1;
                        copiedFiles += 1;
                        notes.Add($"{aCount} logiciel(s) listé(s) dans System\\installed-apps.csv.");
                    }

                    manifest.Items.Add(new BackupManifestItem
                    {
                        Id = item.Id,
                        Category = item.Category,
                        Kind = item.Kind,
                        Title = item.Title,
                        FolderKey = item.FolderKey,
                        BrowserName = item.BrowserName,
                        BrowserSubProfile = item.BrowserSubProfile,
                        RelativeBackupPath = item.RelativeBackupPath,
                        FileCount = itemFiles,
                        TotalBytes = itemBytes,
                        SkippedCount = itemSkipped
                    });
                }

                manifest.Notes = notes;
                File.WriteAllText(
                    Path.Combine(backupDir, ManifestFileName),
                    JsonSerializer.Serialize(manifest, JsonOptions),
                    Encoding.UTF8);

                reportLines.Add(string.Empty);
                reportLines.Add($"Total copié : {copiedFiles} fichier(s) ({OptimizationService.FormatBytes(copiedBytes)}), {skippedCount} ignoré(s), {errorCount} erreur(s).");
                File.WriteAllText(Path.Combine(backupDir, "backup-report.txt"), string.Join(Environment.NewLine, reportLines), Encoding.UTF8);

                App.Logs.Info($"[Migration Profil] Sauvegarde terminée : {backupDir} ({copiedFiles} fich., {OptimizationService.FormatBytes(copiedBytes)}).");
            }
            catch (OperationCanceledException)
            {
                wasCancelled = true;
                reportLines.Add("[Annulé] Sauvegarde interrompue par l'utilisateur.");
                try
                {
                    File.WriteAllText(Path.Combine(backupDir, "backup-report.txt"), string.Join(Environment.NewLine, reportLines), Encoding.UTF8);
                }
                catch { }
            }

            return new BackupOperationResult(!wasCancelled, wasCancelled, backupDir, copiedFiles, copiedBytes, skippedCount, errorCount, notes);
        }, ct);
    }

    public static ProfileBackupManifest LoadManifest(string backupFolderPath)
    {
        string normalized = Path.GetFullPath(backupFolderPath.Trim().Trim('"'));
        string manifestPath = Path.Combine(normalized, ManifestFileName);
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException($"Fichier {ManifestFileName} introuvable dans : {normalized}");

        string json = File.ReadAllText(manifestPath, Encoding.UTF8);
        return JsonSerializer.Deserialize<ProfileBackupManifest>(json)
               ?? throw new InvalidDataException("Le manifeste de sauvegarde est vide ou invalide.");
    }

    public Task<BackupOperationResult> RunRestoreAsync(
        string backupFolderPath,
        ProfileBackupManifest manifest,
        IReadOnlyList<BackupManifestItem> selectedItems,
        UserProfileTarget targetProfile,
        RestoreConflictMode conflictMode,
        IProgress<BackupProgressInfo>? progress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            string normalizedRoot = Path.GetFullPath(backupFolderPath.Trim().Trim('"'));
            string rootWithSep = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
                ? normalizedRoot
                : normalizedRoot + Path.DirectorySeparatorChar;

            long expectedBytes = selectedItems.Sum(i => i.TotalBytes);
            long copiedFiles = 0;
            long copiedBytes = 0;
            int skippedCount = 0;
            int errorCount = 0;
            var notes = new List<string>();
            bool wasCancelled = false;

            long lastReportTick = 0;
            void ReportThrottled(string action, string relPath, bool force = false)
            {
                long now = Environment.TickCount64;
                if (!force && now - lastReportTick < 80)
                    return;

                lastReportTick = now;
                progress?.Report(new BackupProgressInfo(action, copiedFiles, copiedBytes, expectedBytes > 0 ? expectedBytes : null, relPath));
            }

            try
            {
                foreach (BackupManifestItem item in selectedItems)
                {
                    ct.ThrowIfCancellationRequested();

                    if (item.Kind is "Printers" or "InstalledApps")
                        continue;

                    string sourceDir = Path.GetFullPath(Path.Combine(normalizedRoot, item.RelativeBackupPath));
                    if (!sourceDir.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(sourceDir))
                    {
                        notes.Add($"Source introuvable ou ignorée pour : {item.Title}");
                        continue;
                    }

                    string? targetDir = ResolveRestoreDestination(item, targetProfile, out string? resolveNote);
                    if (string.IsNullOrEmpty(targetDir))
                    {
                        notes.Add(resolveNote ?? $"Impossible de déterminer la destination pour : {item.Title}");
                        continue;
                    }
                    if (!string.IsNullOrEmpty(resolveNote))
                        notes.Add(resolveNote);

                    Directory.CreateDirectory(targetDir);
                    ReportThrottled($"Restauration : {item.Title}", targetDir, force: true);

                    bool isBrowser = item.Kind is "ChromiumBookmarks" or "FirefoxBookmarks";
                    int dummyCloud = 0;

                    foreach (string srcFile in EnumerateRegularFiles(sourceDir, skipCloudPlaceholders: false, ref dummyCloud, ct))
                    {
                        ct.ThrowIfCancellationRequested();
                        string rel = Path.GetRelativePath(sourceDir, srcFile);
                        string dstFile = Path.Combine(targetDir, rel);

                        try
                        {
                            if (ShouldSkipByConflictPolicy(srcFile, dstFile, conflictMode))
                            {
                                skippedCount++;
                                continue;
                            }

                            long written = CopySingleFile(srcFile, dstFile, conflictMode, createBakBeforeOverwrite: isBrowser, ct);
                            copiedFiles++;
                            copiedBytes += written;
                            ReportThrottled($"Restauration : {item.Title}", rel);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            errorCount++;
                            notes.Add($"[Échec] {item.Title}\\{rel} : {ex.Message}");
                        }
                    }
                }

                App.Logs.Info($"[Migration Profil] Restauration terminée vers {targetProfile.ProfilePath} ({copiedFiles} fich., {OptimizationService.FormatBytes(copiedBytes)}, {skippedCount} ignoré(s)).");
            }
            catch (OperationCanceledException)
            {
                wasCancelled = true;
            }

            return new BackupOperationResult(!wasCancelled, wasCancelled, targetProfile.ProfilePath, copiedFiles, copiedBytes, skippedCount, errorCount, notes);
        }, ct);
    }

    #region Helpers dossiers & navigateurs

    private static string ResolveSourceFolder(UserProfileTarget profile, string folderKey)
    {
        if (profile.IsCurrentUser)
        {
            return folderKey switch
            {
                "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
                "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
                "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                "favorites" => Environment.GetFolderPath(Environment.SpecialFolder.Favorites),
                "downloads" => ResolveCurrentUserDownloads(profile.ProfilePath),
                "links" => Path.Combine(profile.ProfilePath, "Links"),
                _ => string.Empty
            };
        }

        string sub = folderKey switch
        {
            "desktop" => "Desktop",
            "documents" => "Documents",
            "pictures" => "Pictures",
            "music" => "Music",
            "videos" => "Videos",
            "favorites" => "Favorites",
            "downloads" => "Downloads",
            "links" => "Links",
            _ => string.Empty
        };

        return string.IsNullOrEmpty(sub) ? string.Empty : Path.Combine(profile.ProfilePath, sub);
    }

    private static string ResolveCurrentUserDownloads(string profilePath)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders", writable: false);
            string? val = key?.GetValue(DownloadsFolderGuid, null)?.ToString();
            if (!string.IsNullOrWhiteSpace(val))
                return Environment.ExpandEnvironmentVariables(val);
        }
        catch { }

        return Path.Combine(profilePath, "Downloads");
    }

    private static string? ResolveRestoreDestination(BackupManifestItem item, UserProfileTarget target, out string? note)
    {
        note = null;

        if (item.Kind == "Folder")
        {
            string dest = ResolveSourceFolder(target, item.FolderKey);
            return string.IsNullOrWhiteSpace(dest)
                ? Path.Combine(target.ProfilePath, item.FolderKey)
                : dest;
        }

        if (item.Kind == "ChromiumBookmarks")
        {
            string userDataRel = item.BrowserName switch
            {
                "Chrome" => @"AppData\Local\Google\Chrome\User Data",
                "Edge" => @"AppData\Local\Microsoft\Edge\User Data",
                "Brave" => @"AppData\Local\BraveSoftware\Brave-Browser\User Data",
                _ => string.Empty
            };
            if (string.IsNullOrEmpty(userDataRel))
                return null;

            string sub = string.IsNullOrWhiteSpace(item.BrowserSubProfile) ? "Default" : item.BrowserSubProfile;
            return Path.Combine(target.ProfilePath, userDataRel, sub);
        }

        if (item.Kind == "FirefoxBookmarks")
        {
            string ffRoot = Path.Combine(target.ProfilePath, @"AppData\Roaming\Mozilla\Firefox");
            string? defaultProfile = FindDefaultFirefoxProfileDir(ffRoot);
            if (!string.IsNullOrEmpty(defaultProfile))
                return defaultProfile;

            string fallback = Path.Combine(target.ProfilePath, "Desktop", $"Nunute_Firefox_Restored_{SanitizeFileName(item.BrowserSubProfile)}");
            note = $"Aucun profil Firefox actif trouvé : favoris Firefox déposés dans {fallback}.";
            return fallback;
        }

        return null;
    }

    private static void DiscoverChromiumBookmarks(string profilePath, string browserName, string userDataRel, List<BackupItemEntry> items)
    {
        string userDataPath = Path.Combine(profilePath, userDataRel);
        if (!Directory.Exists(userDataPath))
            return;

        try
        {
            foreach (string subDir in Directory.GetDirectories(userDataPath))
            {
                string subName = Path.GetFileName(subDir);
                if (!subName.Equals("Default", StringComparison.OrdinalIgnoreCase) &&
                    !subName.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!File.Exists(Path.Combine(subDir, "Bookmarks")) &&
                    !File.Exists(Path.Combine(subDir, "Bookmarks.bak")))
                    continue;

                items.Add(new BackupItemEntry
                {
                    Id = $"browser_{browserName.ToLowerInvariant()}_{SanitizeFileName(subName).ToLowerInvariant()}",
                    Category = "Navigateur",
                    Kind = "ChromiumBookmarks",
                    Title = $"Favoris {browserName} ({subName})",
                    Description = $"Fichier Bookmarks du profil {subName}.",
                    BrowserName = browserName,
                    BrowserSubProfile = subName,
                    SourcePath = subDir,
                    RelativeBackupPath = Path.Combine("Browsers", browserName, subName),
                    IsSelected = true
                });
            }
        }
        catch { }
    }

    private static List<string> GetChromiumBookmarkFiles(string profileDir)
    {
        var files = new List<string>();
        foreach (string name in new[] { "Bookmarks", "Bookmarks.bak" })
        {
            string full = Path.Combine(profileDir, name);
            if (File.Exists(full))
                files.Add(full);
        }
        return files;
    }

    private static void DiscoverFirefoxBookmarks(string profilePath, List<BackupItemEntry> items)
    {
        string profilesDir = Path.Combine(profilePath, @"AppData\Roaming\Mozilla\Firefox\Profiles");
        if (!Directory.Exists(profilesDir))
            return;

        try
        {
            foreach (string subDir in Directory.GetDirectories(profilesDir))
            {
                if (GetFirefoxBookmarkFiles(subDir).Count == 0)
                    continue;

                string subName = Path.GetFileName(subDir);
                items.Add(new BackupItemEntry
                {
                    Id = $"browser_firefox_{SanitizeFileName(subName).ToLowerInvariant()}",
                    Category = "Navigateur",
                    Kind = "FirefoxBookmarks",
                    Title = $"Favoris Firefox ({subName})",
                    Description = "places.sqlite (favoris/historique) et dernière sauvegarde bookmarkbackups.",
                    BrowserName = "Firefox",
                    BrowserSubProfile = subName,
                    SourcePath = subDir,
                    RelativeBackupPath = Path.Combine("Browsers", "Firefox", subName),
                    IsSelected = true
                });
            }
        }
        catch { }
    }

    private static List<string> GetFirefoxBookmarkFiles(string profileDir)
    {
        var files = new List<string>();
        string places = Path.Combine(profileDir, "places.sqlite");
        if (File.Exists(places))
            files.Add(places);

        string backupsDir = Path.Combine(profileDir, "bookmarkbackups");
        if (Directory.Exists(backupsDir))
        {
            try
            {
                string? newest = Directory.GetFiles(backupsDir, "*.jsonlz4")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (!string.IsNullOrEmpty(newest))
                    files.Add(newest);
            }
            catch { }
        }

        return files;
    }

    private static string? FindDefaultFirefoxProfileDir(string firefoxRoot)
    {
        string iniPath = Path.Combine(firefoxRoot, "profiles.ini");
        if (File.Exists(iniPath))
        {
            try
            {
                string[] lines = File.ReadAllLines(iniPath);
                string currentSection = string.Empty;
                string? installDefault = null;
                string? profilePath = null;
                bool isRelative = true;
                bool isDefault = false;
                string? markedDefaultPath = null;

                foreach (string rawLine in lines)
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith('[') && line.EndsWith(']'))
                    {
                        if (isDefault && !string.IsNullOrEmpty(profilePath))
                        {
                            string candidate = isRelative
                                ? Path.Combine(firefoxRoot, profilePath.Replace('/', Path.DirectorySeparatorChar))
                                : profilePath;
                            if (Directory.Exists(candidate))
                                markedDefaultPath ??= candidate;
                        }

                        currentSection = line[1..^1];
                        profilePath = null;
                        isRelative = true;
                        isDefault = false;
                        continue;
                    }

                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line[..eq].Trim();
                    string val = line[(eq + 1)..].Trim();

                    if (currentSection.StartsWith("Install", StringComparison.OrdinalIgnoreCase) &&
                        key.Equals("Default", StringComparison.OrdinalIgnoreCase))
                    {
                        string candidate = Path.Combine(firefoxRoot, val.Replace('/', Path.DirectorySeparatorChar));
                        if (Directory.Exists(candidate))
                            installDefault ??= candidate;
                    }
                    else if (currentSection.StartsWith("Profile", StringComparison.OrdinalIgnoreCase))
                    {
                        if (key.Equals("Path", StringComparison.OrdinalIgnoreCase)) profilePath = val;
                        else if (key.Equals("IsRelative", StringComparison.OrdinalIgnoreCase)) isRelative = val == "1";
                        else if (key.Equals("Default", StringComparison.OrdinalIgnoreCase)) isDefault = val == "1";
                    }
                }

                if (isDefault && !string.IsNullOrEmpty(profilePath))
                {
                    string candidate = isRelative
                        ? Path.Combine(firefoxRoot, profilePath.Replace('/', Path.DirectorySeparatorChar))
                        : profilePath;
                    if (Directory.Exists(candidate))
                        markedDefaultPath ??= candidate;
                }

                if (!string.IsNullOrEmpty(installDefault)) return installDefault;
                if (!string.IsNullOrEmpty(markedDefaultPath)) return markedDefaultPath;
            }
            catch { }
        }

        string profilesDir = Path.Combine(firefoxRoot, "Profiles");
        if (Directory.Exists(profilesDir))
        {
            string[] dirs = Directory.GetDirectories(profilesDir);
            return dirs.FirstOrDefault(d => d.Contains("default-release", StringComparison.OrdinalIgnoreCase))
                   ?? dirs.FirstOrDefault();
        }

        return null;
    }

    #endregion

    #region Helpers inventaire (Imprimantes & Logiciels)

    private static int ExportPrintersMetadata(string systemDir)
    {
        var tcpPorts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var portSearcher = new ManagementObjectSearcher(@"root\CIMV2", "SELECT Name, HostAddress FROM Win32_TCPIPPrinterPort");
            foreach (ManagementObject p in portSearcher.Get())
            {
                using (p)
                {
                    string n = p["Name"]?.ToString() ?? string.Empty;
                    string h = p["HostAddress"]?.ToString() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(n) && !string.IsNullOrWhiteSpace(h))
                        tcpPorts[n] = h;
                }
            }
        }
        catch { }

        var printers = new List<object>();
        var textLines = new List<string>
        {
            $"Imprimantes installées sur {Environment.MachineName} ({DateTime.Now:dd/MM/yyyy HH:mm})",
            new string('-', 70)
        };

        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\CIMV2",
                "SELECT Name, DriverName, PortName, Default, Shared, ShareName, Network FROM Win32_Printer");

            foreach (ManagementObject p in searcher.Get())
            {
                using (p)
                {
                    string name = p["Name"]?.ToString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    string driver = p["DriverName"]?.ToString() ?? string.Empty;
                    string port = p["PortName"]?.ToString() ?? string.Empty;
                    bool isDefault = p["Default"] is true;
                    bool isShared = p["Shared"] is true;
                    string shareName = p["ShareName"]?.ToString() ?? string.Empty;
                    bool isNet = p["Network"] is true;
                    tcpPorts.TryGetValue(port, out string? ip);

                    printers.Add(new
                    {
                        Name = name,
                        DriverName = driver,
                        PortName = port,
                        PortIp = ip ?? string.Empty,
                        IsDefault = isDefault,
                        IsShared = isShared,
                        ShareName = shareName,
                        IsNetwork = isNet
                    });

                    textLines.Add($"• {name}{(isDefault ? " [PAR DÉFAUT]" : string.Empty)}");
                    textLines.Add($"  Pilote : {driver}");
                    textLines.Add($"  Port   : {port}{(!string.IsNullOrEmpty(ip) ? $" ({ip})" : string.Empty)}");
                    if (isShared)
                        textLines.Add($"  Partage : {shareName}");
                    textLines.Add(string.Empty);
                }
            }
        }
        catch (Exception ex)
        {
            textLines.Add($"Erreur de lecture WMI : {ex.Message}");
        }

        File.WriteAllText(Path.Combine(systemDir, "printers.json"), JsonSerializer.Serialize(printers, JsonOptions), Encoding.UTF8);
        File.WriteAllText(Path.Combine(systemDir, "printers.txt"), string.Join(Environment.NewLine, textLines), new UTF8Encoding(true));
        return printers.Count;
    }

    private static int ExportInstalledAppsMetadata(string systemDir, bool includeCurrentUser)
    {
        const string uninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var apps = new List<(string Name, string Version, string Publisher, string Scope)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ReadRoot(RegistryHive hive, RegistryView view, string scope)
        {
            try
            {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view);
                using RegistryKey? root = baseKey.OpenSubKey(uninstallPath, writable: false);
                if (root is null) return;

                foreach (string sub in root.GetSubKeyNames())
                {
                    using RegistryKey? appKey = root.OpenSubKey(sub, writable: false);
                    if (appKey is null) continue;

                    if (appKey.GetValue("SystemComponent") is int sc && sc == 1)
                        continue;

                    string name = appKey.GetValue("DisplayName")?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    string version = appKey.GetValue("DisplayVersion")?.ToString()?.Trim() ?? string.Empty;
                    string publisher = appKey.GetValue("Publisher")?.ToString()?.Trim() ?? string.Empty;
                    string dedupKey = $"{name}|{version}";
                    if (!seen.Add(dedupKey))
                        continue;

                    apps.Add((name, version, publisher, scope));
                }
            }
            catch { }
        }

        ReadRoot(RegistryHive.LocalMachine, RegistryView.Registry64, "Machine (64)");
        ReadRoot(RegistryHive.LocalMachine, RegistryView.Registry32, "Machine (32)");
        if (includeCurrentUser)
            ReadRoot(RegistryHive.CurrentUser, RegistryView.Registry64, "Utilisateur");

        var sb = new StringBuilder();
        sb.AppendLine("Nom;Version;Editeur;Portee");
        foreach (var a in apps.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine(string.Join(';', CsvEscape(a.Name), CsvEscape(a.Version), CsvEscape(a.Publisher), CsvEscape(a.Scope)));
        }

        File.WriteAllText(Path.Combine(systemDir, "installed-apps.csv"), sb.ToString(), new UTF8Encoding(true));
        return apps.Count;
    }

    #endregion

    #region Helpers E/S & copie sécurisée

    private static IEnumerable<string> EnumerateRegularFiles(
        string rootDir,
        bool skipCloudPlaceholders,
        ref int skippedCloudCount,
        CancellationToken ct)
    {
        var result = new List<string>();
        var stack = new Stack<string>();
        stack.Push(rootDir);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string current = stack.Pop();

            string[] files;
            try
            {
                files = Directory.GetFiles(current);
            }
            catch
            {
                continue;
            }

            foreach (string file in files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    FileAttributes attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                        continue;

                    if (skipCloudPlaceholders && IsCloudPlaceholder(attrs))
                    {
                        skippedCloudCount++;
                        continue;
                    }

                    result.Add(file);
                }
                catch
                {
                    // Fichier inaccessible ou supprimé
                }
            }

            string[] dirs;
            try
            {
                dirs = Directory.GetDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (string sub in dirs)
            {
                try
                {
                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                        continue;

                    stack.Push(sub);
                }
                catch { }
            }
        }

        return result;
    }

    private static bool IsCloudPlaceholder(FileAttributes attrs) =>
        (attrs & FileAttributes.Offline) != 0 ||
        (attrs & CloudRecallOnOpen) != 0 ||
        (attrs & CloudRecallOnDataAccess) != 0;

    private static bool ShouldSkipByConflictPolicy(string srcFile, string dstFile, RestoreConflictMode mode)
    {
        if (!File.Exists(dstFile))
            return false;

        return mode switch
        {
            RestoreConflictMode.SkipExisting => true,
            RestoreConflictMode.OverwriteIfNewer => File.GetLastWriteTimeUtc(srcFile) <= File.GetLastWriteTimeUtc(dstFile),
            _ => false
        };
    }

    private static long CopySingleFile(
        string srcFile,
        string dstFile,
        RestoreConflictMode conflictMode,
        bool createBakBeforeOverwrite,
        CancellationToken ct)
    {
        string? parentDir = Path.GetDirectoryName(dstFile);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        if (File.Exists(dstFile))
        {
            if (createBakBeforeOverwrite)
            {
                string bakPath = dstFile + ".before-nunute.bak";
                if (!File.Exists(bakPath))
                {
                    try { File.Copy(dstFile, bakPath, overwrite: false); } catch { }
                }
            }

            try
            {
                FileAttributes dstAttrs = File.GetAttributes(dstFile);
                if ((dstAttrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(dstFile, dstAttrs & ~FileAttributes.ReadOnly);
            }
            catch { }
        }

        long totalWritten = 0;
        byte[] buffer = new byte[81920];
        DateTime srcMtimeUtc = File.GetLastWriteTimeUtc(srcFile);

        using (var srcStream = new FileStream(srcFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920))
        using (var dstStream = new FileStream(dstFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920))
        {
            int read;
            while ((read = srcStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                dstStream.Write(buffer, 0, read);
                totalWritten += read;
            }
        }

        try
        {
            File.SetLastWriteTimeUtc(dstFile, srcMtimeUtc);
        }
        catch { }

        return totalWritten;
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch
        {
            return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(invalid.Contains(c) ? '_' : c);
        return sb.Length > 0 ? sb.ToString() : "profil";
    }

    private static string CsvEscape(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.IndexOfAny([';', '"', '\r', '\n']) >= 0
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
    }

    #endregion
}