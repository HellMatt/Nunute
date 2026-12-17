using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Nunute.Services;

public sealed class ScriptItem
{
    public string FileName { get; init; } = string.Empty;
    public string NameWithoutExtension { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public string Extension { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public DateTime LastModifiedLocal { get; init; }
    public string TypeLabel { get; init; } = "SCRIPT";
    public string TypeColorHex { get; init; } = "#64748B";

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    public string SizeFormatted => OptimizationService.FormatBytes(SizeBytes);

    public string MetaLine =>
        $"{FileName}  •  {SizeFormatted}  •  Modifié le {LastModifiedLocal:dd/MM/yyyy HH:mm}";
}

public sealed record ScriptTemplateOption(string Extension, string Label, string Content);

public sealed class ScriptsService
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ps1", ".bat", ".cmd", ".vbs", ".wsf", ".py", ".reg", ".sh"
    };

    private static readonly HashSet<string> IgnoredSystemFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop.ini", "thumbs.db"
    };

    private static readonly Regex EchoOffRegex = new(
        @"^@?\s*(echo\s+off|chcp\s+\d+|setlocal\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public string ScriptsDirectory { get; }

    public ScriptsService()
    {
        ScriptsDirectory = ResolveScriptsDirectory();
    }

    public static string ResolveScriptsDirectory()
    {
        string baseDir = AppContext.BaseDirectory;
        try
        {
            // En développement (dotnet run depuis bin\Debug ou bin\Release), pointe vers E:\Nunute\Scripts
            if (baseDir.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                var dir = new DirectoryInfo(baseDir);
                for (int i = 0; i < 5 && dir is not null; i++)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "Nunute.csproj")))
                        return Path.Combine(dir.FullName, "Scripts");

                    dir = dir.Parent;
                }
            }
        }
        catch { }

        return Path.Combine(baseDir, "Scripts");
    }

    public string EnsureScriptsDirectory()
    {
        if (!Directory.Exists(ScriptsDirectory))
            Directory.CreateDirectory(ScriptsDirectory);

        return ScriptsDirectory;
    }

    public List<ScriptItem> LoadScripts(bool includeOtherFiles)
    {
        string root = EnsureScriptsDirectory();
        var items = new List<ScriptItem>();

        try
        {
            foreach (string file in Directory.EnumerateFiles(root))
            {
                try
                {
                    var fi = new FileInfo(file);
                    if ((fi.Attributes & FileAttributes.Hidden) != 0 ||
                        (fi.Attributes & FileAttributes.ReparsePoint) != 0 ||
                        IgnoredSystemFiles.Contains(fi.Name))
                    {
                        continue;
                    }

                    string ext = fi.Extension.ToLowerInvariant();
                    if (!includeOtherFiles && !SupportedExtensions.Contains(ext))
                        continue;

                    var (typeLabel, colorHex) = GetTypeStyle(ext);
                    string desc = SupportedExtensions.Contains(ext) ? ExtractDescription(fi.FullName, ext) : string.Empty;

                    items.Add(new ScriptItem
                    {
                        FileName = fi.Name,
                        NameWithoutExtension = Path.GetFileNameWithoutExtension(fi.Name),
                        FullPath = fi.FullName,
                        Extension = ext,
                        Description = desc,
                        SizeBytes = fi.Length,
                        LastModifiedLocal = fi.LastWriteTime,
                        TypeLabel = typeLabel,
                        TypeColorHex = colorHex
                    });
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            App.Logs.Info($"[Scripts] Erreur lecture du dossier {root} : {ex.Message}");
        }

        return items
            .OrderBy(i => i.NameWithoutExtension, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Extension, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public (bool Ok, string Message) ExecuteScript(ScriptItem item, bool keepWindowOpen, bool runAsAdmin)
    {
        if (!File.Exists(item.FullPath))
            return (false, $"Script introuvable : {item.FileName}");

        string fullPath = Path.GetFullPath(item.FullPath);
        string workDir = Path.GetDirectoryName(fullPath) ?? ScriptsDirectory;
        string ext = item.Extension.ToLowerInvariant();

        ProcessStartInfo? psi = BuildExecutionStartInfo(fullPath, workDir, ext, keepWindowOpen);
        if (psi is null)
            return (false, $"Type de fichier non exécutable directement : {item.Extension}");

        if (runAsAdmin)
            psi.Verb = "runas";

        try
        {
            Process.Start(psi);
            App.Logs.Info($"[Scripts] Exécution lancée : {item.FileName} (admin={runAsAdmin}, keepOpen={keepWindowOpen}).");
            return (true, $"Script lancé : {item.FileName}");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, $"Exécution annulée pour « {item.FileName} » (élévation UAC refusée).");
        }
        catch (Exception ex)
        {
            return (false, $"Impossible d'exécuter « {item.FileName} » : {ex.Message}");
        }
    }

    public (bool Ok, string Message, string? DestinationPath) ExportScript(ScriptItem item, string destinationFilePath)
    {
        if (!File.Exists(item.FullPath))
            return (false, "Le script source n'existe plus.", null);

        try
        {
            string fullDest = Path.GetFullPath(destinationFilePath);
            string? parentDir = Path.GetDirectoryName(fullDest);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            File.Copy(item.FullPath, fullDest, overwrite: true);
            App.Logs.Info($"[Scripts] Export de '{item.FileName}' vers '{fullDest}'.");
            return (true, $"Script exporté vers : {fullDest}", fullDest);
        }
        catch (Exception ex)
        {
            return (false, $"Erreur d'export : {ex.Message}", null);
        }
    }

    public (bool Ok, string Message, string? NewPath) DuplicateScript(ScriptItem item)
    {
        if (!IsInsideScriptsDirectory(item.FullPath) || !File.Exists(item.FullPath))
            return (false, "Script source invalide ou introuvable.", null);

        try
        {
            string root = EnsureScriptsDirectory();
            string baseName = Path.GetFileNameWithoutExtension(item.FileName);
            string ext = item.Extension;

            string candidate = Path.Combine(root, $"{baseName} - Copie{ext}");
            int counter = 2;
            while (File.Exists(candidate))
            {
                candidate = Path.Combine(root, $"{baseName} - Copie ({counter}){ext}");
                counter++;
            }

            File.Copy(item.FullPath, candidate, overwrite: false);
            string newName = Path.GetFileName(candidate);
            App.Logs.Info($"[Scripts] Duplication : '{item.FileName}' -> '{newName}'.");
            return (true, $"Script dupliqué : {newName}", candidate);
        }
        catch (Exception ex)
        {
            return (false, $"Erreur lors de la duplication : {ex.Message}", null);
        }
    }

    public (bool Ok, string Message) DeleteScript(ScriptItem item)
    {
        if (!IsInsideScriptsDirectory(item.FullPath))
            return (false, "Suppression refusée : chemin hors du dossier Scripts.");

        if (!File.Exists(item.FullPath))
            return (false, "Le fichier n'existe déjà plus.");

        try
        {
            FileAttributes attrs = File.GetAttributes(item.FullPath);
            if ((attrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(item.FullPath, attrs & ~FileAttributes.ReadOnly);

            File.Delete(item.FullPath);
            App.Logs.Info($"[Scripts] Supprimé : {item.FileName}");
            return (true, $"Script supprimé : {item.FileName}");
        }
        catch (Exception ex)
        {
            return (false, $"Impossible de supprimer « {item.FileName} » : {ex.Message}");
        }
    }

    public (bool Ok, string Message, string? ImportedPath) ImportScript(string sourceFilePath, bool overwriteIfExists)
    {
        if (!File.Exists(sourceFilePath))
            return (false, $"Fichier introuvable : {sourceFilePath}", null);

        try
        {
            string root = EnsureScriptsDirectory();
            string fileName = Path.GetFileName(sourceFilePath);
            string dest = Path.Combine(root, fileName);

            if (Path.GetFullPath(sourceFilePath).Equals(Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                return (true, $"« {fileName} » est déjà dans Nunute\\Scripts.", dest);

            if (File.Exists(dest) && !overwriteIfExists)
            {
                string stem = Path.GetFileNameWithoutExtension(fileName);
                string ext = Path.GetExtension(fileName);
                int idx = 2;
                while (File.Exists(dest))
                {
                    dest = Path.Combine(root, $"{stem} ({idx}){ext}");
                    idx++;
                }
            }

            File.Copy(sourceFilePath, dest, overwrite: true);
            string importedName = Path.GetFileName(dest);
            App.Logs.Info($"[Scripts] Importé : {importedName}");
            return (true, $"Script importé : {importedName}", dest);
        }
        catch (Exception ex)
        {
            return (false, $"Échec de l'import : {ex.Message}", null);
        }
    }

    public (bool Ok, string Message, string? SavedPath) SaveScriptContent(
        string rawFileName,
        string content,
        bool isNewFile,
        bool allowOverwrite)
    {
        string cleanedName = rawFileName.Trim();
        if (string.IsNullOrWhiteSpace(cleanedName))
            return (false, "Saisissez un nom de fichier.", null);

        if (cleanedName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            cleanedName.Contains('/') || cleanedName.Contains('\\'))
        {
            return (false, "Le nom du fichier contient des caractères non autorisés.", null);
        }

        try
        {
            string root = EnsureScriptsDirectory();
            string fullPath = Path.Combine(root, cleanedName);
            if (!IsInsideScriptsDirectory(fullPath))
                return (false, "Chemin de destination invalide.", null);

            if (isNewFile && File.Exists(fullPath) && !allowOverwrite)
                return (false, $"Un fichier « {cleanedName} » existe déjà.", null);

            string ext = Path.GetExtension(cleanedName).ToLowerInvariant();
            Encoding encoding = ext switch
            {
                ".ps1" => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), // PowerShell 5.1 lit bien les accents avec BOM
                ".reg" => Encoding.Unicode,                                         // Standard Windows Registry v5.00
                _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)       // Évite de casser @echo off ou #!/bin/bash
            };

            File.WriteAllText(fullPath, content, encoding);
            App.Logs.Info($"[Scripts] Enregistré : {cleanedName}");
            return (true, $"Script enregistré : {cleanedName}", fullPath);
        }
        catch (Exception ex)
        {
            return (false, $"Erreur d'enregistrement : {ex.Message}", null);
        }
    }

    public string ReadScriptContent(string fullPath)
    {
        using var sr = new StreamReader(fullPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return sr.ReadToEnd();
    }

    public void OpenScriptsFolder()
    {
        string root = EnsureScriptsDirectory();
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{root}\"") { UseShellExecute = true });
    }

    public void RevealInExplorer(string fullPath)
    {
        if (!File.Exists(fullPath))
            return;

        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        psi.ArgumentList.Add($"/select,{fullPath}");
        Process.Start(psi);
    }

    public void OpenInNotepad(string fullPath)
    {
        if (!File.Exists(fullPath))
            return;

        var psi = new ProcessStartInfo("notepad.exe") { UseShellExecute = true };
        psi.ArgumentList.Add(fullPath);
        Process.Start(psi);
    }

    public static List<ScriptTemplateOption> GetTemplates() =>
    [
        new(".ps1", "PowerShell (.ps1)",
            "# Description du script PowerShell\r\n" +
            "Write-Host \"Exécution démarrée...\" -ForegroundColor Cyan\r\n\r\n" +
            "# Ajoutez vos commandes ici\r\n"),
        new(".bat", "Batch (.bat)",
            "@echo off\r\n" +
            "chcp 65001 >nul\r\n" +
            ":: Description du script Batch\r\n" +
            "echo Exécution démarrée...\r\n\r\n" +
            "REM Ajoutez vos commandes ici\r\n"),
        new(".cmd", "Commande (.cmd)",
            "@echo off\r\n" +
            "chcp 65001 >nul\r\n" +
            ":: Description du script CMD\r\n" +
            "echo Exécution démarrée...\r\n"),
        new(".vbs", "VBScript (.vbs)",
            "' Description du script VBScript\r\n" +
            "WScript.Echo \"Exécution démarrée...\"\r\n"),
        new(".py", "Python (.py)",
            "# Description du script Python\r\n" +
            "print(\"Exécution démarrée...\")\r\n"),
        new(".reg", "Registre (.reg)",
            "Windows Registry Editor Version 5.00\r\n\r\n" +
            "; Description de la modification de registre\r\n"),
        new(".sh", "Shell (.sh)",
            "#!/usr/bin/env bash\n" +
            "# Description du script Shell\n" +
            "echo \"Exécution démarrée...\"\n")
    ];

    public static bool IsExecutableExtension(string ext) => SupportedExtensions.Contains(ext);

    private bool IsInsideScriptsDirectory(string filePath)
    {
        try
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ScriptsDirectory)) + Path.DirectorySeparatorChar;
            string target = Path.GetFullPath(filePath);
            return target.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static ProcessStartInfo? BuildExecutionStartInfo(
        string fullPath,
        string workDir,
        string ext,
        bool keepWindowOpen)
    {
        string cmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        string cleanDir = Path.TrimEndingDirectorySeparator(workDir);
        if (cleanDir.Length == 2 && cleanDir[1] == ':')
            cleanDir += Path.DirectorySeparatorChar;

        switch (ext)
        {
            case ".ps1":
            {
                string psPath = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
                if (!File.Exists(psPath))
                    psPath = "powershell.exe";

                string args = keepWindowOpen
                    ? $"-NoProfile -ExecutionPolicy Bypass -NoExit -File \"{fullPath}\""
                    : $"-NoProfile -ExecutionPolicy Bypass -File \"{fullPath}\"";

                return new ProcessStartInfo
                {
                    FileName = psPath,
                    Arguments = args,
                    WorkingDirectory = cleanDir,
                    UseShellExecute = true
                };
            }

            case ".bat":
            case ".cmd":
            {
                string mode = keepWindowOpen ? "/k" : "/c";
                string body = $"pushd \"{cleanDir}\" && \"{fullPath}\"";
                return new ProcessStartInfo
                {
                    FileName = cmdExe,
                    Arguments = $"/s {mode} \"{body}\"",
                    WorkingDirectory = cleanDir,
                    UseShellExecute = true
                };
            }

            case ".vbs":
            case ".wsf":
                if (keepWindowOpen)
                {
                    string body = $"pushd \"{cleanDir}\" && cscript.exe //nologo \"{fullPath}\"";
                    return new ProcessStartInfo
                    {
                        FileName = cmdExe,
                        Arguments = $"/s /k \"{body}\"",
                        WorkingDirectory = cleanDir,
                        UseShellExecute = true
                    };
                }

                return new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "wscript.exe"),
                    Arguments = $"\"{fullPath}\"",
                    WorkingDirectory = cleanDir,
                    UseShellExecute = true
                };

            case ".py":
                if (keepWindowOpen)
                {
                    string body = $"pushd \"{cleanDir}\" && python \"{fullPath}\"";
                    return new ProcessStartInfo
                    {
                        FileName = cmdExe,
                        Arguments = $"/s /k \"{body}\"",
                        WorkingDirectory = cleanDir,
                        UseShellExecute = true
                    };
                }

                return new ProcessStartInfo
                {
                    FileName = "python",
                    Arguments = $"\"{fullPath}\"",
                    WorkingDirectory = cleanDir,
                    UseShellExecute = true
                };

            case ".reg":
                return new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe"),
                    Arguments = $"\"{fullPath}\"",
                    WorkingDirectory = cleanDir,
                    UseShellExecute = true
                };

            case ".sh":
            {
                string gitBash = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    @"Git\bin\bash.exe");
                string shellExe = File.Exists(gitBash) ? gitBash : "bash.exe";

                if (keepWindowOpen)
                {
                    string body = $"pushd \"{cleanDir}\" && \"{shellExe}\" \"{fullPath}\"";
                    return new ProcessStartInfo
                    {
                        FileName = cmdExe,
                        Arguments = $"/s /k \"{body}\"",
                        WorkingDirectory = cleanDir,
                        UseShellExecute = true
                    };
                }

                return new ProcessStartInfo
                {
                    FileName = shellExe,
                    Arguments = $"\"{fullPath}\"",
                    WorkingDirectory = cleanDir,
                    UseShellExecute = true
                };
            }

            default:
                return null;
        }
    }

    private static (string Label, string ColorHex) GetTypeStyle(string ext) => ext switch
    {
        ".ps1" => ("PS1", "#0284C7"),
        ".bat" => ("BAT", "#475569"),
        ".cmd" => ("CMD", "#334155"),
        ".vbs" => ("VBS", "#7C3AED"),
        ".wsf" => ("WSF", "#6D28D9"),
        ".py" => ("PY", "#16A34A"),
        ".reg" => ("REG", "#D97706"),
        ".sh" => ("SH", "#0D9488"),
        _ => (ext.TrimStart('.').ToUpperInvariant() is { Length: > 0 } s ? s[..Math.Min(s.Length, 4)] : "FILE", "#64748B")
    };

    private static string ExtractDescription(string fullPath, string ext)
    {
        try
        {
            using var sr = new StreamReader(fullPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            for (int i = 0; i < 15; i++)
            {
                string? raw = sr.ReadLine();
                if (raw is null)
                    break;

                string line = raw.Trim();
                if (string.IsNullOrEmpty(line))
                    continue;

                if (ext == ".ps1" && line.StartsWith("#Requires", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (ext == ".sh" && line.StartsWith("#!", StringComparison.Ordinal))
                    continue;

                if (ext is ".bat" or ".cmd" && EchoOffRegex.IsMatch(line))
                    continue;

                if (ext == ".reg" && line.StartsWith("Windows Registry Editor", StringComparison.OrdinalIgnoreCase))
                    continue;

                string? comment = null;
                if (ext is ".ps1" or ".py" or ".sh" && line.StartsWith('#'))
                    comment = line.TrimStart('#').Trim();
                else if (ext is ".bat" or ".cmd")
                {
                    if (line.StartsWith("::", StringComparison.Ordinal))
                        comment = line[2..].Trim();
                    else if (line.StartsWith("REM ", StringComparison.OrdinalIgnoreCase))
                        comment = line[4..].Trim();
                }
                else if (ext == ".vbs" && line.StartsWith('\''))
                    comment = line[1..].Trim();
                else if (ext == ".reg" && line.StartsWith(';'))
                    comment = line[1..].Trim();

                if (!string.IsNullOrWhiteSpace(comment))
                    return comment.Length > 150 ? comment[..147] + "…" : comment;

                // Arrête la recherche dès la première ligne de code réelle
                break;
            }
        }
        catch { }

        return string.Empty;
    }
}