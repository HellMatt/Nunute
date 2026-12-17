using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Nunute.Services;

public enum WindowsOldSizeState
{
    NotScanned,
    Scanning,
    Scanned,
    Cancelled,
    Error
}

public sealed record WindowsOldProgressInfo(
    string Phase,
    long ProcessedFiles,
    long ProcessedBytes,
    string CurrentPath);

public sealed record WindowsOldDeleteResult(
    bool Succeeded,
    bool WasCancelled,
    bool StillExists,
    long DeletedFiles,
    long FreedBytes,
    int ErrorCount,
    string Message,
    List<string> SampleErrors);

public sealed class WindowsOldItem : INotifyPropertyChanged
{
    private WindowsOldSizeState _sizeState = WindowsOldSizeState.NotScanned;
    private long _sizeBytes;
    private long _fileCount;
    private int _inaccessibleDirs;
    private string _statusNote = string.Empty;

    public string DriveRoot { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public DateTime CreatedAtLocal { get; init; }
    public int AgeDays { get; init; }
    public string DetectedWindowsVersion { get; init; } = string.Empty;
    public bool HasUsersFolder { get; init; }
    public List<string> UserSubFolders { get; init; } = new();
    public bool IsWithinDefaultRollbackWindow => AgeDays <= 10;

    public string Title => $"Ancienne installation — {FullPath}";

    public string CreatedAndAgeText =>
        $"Créé le {CreatedAtLocal:dd/MM/yyyy HH:mm} (il y a {AgeDays} jour(s))";

    public string VersionLine => string.IsNullOrWhiteSpace(DetectedWindowsVersion)
        ? "Version précédente : non lisible (droits restreints ou fichier absent)"
        : $"Version précédente détectée : {DetectedWindowsVersion}";

    public string UsersWarningLine => HasUsersFolder
        ? UserSubFolders.Count > 0
            ? $"Dossier Users présent ({string.Join(", ", UserSubFolders.Take(6))}{(UserSubFolders.Count > 6 ? "…" : string.Empty)}) — vérifiez qu'aucun fichier personnel ne reste dedans."
            : "Dossier Users présent — vérifiez qu'il ne contient aucun fichier personnel oublié."
        : string.Empty;

    public string RollbackBadgeText => IsWithinDefaultRollbackWindow
        ? "Rétrogradation possible"
        : "Probablement expiré";

    public string RollbackBadgeColorHex => IsWithinDefaultRollbackWindow ? "#F59E0B" : "#0284C7";

    public WindowsOldSizeState SizeState
    {
        get => _sizeState;
        set
        {
            if (_sizeState == value) return;
            _sizeState = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeDisplayText));
        }
    }

    public long SizeBytes
    {
        get => _sizeBytes;
        set
        {
            if (_sizeBytes == value) return;
            _sizeBytes = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeDisplayText));
        }
    }

    public long FileCount
    {
        get => _fileCount;
        set
        {
            if (_fileCount == value) return;
            _fileCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeDisplayText));
        }
    }

    public int InaccessibleDirs
    {
        get => _inaccessibleDirs;
        set
        {
            if (_inaccessibleDirs == value) return;
            _inaccessibleDirs = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SizeDisplayText));
        }
    }

    public string StatusNote
    {
        get => _statusNote;
        set
        {
            if (_statusNote == value) return;
            _statusNote = value;
            OnPropertyChanged();
        }
    }

    public string SizeDisplayText => SizeState switch
    {
        WindowsOldSizeState.NotScanned => "Taille non calculée",
        WindowsOldSizeState.Scanning => $"Calcul… {OptimizationService.FormatBytes(SizeBytes)} ({FileCount:N0} fich.)",
        WindowsOldSizeState.Cancelled => $"Interrompu (~{OptimizationService.FormatBytes(SizeBytes)})",
        WindowsOldSizeState.Error => "Erreur de lecture",
        _ => InaccessibleDirs > 0
            ? $"~{OptimizationService.FormatBytes(SizeBytes)} ({FileCount:N0} fich. • {InaccessibleDirs} dossier(s) inaccessible(s))"
            : $"{OptimizationService.FormatBytes(SizeBytes)} ({FileCount:N0} fich.)"
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
}

public sealed class WindowsOldService
{
    private const string VolumeCachesKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches";
    private const string PreviousInstallationsSubKey = "Previous Installations";
    private const int MaxLoggedErrors = 12;

    private static readonly HashSet<string> StandardUserFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Public", "Default", "Default User", "All Users"
    };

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

    public Task<List<WindowsOldItem>> DetectInstallationsAsync(CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var found = new List<WindowsOldItem>();

            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                ct.ThrowIfCancellationRequested();
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                    continue;

                string candidate = Path.Combine(drive.RootDirectory.FullName, "Windows.old");
                if (!Directory.Exists(candidate))
                    continue;

                try
                {
                    FileAttributes attrs = File.GetAttributes(candidate);
                    if ((attrs & FileAttributes.ReparsePoint) != 0)
                        continue;
                }
                catch
                {
                    continue;
                }

                DateTime createdLocal = DateTime.Now;
                try
                {
                    createdLocal = Directory.GetCreationTime(candidate);
                }
                catch { }

                int ageDays = Math.Max(0, (DateTime.Now.Date - createdLocal.Date).Days);
                string versionText = TryReadPreviousWindowsVersion(candidate);
                var (hasUsers, userDirs) = InspectUsersFolder(candidate);

                found.Add(new WindowsOldItem
                {
                    DriveRoot = drive.RootDirectory.FullName,
                    FullPath = candidate,
                    CreatedAtLocal = createdLocal,
                    AgeDays = ageDays,
                    DetectedWindowsVersion = versionText,
                    HasUsersFolder = hasUsers,
                    UserSubFolders = userDirs
                });
            }

            return found
                .OrderByDescending(i => i.DriveRoot.Equals(Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase))
                .ThenBy(i => i.FullPath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }, ct);
    }

    public Task ScanSizeAsync(
        WindowsOldItem item,
        IProgress<WindowsOldProgressInfo>? progress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            if (!Directory.Exists(item.FullPath))
            {
                item.SizeBytes = 0;
                item.FileCount = 0;
                item.InaccessibleDirs = 0;
                item.SizeState = WindowsOldSizeState.Scanned;
                return;
            }

            long totalBytes = 0;
            long fileCount = 0;
            int deniedDirs = 0;
            long lastReportTick = 0;

            var stack = new Stack<string>();
            stack.Push(item.FullPath);

            try
            {
                while (stack.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    string current = stack.Pop();
                    string extCurrent = ToExtendedPath(current);

                    try
                    {
                        foreach (string file in Directory.EnumerateFiles(extCurrent))
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                FileAttributes attrs = File.GetAttributes(file);
                                if ((attrs & FileAttributes.ReparsePoint) != 0)
                                    continue;

                                totalBytes += new FileInfo(file).Length;
                                fileCount++;
                            }
                            catch { }
                        }

                        foreach (string subDir in Directory.EnumerateDirectories(extCurrent))
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                if ((File.GetAttributes(subDir) & FileAttributes.ReparsePoint) != 0)
                                    continue;

                                stack.Push(StripExtendedPrefix(subDir));
                            }
                            catch
                            {
                                deniedDirs++;
                            }
                        }
                    }
                    catch (UnauthorizedAccessException)
                    {
                        deniedDirs++;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        deniedDirs++;
                    }

                    long now = Environment.TickCount64;
                    if (now - lastReportTick >= 100)
                    {
                        lastReportTick = now;
                        progress?.Report(new WindowsOldProgressInfo("Analyse de Windows.old", fileCount, totalBytes, current));
                    }
                }

                item.SizeBytes = totalBytes;
                item.FileCount = fileCount;
                item.InaccessibleDirs = deniedDirs;
                item.SizeState = WindowsOldSizeState.Scanned;
                progress?.Report(new WindowsOldProgressInfo("Analyse terminée", fileCount, totalBytes, item.FullPath));
            }
            catch (OperationCanceledException)
            {
                item.SizeBytes = totalBytes;
                item.FileCount = fileCount;
                item.InaccessibleDirs = deniedDirs;
                item.SizeState = WindowsOldSizeState.Cancelled;
            }
            catch (Exception ex)
            {
                item.StatusNote = ex.Message;
                item.SizeState = WindowsOldSizeState.Error;
            }
        }, ct);
    }

    /// <summary>
    /// Méthode recommandée : déclenche le Nettoyage de disque Windows (cleanmgr.exe)
    /// uniquement pour la catégorie "Previous Installations" sur un créneau StateFlags libre.
    /// </summary>
    public Task<WindowsOldDeleteResult> DeleteViaDiskCleanupAsync(
        WindowsOldItem item,
        IProgress<WindowsOldProgressInfo>? progress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            if (!IsAdministrator())
            {
                return new WindowsOldDeleteResult(
                    false, false, Directory.Exists(item.FullPath), 0, 0, 1,
                    "Droits administrateur requis pour exécuter le nettoyage Windows.old.",
                    new List<string>());
            }

            if (!IsValidWindowsOldPath(item.FullPath))
            {
                return new WindowsOldDeleteResult(
                    false, false, Directory.Exists(item.FullPath), 0, 0, 1,
                    "Chemin Windows.old invalide ou redirigé (lien symbolique détecté).",
                    new List<string>());
            }

            int? chosenSlot = null;
            string? flagName = null;
            bool wasCancelled = false;
            Process? cleanMgr = null;

            try
            {
                using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using RegistryKey? vcRoot = hklm.OpenSubKey(VolumeCachesKeyPath, writable: false);
                if (vcRoot is null)
                {
                    return new WindowsOldDeleteResult(
                        false, false, Directory.Exists(item.FullPath), 0, 0, 1,
                        "Clé VolumeCaches introuvable sur ce système.",
                        new List<string>());
                }

                using RegistryKey? prevInst = hklm.OpenSubKey($@"{VolumeCachesKeyPath}\{PreviousInstallationsSubKey}", writable: true);
                if (prevInst is null)
                {
                    return new WindowsOldDeleteResult(
                        false, false, Directory.Exists(item.FullPath), 0, 0, 1,
                        "Le gestionnaire « Installations précédentes de Windows » n'est pas enregistré. Utilisez « Stockage Windows » ou la suppression directe.",
                        new List<string>());
                }

                chosenSlot = FindFreeStateFlagSlot(vcRoot);
                if (!chosenSlot.HasValue)
                {
                    return new WindowsOldDeleteResult(
                        false, false, Directory.Exists(item.FullPath), 0, 0, 1,
                        "Aucun créneau StateFlags libre trouvé pour cleanmgr.exe.",
                        new List<string>());
                }

                flagName = $"StateFlags{chosenSlot.Value:D4}";
                prevInst.SetValue(flagName, 2, RegistryValueKind.DWord);

                progress?.Report(new WindowsOldProgressInfo("Exécution de cleanmgr.exe (Installations précédentes)…", 0, 0, item.FullPath));
                App.Logs.Info($"[Cleaner] Lancement cleanmgr.exe /sagerun:{chosenSlot.Value} pour {item.FullPath}.");

                var psi = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "cleanmgr.exe"),
                    UseShellExecute = false,
                    CreateNoWindow = false
                };
                psi.ArgumentList.Add($"/sagerun:{chosenSlot.Value}");

                cleanMgr = Process.Start(psi);
                if (cleanMgr is null)
                {
                    return new WindowsOldDeleteResult(
                        false, false, Directory.Exists(item.FullPath), 0, 0, 1,
                        "Impossible de démarrer cleanmgr.exe.",
                        new List<string>());
                }

                while (!cleanMgr.WaitForExit(400))
                {
                    if (ct.IsCancellationRequested)
                    {
                        wasCancelled = true;
                        try { cleanMgr.Kill(); } catch { }
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                return new WindowsOldDeleteResult(
                    false, wasCancelled, Directory.Exists(item.FullPath), 0, 0, 1,
                    $"Erreur cleanmgr.exe : {ex.Message}",
                    new List<string> { ex.Message });
            }
            finally
            {
                cleanMgr?.Dispose();

                if (flagName is not null)
                {
                    try
                    {
                        using RegistryKey hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                        using RegistryKey? prevInst = hklm.OpenSubKey($@"{VolumeCachesKeyPath}\{PreviousInstallationsSubKey}", writable: true);
                        prevInst?.DeleteValue(flagName, throwOnMissingValue: false);
                    }
                    catch { }
                }
            }

            bool stillExists = Directory.Exists(item.FullPath);
            if (wasCancelled)
            {
                return new WindowsOldDeleteResult(
                    false, true, stillExists, 0, 0, 0,
                    "Nettoyage interrompu par l'utilisateur.",
                    new List<string>());
            }

            string msg = !stillExists
                ? $"Suppression terminée via cleanmgr.exe : {item.FullPath} a été retiré."
                : "cleanmgr.exe s'est terminé, mais Windows.old existe encore (vérifiez la taille restante ou utilisez la suppression directe).";

            App.Logs.Info($"[Cleaner] {msg}");
            return new WindowsOldDeleteResult(!stillExists, false, stillExists, 0, 0, stillExists ? 1 : 0, msg, new List<string>());
        }, ct);
    }

    /// <summary>
    /// Méthode alternative (forcée) : prise de propriété via SeTakeOwnershipPrivilege + SeRestorePrivilege,
    /// droits accordés au groupe Administrateurs (SID S-1-5-32-544, indépendant de la langue),
    /// suppression de bas en haut sans traverser les jonctions/liens symboliques NTFS.
    /// </summary>
    public Task<WindowsOldDeleteResult> DeleteDirectlyAsync(
        WindowsOldItem item,
        IProgress<WindowsOldProgressInfo>? progress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            if (!IsAdministrator())
            {
                return new WindowsOldDeleteResult(
                    false, false, Directory.Exists(item.FullPath), 0, 0, 1,
                    "Droits administrateur requis pour supprimer Windows.old.",
                    new List<string>());
            }

            if (!IsValidWindowsOldPath(item.FullPath))
            {
                return new WindowsOldDeleteResult(
                    false, false, Directory.Exists(item.FullPath), 0, 0, 1,
                    "Chemin Windows.old invalide ou redirigé (lien symbolique détecté).",
                    new List<string>());
            }

            bool takeOwnEnabled = TryEnablePrivilege("SeTakeOwnershipPrivilege");
            bool restoreEnabled = TryEnablePrivilege("SeRestorePrivilege");
            App.Logs.Info($"[Cleaner] Suppression directe de {item.FullPath} (SeTakeOwnership={takeOwnEnabled}, SeRestore={restoreEnabled}).");

            var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var directoriesBottomUp = new List<string>();
            var reparseDirLinks = new List<string>();
            var sampleErrors = new List<string>();

            long deletedFiles = 0;
            long freedBytes = 0;
            int errorCount = 0;
            bool wasCancelled = false;
            long lastReportTick = 0;

            void AddError(string path, string reason)
            {
                errorCount++;
                if (sampleErrors.Count < MaxLoggedErrors)
                    sampleErrors.Add($"{StripExtendedPrefix(path)} : {reason}");
            }

            void Report(string phase, string currentPath, bool force = false)
            {
                long now = Environment.TickCount64;
                if (!force && now - lastReportTick < 100)
                    return;

                lastReportTick = now;
                progress?.Report(new WindowsOldProgressInfo(phase, deletedFiles, freedBytes, StripExtendedPrefix(currentPath)));
            }

            try
            {
                // Phase 1 : inventaire top-down (pas d'entrée dans une jonction / lien symbolique)
                var walkStack = new Stack<string>();
                walkStack.Push(item.FullPath);

                while (walkStack.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    string current = walkStack.Pop();
                    directoriesBottomUp.Add(current);
                    Report("Inventaire de la structure…", current);

                    string extCurrent = ToExtendedPath(current);
                    string[] subDirs;
                    try
                    {
                        subDirs = Directory.GetDirectories(extCurrent);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        if (TryGrantAdminFullControlDirectory(current, adminSid))
                        {
                            try { subDirs = Directory.GetDirectories(extCurrent); }
                            catch (Exception ex) { AddError(current, ex.Message); continue; }
                        }
                        else
                        {
                            AddError(current, "Accès refusé lors du parcours.");
                            continue;
                        }
                    }
                    catch (Exception ex)
                    {
                        AddError(current, ex.Message);
                        continue;
                    }

                    foreach (string sub in subDirs)
                    {
                        ct.ThrowIfCancellationRequested();
                        string cleanSub = StripExtendedPrefix(sub);
                        try
                        {
                            FileAttributes attrs = File.GetAttributes(sub);
                            if ((attrs & FileAttributes.ReparsePoint) != 0)
                                reparseDirLinks.Add(cleanSub);
                            else
                                walkStack.Push(cleanSub);
                        }
                        catch (Exception ex)
                        {
                            AddError(cleanSub, ex.Message);
                        }
                    }
                }

                // Phase 2 : suppression des liens/jonctions dossiers (lien uniquement, pas la cible)
                foreach (string linkDir in reparseDirLinks)
                {
                    ct.ThrowIfCancellationRequested();
                    TryDeleteDirectoryNode(linkDir, adminSid, AddError);
                }

                // Phase 3 : suppression des fichiers puis des dossiers vides de bas en haut
                directoriesBottomUp.Reverse();
                foreach (string dir in directoriesBottomUp)
                {
                    ct.ThrowIfCancellationRequested();
                    Report("Suppression de Windows.old…", dir);

                    string extDir = ToExtendedPath(dir);
                    string[] files;
                    try
                    {
                        files = Directory.GetFiles(extDir);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        if (TryGrantAdminFullControlDirectory(dir, adminSid))
                        {
                            try { files = Directory.GetFiles(extDir); }
                            catch (Exception ex) { AddError(dir, ex.Message); continue; }
                        }
                        else
                        {
                            AddError(dir, "Accès refusé à la liste des fichiers.");
                            continue;
                        }
                    }
                    catch (DirectoryNotFoundException)
                    {
                        continue;
                    }
                    catch (Exception ex)
                    {
                        AddError(dir, ex.Message);
                        continue;
                    }

                    foreach (string rawFile in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        string extFile = ToExtendedPath(rawFile);
                        long size = 0;
                        try
                        {
                            FileAttributes fAttrs = File.GetAttributes(extFile);
                            if ((fAttrs & FileAttributes.ReparsePoint) == 0)
                                size = new FileInfo(extFile).Length;
                        }
                        catch { }

                        if (TryDeleteFile(extFile, StripExtendedPrefix(rawFile), adminSid, AddError))
                        {
                            deletedFiles++;
                            freedBytes += size;
                            Report("Suppression de Windows.old…", rawFile);
                        }
                    }

                    TryDeleteDirectoryNode(dir, adminSid, AddError);
                }
            }
            catch (OperationCanceledException)
            {
                wasCancelled = true;
            }

            bool stillExists = Directory.Exists(item.FullPath);
            string message;
            if (wasCancelled)
            {
                message = $"Suppression interrompue : {deletedFiles:N0} fichier(s) supprimé(s) (~{OptimizationService.FormatBytes(freedBytes)}).";
            }
            else if (!stillExists)
            {
                message = $"Windows.old supprimé : {deletedFiles:N0} fichier(s) retiré(s) (~{OptimizationService.FormatBytes(freedBytes)}).";
            }
            else
            {
                message = $"Suppression partielle : {deletedFiles:N0} fichier(s) retiré(s) (~{OptimizationService.FormatBytes(freedBytes)}), {errorCount} élément(s) verrouillé(s) ou refusé(s).";
            }

            App.Logs.Info($"[Cleaner] {message}");
            return new WindowsOldDeleteResult(!stillExists && !wasCancelled, wasCancelled, stillExists, deletedFiles, freedBytes, errorCount, message, sampleErrors);
        }, ct);
    }

    public void OpenFolder(string path)
    {
        if (Directory.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    public void OpenStorageSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:storagesense") { UseShellExecute = true });
        }
        catch { }
    }

    #region Helpers ACL & suppression sécurisée

    private static bool IsValidWindowsOldPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;

        try
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root))
                return false;

            string expected = Path.Combine(root, "Windows.old");
            if (!full.Equals(expected, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!Directory.Exists(full))
                return false;

            FileAttributes attrs = File.GetAttributes(full);
            return (attrs & FileAttributes.ReparsePoint) == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDeleteFile(
        string extFile,
        string displayPath,
        SecurityIdentifier adminSid,
        Action<string, string> addError)
    {
        try
        {
            ClearReadOnlyAttribute(extFile);
            File.Delete(extFile);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            if (TryGrantAdminFullControlFile(displayPath, adminSid))
            {
                try
                {
                    ClearReadOnlyAttribute(extFile);
                    File.Delete(extFile);
                    return true;
                }
                catch (Exception ex)
                {
                    addError(displayPath, ex.Message);
                    return false;
                }
            }

            addError(displayPath, "Accès refusé (droits TrustedInstaller/verrou).");
            return false;
        }
        catch (Exception ex)
        {
            addError(displayPath, ex.Message);
            return false;
        }
    }

    private static void TryDeleteDirectoryNode(
        string dirPath,
        SecurityIdentifier adminSid,
        Action<string, string> addError)
    {
        string extDir = ToExtendedPath(dirPath);
        if (!Directory.Exists(extDir))
            return;

        try
        {
            ClearReadOnlyAttribute(extDir);
            Directory.Delete(extDir, recursive: false);
        }
        catch (DirectoryNotFoundException)
        {
            // Déjà supprimé
        }
        catch (UnauthorizedAccessException)
        {
            if (TryGrantAdminFullControlDirectory(dirPath, adminSid))
            {
                try
                {
                    ClearReadOnlyAttribute(extDir);
                    Directory.Delete(extDir, recursive: false);
                }
                catch (Exception ex)
                {
                    addError(dirPath, ex.Message);
                }
            }
            else
            {
                addError(dirPath, "Accès refusé lors de la suppression du dossier.");
            }
        }
        catch (IOException)
        {
            // Dossier encore non vide (ex. sous-fichier verrouillé) : erreur déjà comptabilisée sur le fichier
        }
        catch (Exception ex)
        {
            addError(dirPath, ex.Message);
        }
    }

    private static bool TryGrantAdminFullControlDirectory(string dirPath, SecurityIdentifier adminSid)
    {
        try
        {
            var di = new DirectoryInfo(ToExtendedPath(dirPath));
            var ownerSec = new DirectorySecurity();
            ownerSec.SetOwner(adminSid);
            di.SetAccessControl(ownerSec);

            DirectorySecurity accessSec = di.GetAccessControl(AccessControlSections.Access);
            accessSec.AddAccessRule(new FileSystemAccessRule(
                adminSid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            di.SetAccessControl(accessSec);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryGrantAdminFullControlFile(string filePath, SecurityIdentifier adminSid)
    {
        try
        {
            var fi = new FileInfo(ToExtendedPath(filePath));
            var ownerSec = new FileSecurity();
            ownerSec.SetOwner(adminSid);
            fi.SetAccessControl(ownerSec);

            FileSecurity accessSec = fi.GetAccessControl(AccessControlSections.Access);
            accessSec.AddAccessRule(new FileSystemAccessRule(
                adminSid,
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            fi.SetAccessControl(accessSec);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void ClearReadOnlyAttribute(string path)
    {
        try
        {
            FileAttributes attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
        }
        catch { }
    }

    private static int? FindFreeStateFlagSlot(RegistryKey volumeCachesRoot)
    {
        string[] subKeys = volumeCachesRoot.GetSubKeyNames();
        for (int slot = 7100; slot <= 7199; slot++)
        {
            string flagName = $"StateFlags{slot:D4}";
            bool used = false;

            foreach (string subName in subKeys)
            {
                using RegistryKey? sub = volumeCachesRoot.OpenSubKey(subName, writable: false);
                if (sub?.GetValue(flagName, null) is not null)
                {
                    used = true;
                    break;
                }
            }

            if (!used)
                return slot;
        }

        return null;
    }

    private static string TryReadPreviousWindowsVersion(string windowsOldPath)
    {
        try
        {
            string kernelPath = Path.Combine(windowsOldPath, "Windows", "System32", "ntoskrnl.exe");
            if (!File.Exists(kernelPath))
                return string.Empty;

            FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(kernelPath);
            if (string.IsNullOrWhiteSpace(fvi.ProductVersion))
                return string.Empty;

            return fvi.FileBuildPart >= 22000
                ? $"Windows 11 (build {fvi.FileBuildPart}.{fvi.FilePrivatePart})"
                : $"Windows 10 / antérieur (build {fvi.FileBuildPart}.{fvi.FilePrivatePart})";
        }
        catch
        {
            return string.Empty;
        }
    }

    private static (bool HasUsers, List<string> SubFolders) InspectUsersFolder(string windowsOldPath)
    {
        string usersPath = Path.Combine(windowsOldPath, "Users");
        if (!Directory.Exists(usersPath))
            return (false, new List<string>());

        var dirs = new List<string>();
        try
        {
            foreach (string dir in Directory.GetDirectories(usersPath))
            {
                string leaf = Path.GetFileName(dir);
                if (!StandardUserFolders.Contains(leaf))
                    dirs.Add(leaf);
            }
        }
        catch { }

        return (true, dirs);
    }

    private static string ToExtendedPath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;

        return path.Length >= 240 ? @"\\?\" + path : path;
    }

    private static string StripExtendedPrefix(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;

    #endregion

    #region P/Invoke privilèges Win32

    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;
    private const uint SePrivilegeEnabled = 0x00000002;
    private const int ErrorNotAllAssigned = 1300;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID_AND_ATTRIBUTES
    {
        public LUID Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID_AND_ATTRIBUTES Privileges;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(
        IntPtr processHandle,
        uint desiredAccess,
        out IntPtr tokenHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(
        string? lpSystemName,
        string lpName,
        out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState,
        uint bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    private static bool TryEnablePrivilege(string privilegeName)
    {
        IntPtr tokenHandle = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out tokenHandle))
                return false;

            if (!LookupPrivilegeValue(null, privilegeName, out LUID luid))
                return false;

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privileges = new LUID_AND_ATTRIBUTES
                {
                    Luid = luid,
                    Attributes = SePrivilegeEnabled
                }
            };

            if (!AdjustTokenPrivileges(tokenHandle, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero))
                return false;

            return Marshal.GetLastWin32Error() != ErrorNotAllAssigned;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (tokenHandle != IntPtr.Zero)
                CloseHandle(tokenHandle);
        }
    }

    #endregion
}