using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Nunute.Services;

public sealed class CleanupCategory
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string? FolderPath { get; init; }
    public bool IsRecycleBin { get; init; }
    public bool IsWindowsUpdateCache { get; init; }
    public bool RequiresAdmin { get; init; }

    public bool IsSelected { get; set; }
    public bool IsScanned { get; set; }
    public long EstimatedBytes { get; set; }
    public long ItemCount { get; set; }
}

public sealed record CleanupResult(
    long FreedBytes,
    int DeletedCount,
    int SkippedCount,
    List<string> Notes);

public sealed record ProcessRunResult(
    int ExitCode,
    bool WasCancelled);

public sealed class RegistryValueSpec
{
    public RegistryHive Hive { get; init; }
    public string SubKey { get; init; } = string.Empty;
    public string ValueName { get; init; } = string.Empty;
    public RegistryValueKind ValueKind { get; init; } = RegistryValueKind.DWord;
    public object TargetValue { get; init; } = 0;

    /// <summary>
    /// Utilisé par exemple pour supprimer le CLSID créé par le menu contextuel classique
    /// uniquement s'il n'existait pas avant l'activation du réglage.
    /// </summary>
    public string? CleanupKeyOnRestore { get; init; }
}

public sealed class RegistryTweakDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string ScopeLabel { get; init; } = "HKCU";
    public bool RequiresAdmin { get; init; }
    public bool RequiresExplorerRestart { get; init; }
    public bool IsClassicContextMenu { get; init; }
    public bool AcceptLessOrEqualTarget { get; init; }
    public List<RegistryValueSpec> Values { get; init; } = new();
}

public sealed class SavedValueState
{
    public string Hive { get; set; } = string.Empty;
    public string SubKey { get; set; } = string.Empty;
    public string ValueName { get; set; } = string.Empty;
    public string? CleanupKeyOnRestore { get; set; }
    public bool ParentKeyExisted { get; set; }
    public bool KeyExisted { get; set; }
    public bool ValueExisted { get; set; }
    public string ValueKind { get; set; } = nameof(RegistryValueKind.DWord);
    public int? DWordValue { get; set; }
    public string? StringValue { get; set; }
}

public sealed class TweaksBackupFile
{
    public Dictionary<string, List<SavedValueState>> Originals { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class OptimizationService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly EnumerationOptions SafeEnumOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = true,
        ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static string GetBackupFilePath()
    {
        string portablePath = Path.Combine(AppContext.BaseDirectory, "nunute-tweaks-backup.json");
        try
        {
            if (Directory.Exists(AppContext.BaseDirectory))
            {
                if (File.Exists(portablePath))
                {
                    using FileStream fs = File.Open(portablePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                    return portablePath;
                }

                string probe = Path.Combine(AppContext.BaseDirectory, $".probe_{Guid.NewGuid():N}.tmp");
                File.WriteAllText(probe, string.Empty);
                File.Delete(probe);
                return portablePath;
            }
        }
        catch
        {
            // Support en lecture seule : repli dans AppData\Local\Nunute
        }

        string appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Nunute");
        Directory.CreateDirectory(appDataDir);
        return Path.Combine(appDataDir, "nunute-tweaks-backup.json");
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} o";
        if (bytes < 1024L * 1024L)
            return $"{bytes / 1024.0:F1} Ko";
        if (bytes < 1024L * 1024L * 1024L)
            return $"{bytes / (1024.0 * 1024.0):F1} Mo";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} Go";
    }

    #region 1. Nettoyage des fichiers temporaires & prévisualisation

    public List<CleanupCategory> CreateDefaultCleanupCategories()
    {
        bool isAdmin = IsAdministrator();
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        return
        [
            new CleanupCategory
            {
                Id = "user_temp",
                Title = "Fichiers temporaires utilisateur (%TEMP%)",
                Description = "Caches et fichiers temporaires de la session active. Les fichiers en cours d'utilisation sont ignorés.",
                FolderPath = Path.GetTempPath(),
                RequiresAdmin = false,
                IsSelected = true
            },
            new CleanupCategory
            {
                Id = "win_temp",
                Title = "Fichiers temporaires système (Windows\\Temp)",
                Description = "Résidus d'installations et de services système dans C:\\Windows\\Temp.",
                FolderPath = Path.Combine(winDir, "Temp"),
                RequiresAdmin = true,
                IsSelected = isAdmin
            },
            new CleanupCategory
            {
                Id = "wu_cache",
                Title = "Cache téléchargements Windows Update",
                Description = "Vide SoftwareDistribution\\Download après arrêt temporaire des services wuauserv et bits.",
                FolderPath = Path.Combine(winDir, "SoftwareDistribution", "Download"),
                IsWindowsUpdateCache = true,
                RequiresAdmin = true,
                IsSelected = false
            },
            new CleanupCategory
            {
                Id = "recycle_bin",
                Title = "Corbeille Windows",
                Description = "Vide la corbeille sur l'ensemble des lecteurs fixes.",
                IsRecycleBin = true,
                RequiresAdmin = false,
                IsSelected = false
            }
        ];
    }

    public Task ScanCleanupCategoriesAsync(IEnumerable<CleanupCategory> categories, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            foreach (CleanupCategory cat in categories)
            {
                ct.ThrowIfCancellationRequested();

                if (cat.IsRecycleBin)
                {
                    var (size, count) = QueryRecycleBin();
                    cat.EstimatedBytes = size;
                    cat.ItemCount = count;
                    cat.IsScanned = true;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(cat.FolderPath) && Directory.Exists(cat.FolderPath))
                {
                    var (size, count) = ScanDirectory(cat.FolderPath, ct);
                    cat.EstimatedBytes = size;
                    cat.ItemCount = count;
                }
                else
                {
                    cat.EstimatedBytes = 0;
                    cat.ItemCount = 0;
                }

                cat.IsScanned = true;
            }
        }, ct);
    }

    public async Task<CleanupResult> CleanSelectedCategoriesAsync(
        IEnumerable<CleanupCategory> categories,
        Action<string, bool> onLog,
        CancellationToken ct)
    {
        long totalFreed = 0;
        int totalDeleted = 0;
        int totalSkipped = 0;
        var notes = new List<string>();
        bool isAdmin = IsAdministrator();

        foreach (CleanupCategory cat in categories.Where(c => c.IsSelected))
        {
            ct.ThrowIfCancellationRequested();

            if (cat.RequiresAdmin && !isAdmin)
            {
                string msg = $"[Ignoré] {cat.Title} : droits administrateur requis.";
                onLog(msg, false);
                notes.Add(msg);
                continue;
            }

            if (cat.IsRecycleBin)
            {
                var (sizeBefore, countBefore) = QueryRecycleBin();
                if (countBefore == 0 && sizeBefore == 0)
                {
                    onLog("[Corbeille] Déjà vide.", false);
                    continue;
                }

                int hr = await Task.Run(() => SHEmptyRecycleBinW(IntPtr.Zero, null, SherbNoConfirmation | SherbNoProgressUi | SherbNoSound), ct);
                if (hr == 0)
                {
                    totalFreed += sizeBefore;
                    totalDeleted += (int)Math.Min(countBefore, int.MaxValue);
                    onLog($"[Corbeille] Vidée ({FormatBytes(sizeBefore)}, {countBefore} élément(s)).", false);
                }
                else
                {
                    string msg = $"[Corbeille] Code de retour Shell : 0x{hr:X8}";
                    onLog(msg, false);
                    notes.Add(msg);
                }
                continue;
            }

            if (cat.IsWindowsUpdateCache)
            {
                var wuRes = await ClearWindowsUpdateCacheAsync(onLog, ct);
                totalFreed += wuRes.FreedBytes;
                totalDeleted += wuRes.DeletedCount;
                totalSkipped += wuRes.SkippedCount;
                notes.AddRange(wuRes.Notes);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(cat.FolderPath) && Directory.Exists(cat.FolderPath))
            {
                onLog($"[Nettoyage] {cat.Title}...", false);
                var (freed, deleted, skipped) = await Task.Run(() => CleanDirectory(cat.FolderPath, ct), ct);
                totalFreed += freed;
                totalDeleted += deleted;
                totalSkipped += skipped;
                onLog($"  → {FormatBytes(freed)} libéré(s) ({deleted} supprimé(s), {skipped} verrouillé(s)/ignoré(s)).", false);
            }
        }

        App.Logs.Info($"[Optimisation] Nettoyage terminé : {FormatBytes(totalFreed)}, {totalDeleted} supprimés, {totalSkipped} ignorés.");
        return new CleanupResult(totalFreed, totalDeleted, totalSkipped, notes);
    }

    public async Task<CleanupResult> ClearWindowsUpdateCacheAsync(Action<string, bool> onLog, CancellationToken ct)
    {
        if (!IsAdministrator())
        {
            const string err = "[Windows Update] Droits administrateur requis.";
            onLog(err, false);
            return new CleanupResult(0, 0, 0, [err]);
        }

        string downloadDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "SoftwareDistribution",
            "Download");

        var servicesToRestart = new List<string>();
        var notes = new List<string>();
        long freed = 0;
        int deleted = 0;
        int skipped = 0;

        try
        {
            foreach (string svc in new[] { "wuauserv", "bits" })
            {
                if (await IsServiceRunningAsync(svc, ct))
                {
                    servicesToRestart.Add(svc);
                    onLog($"[Service] Arrêt de {svc}...", false);
                    bool stopped = await StopServiceAsync(svc, TimeSpan.FromSeconds(25), ct);
                    if (!stopped)
                    {
                        string warn = $"[Service] {svc} ne s'est pas arrêté dans le délai imparti.";
                        onLog(warn, false);
                        notes.Add(warn);
                    }
                }
            }

            if (Directory.Exists(downloadDir))
            {
                onLog($"[Nettoyage] Vidage de {downloadDir}...", false);
                (freed, deleted, skipped) = await Task.Run(() => CleanDirectory(downloadDir, ct), ct);
                onLog($"  → {FormatBytes(freed)} libéré(s) ({deleted} supprimé(s), {skipped} ignoré(s)).", false);
            }
            else
            {
                onLog("[Windows Update] Dossier Download introuvable.", false);
            }
        }
        finally
        {
            // Relance uniquement les services qui étaient actifs avant l'opération
            foreach (string svc in servicesToRestart)
            {
                onLog($"[Service] Redémarrage de {svc}...", false);
                await RunScAsync($"start {svc}", CancellationToken.None);
            }
        }

        return new CleanupResult(freed, deleted, skipped, notes);
    }

    private static (long Size, long Count) ScanDirectory(string rootPath, CancellationToken ct)
    {
        long totalBytes = 0;
        long count = 0;

        try
        {
            foreach (string file in Directory.EnumerateFiles(rootPath, "*", SafeEnumOptions))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var fi = new FileInfo(file);
                    totalBytes += fi.Length;
                    count++;
                }
                catch
                {
                    // Fichier supprimé ou inaccessible entre-temps
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Dossier racine inaccessible
        }

        return (totalBytes, count);
    }

    private static (long FreedBytes, int DeletedCount, int SkippedCount) CleanDirectory(string rootPath, CancellationToken ct)
    {
        long freedBytes = 0;
        int deleted = 0;
        int skipped = 0;

        var files = new List<string>();
        try
        {
            files.AddRange(Directory.EnumerateFiles(rootPath, "*", SafeEnumOptions));
        }
        catch
        {
            return (0, 0, 0);
        }

        foreach (string file in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var fi = new FileInfo(file);
                long len = fi.Length;
                fi.Delete();
                freedBytes += len;
                deleted++;
            }
            catch
            {
                skipped++;
            }
        }

        // Supprime les sous-dossiers devenus vides en laissant le dossier racine intact
        try
        {
            var dirs = Directory.EnumerateDirectories(rootPath, "*", SafeEnumOptions)
                .OrderByDescending(d => d.Length)
                .ToList();

            foreach (string dir in dirs)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir, recursive: false);
                }
                catch
                {
                    // Dossier encore utilisé ou protégé
                }
            }
        }
        catch
        {
            // Ignore les erreurs d'énumération des dossiers
        }

        return (freedBytes, deleted, skipped);
    }

    #endregion

    #region 2. Réparation Windows (DISM / SFC), Réseau & Point de restauration

    public Task<ProcessRunResult> RunDismCheckHealthAsync(Action<string, bool> onLog, CancellationToken ct)
    {
        string dism = Path.Combine(Environment.SystemDirectory, "dism.exe");
        return RunProcessStreamingAsync(dism, ["/Online", "/Cleanup-Image", "/CheckHealth"], isUtf16Le: false, onLog, ct);
    }

    public Task<ProcessRunResult> RunDismRestoreHealthAsync(Action<string, bool> onLog, CancellationToken ct)
    {
        string dism = Path.Combine(Environment.SystemDirectory, "dism.exe");
        return RunProcessStreamingAsync(dism, ["/Online", "/Cleanup-Image", "/RestoreHealth"], isUtf16Le: false, onLog, ct);
    }

    public Task<ProcessRunResult> RunSfcScanNowAsync(Action<string, bool> onLog, CancellationToken ct)
    {
        string sfc = Path.Combine(Environment.SystemDirectory, "sfc.exe");
        return RunProcessStreamingAsync(sfc, ["/scannow"], isUtf16Le: true, onLog, ct);
    }

    public Task<ProcessRunResult> RunFlushDnsAsync(Action<string, bool> onLog, CancellationToken ct)
    {
        string ipconfig = Path.Combine(Environment.SystemDirectory, "ipconfig.exe");
        return RunProcessStreamingAsync(ipconfig, ["/flushdns"], isUtf16Le: false, onLog, ct);
    }

    public async Task<ProcessRunResult> RunNetworkStackResetAsync(Action<string, bool> onLog, CancellationToken ct)
    {
        string netsh = Path.Combine(Environment.SystemDirectory, "netsh.exe");

        onLog("=== Réinitialisation Winsock ===", false);
        var r1 = await RunProcessStreamingAsync(netsh, ["winsock", "reset"], isUtf16Le: false, onLog, ct);
        if (r1.WasCancelled)
            return r1;

        onLog("=== Réinitialisation TCP/IP ===", false);
        var r2 = await RunProcessStreamingAsync(netsh, ["int", "ip", "reset"], isUtf16Le: false, onLog, ct);
        onLog("Un redémarrage du poste est nécessaire pour appliquer complètement la réinitialisation réseau.", false);
        return r2;
    }

    public Task<ProcessRunResult> CreateRestorePointAsync(Action<string, bool> onLog, CancellationToken ct)
    {
        string ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        string script =
            "Enable-ComputerRestore -Drive $env:SystemDrive -ErrorAction SilentlyContinue; " +
            "Checkpoint-Computer -Description 'Nunute - Avant optimisation' -RestorePointType 'MODIFY_SETTINGS' -ErrorAction Stop; " +
            "Write-Output 'Point de restauration créé avec succès.'";

        return RunProcessStreamingAsync(
            ps,
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script],
            isUtf16Le: false,
            onLog,
            ct);
    }

    public async Task RestartExplorerAsync(Action<string, bool> onLog)
    {
        onLog("[Explorateur] Redémarrage de explorer.exe...", false);
        await Task.Run(async () =>
        {
            foreach (Process p in Process.GetProcessesByName("explorer"))
            {
                try
                {
                    p.Kill();
                    p.WaitForExit(3000);
                }
                catch { }
                finally
                {
                    p.Dispose();
                }
            }

            await Task.Delay(1200);

            if (Process.GetProcessesByName("explorer").Length == 0)
            {
                string explorerPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(explorerPath) { UseShellExecute = true });
            }
        });
        onLog("[Explorateur] Relancé.", false);
    }

    private static async Task<ProcessRunResult> RunProcessStreamingAsync(
        string fileName,
        IEnumerable<string> arguments,
        bool isUtf16Le,
        Action<string, bool> onLog,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (string arg in arguments)
            psi.ArgumentList.Add(arg);

        onLog($"> {Path.GetFileName(fileName)} {string.Join(' ', psi.ArgumentList)}", false);

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start())
            {
                onLog($"[Erreur] Impossible de démarrer {fileName}.", false);
                return new ProcessRunResult(-1, false);
            }
        }
        catch (Exception ex)
        {
            onLog($"[Erreur] {ex.Message}", false);
            return new ProcessRunResult(-1, false);
        }

        bool cancelled = false;
        using CancellationTokenRegistration reg = ct.Register(() =>
        {
            cancelled = true;
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch { }
        });

        Task outTask = ReadStreamLinesAsync(proc.StandardOutput.BaseStream, isUtf16Le, onLog);
        Task errTask = ReadStreamLinesAsync(proc.StandardError.BaseStream, isUtf16Le, onLog);

        await proc.WaitForExitAsync(CancellationToken.None);
        await Task.WhenAll(outTask, errTask);

        if (cancelled)
        {
            onLog("[Annulé] Opération interrompue par l'utilisateur.", false);
            return new ProcessRunResult(-1, true);
        }

        onLog($"[Terminé] Code de sortie : {proc.ExitCode}", false);
        return new ProcessRunResult(proc.ExitCode, false);
    }

    private static async Task ReadStreamLinesAsync(
        Stream stream,
        bool isUtf16Le,
        Action<string, bool> onLine)
    {
        byte[] buffer = new byte[2048];
        byte? pendingOddByte = null;
        var lineBuilder = new StringBuilder();
        bool pendingCr = false;

        try
        {
            while (true)
            {
                int bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
                if (bytesRead == 0)
                    break;

                string chunk = DecodeConsoleBytes(buffer, bytesRead, isUtf16Le, ref pendingOddByte);
                foreach (char ch in chunk)
                {
                    if (ch == '\0')
                        continue;

                    if (pendingCr)
                    {
                        pendingCr = false;
                        if (ch == '\n')
                        {
                            if (lineBuilder.Length > 0)
                            {
                                onLine(lineBuilder.ToString(), false);
                                lineBuilder.Clear();
                            }
                            continue;
                        }

                        if (lineBuilder.Length > 0)
                        {
                            onLine(lineBuilder.ToString(), true);
                            lineBuilder.Clear();
                        }
                    }

                    if (ch == '\r')
                    {
                        pendingCr = true;
                    }
                    else if (ch == '\n')
                    {
                        if (lineBuilder.Length > 0)
                        {
                            onLine(lineBuilder.ToString(), false);
                            lineBuilder.Clear();
                        }
                    }
                    else
                    {
                        lineBuilder.Append(ch);
                    }
                }
            }
        }
        catch
        {
            // Flux fermé suite à une annulation
        }

        if (lineBuilder.Length > 0)
            onLine(lineBuilder.ToString(), false);
    }

    private static string DecodeConsoleBytes(byte[] buffer, int bytesRead, bool isUtf16Le, ref byte? pendingOddByte)
    {
        if (!isUtf16Le)
            return DecodeOemBytes(buffer, bytesRead);

        byte[] aligned;
        if (pendingOddByte.HasValue)
        {
            aligned = new byte[bytesRead + 1];
            aligned[0] = pendingOddByte.Value;
            Buffer.BlockCopy(buffer, 0, aligned, 1, bytesRead);
            pendingOddByte = null;
        }
        else
        {
            aligned = buffer;
        }

        int totalLen = ReferenceEquals(aligned, buffer) ? bytesRead : aligned.Length;
        if ((totalLen & 1) != 0)
        {
            pendingOddByte = aligned[totalLen - 1];
            totalLen--;
        }

        return totalLen > 0 ? Encoding.Unicode.GetString(aligned, 0, totalLen) : string.Empty;
    }

    private static string DecodeOemBytes(byte[] bytes, int count)
    {
        if (count <= 0)
            return string.Empty;

        try
        {
            uint oemCp = GetOEMCP();
            int charCount = MultiByteToWideChar(oemCp, 0, bytes, count, null, 0);
            if (charCount <= 0)
                return Encoding.UTF8.GetString(bytes, 0, count);

            char[] chars = new char[charCount];
            MultiByteToWideChar(oemCp, 0, bytes, count, chars, charCount);
            return new string(chars);
        }
        catch
        {
            return Encoding.UTF8.GetString(bytes, 0, count);
        }
    }

    private static async Task<bool> IsServiceRunningAsync(string serviceName, CancellationToken ct)
    {
        string output = await RunScAsync($"query {serviceName}", ct);
        return Regex.IsMatch(output, @":\s*4\s+RUNNING", RegexOptions.IgnoreCase);
    }

    private static async Task<bool> StopServiceAsync(string serviceName, TimeSpan timeout, CancellationToken ct)
    {
        await RunScAsync($"stop {serviceName}", ct);

        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            string status = await RunScAsync($"query {serviceName}", ct);
            if (Regex.IsMatch(status, @":\s*1\s+STOPPED", RegexOptions.IgnoreCase))
                return true;

            await Task.Delay(500, ct);
        }

        return false;
    }

    private static async Task<string> RunScAsync(string arguments, CancellationToken ct)
    {
        string sc = Path.Combine(Environment.SystemDirectory, "sc.exe");
        var psi = new ProcessStartInfo
        {
            FileName = sc,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var proc = new Process { StartInfo = psi };
        try
        {
            if (!proc.Start())
                return string.Empty;

            using var ms = new MemoryStream();
            await proc.StandardOutput.BaseStream.CopyToAsync(ms, ct);
            await proc.WaitForExitAsync(ct);

            byte[] data = ms.ToArray();
            return DecodeOemBytes(data, data.Length);
        }
        catch
        {
            return string.Empty;
        }
    }

    #endregion

    #region 3. Interrupteurs de registre réversibles

    public IReadOnlyList<RegistryTweakDefinition> GetRegistryTweaks() =>
    [
        new RegistryTweakDefinition
        {
            Id = "show_file_ext",
            Title = "Afficher les extensions de fichiers",
            Description = "Rend visibles les extensions (.exe, .pdf, .ps1…) dans l'Explorateur Windows.",
            ScopeLabel = "HKCU",
            RequiresExplorerRestart = true,
            Values =
            [
                new RegistryValueSpec
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced",
                    ValueName = "HideFileExt",
                    ValueKind = RegistryValueKind.DWord,
                    TargetValue = 0
                }
            ]
        },
        new RegistryTweakDefinition
        {
            Id = "disable_suggestions",
            Title = "Désactiver les suggestions et apps sponsorisées",
            Description = "Coupe les suggestions du menu Démarrer, astuces et installations silencieuses d'applications tierces.",
            ScopeLabel = "HKCU",
            Values =
            [
                new RegistryValueSpec
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKey = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    ValueName = "SystemPaneSuggestionsEnabled",
                    ValueKind = RegistryValueKind.DWord,
                    TargetValue = 0
                },
                new RegistryValueSpec
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKey = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    ValueName = "SubscribedContent-338388Enabled",
                    ValueKind = RegistryValueKind.DWord,
                    TargetValue = 0
                },
                new RegistryValueSpec
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKey = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    ValueName = "SubscribedContent-338389Enabled",
                    ValueKind = RegistryValueKind.DWord,
                    TargetValue = 0
                },
                new RegistryValueSpec
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKey = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
                    ValueName = "SilentInstalledAppsEnabled",
                    ValueKind = RegistryValueKind.DWord,
                    TargetValue = 0
                }
            ]
        },
        new RegistryTweakDefinition
        {
            Id = "disable_web_search",
            Title = "Désactiver les suggestions Web / Bing dans la recherche",
            Description = "Limite la barre de recherche du menu Démarrer aux résultats locaux (via DisableSearchBoxSuggestions).",
            ScopeLabel = "HKCU",
            RequiresExplorerRestart = true,
            Values =
            [
                new RegistryValueSpec
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKey = @"Software\Policies\Microsoft\Windows\Explorer",
                    ValueName = "DisableSearchBoxSuggestions",
                    ValueKind = RegistryValueKind.DWord,
                    TargetValue = 1
                }
            ]
        },
        new RegistryTweakDefinition
        {
            Id = "classic_context_menu",
            Title = "Menu contextuel classique (Windows 11)",
            Description = "Affiche directement le menu complet au clic droit sans passer par « Afficher d'autres options ».",
            ScopeLabel = "HKCU",
            RequiresExplorerRestart = true,
            IsClassicContextMenu = true,
            Values =
            [
                new RegistryValueSpec
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKey = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32",
                    ValueName = string.Empty,
                    ValueKind = RegistryValueKind.String,
                    TargetValue = string.Empty,
                    CleanupKeyOnRestore = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}"
                }
            ]
        },
        new RegistryTweakDefinition
        {
            Id = "disable_copilot_policy",
            Title = "Désactiver Copilot intégré (stratégie utilisateur)",
            Description = "Applique TurnOffWindowsCopilot lorsque la fonction système est présente.",
            ScopeLabel = "HKCU",
            Values =
            [
                new RegistryValueSpec
                {
                    Hive = RegistryHive.CurrentUser,
                    SubKey = @"Software\Policies\Microsoft\Windows\WindowsCopilot",
                    ValueName = "TurnOffWindowsCopilot",
                    ValueKind = RegistryValueKind.DWord,
                    TargetValue = 1
                }
            ]
        },
        new RegistryTweakDefinition
        {
            Id = "disable_fast_startup",
            Title = "Désactiver le démarrage rapide (Fast Startup)",
            Description = "Force un arrêt complet du noyau Windows (utile en dépannage matériel et dual-boot).",
            ScopeLabel = "HKLM",
            RequiresAdmin = true,
            Values =
            [
                new RegistryValueSpec
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKey = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power",
                    ValueName = "HiberbootEnabled",
                    ValueKind = RegistryValueKind.DWord,
                    TargetValue = 0
                }
            ]
        },
        new RegistryTweakDefinition
        {
            Id = "minimize_telemetry",
            Title = "Réduire la télémétrie Windows au minimum",
            Description = "Définit AllowTelemetry à 0 (Windows Home/Pro applique généralement le minimum « Données requises », niveau 1).",
            ScopeLabel = "HKLM",
            RequiresAdmin = true,
            AcceptLessOrEqualTarget = true,
            Values =
            [
                new RegistryValueSpec
                {
                    Hive = RegistryHive.LocalMachine,
                    SubKey = @"SOFTWARE\Policies\Microsoft\Windows\DataCollection",
                    ValueName = "AllowTelemetry",
                    ValueKind = RegistryValueKind.DWord,
                    TargetValue = 0
                }
            ]
        }
    ];

    public TweaksBackupFile LoadBackup()
    {
        try
        {
            string path = GetBackupFilePath();
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<TweaksBackupFile>(json) ?? new TweaksBackupFile();
            }
        }
        catch { }

        return new TweaksBackupFile();
    }

    private static void SaveBackup(TweaksBackupFile backup)
    {
        string path = GetBackupFilePath();
        string json = JsonSerializer.Serialize(backup, JsonOptions);
        File.WriteAllText(path, json);
    }

    public bool IsTweakApplied(RegistryTweakDefinition tweak)
    {
        try
        {
            if (tweak.IsClassicContextMenu)
            {
                RegistryValueSpec spec = tweak.Values[0];
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(spec.Hive, RegistryView.Registry64);
                using RegistryKey? key = baseKey.OpenSubKey(spec.SubKey, writable: false);
                return key is not null && key.GetValue(string.Empty) is string s && s.Length == 0;
            }

            foreach (RegistryValueSpec spec in tweak.Values)
            {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(spec.Hive, RegistryView.Registry64);
                using RegistryKey? key = baseKey.OpenSubKey(spec.SubKey, writable: false);
                object? val = key?.GetValue(spec.ValueName, null);
                if (val is null)
                    return false;

                if (spec.ValueKind == RegistryValueKind.DWord)
                {
                    int current = Convert.ToInt32(val);
                    int target = Convert.ToInt32(spec.TargetValue);
                    if (tweak.AcceptLessOrEqualTarget ? current > 1 : current != target)
                        return false;
                }
                else
                {
                    if (!string.Equals(val.ToString(), spec.TargetValue?.ToString(), StringComparison.Ordinal))
                        return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public void ApplyTweak(RegistryTweakDefinition tweak)
    {
        TweaksBackupFile backup = LoadBackup();

        // Capture l'état réel uniquement lors de la première activation par Nunute
        if (!backup.Originals.ContainsKey(tweak.Id))
        {
            var snapshots = new List<SavedValueState>();
            foreach (RegistryValueSpec spec in tweak.Values)
            {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(spec.Hive, RegistryView.Registry64);
                bool parentExisted = string.IsNullOrEmpty(spec.CleanupKeyOnRestore)
                    ? true
                    : CheckKeyExists(baseKey, spec.CleanupKeyOnRestore);

                using RegistryKey? existing = baseKey.OpenSubKey(spec.SubKey, writable: false);
                var state = new SavedValueState
                {
                    Hive = spec.Hive.ToString(),
                    SubKey = spec.SubKey,
                    ValueName = spec.ValueName,
                    CleanupKeyOnRestore = spec.CleanupKeyOnRestore,
                    ParentKeyExisted = parentExisted,
                    KeyExisted = existing is not null
                };

                if (existing is not null)
                {
                    object? raw = existing.GetValue(spec.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (raw is not null)
                    {
                        state.ValueExisted = true;
                        RegistryValueKind kind = existing.GetValueKind(spec.ValueName);
                        state.ValueKind = kind.ToString();

                        if (kind == RegistryValueKind.DWord)
                            state.DWordValue = Convert.ToInt32(raw);
                        else
                            state.StringValue = raw.ToString();
                    }
                }

                snapshots.Add(state);
            }

            backup.Originals[tweak.Id] = snapshots;
            SaveBackup(backup);
        }

        foreach (RegistryValueSpec spec in tweak.Values)
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(spec.Hive, RegistryView.Registry64);
            using RegistryKey key = baseKey.CreateSubKey(spec.SubKey, writable: true);
            key.SetValue(spec.ValueName, spec.TargetValue, spec.ValueKind);
        }

        App.Logs.Info($"[Optimisation] Réglage activé : {tweak.Id}");
    }

    public bool RevertTweak(RegistryTweakDefinition tweak)
    {
        TweaksBackupFile backup = LoadBackup();
        if (!backup.Originals.TryGetValue(tweak.Id, out List<SavedValueState>? snapshots))
            return false;

        RestoreSnapshots(snapshots);
        backup.Originals.Remove(tweak.Id);
        SaveBackup(backup);

        App.Logs.Info($"[Optimisation] Réglage restauré : {tweak.Id}");
        return true;
    }

    public int RestoreAllBackedUpTweaks()
    {
        TweaksBackupFile backup = LoadBackup();
        int count = 0;
        var restoredIds = new List<string>();

        foreach (var kvp in backup.Originals)
        {
            try
            {
                RestoreSnapshots(kvp.Value);
                restoredIds.Add(kvp.Key);
                count++;
            }
            catch (Exception ex)
            {
                App.Logs.Info($"[Optimisation] Échec restauration {kvp.Key} : {ex.Message}");
            }
        }

        foreach (string id in restoredIds)
            backup.Originals.Remove(id);

        SaveBackup(backup);
        return count;
    }

    private static void RestoreSnapshots(List<SavedValueState> snapshots)
    {
        foreach (SavedValueState state in snapshots)
        {
            if (!Enum.TryParse(state.Hive, out RegistryHive hive))
                continue;

            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);

            if (!string.IsNullOrEmpty(state.CleanupKeyOnRestore) && !state.ParentKeyExisted)
            {
                baseKey.DeleteSubKeyTree(state.CleanupKeyOnRestore, throwOnMissingSubKey: false);
                continue;
            }

            if (!state.KeyExisted)
            {
                baseKey.DeleteSubKeyTree(state.SubKey, throwOnMissingSubKey: false);
                continue;
            }

            using RegistryKey? key = baseKey.OpenSubKey(state.SubKey, writable: true);
            if (key is null)
                continue;

            if (!state.ValueExisted)
            {
                key.DeleteValue(state.ValueName, throwOnMissingValue: false);
                continue;
            }

            RegistryValueKind kind = Enum.TryParse(state.ValueKind, out RegistryValueKind parsed)
                ? parsed
                : RegistryValueKind.DWord;

            if (kind == RegistryValueKind.DWord)
                key.SetValue(state.ValueName, state.DWordValue ?? 0, RegistryValueKind.DWord);
            else
                key.SetValue(state.ValueName, state.StringValue ?? string.Empty, kind);
        }
    }

    private static bool CheckKeyExists(RegistryKey baseKey, string subKey)
    {
        using RegistryKey? k = baseKey.OpenSubKey(subKey, writable: false);
        return k is not null;
    }

    #endregion

    #region P/Invoke Windows (Corbeille & page de code console OEM)

    private const uint SherbNoConfirmation = 0x00000001;
    private const uint SherbNoProgressUi = 0x00000002;
    private const uint SherbNoSound = 0x00000004;

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public uint cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern int MultiByteToWideChar(
		uint codePage,
		uint dwFlags,
		byte[] lpMultiByteStr,
		int cbMultiByte,
		[Out] char[]? lpWideCharStr,
		int cchWideChar);

    private static (long Size, long Count) QueryRecycleBin()
    {
        try
        {
            var info = new SHQUERYRBINFO
            {
                cbSize = (uint)Marshal.SizeOf<SHQUERYRBINFO>()
            };
            int hr = SHQueryRecycleBinW(null, ref info);
            return hr == 0 ? (Math.Max(0, info.i64Size), Math.Max(0, info.i64NumItems)) : (0, 0);
        }
        catch
        {
            return (0, 0);
        }
    }

    #endregion
}