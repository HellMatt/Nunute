using System.Diagnostics;
using System.IO;
using System.Text;

namespace Nunute.Services;

public enum MaintenanceTaskKind
{
    CleanTempFiles,
    DismComponentCleanup,
    WindowsUpdateScan,
    FullPostDeploy
}

public class MaintenanceService
{
    public void TriggerWindowsUpdateScan(Action<string>? onOutputLine)
    {
        try
        {
            string usoPath = Path.Combine(Environment.SystemDirectory, "UsoClient.exe");
            if (File.Exists(usoPath))
            {
                onOutputLine?.Invoke("Exécution de UsoClient.exe StartInteractiveScan...");
                Process.Start(new ProcessStartInfo
                {
                    FileName = usoPath,
                    Arguments = "StartInteractiveScan",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
        }
        catch (Exception ex)
        {
            onOutputLine?.Invoke($"[WARN] UsoClient : {ex.Message}");
        }

        try
        {
            onOutputLine?.Invoke("Ouverture des paramètres Windows Update...");
            Process.Start(new ProcessStartInfo
            {
                FileName = "ms-settings:windowsupdate",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            onOutputLine?.Invoke($"[WARN] Ouverture Windows Update : {ex.Message}");
        }
    }

    public async Task<bool> CleanTempFilesAsync(
        bool isAdmin,
        Action<string>? onOutputLine,
        CancellationToken ct)
    {
        string systemDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        long freeBefore = GetDriveAvailableFreeSpace(systemDrive);

        string script = $$"""
            $ErrorActionPreference = 'SilentlyContinue'
            function Clear-FolderContents([string]$TargetDir, [string]$Label) {
                if (-not (Test-Path $TargetDir)) { return }
                Write-Output "Nettoyage : $Label ($TargetDir)..."
                Get-ChildItem -Path $TargetDir -Force | ForEach-Object {
                    Remove-Item -Path $_.FullName -Recurse -Force -ErrorAction SilentlyContinue
                }
            }

            Clear-FolderContents -TargetDir $env:TEMP -Label 'Fichiers temporaires utilisateur'

            $isAdmin = {{(isAdmin ? "$true" : "$false")}}
            if ($isAdmin) {
                Clear-FolderContents -TargetDir (Join-Path $env:SystemRoot 'Temp') -Label 'Fichiers temporaires système'

                Write-Output 'Nettoyage du cache de téléchargement Windows Update...'
                $wuWasRunning = (Get-Service -Name 'wuauserv' -ErrorAction SilentlyContinue).Status -eq 'Running'
                if ($wuWasRunning) {
                    Stop-Service -Name 'wuauserv' -Force -ErrorAction SilentlyContinue
                }
                Clear-FolderContents -TargetDir (Join-Path $env:SystemRoot 'SoftwareDistribution\Download') -Label 'Cache Windows Update'
                if ($wuWasRunning) {
                    Start-Service -Name 'wuauserv' -ErrorAction SilentlyContinue
                }
            }

            Write-Output 'Vidage de la Corbeille...'
            Clear-RecycleBin -Force -ErrorAction SilentlyContinue
            Write-Output 'Nettoyage des fichiers temporaires terminé.'
            """;

        bool ok = await RunPowerShellSnippetAsync(script, onOutputLine, ct);

        long freeAfter = GetDriveAvailableFreeSpace(systemDrive);
        long delta = freeAfter - freeBefore;
        if (delta > 0)
            onOutputLine?.Invoke($"Espace disque récupéré sur {systemDrive.TrimEnd('\\')} : {SystemInventoryService.FormatBytes(delta)}");

        return ok;
    }

    public async Task<bool> RunDismComponentCleanupAsync(
        Action<string>? onOutputLine,
        CancellationToken ct)
    {
        const string script = """
            $ErrorActionPreference = 'Continue'
            Write-Output 'Lancement de DISM /Online /Cleanup-Image /StartComponentCleanup...'
            & dism.exe /Online /Cleanup-Image /StartComponentCleanup
            exit $LASTEXITCODE
            """;

        return await RunPowerShellSnippetAsync(script, onOutputLine, ct);
    }

    private static long GetDriveAvailableFreeSpace(string rootPath)
    {
        try
        {
            return new DriveInfo(rootPath).AvailableFreeSpace;
        }
        catch
        {
            return 0;
        }
    }

    private static async Task<bool> RunPowerShellSnippetAsync(
        string script,
        Action<string>? onOutputLine,
        CancellationToken ct)
    {
        string wrappedScript = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" + script;
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(wrappedScript));

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        string? lastLine = null;
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            string? line = e.Data?.Trim();
            if (!string.IsNullOrWhiteSpace(line) && line != lastLine)
            {
                lastLine = line;
                onOutputLine?.Invoke(line);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            string? line = e.Data?.Trim();
            if (!string.IsNullOrWhiteSpace(line))
                onOutputLine?.Invoke($"[WARN] {line}");
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(ct);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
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
            throw;
        }
    }
}