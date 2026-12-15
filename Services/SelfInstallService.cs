using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace Nunute.Services;

public enum SelfInstallLocationKind
{
    AppData,
    ProgramFiles
}

public sealed record ExistingInstallationInfo(
    bool IsInstalled,
    SelfInstallLocationKind LocationKind,
    string InstalledDir,
    string InstalledExePath);

public sealed record SelfInstallResult(
    bool Success,
    string InstalledExePath,
    string ErrorMessage = "",
    bool RequiresAppShutdown = false);

public class SelfInstallService
{
    public static string GetTargetDirectory(SelfInstallLocationKind kind) =>
        kind == SelfInstallLocationKind.ProgramFiles
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Nunute")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Nunute");

    public static ExistingInstallationInfo DetectExistingInstallation()
    {
        string pfDir = GetTargetDirectory(SelfInstallLocationKind.ProgramFiles);
        string pfExe = Path.Combine(pfDir, "Nunute.exe");
        if (File.Exists(pfExe))
            return new ExistingInstallationInfo(true, SelfInstallLocationKind.ProgramFiles, pfDir, pfExe);

        string adDir = GetTargetDirectory(SelfInstallLocationKind.AppData);
        string adExe = Path.Combine(adDir, "Nunute.exe");
        if (File.Exists(adExe))
            return new ExistingInstallationInfo(true, SelfInstallLocationKind.AppData, adDir, adExe);

        return new ExistingInstallationInfo(false, SelfInstallLocationKind.AppData, string.Empty, string.Empty);
    }

    public static bool IsCurrentlyAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsMultiFileBuild(string sourceDir) =>
        File.Exists(Path.Combine(sourceDir, "Nunute.dll")) &&
        File.Exists(Path.Combine(sourceDir, "Nunute.runtimeconfig.json"));

    public Task<SelfInstallResult> InstallNunuteAsync(
        SelfInstallLocationKind locationKind,
        bool createDesktopShortcut)
    {
        return Task.Run(() =>
        {
            string? currentExe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
                return new SelfInstallResult(false, string.Empty, "Exécutable Nunute introuvable.");

            string sourceDir = Path.GetDirectoryName(currentExe) ?? string.Empty;
            string targetDir = GetTargetDirectory(locationKind);
            string targetExe = Path.Combine(targetDir, "Nunute.exe");
            bool multiFile = IsMultiFileBuild(sourceDir);

            if (string.Equals(
                Path.GetFullPath(currentExe),
                Path.GetFullPath(targetExe),
                StringComparison.OrdinalIgnoreCase))
            {
                if (createDesktopShortcut)
                    CreateDesktopShortcut(targetExe, targetDir);

                return new SelfInstallResult(true, targetExe);
            }

            if (locationKind == SelfInstallLocationKind.ProgramFiles && !IsCurrentlyAdministrator())
            {
                return InstallElevatedViaPowerShell(currentExe, sourceDir, targetDir, targetExe, multiFile, createDesktopShortcut);
            }

            try
            {
                Directory.CreateDirectory(targetDir);

                if (multiFile)
                {
                    CopyRuntimeDirectory(sourceDir, targetDir);
                }
                else
                {
                    File.Copy(currentExe, targetExe, overwrite: true);

                    string sourceAssets = Path.Combine(sourceDir, "Assets");
                    if (Directory.Exists(sourceAssets))
                        CopyDirectoryRecursive(sourceAssets, Path.Combine(targetDir, "Assets"));
                }

                RegisterWindowsUninstallEntry(
                    locationKind == SelfInstallLocationKind.ProgramFiles ? Registry.LocalMachine : Registry.CurrentUser,
                    targetDir,
                    targetExe);

                if (createDesktopShortcut)
                    CreateDesktopShortcut(targetExe, targetDir);

                return new SelfInstallResult(true, targetExe);
            }
            catch (Exception ex)
            {
                return new SelfInstallResult(false, targetExe, ex.Message);
            }
        });
    }

    public Task<SelfInstallResult> UninstallNunuteAsync(ExistingInstallationInfo installation)
    {
        return Task.Run(() =>
        {
            if (!installation.IsInstalled || string.IsNullOrWhiteSpace(installation.InstalledDir))
                return new SelfInstallResult(false, string.Empty, "Aucune installation détectée.");

            string? currentExe = Environment.ProcessPath;
            bool isRunningFromInstalledDir = !string.IsNullOrWhiteSpace(currentExe) &&
                Path.GetFullPath(currentExe).StartsWith(
                    Path.GetFullPath(installation.InstalledDir).TrimEnd('\\') + "\\",
                    StringComparison.OrdinalIgnoreCase);

            RemoveDesktopShortcut();

            // Si l'utilisateur a lancé Nunute depuis le dossier installé lui-même, planifier la suppression juste après fermeture
            if (isRunningFromInstalledDir)
            {
                RemoveWindowsUninstallEntry(
                    installation.LocationKind == SelfInstallLocationKind.ProgramFiles
                        ? Registry.LocalMachine
                        : Registry.CurrentUser);

                ScheduleDeferredFolderRemoval(
                    installation.InstalledDir,
                    elevate: installation.LocationKind == SelfInstallLocationKind.ProgramFiles && !IsCurrentlyAdministrator());

                return new SelfInstallResult(true, installation.InstalledExePath, RequiresAppShutdown: true);
            }

            if (installation.LocationKind == SelfInstallLocationKind.ProgramFiles && !IsCurrentlyAdministrator())
            {
                return UninstallElevatedViaPowerShell(installation.InstalledDir, installation.InstalledExePath);
            }

            try
            {
                RemoveWindowsUninstallEntry(
                    installation.LocationKind == SelfInstallLocationKind.ProgramFiles
                        ? Registry.LocalMachine
                        : Registry.CurrentUser);

                if (Directory.Exists(installation.InstalledDir))
                    Directory.Delete(installation.InstalledDir, recursive: true);

                return new SelfInstallResult(true, installation.InstalledExePath);
            }
            catch (Exception ex)
            {
                return new SelfInstallResult(false, installation.InstalledExePath, ex.Message);
            }
        });
    }

    private static void ScheduleDeferredFolderRemoval(string targetDir, bool elevate)
    {
        try
        {
            string escDir = targetDir.Replace("\"", "\\\"");
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c timeout /t 2 /nobreak >nul & rmdir /s /q \"{escDir}\"",
                UseShellExecute = elevate,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };

            if (elevate)
                psi.Verb = "runas";

            Process.Start(psi);
        }
        catch
        {
            // Ignoré
        }
    }

    private static SelfInstallResult UninstallElevatedViaPowerShell(string targetDir, string targetExe)
    {
        try
        {
            string escDir = targetDir.Replace("'", "''");
            string script =
                $"$ErrorActionPreference='SilentlyContinue'; " +
                $"Remove-Item -Path 'HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Nunute' -Recurse -Force; " +
                $"if (Test-Path '{escDir}') {{ Remove-Item -Path '{escDir}' -Recurse -Force }};";

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{script}\"",
                UseShellExecute = true,
                Verb = "runas"
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
                return new SelfInstallResult(false, targetExe, "Élévation UAC annulée.");

            proc.WaitForExit();
            if (Directory.Exists(targetDir))
                return new SelfInstallResult(false, targetExe, "Impossible de supprimer le dossier Program Files\\Nunute.");

            return new SelfInstallResult(true, targetExe);
        }
        catch (Exception ex)
        {
            return new SelfInstallResult(false, targetExe, ex.Message);
        }
    }

    private static void CopyRuntimeDirectory(string sourceDir, string targetDir)
    {
        foreach (string file in Directory.EnumerateFiles(sourceDir))
        {
            if (Path.GetExtension(file).Equals(".pdb", StringComparison.OrdinalIgnoreCase))
                continue;

            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
        }

        foreach (string subDir in Directory.EnumerateDirectories(sourceDir))
            CopyDirectoryRecursive(subDir, Path.Combine(targetDir, Path.GetFileName(subDir)));
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);

        foreach (string file in Directory.EnumerateFiles(sourceDir))
        {
            if (Path.GetExtension(file).Equals(".pdb", StringComparison.OrdinalIgnoreCase))
                continue;

            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        }

        foreach (string subDir in Directory.EnumerateDirectories(sourceDir))
            CopyDirectoryRecursive(subDir, Path.Combine(destDir, Path.GetFileName(subDir)));
    }

    private static SelfInstallResult InstallElevatedViaPowerShell(
        string sourceExe,
        string sourceDir,
        string targetDir,
        string targetExe,
        bool multiFile,
        bool createDesktopShortcut)
    {
        try
        {
            string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.5.0";
            string escSrc = sourceExe.Replace("'", "''");
            string escSrcDir = sourceDir.Replace("'", "''");
            string escDir = targetDir.Replace("'", "''");
            string escExe = targetExe.Replace("'", "''");

            string copyStep = multiFile
                ? $"Get-ChildItem -Path '{escSrcDir}' -Exclude '*.pdb' | Copy-Item -Destination '{escDir}' -Recurse -Force; "
                : $"Copy-Item -Path '{escSrc}' -Destination '{escExe}' -Force; " +
                  $"if (Test-Path '{escSrcDir}\\Assets') {{ Copy-Item -Path '{escSrcDir}\\Assets' -Destination '{escDir}\\Assets' -Recurse -Force }}; ";

            string script =
                $"$ErrorActionPreference='Stop'; " +
                $"New-Item -ItemType Directory -Path '{escDir}' -Force | Out-Null; " +
                copyStep +
                $"$reg='HKLM:\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Nunute'; " +
                $"New-Item -Path $reg -Force | Out-Null; " +
                $"Set-ItemProperty -Path $reg -Name 'DisplayName' -Value 'Nunute'; " +
                $"Set-ItemProperty -Path $reg -Name 'DisplayVersion' -Value '{version}'; " +
                $"Set-ItemProperty -Path $reg -Name 'Publisher' -Value 'HellMatt'; " +
                $"Set-ItemProperty -Path $reg -Name 'InstallLocation' -Value '{escDir}'; " +
                $"Set-ItemProperty -Path $reg -Name 'DisplayIcon' -Value '{escExe},0'; " +
                $"Set-ItemProperty -Path $reg -Name 'UninstallString' -Value 'cmd.exe /c rmdir /s /q \"{escDir}\"';";

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{script}\"",
                UseShellExecute = true,
                Verb = "runas"
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
                return new SelfInstallResult(false, targetExe, "Élévation UAC annulée.");

            proc.WaitForExit();
            if (proc.ExitCode != 0 || !File.Exists(targetExe))
                return new SelfInstallResult(false, targetExe, "Échec de l'installation dans Program Files.");

            if (createDesktopShortcut)
                CreateDesktopShortcut(targetExe, targetDir);

            return new SelfInstallResult(true, targetExe);
        }
        catch (Exception ex)
        {
            return new SelfInstallResult(false, targetExe, ex.Message);
        }
    }

    private static void RegisterWindowsUninstallEntry(RegistryKey rootHive, string targetDir, string targetExe)
    {
        try
        {
            string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.5.0";
            using RegistryKey key = rootHive.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Nunute", writable: true);
            key.SetValue("DisplayName", "Nunute", RegistryValueKind.String);
            key.SetValue("DisplayVersion", version, RegistryValueKind.String);
            key.SetValue("Publisher", "HellMatt", RegistryValueKind.String);
            key.SetValue("InstallLocation", targetDir, RegistryValueKind.String);
            key.SetValue("DisplayIcon", $"{targetExe},0", RegistryValueKind.String);
            key.SetValue("UninstallString", $"cmd.exe /c rmdir /s /q \"{targetDir}\"", RegistryValueKind.String);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        catch
        {
            // Ignoré
        }
    }

    private static void RemoveWindowsUninstallEntry(RegistryKey rootHive)
    {
        try
        {
            rootHive.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Nunute", throwOnMissingSubKey: false);
        }
        catch
        {
            // Ignoré
        }
    }

    public static void CreateDesktopShortcut(string targetExePath, string workingDirectory)
    {
        string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string shortcutPath = Path.Combine(desktopDir, "Nunute.lnk");

        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
            return;

        object? shell = Activator.CreateInstance(shellType);
        if (shell is null)
            return;

        try
        {
            dynamic shortcut = ((dynamic)shell).CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetExePath;
            shortcut.WorkingDirectory = workingDirectory;
            shortcut.IconLocation = $"{targetExePath},0";
            shortcut.Description = "Nunute — Déploiement & Boîte à outils système";
            shortcut.Save();
        }
        finally
        {
            if (Marshal.IsComObject(shell))
                Marshal.ReleaseComObject(shell);
        }
    }

    public static void RemoveDesktopShortcut()
    {
        try
        {
            string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string shortcutPath = Path.Combine(desktopDir, "Nunute.lnk");
            if (File.Exists(shortcutPath))
                File.Delete(shortcutPath);
        }
        catch
        {
            // Ignoré
        }
    }
}