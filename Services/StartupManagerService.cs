using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using Microsoft.Win32;

namespace Nunute.Services;

public enum StartupSourceType
{
    RegistryUserRun,
    RegistryUserRunOnce,
    RegistryMachineRun,
    RegistryMachineRunOnce,
    RegistryMachineWow64Run,
    FolderUserStartup,
    FolderCommonStartup
}

public sealed class StartupEntryItem : INotifyPropertyChanged
{
    private bool _isEnabled;

    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
    public string Publisher { get; init; } = string.Empty;
    public string LocationLabel { get; init; } = string.Empty;
    public StartupSourceType SourceType { get; init; }
    public bool IsMachineScope { get; init; }
    public bool FileExists { get; init; }
    public string BackupIdentifier { get; init; } = string.Empty;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled != value)
            {
                _isEnabled = value;
                OnPropertyChanged(nameof(IsEnabled));
                OnPropertyChanged(nameof(StatusLabel));
                OnPropertyChanged(nameof(StatusBrush));
            }
        }
    }

    public bool IsFrench { get; init; }

    public string StatusLabel => IsEnabled
        ? (IsFrench ? "Activé" : "Enabled")
        : (IsFrench ? "Désactivé" : "Disabled");

    public Brush StatusBrush => IsEnabled
        ? new SolidColorBrush(Color.FromRgb(34, 197, 94))
        : new SolidColorBrush(Color.FromRgb(148, 163, 184));

    public Brush CommandBrush => FileExists
        ? new SolidColorBrush(Color.FromRgb(148, 163, 184))
        : new SolidColorBrush(Color.FromRgb(245, 158, 11));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public class StartupManagerService
{
    private const string NunuteBackupSubKey = @"Software\Nunute\DisabledStartup";

    private static string DisabledFolderUser =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nunute", "DisabledStartup", "User");

    private static string DisabledFolderCommon =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nunute", "DisabledStartup", "Common");

    public Task<List<StartupEntryItem>> LoadStartupEntriesAsync(bool isFrench)
    {
        return Task.Run(() =>
        {
            var items = new List<StartupEntryItem>();

            // 1. Entrées actives dans le Registre
            ReadRegistryRunKey(items, Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run",
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
                StartupSourceType.RegistryUserRun, false, isFrench ? "Registre Utilisateur (Run)" : "User Registry (Run)", isFrench);

            ReadRegistryRunKey(items, Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
                null,
                StartupSourceType.RegistryUserRunOnce, false, isFrench ? "Registre Utilisateur (RunOnce)" : "User Registry (RunOnce)", isFrench);

            ReadRegistryRunKey(items, Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run",
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
                StartupSourceType.RegistryMachineRun, true, isFrench ? "Registre Système (HKLM Run)" : "System Registry (HKLM Run)", isFrench);

            ReadRegistryRunKey(items, Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\RunOnce",
                null,
                StartupSourceType.RegistryMachineRunOnce, true, isFrench ? "Registre Système (HKLM RunOnce)" : "System Registry (HKLM RunOnce)", isFrench);

            ReadRegistryRunKey(items, Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32",
                StartupSourceType.RegistryMachineWow64Run, true, isFrench ? "Registre Système 32-bit (WOW64)" : "System 32-bit Registry (WOW64)", isFrench);

            // 2. Entrées Registre sauvegardées comme désactivées par Nunute
            ReadNunuteDisabledRegistryBackup(items, Registry.CurrentUser, isFrench);
            ReadNunuteDisabledRegistryBackup(items, Registry.LocalMachine, isFrench);

            // 3. Dossiers Démarrage Windows (actifs + désactivés)
            string userStartupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            string commonStartupDir = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);

            ReadStartupFolder(items, userStartupDir, true, StartupSourceType.FolderUserStartup, false,
                isFrench ? "Dossier Démarrage (Utilisateur)" : "Startup Folder (User)", isFrench);
            ReadStartupFolder(items, DisabledFolderUser, false, StartupSourceType.FolderUserStartup, false,
                isFrench ? "Dossier Démarrage (Utilisateur)" : "Startup Folder (User)", isFrench);

            ReadStartupFolder(items, commonStartupDir, true, StartupSourceType.FolderCommonStartup, true,
                isFrench ? "Dossier Démarrage (Tous)" : "Startup Folder (All Users)", isFrench);
            ReadStartupFolder(items, DisabledFolderCommon, false, StartupSourceType.FolderCommonStartup, true,
                isFrench ? "Dossier Démarrage (Tous)" : "Startup Folder (All Users)", isFrench);

            return items
                .OrderByDescending(i => i.IsEnabled)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        });
    }

    private static void ReadRegistryRunKey(
        List<StartupEntryItem> sink,
        RegistryKey rootHive,
        string subKeyPath,
        string? approvedSubKeyPath,
        StartupSourceType sourceType,
        bool isMachine,
        string locationLabel,
        bool isFrench)
    {
        try
        {
            using RegistryKey? key = rootHive.OpenSubKey(subKeyPath, writable: false);
            if (key is null)
                return;

            using RegistryKey? approvedKey = !string.IsNullOrWhiteSpace(approvedSubKeyPath)
                ? rootHive.OpenSubKey(approvedSubKeyPath, writable: false)
                : null;

            foreach (string valueName in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(valueName))
                    continue;

                string command = key.GetValue(valueName)?.ToString()?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(command))
                    continue;

                bool enabled = true;
                if (approvedKey?.GetValue(valueName) is byte[] rawState && rawState.Length > 0)
                {
                    // Dans StartupApproved, 0x02 ou 0x06 signifie activé ; toute autre valeur indique désactivé
                    enabled = rawState[0] is 0x02 or 0x06;
                }

                string exePath = ExtractExecutablePath(command);
                (string publisher, bool exists) = InspectTargetFile(exePath, isFrench);

                sink.Add(new StartupEntryItem
                {
                    Id = $"{sourceType}:{valueName}",
                    Name = valueName,
                    Command = command,
                    ExecutablePath = exePath,
                    Publisher = publisher,
                    LocationLabel = locationLabel,
                    SourceType = sourceType,
                    IsMachineScope = isMachine,
                    FileExists = exists,
                    BackupIdentifier = valueName,
                    IsEnabled = enabled,
                    IsFrench = isFrench
                });
            }
        }
        catch
        {
            // Ignoré si accès refusé
        }
    }

    private static void ReadNunuteDisabledRegistryBackup(
        List<StartupEntryItem> sink,
        RegistryKey rootHive,
        bool isFrench)
    {
        bool isMachine = rootHive == Registry.LocalMachine;
        try
        {
            using RegistryKey? backupRoot = rootHive.OpenSubKey(NunuteBackupSubKey, writable: false);
            if (backupRoot is null)
                return;

            foreach (string bucketName in backupRoot.GetSubKeyNames())
            {
                if (!Enum.TryParse(bucketName, out StartupSourceType sourceType))
                    continue;

                using RegistryKey? bucketKey = backupRoot.OpenSubKey(bucketName, writable: false);
                if (bucketKey is null)
                    continue;

                string locationLabel = GetLocationLabel(sourceType, isFrench);

                foreach (string valueName in bucketKey.GetValueNames())
                {
                    string command = bucketKey.GetValue(valueName)?.ToString()?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(command))
                        continue;

                    string exePath = ExtractExecutablePath(command);
                    (string publisher, bool exists) = InspectTargetFile(exePath, isFrench);

                    sink.Add(new StartupEntryItem
                    {
                        Id = $"{sourceType}:disabled:{valueName}",
                        Name = valueName,
                        Command = command,
                        ExecutablePath = exePath,
                        Publisher = publisher,
                        LocationLabel = locationLabel,
                        SourceType = sourceType,
                        IsMachineScope = isMachine,
                        FileExists = exists,
                        BackupIdentifier = valueName,
                        IsEnabled = false,
                        IsFrench = isFrench
                    });
                }
            }
        }
        catch
        {
            // Ignoré
        }
    }

    private static void ReadStartupFolder(
        List<StartupEntryItem> sink,
        string folderPath,
        bool isActiveFolder,
        StartupSourceType sourceType,
        bool isMachine,
        string locationLabel,
        bool isFrench)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return;

        string approvedSubKey = isMachine
            ? @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder"
            : @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";
        RegistryKey rootHive = isMachine ? Registry.LocalMachine : Registry.CurrentUser;

        try
        {
            using RegistryKey? approvedKey = isActiveFolder
                ? rootHive.OpenSubKey(approvedSubKey, writable: false)
                : null;

            foreach (string filePath in Directory.EnumerateFiles(folderPath))
            {
                string fileName = Path.GetFileName(filePath);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    continue;

                bool enabled = isActiveFolder;
                if (isActiveFolder && approvedKey?.GetValue(fileName) is byte[] rawState && rawState.Length > 0)
                    enabled = rawState[0] is 0x02 or 0x06;

                string targetPath = filePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                    ? ResolveShortcutTarget(filePath)
                    : filePath;

                string effectiveExe = string.IsNullOrWhiteSpace(targetPath) ? filePath : targetPath;
                (string publisher, bool exists) = InspectTargetFile(effectiveExe, isFrench);

                sink.Add(new StartupEntryItem
                {
                    Id = $"{sourceType}:{filePath}",
                    Name = Path.GetFileNameWithoutExtension(fileName),
                    Command = effectiveExe,
                    ExecutablePath = effectiveExe,
                    Publisher = publisher,
                    LocationLabel = locationLabel,
                    SourceType = sourceType,
                    IsMachineScope = isMachine,
                    FileExists = exists,
                    BackupIdentifier = fileName,
                    IsEnabled = enabled,
                    IsFrench = isFrench
                });
            }
        }
        catch
        {
            // Ignoré
        }
    }

    public bool SetEntryEnabled(StartupEntryItem item, bool enable)
    {
        try
        {
            if (item.SourceType is StartupSourceType.FolderUserStartup or StartupSourceType.FolderCommonStartup)
            {
                bool isCommon = item.SourceType == StartupSourceType.FolderCommonStartup;
                string activeDir = isCommon
                    ? Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
                    : Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                string disabledDir = isCommon ? DisabledFolderCommon : DisabledFolderUser;

                string activeFile = Path.Combine(activeDir, item.BackupIdentifier);
                string disabledFile = Path.Combine(disabledDir, item.BackupIdentifier);

                if (enable)
                {
                    if (File.Exists(disabledFile))
                    {
                        Directory.CreateDirectory(activeDir);
                        File.Move(disabledFile, activeFile, overwrite: true);
                    }
                    SetStartupApprovedState(isCommon ? Registry.LocalMachine : Registry.CurrentUser,
                        @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
                        item.BackupIdentifier, true);
                }
                else
                {
                    if (File.Exists(activeFile))
                    {
                        Directory.CreateDirectory(disabledDir);
                        File.Move(activeFile, disabledFile, overwrite: true);
                    }
                }

                item.IsEnabled = enable;
                return true;
            }

            // Cas Registre Run / RunOnce
            (RegistryKey hive, string activePath, string? approvedPath) = GetRegistryPaths(item.SourceType);
            string backupPath = $@"{NunuteBackupSubKey}\{item.SourceType}";

            if (enable)
            {
                using RegistryKey? backupKey = hive.OpenSubKey(backupPath, writable: true);
                string? savedCmd = backupKey?.GetValue(item.Name)?.ToString();
                if (!string.IsNullOrWhiteSpace(savedCmd))
                {
                    using RegistryKey activeKey = hive.CreateSubKey(activePath, writable: true);
                    activeKey.SetValue(item.Name, savedCmd, RegistryValueKind.String);
                    backupKey!.DeleteValue(item.Name, throwOnMissingValue: false);
                }

                if (!string.IsNullOrWhiteSpace(approvedPath))
                    SetStartupApprovedState(hive, approvedPath, item.Name, true);
            }
            else
            {
                using RegistryKey? activeKey = hive.OpenSubKey(activePath, writable: true);
                string? currentCmd = activeKey?.GetValue(item.Name)?.ToString() ?? item.Command;
                if (!string.IsNullOrWhiteSpace(currentCmd))
                {
                    using RegistryKey backupKey = hive.CreateSubKey(backupPath, writable: true);
                    backupKey.SetValue(item.Name, currentCmd, RegistryValueKind.String);
                    activeKey?.DeleteValue(item.Name, throwOnMissingValue: false);
                }
            }

            item.IsEnabled = enable;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool DeleteEntry(StartupEntryItem item)
    {
        try
        {
            if (item.SourceType is StartupSourceType.FolderUserStartup or StartupSourceType.FolderCommonStartup)
            {
                bool isCommon = item.SourceType == StartupSourceType.FolderCommonStartup;
                string activeDir = isCommon
                    ? Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup)
                    : Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                string disabledDir = isCommon ? DisabledFolderCommon : DisabledFolderUser;

                string activeFile = Path.Combine(activeDir, item.BackupIdentifier);
                string disabledFile = Path.Combine(disabledDir, item.BackupIdentifier);

                if (File.Exists(activeFile))
                    File.Delete(activeFile);
                if (File.Exists(disabledFile))
                    File.Delete(disabledFile);

                return true;
            }

            (RegistryKey hive, string activePath, _) = GetRegistryPaths(item.SourceType);
            using (RegistryKey? activeKey = hive.OpenSubKey(activePath, writable: true))
            {
                activeKey?.DeleteValue(item.Name, throwOnMissingValue: false);
            }

            string backupPath = $@"{NunuteBackupSubKey}\{item.SourceType}";
            using (RegistryKey? backupKey = hive.OpenSubKey(backupPath, writable: true))
            {
                backupKey?.DeleteValue(item.Name, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void SetStartupApprovedState(RegistryKey hive, string approvedPath, string valueName, bool enabled)
    {
        try
        {
            using RegistryKey? key = hive.OpenSubKey(approvedPath, writable: true);
            if (key?.GetValue(valueName) is byte[] existing && existing.Length >= 12)
            {
                existing[0] = enabled ? (byte)0x02 : (byte)0x03;
                key.SetValue(valueName, existing, RegistryValueKind.Binary);
            }
        }
        catch
        {
            // Ignoré
        }
    }

    private static (RegistryKey Hive, string ActivePath, string? ApprovedPath) GetRegistryPaths(StartupSourceType type) =>
        type switch
        {
            StartupSourceType.RegistryUserRun => (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"),
            StartupSourceType.RegistryUserRunOnce => (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", null),
            StartupSourceType.RegistryMachineRun => (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"),
            StartupSourceType.RegistryMachineRunOnce => (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", null),
            StartupSourceType.RegistryMachineWow64Run => (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32"),
            _ => (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", null)
        };

    private static string GetLocationLabel(StartupSourceType type, bool isFrench) =>
        type switch
        {
            StartupSourceType.RegistryUserRun => isFrench ? "Registre Utilisateur (Run)" : "User Registry (Run)",
            StartupSourceType.RegistryUserRunOnce => isFrench ? "Registre Utilisateur (RunOnce)" : "User Registry (RunOnce)",
            StartupSourceType.RegistryMachineRun => isFrench ? "Registre Système (HKLM Run)" : "System Registry (HKLM Run)",
            StartupSourceType.RegistryMachineRunOnce => isFrench ? "Registre Système (HKLM RunOnce)" : "System Registry (HKLM RunOnce)",
            StartupSourceType.RegistryMachineWow64Run => isFrench ? "Registre Système 32-bit (WOW64)" : "System 32-bit Registry (WOW64)",
            StartupSourceType.FolderUserStartup => isFrench ? "Dossier Démarrage (Utilisateur)" : "Startup Folder (User)",
            StartupSourceType.FolderCommonStartup => isFrench ? "Dossier Démarrage (Tous)" : "Startup Folder (All Users)",
            _ => "Startup"
        };

    private static string ExtractExecutablePath(string command)
    {
        if (string.IsNullOrWhiteSpace(command))
            return string.Empty;

        string expanded = Environment.ExpandEnvironmentVariables(command.Trim());
        if (expanded.StartsWith('"'))
        {
            int endQuote = expanded.IndexOf('"', 1);
            if (endQuote > 1)
                return expanded[1..endQuote];
        }

        string[] knownExts = { ".exe", ".bat", ".cmd", ".vbs", ".ps1", ".msc", ".lnk" };
        foreach (string ext in knownExts)
        {
            int idx = expanded.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
            if (idx > 0)
            {
                int end = idx + ext.Length;
                if (end == expanded.Length || char.IsWhiteSpace(expanded[end]) || expanded[end] == '"')
                    return expanded[..end].Trim('"');
            }
        }

        int firstSpace = expanded.IndexOf(' ');
        return firstSpace > 0 ? expanded[..firstSpace] : expanded;
    }

    private static (string Publisher, bool Exists) InspectTargetFile(string path, bool isFrench)
    {
        if (string.IsNullOrWhiteSpace(path))
            return (isFrench ? "Inconnu" : "Unknown", false);

        try
        {
            if (!File.Exists(path))
            {
                // Vérifier dans System32 si seul le nom de l'exécutable est donné (ex: OneDriveSetup.exe / rundll32.exe)
                string sysPath = Path.Combine(Environment.SystemDirectory, Path.GetFileName(path));
                if (!File.Exists(sysPath))
                    return (isFrench ? "Fichier introuvable" : "File not found", false);
                path = sysPath;
            }

            FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(path);
            string company = !string.IsNullOrWhiteSpace(fvi.CompanyName)
                ? fvi.CompanyName.Trim()
                : (!string.IsNullOrWhiteSpace(fvi.FileDescription) ? fvi.FileDescription.Trim() : (isFrench ? "Éditeur non signé" : "Unknown publisher"));
            return (company, true);
        }
        catch
        {
            return (isFrench ? "Inconnu" : "Unknown", File.Exists(path));
        }
    }

    private static string ResolveShortcutTarget(string lnkPath)
    {
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
                return lnkPath;

            object? shell = Activator.CreateInstance(shellType);
            if (shell is null)
                return lnkPath;

            try
            {
                dynamic shortcut = ((dynamic)shell).CreateShortcut(lnkPath);
                string target = shortcut.TargetPath as string ?? string.Empty;
                return string.IsNullOrWhiteSpace(target) ? lnkPath : target;
            }
            finally
            {
                if (Marshal.IsComObject(shell))
                    Marshal.ReleaseComObject(shell);
            }
        }
        catch
        {
            return lnkPath;
        }
    }
}