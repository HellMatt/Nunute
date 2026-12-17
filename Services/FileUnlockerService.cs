using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace Nunute.Services;

public sealed record FileLockScanResult(
    string TargetPath,
    bool IsDirectory,
    int FilesScanned,
    bool WasTruncated,
    List<LockingProcessItem> Processes,
    List<string> Warnings);

public sealed class LockingProcessItem
{
    public int Pid { get; init; }
    public string AppName { get; init; } = string.Empty;
    public string ProcessName { get; init; } = string.Empty;
    public string ServiceShortName { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
    public string AppTypeLabel { get; init; } = string.Empty;
    public uint SessionId { get; init; }
    public bool IsService { get; init; }
    public bool IsExplorer { get; init; }
    public bool IsCritical { get; init; }
    public bool IsSelf { get; init; }
    public bool CanCloseGracefully { get; init; }
    public DateTime? StartTimeUtc { get; init; }

    public string DisplayTitle =>
        !string.IsNullOrWhiteSpace(AppName) ? AppName :
        !string.IsNullOrWhiteSpace(ProcessName) ? ProcessName :
        $"PID {Pid}";

    public string Subtitle
    {
        get
        {
            var parts = new List<string>();
            if (IsService && !string.IsNullOrWhiteSpace(ServiceShortName))
                parts.Add($"Service : {ServiceShortName}");
            if (!string.IsNullOrWhiteSpace(ExecutablePath))
                parts.Add(ExecutablePath);
            else if (!string.IsNullOrWhiteSpace(ProcessName))
                parts.Add($"{ProcessName}.exe");
            return string.Join("  •  ", parts);
        }
    }

    public string BadgeText
    {
        get
        {
            if (IsSelf) return "Nunute";
            if (IsCritical) return "Système protégé";
            if (IsExplorer) return "Explorateur";
            if (IsService) return "Service";
            return AppTypeLabel;
        }
    }

    public string BadgeColorHex
    {
        get
        {
            if (IsSelf || IsCritical) return "#EF4444";
            if (IsExplorer) return "#F59E0B";
            if (IsService) return "#6366F1";
            return "#0284C7";
        }
    }
}

public sealed class FileUnlockerService
{
    private const int ErrorSuccess = 0;
    private const int ErrorMoreData = 234;
    private const int MaxFilesToScan = 1500;
    private const int RegistrationBatchSize = 250;

    private static readonly EnumerationOptions SafeEnumOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = true,
        ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    private static readonly HashSet<string> CriticalProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "dwm", "fontdrvhost", "sihost"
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

    public Task<FileLockScanResult> ScanPathAsync(string rawPath, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            string target = rawPath.Trim().Trim('"');
            bool isDir = Directory.Exists(target);
            bool isFile = File.Exists(target);

            if (!isDir && !isFile)
                throw new FileNotFoundException($"Chemin introuvable : {target}");

            var warnings = new List<string>();
            var filesToCheck = new List<string>();
            bool truncated = false;

            if (isFile)
            {
                filesToCheck.Add(Path.GetFullPath(target));
            }
            else
            {
                try
                {
                    foreach (string file in Directory.EnumerateFiles(target, "*", SafeEnumOptions))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (filesToCheck.Count >= MaxFilesToScan)
                        {
                            truncated = true;
                            warnings.Add($"Dossier volumineux : analyse limitée aux {MaxFilesToScan} premiers fichiers.");
                            break;
                        }
                        filesToCheck.Add(file);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    warnings.Add($"Énumération partielle du dossier : {ex.Message}");
                }
            }

            if (filesToCheck.Count == 0)
            {
                warnings.Add("Aucun fichier trouvé dans ce dossier (Restart Manager ne trace pas directement les répertoires vides).");
                return new FileLockScanResult(target, isDir, 0, truncated, new List<LockingProcessItem>(), warnings);
            }

            var processes = QueryRestartManager(filesToCheck, warnings, ct);
            return new FileLockScanResult(target, isDir, filesToCheck.Count, truncated, processes, warnings);
        }, ct);
    }

    public Task<(bool Ok, string Message)> CloseProcessGracefullyAsync(LockingProcessItem item)
    {
        return Task.Run(() =>
        {
            if (item.IsSelf || item.IsCritical)
                return (false, "Action refusée sur un processus système protégé ou sur Nunute.");

            if (item.IsExplorer)
                return RestartExplorerInternal();

            Process? proc = null;
            try
            {
                proc = Process.GetProcessById(item.Pid);
                var (matches, err) = VerifyProcessIdentity(proc, item);
                if (!matches)
                    return (false, err);

                if (proc.MainWindowHandle == IntPtr.Zero)
                    return (false, $"'{item.DisplayTitle}' n'a pas de fenêtre principale. Utilisez « Forcer l'arrêt » ou « Arrêter le service ».");

                if (!proc.CloseMainWindow())
                    return (false, $"Windows n'a pas pu demander la fermeture propre de '{item.DisplayTitle}'.");

                bool exited = proc.WaitForExit(3500);
                App.Logs.Info($"[Débloqueur] Fermeture propre de {item.DisplayTitle} (PID {item.Pid}) : {(exited ? "OK" : "toujours actif")}.");

                return exited
                    ? (true, $"'{item.DisplayTitle}' (PID {item.Pid}) a été fermé proprement.")
                    : (false, $"'{item.DisplayTitle}' est toujours ouvert (boîte de dialogue d'enregistrement ou blocage).");
            }
            catch (ArgumentException)
            {
                return (true, $"Le processus PID {item.Pid} est déjà fermé.");
            }
            catch (Exception ex)
            {
                return (false, $"Erreur lors de la fermeture : {ex.Message}");
            }
            finally
            {
                proc?.Dispose();
            }
        });
    }

    public Task<(bool Ok, string Message)> ForceKillProcessAsync(LockingProcessItem item)
    {
        return Task.Run(() =>
        {
            if (item.IsSelf || item.IsCritical)
                return (false, "Action refusée sur un processus système protégé ou sur Nunute.");

            if (item.IsExplorer)
                return RestartExplorerInternal();

            Process? proc = null;
            try
            {
                proc = Process.GetProcessById(item.Pid);
                var (matches, err) = VerifyProcessIdentity(proc, item);
                if (!matches)
                    return (false, err);

                proc.Kill(entireProcessTree: false);
                bool exited = proc.WaitForExit(3500);
                App.Logs.Info($"[Débloqueur] Arrêt forcé de {item.DisplayTitle} (PID {item.Pid}) : {(exited ? "OK" : "en cours")}.");

                return exited
                    ? (true, $"'{item.DisplayTitle}' (PID {item.Pid}) a été arrêté.")
                    : (false, $"Arrêt demandé pour PID {item.Pid}, mais le processus met plus de 3,5 s à se terminer.");
            }
            catch (ArgumentException)
            {
                return (true, $"Le processus PID {item.Pid} est déjà fermé.");
            }
            catch (Exception ex)
            {
                return (false, $"Impossible d'arrêter le processus : {ex.Message}");
            }
            finally
            {
                proc?.Dispose();
            }
        });
    }

    public async Task<(bool Ok, string Message)> StopLockingServiceAsync(LockingProcessItem item, CancellationToken ct)
    {
        if (!item.IsService || string.IsNullOrWhiteSpace(item.ServiceShortName))
            return (false, "Cet élément n'est pas identifié comme un service Windows.");

        if (!IsAdministrator())
            return (false, "Droits administrateur requis pour arrêter un service Windows.");

        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "sc.exe"),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("stop");
        psi.ArgumentList.Add(item.ServiceShortName);

        using var proc = Process.Start(psi);
        if (proc is null)
            return (false, "Impossible de lancer sc.exe.");

        await proc.WaitForExitAsync(ct);
        await Task.Delay(800, ct);

        App.Logs.Info($"[Débloqueur] sc stop {item.ServiceShortName} (code {proc.ExitCode}).");
        return proc.ExitCode == 0
            ? (true, $"Arrêt du service '{item.ServiceShortName}' envoyé. Relancez l'analyse pour vérifier.")
            : (false, $"sc stop '{item.ServiceShortName}' a retourné le code {proc.ExitCode}.");
    }

    public Task<(bool Ok, string Message)> DeleteUnlockedFileAsync(string rawPath)
    {
        return Task.Run(() =>
        {
            string target = rawPath.Trim().Trim('"');
            if (!File.Exists(target))
                return (false, "Le fichier n'existe déjà plus.");

            try
            {
                File.Delete(target);
                App.Logs.Info($"[Débloqueur] Fichier supprimé : {target}");
                return (true, $"Fichier supprimé : {Path.GetFileName(target)}");
            }
            catch (Exception ex)
            {
                return (false, $"Suppression impossible : {ex.Message}");
            }
        });
    }

    public void OpenContainingFolder(string rawPath)
    {
        string target = rawPath.Trim().Trim('"');
        if (File.Exists(target))
        {
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            psi.ArgumentList.Add($"/select,{target}");
            Process.Start(psi);
        }
        else if (Directory.Exists(target))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true });
        }
    }

    private static List<LockingProcessItem> QueryRestartManager(
        List<string> files,
        List<string> warnings,
        CancellationToken ct)
    {
        var results = new List<LockingProcessItem>();
        string sessionKey = Guid.NewGuid().ToString("N");

        int startRes = RmStartSession(out uint sessionHandle, 0, sessionKey);
        if (startRes != ErrorSuccess)
        {
            warnings.Add($"Impossible d'ouvrir une session Restart Manager (code Win32 : {startRes}).");
            return results;
        }

        try
        {
            for (int i = 0; i < files.Count; i += RegistrationBatchSize)
            {
                ct.ThrowIfCancellationRequested();
                string[] batch = files.Skip(i).Take(RegistrationBatchSize).ToArray();
                int regRes = RmRegisterResources(sessionHandle, (uint)batch.Length, batch, 0, null, 0, null);
                if (regRes != ErrorSuccess)
                    warnings.Add($"Lot de fichiers {i / RegistrationBatchSize + 1} ignoré (code Win32 : {regRes}).");
            }

            uint pnProcInfoNeeded = 0;
            uint pnProcInfo = 0;
            uint rebootReasons = 0;
            RM_PROCESS_INFO[]? processInfos = null;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                int listRes = RmGetList(sessionHandle, out pnProcInfoNeeded, ref pnProcInfo, processInfos, ref rebootReasons);

                if (listRes == ErrorSuccess)
                    break;

                if (listRes == ErrorMoreData && pnProcInfoNeeded > 0)
                {
                    processInfos = new RM_PROCESS_INFO[pnProcInfoNeeded];
                    pnProcInfo = pnProcInfoNeeded;
                    continue;
                }

                warnings.Add($"Lecture des verrous incomplète (code Win32 : {listRes}).");
                return results;
            }

            if (processInfos is null || pnProcInfo == 0)
                return results;

            int selfPid = Environment.ProcessId;
            var seenPids = new HashSet<int>();

            for (int i = 0; i < pnProcInfo; i++)
            {
                RM_PROCESS_INFO info = processInfos[i];
                int pid = info.Process.dwProcessId;
                if (!seenPids.Add(pid))
                    continue;

                string procName = string.Empty;
                string exePath = string.Empty;
                bool canCloseGracefully = false;

                try
                {
                    using var p = Process.GetProcessById(pid);
                    procName = p.ProcessName;
                    canCloseGracefully = p.MainWindowHandle != IntPtr.Zero;
                    try { exePath = p.MainModule?.FileName ?? string.Empty; } catch { }
                }
                catch { }

                bool isSelf = pid == selfPid;
                bool isExplorer = info.ApplicationType == RM_APP_TYPE.RmExplorer ||
                                  procName.Equals("explorer", StringComparison.OrdinalIgnoreCase);
                bool isService = info.ApplicationType == RM_APP_TYPE.RmService ||
                                 !string.IsNullOrWhiteSpace(info.strServiceShortName);
                bool isCritical = info.ApplicationType == RM_APP_TYPE.RmCritical ||
                                  pid <= 4 ||
                                  CriticalProcessNames.Contains(procName);

                results.Add(new LockingProcessItem
                {
                    Pid = pid,
                    AppName = info.strAppName?.Trim() ?? string.Empty,
                    ProcessName = procName,
                    ServiceShortName = info.strServiceShortName?.Trim() ?? string.Empty,
                    ExecutablePath = exePath,
                    AppTypeLabel = MapAppType(info.ApplicationType),
                    SessionId = info.TSSessionId,
                    IsService = isService,
                    IsExplorer = isExplorer,
                    IsCritical = isCritical,
                    IsSelf = isSelf,
                    CanCloseGracefully = canCloseGracefully || isExplorer,
                    StartTimeUtc = FileTimeToUtc(info.Process.ProcessStartTime)
                });
            }
        }
        finally
        {
            RmEndSession(sessionHandle);
        }

        return results
            .OrderBy(p => p.IsCritical || p.IsSelf)
            .ThenBy(p => p.DisplayTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static (bool Ok, string Message) RestartExplorerInternal()
    {
        try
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

            Thread.Sleep(1000);

            if (Process.GetProcessesByName("explorer").Length == 0)
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }

            App.Logs.Info("[Débloqueur] explorer.exe redémarré.");
            return (true, "L'Explorateur Windows a été redémarré proprement.");
        }
        catch (Exception ex)
        {
            return (false, $"Échec du redémarrage de l'Explorateur : {ex.Message}");
        }
    }

    private static (bool Matches, string Error) VerifyProcessIdentity(Process proc, LockingProcessItem item)
    {
        if (!item.StartTimeUtc.HasValue)
            return (true, string.Empty);

        try
        {
            DateTime actual = proc.StartTime.ToUniversalTime();
            if (Math.Abs((actual - item.StartTimeUtc.Value).TotalSeconds) > 2)
                return (false, $"Le PID {item.Pid} a été réattribué à un autre processus. Relancez l'analyse.");
        }
        catch
        {
            // Accès refusé à StartTime (session/droits) : on ne bloque pas l'utilisateur
        }

        return (true, string.Empty);
    }

    private static DateTime? FileTimeToUtc(FILETIME ft)
    {
        try
        {
            long raw = ((long)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
            return raw > 0 ? DateTime.FromFileTimeUtc(raw) : null;
        }
        catch
        {
            return null;
        }
    }

    private static string MapAppType(RM_APP_TYPE type) => type switch
    {
        RM_APP_TYPE.RmMainWindow => "Application",
        RM_APP_TYPE.RmOtherWindow => "Fenêtre",
        RM_APP_TYPE.RmService => "Service",
        RM_APP_TYPE.RmExplorer => "Explorateur",
        RM_APP_TYPE.RmConsole => "Console",
        RM_APP_TYPE.RmCritical => "Système",
        _ => "Processus"
    };

    private enum RM_APP_TYPE
    {
        RmUnknownApp = 0,
        RmMainWindow = 1,
        RmOtherWindow = 2,
        RmService = 3,
        RmExplorer = 4,
        RmConsole = 5,
        RmCritical = 1000
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RM_UNIQUE_PROCESS
    {
        public int dwProcessId;
        public FILETIME ProcessStartTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RM_PROCESS_INFO
    {
        public RM_UNIQUE_PROCESS Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string strServiceShortName;
        public RM_APP_TYPE ApplicationType;
        public uint AppStatus;
        public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, string strSessionKey);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint pSessionHandle);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(
        uint pSessionHandle,
        uint nFiles,
        string[] rgsFileNames,
        uint nApplications,
        [In] RM_UNIQUE_PROCESS[]? rgApplications,
        uint nServices,
        string[]? rgsServiceNames);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmGetList(
        uint dwSessionHandle,
        out uint pnProcInfoNeeded,
        ref uint pnProcInfo,
        [In, Out] RM_PROCESS_INFO[]? rgAffectedApps,
        ref uint lpdwRebootReasons);
}