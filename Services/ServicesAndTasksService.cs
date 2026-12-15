using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Windows.Media;

namespace Nunute.Services;

public sealed class WindowsServiceEntry : INotifyPropertyChanged
{
    private string _state = string.Empty;
    private string _startMode = string.Empty;

    public string Name { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string PathName { get; init; } = string.Empty;
    public bool IsMicrosoft { get; init; }
    public bool IsFrench { get; init; }

    public string State
    {
        get => _state;
        set
        {
            if (_state != value)
            {
                _state = value;
                OnPropertyChanged(nameof(State));
                OnPropertyChanged(nameof(StateLabel));
                OnPropertyChanged(nameof(StateBrush));
                OnPropertyChanged(nameof(IsAutoStopped));
            }
        }
    }

    public string StartMode
    {
        get => _startMode;
        set
        {
            if (_startMode != value)
            {
                _startMode = value;
                OnPropertyChanged(nameof(StartMode));
                OnPropertyChanged(nameof(StartModeLabel));
                OnPropertyChanged(nameof(IsAutoStopped));
            }
        }
    }

    public bool IsRunning => State.Equals("Running", StringComparison.OrdinalIgnoreCase);
    public bool IsAutoStopped => StartMode.Equals("Auto", StringComparison.OrdinalIgnoreCase) && !IsRunning;

    public string StateLabel => IsRunning
        ? (IsFrench ? "En cours" : "Running")
        : (IsFrench ? "Arrêté" : "Stopped");

    public string StartModeLabel => StartMode switch
    {
        "Auto" => IsFrench ? "Automatique" : "Automatic",
        "Manual" => IsFrench ? "Manuel" : "Manual",
        "Disabled" => IsFrench ? "Désactivé" : "Disabled",
        _ => StartMode
    };

    public Brush StateBrush => IsRunning
        ? new SolidColorBrush(Color.FromRgb(34, 197, 94))
        : (IsAutoStopped
            ? new SolidColorBrush(Color.FromRgb(239, 68, 68))
            : new SolidColorBrush(Color.FromRgb(148, 163, 184)));

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ScheduledTaskEntry : INotifyPropertyChanged
{
    private string _status = string.Empty;

    public string TaskFullName { get; init; } = string.Empty;
    public string TaskName { get; init; } = string.Empty;
    public string FolderPath { get; init; } = string.Empty;
    public string Author { get; init; } = string.Empty;
    public string NextRunTime { get; init; } = string.Empty;
    public string LastRunTime { get; init; } = string.Empty;
    public string ActionCommand { get; init; } = string.Empty;
    public bool IsMicrosoft { get; init; }

    public string Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDisabled)));
            }
        }
    }

    public bool IsDisabled =>
        Status.Contains("Disabled", StringComparison.OrdinalIgnoreCase) ||
        Status.Contains("Désactivé", StringComparison.OrdinalIgnoreCase);

    public event PropertyChangedEventHandler? PropertyChanged;
}

public class ServicesAndTasksService
{
    public Task<List<WindowsServiceEntry>> LoadServicesAsync(bool isFrench)
    {
        return Task.Run(() =>
        {
            const string psScript = """
                $ErrorActionPreference = 'SilentlyContinue'
                [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
                Get-CimInstance -ClassName Win32_Service | ForEach-Object {
                    [PSCustomObject]@{
                        Name = $_.Name
                        DisplayName = $_.DisplayName
                        State = $_.State
                        StartMode = $_.StartMode
                        PathName = $_.PathName
                    }
                } | ConvertTo-Json -Compress
                """;

            var list = new List<WindowsServiceEntry>();
            try
            {
                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psScript));
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };

                using Process? p = Process.Start(psi);
                if (p is not null)
                {
                    string json = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(10000);

                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        using JsonDocument doc = JsonDocument.Parse(json.Trim());
                        if (doc.RootElement.ValueKind == JsonValueKind.Array)
                        {
                            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                            foreach (JsonElement el in doc.RootElement.EnumerateArray())
                            {
                                string name = el.TryGetProperty("Name", out JsonElement n) ? n.GetString() ?? string.Empty : string.Empty;
                                string disp = el.TryGetProperty("DisplayName", out JsonElement d) ? d.GetString() ?? name : name;
                                string state = el.TryGetProperty("State", out JsonElement s) ? s.GetString() ?? string.Empty : string.Empty;
                                string mode = el.TryGetProperty("StartMode", out JsonElement m) ? m.GetString() ?? string.Empty : string.Empty;
                                string path = el.TryGetProperty("PathName", out JsonElement pa) ? pa.GetString() ?? string.Empty : string.Empty;

                                bool isMs = path.StartsWith(winDir, StringComparison.OrdinalIgnoreCase) ||
                                            path.StartsWith('"' + winDir, StringComparison.OrdinalIgnoreCase);

                                list.Add(new WindowsServiceEntry
                                {
                                    Name = name,
                                    DisplayName = disp,
                                    State = state,
                                    StartMode = mode,
                                    PathName = path,
                                    IsMicrosoft = isMs,
                                    IsFrench = isFrench
                                });
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignoré
            }

            return list.OrderBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        });
    }

    public Task<List<ScheduledTaskEntry>> LoadScheduledTasksAsync()
    {
        return Task.Run(() =>
        {
            const string psScript = """
                $ErrorActionPreference = 'SilentlyContinue'
                [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
                Get-ScheduledTask | ForEach-Object {
                    $info = Get-ScheduledTaskInfo -TaskName $_.TaskName -TaskPath $_.TaskPath
                    $act = ($_.Actions | Select-Object -First 1)
                    $cmd = if ($act.Execute) { "$($act.Execute) $($act.Arguments)".Trim() } else { '' }
                    [PSCustomObject]@{
                        TaskName = $_.TaskName
                        TaskPath = $_.TaskPath
                        State = $_.State.ToString()
                        Author = $_.Author
                        NextRun = if ($info.NextRunTime) { $info.NextRunTime.ToString('dd/MM/yyyy HH:mm') } else { '—' }
                        LastRun = if ($info.LastRunTime -and $info.LastRunTime.Year -gt 2000) { $info.LastRunTime.ToString('dd/MM/yyyy HH:mm') } else { '—' }
                        Command = $cmd
                    }
                } | ConvertTo-Json -Compress
                """;

            var list = new List<ScheduledTaskEntry>();
            try
            {
                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(psScript));
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8
                };

                using Process? p = Process.Start(psi);
                if (p is not null)
                {
                    string json = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(12000);

                    if (!string.IsNullOrWhiteSpace(json))
                    {
                        using JsonDocument doc = JsonDocument.Parse(json.Trim());
                        if (doc.RootElement.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement el in doc.RootElement.EnumerateArray())
                            {
                                string tName = el.TryGetProperty("TaskName", out JsonElement tn) ? tn.GetString() ?? string.Empty : string.Empty;
                                string tPath = el.TryGetProperty("TaskPath", out JsonElement tp) ? tp.GetString() ?? "\\" : "\\";
                                string state = el.TryGetProperty("State", out JsonElement st) ? st.GetString() ?? string.Empty : string.Empty;
                                string author = el.TryGetProperty("Author", out JsonElement au) ? au.GetString() ?? string.Empty : string.Empty;
                                string nextRun = el.TryGetProperty("NextRun", out JsonElement nr) ? nr.GetString() ?? "—" : "—";
                                string lastRun = el.TryGetProperty("LastRun", out JsonElement lr) ? lr.GetString() ?? "—" : "—";
                                string cmd = el.TryGetProperty("Command", out JsonElement cm) ? cm.GetString() ?? string.Empty : string.Empty;

                                bool isMs = tPath.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) ||
                                            author.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

                                list.Add(new ScheduledTaskEntry
                                {
                                    TaskFullName = $"{tPath}{tName}",
                                    TaskName = tName,
                                    FolderPath = tPath,
                                    Status = state,
                                    Author = author,
                                    NextRunTime = nextRun,
                                    LastRunTime = lastRun,
                                    ActionCommand = cmd,
                                    IsMicrosoft = isMs
                                });
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignoré
            }

            return list.OrderBy(t => t.TaskName, StringComparer.OrdinalIgnoreCase).ToList();
        });
    }

    public Task<bool> ControlServiceAsync(string serviceName, string action) =>
        Task.Run(() =>
        {
            string cmd = action switch
            {
                "start" => $"sc.exe start \"{serviceName}\"",
                "stop" => $"sc.exe stop \"{serviceName}\"",
                "restart" => $"sc.exe stop \"{serviceName}\" && timeout /t 2 /nobreak >nul && sc.exe start \"{serviceName}\"",
                "auto" => $"sc.exe config \"{serviceName}\" start= auto",
                "demand" => $"sc.exe config \"{serviceName}\" start= demand",
                "disabled" => $"sc.exe config \"{serviceName}\" start= disabled",
                _ => string.Empty
            };
            return !string.IsNullOrEmpty(cmd) && RunCmdExitCode(cmd) == 0;
        });

    public Task<bool> ControlScheduledTaskAsync(string taskFullName, string action) =>
        Task.Run(() =>
        {
            string escaped = taskFullName.Replace("\"", "\\\"");
            string cmd = action switch
            {
                "run" => $"schtasks.exe /run /tn \"{escaped}\"",
                "enable" => $"schtasks.exe /change /tn \"{escaped}\" /enable",
                "disable" => $"schtasks.exe /change /tn \"{escaped}\" /disable",
                _ => string.Empty
            };
            return !string.IsNullOrEmpty(cmd) && RunCmdExitCode(cmd) == 0;
        });

    private static int RunCmdExitCode(string command)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {command}",
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using Process? p = Process.Start(psi);
            if (p is null)
                return -1;
            p.WaitForExit(8000);
            return p.ExitCode;
        }
        catch
        {
            return -1;
        }
    }
}