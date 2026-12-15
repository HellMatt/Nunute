using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace Nunute.Services;

public enum RepairTaskExecutionState
{
    Idle,
    Running,
    Success,
    WarningOrError
}

public sealed class WindowsRepairTaskItem : INotifyPropertyChanged
{
    private bool _isChecked;
    private RepairTaskExecutionState _state = RepairTaskExecutionState.Idle;

    public string Id { get; init; } = string.Empty;
    public string CategoryId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string CommandPreview { get; init; } = string.Empty;
    public bool IsRecommended { get; init; }
    public bool RequiresAdmin { get; init; } = true;
    public Func<Action<string>, CancellationToken, Task<int>> Executor { get; init; } =
        (_, _) => Task.FromResult(0);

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

    public RepairTaskExecutionState State
    {
        get => _state;
        set
        {
            if (_state != value)
            {
                _state = value;
                OnPropertyChanged(nameof(State));
                OnPropertyChanged(nameof(StateGlyph));
            }
        }
    }

    public string StateGlyph => State switch
    {
        RepairTaskExecutionState.Running => "⏳",
        RepairTaskExecutionState.Success => "✅",
        RepairTaskExecutionState.WarningOrError => "⚠️",
        _ => string.Empty
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class WindowsRepairCategoryGroup : INotifyPropertyChanged
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string IconGlyph { get; init; } = "🛠️";
    public ObservableCollection<WindowsRepairTaskItem> Tasks { get; } = new();

    public bool? IsGroupChecked
    {
        get
        {
            if (Tasks.Count == 0)
                return false;
            int checkedCount = Tasks.Count(t => t.IsChecked);
            if (checkedCount == 0)
                return false;
            if (checkedCount == Tasks.Count)
                return true;
            return null;
        }
    }

    public void RefreshState() =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsGroupChecked)));

    public event PropertyChangedEventHandler? PropertyChanged;
}

public class WindowsRepairService
{
    static WindowsRepairService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public List<WindowsRepairCategoryGroup> CreateDefaultCategories(bool isFrench)
    {
        // 1. Intégrité du système Windows (DISM & SFC)
        var sysGroup = new WindowsRepairCategoryGroup
        {
            Id = "system_integrity",
            Title = isFrench ? "Intégrité Système (DISM & SFC)" : "System Integrity (DISM & SFC)",
            IconGlyph = "🛡️"
        };

        sysGroup.Tasks.Add(new WindowsRepairTaskItem
        {
            Id = "dism_check",
            CategoryId = sysGroup.Id,
            Title = isFrench ? "Vérification rapide de l'image (DISM CheckHealth)" : "Quick image check (DISM CheckHealth)",
            Description = isFrench ? "Vérifie instantanément si le magasin de composants Windows est marqué comme corrompu." : "Instantly checks if the Windows component store is flagged as corrupted.",
            CommandPreview = "DISM /Online /Cleanup-Image /CheckHealth",
            IsRecommended = false,
            IsChecked = false,
            Executor = (log, ct) => RunCmdProcessAsync("DISM.exe /Online /Cleanup-Image /CheckHealth", log, ct)
        });

        sysGroup.Tasks.Add(new WindowsRepairTaskItem
        {
            Id = "dism_restore",
            CategoryId = sysGroup.Id,
            Title = isFrench ? "Réparer l'image Windows (DISM RestoreHealth)" : "Repair Windows image (DISM RestoreHealth)",
            Description = isFrench ? "Répare automatiquement les fichiers du magasin WinSxS via Windows Update." : "Automatically repairs WinSxS component store corruption via Windows Update.",
            CommandPreview = "DISM /Online /Cleanup-Image /RestoreHealth",
            IsRecommended = true,
            IsChecked = true,
            Executor = (log, ct) => RunCmdProcessAsync("DISM.exe /Online /Cleanup-Image /RestoreHealth", log, ct)
        });

        sysGroup.Tasks.Add(new WindowsRepairTaskItem
        {
            Id = "sfc_scannow",
            CategoryId = sysGroup.Id,
            Title = isFrench ? "Contrôle des fichiers système (sfc /scannow)" : "System File Checker (sfc /scannow)",
            Description = isFrench ? "Analyse l'intégrité de tous les fichiers système protégés et remplace les versions corrompues." : "Scans integrity of all protected system files and replaces corrupted versions.",
            CommandPreview = "sfc /scannow",
            IsRecommended = true,
            IsChecked = true,
            Executor = (log, ct) => RunCmdProcessAsync("sfc.exe /scannow", log, ct)
        });

        sysGroup.Tasks.Add(new WindowsRepairTaskItem
        {
            Id = "dism_cleanup",
            CategoryId = sysGroup.Id,
            Title = isFrench ? "Nettoyer les composants WinSxS obsolètes" : "Clean up superseded WinSxS components",
            Description = isFrench ? "Supprime les anciennes versions de composants remplacées par les mises à jour cumulatives." : "Removes older versions of components superseded by cumulative updates.",
            CommandPreview = "DISM /Online /Cleanup-Image /StartComponentCleanup",
            IsRecommended = false,
            IsChecked = false,
            Executor = (log, ct) => RunCmdProcessAsync("DISM.exe /Online /Cleanup-Image /StartComponentCleanup", log, ct)
        });

        // 2. Réseau & Connectivité
        var netGroup = new WindowsRepairCategoryGroup
        {
            Id = "network_repair",
            Title = isFrench ? "Réseau & Connectivité" : "Network & Connectivity",
            IconGlyph = "🌐"
        };

        netGroup.Tasks.Add(new WindowsRepairTaskItem
        {
            Id = "flush_dns",
            CategoryId = netGroup.Id,
            Title = isFrench ? "Vider le cache DNS (FlushDNS)" : "Flush DNS resolver cache",
            Description = isFrench ? "Purge les entrées DNS mises en cache localement." : "Purges locally cached DNS resolution entries.",
            CommandPreview = "ipconfig /flushdns",
            IsRecommended = true,
            IsChecked = true,
            RequiresAdmin = false,
            Executor = (log, ct) => RunCmdProcessAsync("ipconfig.exe /flushdns", log, ct)
        });

        netGroup.Tasks.Add(new WindowsRepairTaskItem
        {
            Id = "renew_dhcp",
            CategoryId = netGroup.Id,
            Title = isFrench ? "Renouveler le bail IP DHCP (Release / Renew)" : "Renew DHCP IP lease (Release / Renew)",
            Description = isFrench ? "Libère puis redemande une configuration IP au serveur DHCP." : "Releases and requests a fresh IP configuration from DHCP.",
            CommandPreview = "ipconfig /release && ipconfig /renew",
            IsRecommended = false,
            IsChecked = false,
            RequiresAdmin = false,
            Executor = (log, ct) => RunCmdProcessAsync("ipconfig.exe /release && ipconfig.exe /renew", log, ct)
        });

        netGroup.Tasks.Add(new WindowsRepairTaskItem
        {
            Id = "reset_winsock",
            CategoryId = netGroup.Id,
            Title = isFrench ? "Réinitialiser le catalogue Winsock" : "Reset Winsock catalog",
            Description = isFrench ? "Remet à zéro les sockets réseau Windows (redémarrage conseillé ensuite)." : "Resets Windows network sockets to clean state (reboot recommended afterward).",
            CommandPreview = "netsh winsock reset",
            IsRecommended = true,
            IsChecked = true,
            Executor = (log, ct) => RunCmdProcessAsync("netsh.exe winsock reset", log, ct)
        });

        netGroup.Tasks.Add(new WindowsRepairTaskItem
        {
            Id = "reset_tcpip",
            CategoryId = netGroup.Id,
            Title = isFrench ? "Réinitialiser la pile TCP/IP" : "Reset TCP/IP stack",
            Description = isFrench ? "Réécrit les clés Registre TCP/IP par défaut de Windows." : "Rewrites default Windows TCP/IP registry parameters.",
            CommandPreview = "netsh int ip reset",
            IsRecommended = false,
            IsChecked = false,
            Executor = (log, ct) => RunCmdProcessAsync("netsh.exe int ip reset", log, ct)
        });

        // 3. Services & Composants Windows
        var svcGroup = new WindowsRepairCategoryGroup
        {
            Id = "services_components",
            Title = isFrench ? "Services & Composants Windows" : "Windows Services & Components",
            IconGlyph = "⚙️"
        };

        svcGroup.Tasks.Add(new WindowsRepairTaskItem
        {
            Id = "reset_wu",
            CategoryId = svcGroup.Id,
            Title = isFrench ? "Réinitialiser les services Windows Update" : "Reset Windows Update services & cache",
            Description = isFrench ? "Arrête wuauserv/bits/cryptsvc, réinitialise SoftwareDistribution et redémarre les services." : "Stops wuauserv/bits/cryptsvc, resets SoftwareDistribution folder and restarts services.",
            CommandPreview = "net stop wuauserv/bits + reset SoftwareDistribution",
            IsRecommended = false,
            IsChecked = false,
            Executor = (log, ct) => ResetWindowsUpdateAsync(isFrench, log, ct)
        });

        svcGroup.Tasks.Add(new WindowsRepairTaskItem
        {
            Id = "reset_spooler",
            CategoryId = svcGroup.Id,
            Title = isFrench ? "Débloquer le spouleur d'impression" : "Reset Print Spooler & clear queue",
            Description = isFrench ? "Arrête le service Spooler, vide la file d'attente bloquée et relance le service." : "Stops Print Spooler service, clears stuck print jobs, and restarts it.",
            CommandPreview = "net stop spooler + del PRINTERS\\* + net start spooler",
            IsRecommended = false,
            IsChecked = false,
            Executor = (log, ct) => ResetPrintSpoolerAsync(isFrench, log, ct)
        });

        svcGroup.Tasks.Add(new WindowsRepairTaskItem
        {
            Id = "rebuild_icon_cache",
            CategoryId = svcGroup.Id,
            Title = isFrench ? "Reconstruire le cache des icônes Windows" : "Rebuild Windows icon cache",
            Description = isFrench ? "Actualise les associations d'icônes et le cache de l'Explorateur via ie4uinit." : "Refreshes shell icon associations and Explorer cache via ie4uinit.",
            CommandPreview = "ie4uinit.exe -show",
            IsRecommended = false,
            IsChecked = false,
            RequiresAdmin = false,
            Executor = (log, ct) => RunCmdProcessAsync("ie4uinit.exe -show", log, ct)
        });

        return new List<WindowsRepairCategoryGroup>
        {
            sysGroup,
            netGroup,
            svcGroup
        };
    }

    private static async Task<int> ResetWindowsUpdateAsync(bool isFrench, Action<string> log, CancellationToken ct)
    {
        string[] services = { "wuauserv", "cryptSvc", "bits", "msiserver" };
        foreach (string svc in services)
        {
            ct.ThrowIfCancellationRequested();
            await RunCmdProcessAsync($"net.exe stop {svc} /y", log, ct);
        }

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string softDist = Path.Combine(winDir, "SoftwareDistribution");
        string catRoot = Path.Combine(winDir, "System32", "catroot2");
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");

        TryRenameFolder(softDist, $"{softDist}.bak_{stamp}", isFrench, log);
        TryRenameFolder(catRoot, $"{catRoot}.bak_{stamp}", isFrench, log);

        int lastCode = 0;
        foreach (string svc in services.Reverse())
        {
            ct.ThrowIfCancellationRequested();
            int code = await RunCmdProcessAsync($"net.exe start {svc}", log, ct);
            if (code != 0)
                lastCode = code;
        }

        return lastCode;
    }

    private static async Task<int> ResetPrintSpoolerAsync(bool isFrench, Action<string> log, CancellationToken ct)
    {
        await RunCmdProcessAsync("net.exe stop spooler /y", log, ct);

        string printersDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "spool",
            "PRINTERS");

        if (Directory.Exists(printersDir))
        {
            int removed = 0;
            foreach (string file in Directory.EnumerateFiles(printersDir))
            {
                try
                {
                    File.Delete(file);
                    removed++;
                }
                catch
                {
                    // Ignoré
                }
            }
            log(isFrench
                ? $"[Spooler] {removed} fichier(s) supprimé(s) dans {printersDir}"
                : $"[Spooler] {removed} queued file(s) removed from {printersDir}");
        }

        return await RunCmdProcessAsync("net.exe start spooler", log, ct);
    }

    private static void TryRenameFolder(string sourcePath, string destPath, bool isFrench, Action<string> log)
    {
        try
        {
            if (Directory.Exists(sourcePath))
            {
                Directory.Move(sourcePath, destPath);
                log(isFrench
                    ? $"Dossier renommé : {sourcePath} -> {Path.GetFileName(destPath)}"
                    : $"Folder renamed: {sourcePath} -> {Path.GetFileName(destPath)}");
            }
        }
        catch (Exception ex)
        {
            log($"[Info] {sourcePath} : {ex.Message}");
        }
    }

    private static async Task<int> RunCmdProcessAsync(string command, Action<string> log, CancellationToken ct)
    {
        int oemCodePage = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
        Encoding oemEncoding = Encoding.GetEncoding(oemCodePage);

        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c {command}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = oemEncoding,
            StandardErrorEncoding = oemEncoding
        };

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

        void HandleLine(string? raw)
        {
            if (raw is null)
                return;

            // Nettoyer les éventuels octets nuls UTF-16LE émis par sfc.exe
            string clean = raw.Replace("\0", string.Empty).TrimEnd();
            if (!string.IsNullOrWhiteSpace(clean))
                log(clean);
        }

        process.OutputDataReceived += (_, e) => HandleLine(e.Data);
        process.ErrorDataReceived += (_, e) => HandleLine(e.Data);

        if (!process.Start())
            return -1;

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using CancellationTokenRegistration reg = ct.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Ignoré
            }
        });

        await process.WaitForExitAsync(ct);
        return process.ExitCode;
    }
}