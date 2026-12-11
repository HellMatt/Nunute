using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace Nunute.Services;

public enum DebloatCategory
{
    BloatwareApps,
    PrivacyTelemetry,
    PerformanceTweaks,
    WorkstationTweaks
}

public sealed class DebloatTaskItem : INotifyPropertyChanged
{
    private bool _isChecked;
    private bool _isApplied;
    private string _title = string.Empty;

    public string Id { get; init; } = string.Empty;
    public string TitleKey { get; init; } = string.Empty;
    public string DefaultTitle { get; init; } = string.Empty;
    public DebloatCategory Category { get; init; }
    public bool IncludedInRecommended { get; init; }
    public string PowerShellScript { get; init; } = string.Empty;
    public Func<bool>? CheckIsApplied { get; init; }

    public string Title
    {
        get => string.IsNullOrWhiteSpace(_title) ? DefaultTitle : _title;
        set
        {
            if (_title != value)
            {
                _title = value;
                OnPropertyChanged(nameof(Title));
            }
        }
    }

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

    public bool IsApplied
    {
        get => _isApplied;
        set
        {
            if (_isApplied != value)
            {
                _isApplied = value;
                OnPropertyChanged(nameof(IsApplied));
                OnPropertyChanged(nameof(AppliedBadgeVisibility));
            }
        }
    }

    public Visibility AppliedBadgeVisibility => IsApplied ? Visibility.Visible : Visibility.Collapsed;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class DebloatCategoryGroup : INotifyPropertyChanged
{
    private bool _isExpanded = true;
    private bool? _isGroupChecked = false;
    private string _countSummary = string.Empty;

    public DebloatCategory Category { get; init; }
    public string Title { get; set; } = string.Empty;
    public List<DebloatTaskItem> Tasks { get; init; } = new();

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded != value)
            {
                _isExpanded = value;
                OnPropertyChanged(nameof(IsExpanded));
                OnPropertyChanged(nameof(ExpandGlyph));
            }
        }
    }

    public string ExpandGlyph => IsExpanded ? "▾" : "▸";

    public bool? IsGroupChecked
    {
        get => _isGroupChecked;
        private set
        {
            if (_isGroupChecked != value)
            {
                _isGroupChecked = value;
                OnPropertyChanged(nameof(IsGroupChecked));
            }
        }
    }

    public string CountSummary
    {
        get => _countSummary;
        private set
        {
            if (_countSummary != value)
            {
                _countSummary = value;
                OnPropertyChanged(nameof(CountSummary));
            }
        }
    }

    public void ToggleAll()
    {
        bool targetState = IsGroupChecked != true;
        foreach (DebloatTaskItem task in Tasks)
            task.IsChecked = targetState;
        RefreshState();
    }

    public void RefreshState()
    {
        int selected = Tasks.Count(t => t.IsChecked);
        IsGroupChecked = selected == 0
            ? false
            : (selected == Tasks.Count ? true : null);
        CountSummary = $"({selected}/{Tasks.Count})";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public class DebloatService
{
    public IReadOnlyList<DebloatTaskItem> Tasks { get; } = BuildCatalog();

    public Dictionary<string, bool> EvaluateAppliedStates()
    {
        var results = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (DebloatTaskItem task in Tasks)
        {
            try
            {
                results[task.Id] = task.CheckIsApplied?.Invoke() ?? false;
            }
            catch
            {
                results[task.Id] = false;
            }
        }
        return results;
    }

    public async Task<bool> ExecuteTaskAsync(
        DebloatTaskItem task,
        Action<string>? onOutputLine,
        CancellationToken ct)
    {
        return await RunPowerShellSnippetAsync(task.PowerShellScript, onOutputLine, ct);
    }

	public async Task<bool> RestoreDefaultsAsync(
        Action<string>? onOutputLine,
        CancellationToken ct)
    {
        const string restoreScript = """
            $ErrorActionPreference = 'SilentlyContinue'
            Write-Output 'Restauration des paramètres système par défaut...'

            Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection' -Name 'AllowTelemetry' -Force
            Set-Service -Name 'DiagTrack' -StartupType Automatic
            Start-Service -Name 'DiagTrack'

            Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications' -Name 'GlobalUserDisabled' -Force
            Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy' -Name 'LetAppsRunInBackground' -Force

            Remove-ItemProperty -Path 'HKCU:\Software\Policies\Microsoft\Windows\Explorer' -Name 'DisableSearchBoxSuggestions' -Force
            Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Dsh' -Name 'AllowNewsAndInterests' -Force
            Remove-ItemProperty -Path 'HKCU:\Software\Policies\Microsoft\Windows\WindowsCopilot' -Name 'TurnOffWindowsCopilot' -Force
            Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot' -Name 'TurnOffWindowsCopilot' -Force

            Set-ItemProperty -Path 'HKCU:\System\GameConfigStore' -Name 'GameDVR_Enabled' -Value 1 -Type DWord
            Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\GameDVR' -Name 'AllowGameDVR' -Force

            Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name 'HideFileExt' -Value 1 -Type DWord
            Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name 'Hidden' -Value 2 -Type DWord
            Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name 'LaunchTo' -Force
            Remove-Item -Path 'HKCU:\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}' -Recurse -Force
            Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' -Name 'HiberbootEnabled' -Value 1 -Type DWord
            Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name 'ShowTaskViewButton' -Value 1 -Type DWord
            Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name 'TaskbarDa' -Value 1 -Type DWord
            Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\CrossDeviceResume\Configuration' -Name 'IsResumeAllowed' -Force
            Remove-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System' -Name 'EnableCrossDeviceResume' -Force
            Remove-ItemProperty -Path 'HKCU:\Software\Policies\Microsoft\Windows\Explorer' -Name 'NoPinningStoreToTaskbar' -Force
            powercfg.exe /setactive 381b4222-f694-41f0-9685-ff5bb260df2e

            Write-Output 'Paramètres système restaurés.'
            """;

        return await RunPowerShellSnippetAsync(restoreScript, onOutputLine, ct);
    }

    private static int? ReadDword(RegistryHive hive, string subKeyPath, string valueName)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using RegistryKey? key = baseKey.OpenSubKey(subKeyPath);
            object? raw = key?.GetValue(valueName);
            return raw is int intVal ? intVal : null;
        }
        catch
        {
            return null;
        }
    }
	
	private static bool SubKeyExists(RegistryHive hive, string subKeyPath)
    {
        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using RegistryKey? key = baseKey.OpenSubKey(subKeyPath);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    private static bool AreAnyAppxPrefixesInstalled(params string[] prefixes)
    {
        try
        {
            const string repoPath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
            using RegistryKey? repoKey = Registry.CurrentUser.OpenSubKey(repoPath);
            if (repoKey is null)
                return false;

            string[] installedNames = repoKey.GetSubKeyNames();
            foreach (string pkgName in installedNames)
            {
                foreach (string prefix in prefixes)
                {
                    if (pkgName.Contains(prefix, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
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

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                onOutputLine?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                onOutputLine?.Invoke($"[WARN] {e.Data}");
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

    private static string BuildAppxRemovalHelper() => """
        $ErrorActionPreference = 'SilentlyContinue'
        function Remove-BloatPattern([string]$pattern) {
            $pkgs = Get-AppxPackage -AllUsers | Where-Object { $_.Name -like $pattern -and -not $_.NonRemovable }
            foreach ($p in $pkgs) {
                Write-Output "Suppression paquet : $($p.Name)"
                Remove-AppxPackage -Package $p.PackageFullName -AllUsers -ErrorAction SilentlyContinue
            }
            $prov = Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -like $pattern }
            foreach ($pr in $prov) {
                Write-Output "Suppression provisionnement : $($pr.DisplayName)"
                Remove-AppxProvisionedPackage -Online -PackageName $pr.PackageName -ErrorAction SilentlyContinue | Out-Null
            }
        }
        """;

    private static List<DebloatTaskItem> BuildCatalog()
    {
        string helper = BuildAppxRemovalHelper();

        return new List<DebloatTaskItem>
        {
            // --- 1. APPLICATIONS PRÉINSTALLÉES (BLOATWARE) ---
            new()
            {
                Id = "apps_ms_bloat",
                TitleKey = "debloat_task_ms_apps",
                DefaultTitle = "Supprimer les applications Microsoft inutiles (Clipchamp, Bing, Astuces, Cortana, Teams...)",
                Category = DebloatCategory.BloatwareApps,
                IncludedInRecommended = true,
                CheckIsApplied = () => !AreAnyAppxPrefixesInstalled(
                    "Clipchamp.Clipchamp_",
                    "Microsoft.BingNews_",
                    "Microsoft.BingWeather_",
                    "Microsoft.GetHelp_",
                    "Microsoft.Getstarted_",
                    "Microsoft.MicrosoftSolitaireCollection_",
                    "Microsoft.ZuneMusic_",
                    "Microsoft.ZuneVideo_",
                    "Microsoft.WindowsMaps_"),
                PowerShellScript = helper + """
                    $patterns = @(
                        '*Clipchamp*', '*BingNews*', '*BingWeather*', '*BingFinance*', '*BingSports*', '*BingSearch*',
                        '*GetHelp*', '*Getstarted*', '*WindowsFeedbackHub*', '*MicrosoftOfficeHub*',
                        '*MicrosoftSolitaireCollection*', '*Todos*', '*PowerAutomateDesktop*', '*QuickAssist*',
                        '*Cortana*', '*549981C3F5F10*', '*MicrosoftTeams*', '*MSTeams*', '*OutlookForWindows*',
                        '*Windows.DevHome*', '*People*', '*SkypeApp*', '*YourPhone*', '*ZuneMusic*', '*ZuneVideo*',
                        '*3DBuilder*', '*3DViewer*', '*Microsoft3DViewer*', '*MixedReality.Portal*',
                        '*WindowsMaps*', '*WindowsSoundRecorder*', '*Whiteboard*', '*Family*'
                    )
                    foreach ($pat in $patterns) { Remove-BloatPattern $pat }
                    Write-Output 'Applications Microsoft inutiles nettoyées.'
                    """
            },
            new()
            {
                Id = "apps_third_party",
                TitleKey = "debloat_task_third_party",
                DefaultTitle = "Supprimer les applications tierces sponsorisées (Candy Crush, TikTok, Spotify, Disney+...)",
                Category = DebloatCategory.BloatwareApps,
                IncludedInRecommended = true,
                CheckIsApplied = () => !AreAnyAppxPrefixesInstalled(
                    "CandyCrush",
                    "Disney",
                    "SpotifyAB.SpotifyMusic",
                    "BytedancePte.Ltd.TikTok",
                    "Facebook",
                    "Instagram",
                    "Netflix",
                    "AmazonVideo.PrimeVideo",
                    "Duolingo"),
                PowerShellScript = helper + """
                    $patterns = @(
                        '*CandyCrush*', '*BubbleWitch*', '*FarmVille*', '*Disney*', '*SpotifyAB.SpotifyMusic*',
                        '*BytedancePte.Ltd.TikTok*', '*Facebook*', '*Instagram*', '*Messenger*',
                        '*AmazonVideo.PrimeVideo*', '*Netflix*', '*LinkedInforWindows*', '*Duolingo*',
                        '*AdobeSystemsIncorporated.AdobeExpress*', '*Dolby*', '*HiddenCity*', '*MarchofEmpires*', '*Plex*'
                    )
                    foreach ($pat in $patterns) { Remove-BloatPattern $pat }
                    Write-Output 'Applications sponsorisées tierces supprimées.'
                    """
            },
            new()
            {
                Id = "apps_xbox",
                TitleKey = "debloat_task_xbox",
                DefaultTitle = "Supprimer la suite Xbox & Game Bar",
                Category = DebloatCategory.BloatwareApps,
                IncludedInRecommended = false,
                CheckIsApplied = () => !AreAnyAppxPrefixesInstalled(
                    "Microsoft.XboxApp_",
                    "Microsoft.XboxGamingOverlay_",
                    "Microsoft.GamingApp_"),
                PowerShellScript = helper + """
                    $patterns = @(
                        '*XboxApp*', '*XboxGamingOverlay*', '*XboxGameOverlay*', '*XboxIdentityProvider*',
                        '*XboxSpeechToTextOverlay*', '*Xbox.TCUI*', '*GamingApp*'
                    )
                    foreach ($pat in $patterns) { Remove-BloatPattern $pat }
                    Write-Output 'Composants Xbox supprimés.'
                    """
            },
            new()
            {
                Id = "apps_onedrive",
                TitleKey = "debloat_task_onedrive",
                DefaultTitle = "Désinstaller complètement Microsoft OneDrive",
                Category = DebloatCategory.BloatwareApps,
                IncludedInRecommended = false,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\OneDrive", "DisableFileSyncNGSC") == 1 ||
                    !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "OneDrive", "OneDrive.exe")),
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    Write-Output 'Arrêt des processus OneDrive...'
                    Stop-Process -Name 'OneDrive' -Force

                    $setup64 = Join-Path $env:SystemRoot 'SysWOW64\OneDriveSetup.exe'
                    $setup32 = Join-Path $env:SystemRoot 'System32\OneDriveSetup.exe'
                    if (Test-Path $setup64) {
                        Start-Process -FilePath $setup64 -ArgumentList '/uninstall' -Wait -NoNewWindow
                    } elseif (Test-Path $setup32) {
                        Start-Process -FilePath $setup32 -ArgumentList '/uninstall' -Wait -NoNewWindow
                    }

                    Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'OneDrive' -Force
                    New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\OneDrive' -Force | Out-Null
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\OneDrive' -Name 'DisableFileSyncNGSC' -Value 1 -Type DWord
                    Write-Output 'OneDrive désinstallé et désactivé.'
                    """
            },
			new()
            {
                Id = "apps_edge",
                TitleKey = "debloat_task_remove_edge",
                DefaultTitle = "Supprimer complètement Microsoft Edge (hors WebView2)",
                Category = DebloatCategory.BloatwareApps,
                IncludedInRecommended = false,
                CheckIsApplied = () =>
                    !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe")) &&
                    !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe")),
                PowerShellScript = helper + """
                    $ErrorActionPreference = 'SilentlyContinue'
                    Write-Output 'Fermeture de Microsoft Edge...'
                    Stop-Process -Name 'msedge' -Force

                    $edgeBases = @(
                        (Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application'),
                        (Join-Path $env:ProgramFiles 'Microsoft\Edge\Application')
                    )

                    foreach ($base in $edgeBases) {
                        if (Test-Path $base) {
                            $setup = Get-ChildItem -Path $base -Filter 'setup.exe' -Recurse |
                                     Where-Object { $_.FullName -like '*\Installer\setup.exe' } |
                                     Select-Object -First 1
                            if ($setup) {
                                Write-Output "Désinstallation système via $($setup.FullName)..."
                                Start-Process -FilePath $setup.FullName -ArgumentList '--uninstall --system-level --verbose-logging --force-uninstall' -Wait -NoNewWindow
                            }
                        }
                    }

                    Get-AppxPackage -AllUsers | Where-Object { $_.Name -like '*MicrosoftEdge*' -and $_.Name -notlike '*WebView*' -and -not $_.NonRemovable } | ForEach-Object {
                        Remove-AppxPackage -Package $_.PackageFullName -AllUsers -ErrorAction SilentlyContinue
                    }

                    New-Item -Path 'HKLM:\SOFTWARE\Microsoft\EdgeUpdate' -Force | Out-Null
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\EdgeUpdate' -Name 'DoNotUpdateToEdgeWithChromium' -Value 1 -Type DWord

                    Remove-Item -Path (Join-Path $env:PUBLIC 'Desktop\Microsoft Edge.lnk') -Force -ErrorAction SilentlyContinue
                    Remove-Item -Path (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Microsoft Edge.lnk') -Force -ErrorAction SilentlyContinue
                    Write-Output 'Microsoft Edge supprimé.'
                    """
            },
            new()
            {
                Id = "apps_copilot_remove",
                TitleKey = "debloat_task_remove_copilot",
                DefaultTitle = "Supprimer complètement l'application Microsoft Copilot",
                Category = DebloatCategory.BloatwareApps,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    !AreAnyAppxPrefixesInstalled("Microsoft.Copilot_", "Microsoft.Windows.Ai.Copilot.Provider_") &&
                    (ReadDword(RegistryHive.CurrentUser, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot") == 1 ||
                     ReadDword(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot") == 1),
                PowerShellScript = helper + """
                    $ErrorActionPreference = 'SilentlyContinue'
                    Write-Output 'Suppression des paquets Microsoft Copilot...'
                    Remove-BloatPattern '*Microsoft.Copilot*'
                    Remove-BloatPattern '*Copilot*'

                    New-Item -Path 'HKCU:\Software\Policies\Microsoft\Windows\WindowsCopilot' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\Software\Policies\Microsoft\Windows\WindowsCopilot' -Name 'TurnOffWindowsCopilot' -Value 1 -Type DWord

                    New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot' -Force | Out-Null
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot' -Name 'TurnOffWindowsCopilot' -Value 1 -Type DWord

                    New-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name 'ShowCopilotButton' -Value 0 -Type DWord
                    Write-Output 'Application Microsoft Copilot supprimée et désactivée.'
                    """
            },

            // --- 2. TÉLÉMÉTRIE & CONFIDENTIALITÉ ---
            new()
            {
                Id = "priv_telemetry",
                TitleKey = "debloat_task_telemetry",
                DefaultTitle = "Désactiver la télémétrie Windows et le service DiagTrack",
                Category = DebloatCategory.PrivacyTelemetry,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry") == 0 &&
                    ReadDword(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services\DiagTrack", "Start") == 4,
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection' -Force | Out-Null
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection' -Name 'AllowTelemetry' -Value 0 -Type DWord
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DataCollection' -Name 'DoNotShowFeedbackNotifications' -Value 1 -Type DWord

                    foreach ($svc in @('DiagTrack', 'dmwappushservice')) {
                        Stop-Service -Name $svc -Force
                        Set-Service -Name $svc -StartupType Disabled
                    }
                    Write-Output 'Télémétrie et services DiagTrack/dmwappushservice désactivés.'
                    """
            },
            new()
            {
                Id = "priv_ads_suggestions",
                TitleKey = "debloat_task_ads",
                DefaultTitle = "Désactiver l'ID publicitaire, les astuces et suggestions",
                Category = DebloatCategory.PrivacyTelemetry,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled") == 0 &&
                    ReadDword(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures") == 1,
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    New-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo' -Name 'Enabled' -Value 0 -Type DWord

                    $cdm = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager'
                    New-Item -Path $cdm -Force | Out-Null
                    $keys = @(
                        'ContentDeliveryAllowed', 'OemPreInstalledAppsEnabled', 'PreInstalledAppsEnabled',
                        'PreInstalledAppsEverEnabled', 'SilentInstalledAppsEnabled', 'SoftLandingEnabled',
                        'SubscribedContent-310093Enabled', 'SubscribedContent-338387Enabled',
                        'SubscribedContent-338388Enabled', 'SubscribedContent-338389Enabled',
                        'SubscribedContent-338393Enabled', 'SubscribedContent-353694Enabled',
                        'SubscribedContent-353696Enabled', 'SystemPaneSuggestionsEnabled'
                    )
                    foreach ($k in $keys) {
                        Set-ItemProperty -Path $cdm -Name $k -Value 0 -Type DWord
                    }

                    New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\CloudContent' -Force | Out-Null
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\CloudContent' -Name 'DisableWindowsConsumerFeatures' -Value 1 -Type DWord
                    Write-Output 'Publicités ciblées et installations silencieuses bloquées.'
                    """
            },
            new()
            {
                Id = "priv_activity_history",
                TitleKey = "debloat_task_activity",
                DefaultTitle = "Désactiver l'historique d'activité Windows",
                Category = DebloatCategory.PrivacyTelemetry,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed") == 0 &&
                    ReadDword(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities") == 0,
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System' -Force | Out-Null
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System' -Name 'EnableActivityFeed' -Value 0 -Type DWord
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System' -Name 'PublishUserActivities' -Value 0 -Type DWord
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System' -Name 'UploadUserActivities' -Value 0 -Type DWord

                    New-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name 'Start_TrackProgs' -Value 0 -Type DWord
                    Write-Output 'Historique d''activité Windows désactivé.'
                    """
            },

            // --- 3. OPTIMISATION RAM & CPU ---
            new()
            {
                Id = "perf_background_apps",
                TitleKey = "debloat_task_bg_apps",
                DefaultTitle = "Bloquer les applications UWP en arrière-plan (gain RAM/CPU)",
                Category = DebloatCategory.PerformanceTweaks,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled") == 1 ||
                    ReadDword(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy", "LetAppsRunInBackground") == 2,
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    New-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications' -Name 'GlobalUserDisabled' -Value 1 -Type DWord

                    New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy' -Force | Out-Null
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\AppPrivacy' -Name 'LetAppsRunInBackground' -Value 2 -Type DWord
                    Write-Output 'Exécution en arrière-plan des applications UWP désactivée.'
                    """
            },
            new()
            {
                Id = "perf_bing_search",
                TitleKey = "debloat_task_bing_search",
                DefaultTitle = "Désactiver la recherche Web Bing dans le menu Démarrer",
                Category = DebloatCategory.PerformanceTweaks,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.CurrentUser, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions") == 1 ||
                    ReadDword(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled") == 0,
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    New-Item -Path 'HKCU:\Software\Policies\Microsoft\Windows\Explorer' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\Software\Policies\Microsoft\Windows\Explorer' -Name 'DisableSearchBoxSuggestions' -Value 1 -Type DWord

                    New-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Search' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Search' -Name 'BingSearchEnabled' -Value 0 -Type DWord
                    Write-Output 'Recherche Web Bing désactivée dans le menu Démarrer.'
                    """
            },
            new()
            {
                Id = "perf_widgets",
                TitleKey = "debloat_task_widgets",
                DefaultTitle = "Désactiver les Widgets / Actualités et champs d'intérêt",
                Category = DebloatCategory.PerformanceTweaks,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests") == 0 ||
                    ReadDword(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa") == 0,
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Dsh' -Force | Out-Null
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Dsh' -Name 'AllowNewsAndInterests' -Value 0 -Type DWord

                    New-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name 'TaskbarDa' -Value 0 -Type DWord
                    Write-Output 'Widgets et flux d''actualités désactivés.'
                    """
            },
            new()
            {
                Id = "perf_copilot",
                TitleKey = "debloat_task_copilot",
                DefaultTitle = "Désactiver Windows Copilot",
                Category = DebloatCategory.PerformanceTweaks,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.CurrentUser, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot") == 1 ||
                    ReadDword(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot") == 1,
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    New-Item -Path 'HKCU:\Software\Policies\Microsoft\Windows\WindowsCopilot' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\Software\Policies\Microsoft\Windows\WindowsCopilot' -Name 'TurnOffWindowsCopilot' -Value 1 -Type DWord

                    New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot' -Force | Out-Null
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot' -Name 'TurnOffWindowsCopilot' -Value 1 -Type DWord

                    New-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name 'ShowCopilotButton' -Value 0 -Type DWord
                    Write-Output 'Windows Copilot désactivé.'
                    """
            },
            new()
            {
                Id = "perf_gamedvr",
                TitleKey = "debloat_task_gamedvr",
                DefaultTitle = "Désactiver l'enregistrement vidéo en arrière-plan (Game DVR)",
                Category = DebloatCategory.PerformanceTweaks,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled") == 0 &&
                    ReadDword(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR") == 0,
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    New-Item -Path 'HKCU:\System\GameConfigStore' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\System\GameConfigStore' -Name 'GameDVR_Enabled' -Value 0 -Type DWord

                    New-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\GameDVR' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\GameDVR' -Name 'AppCaptureEnabled' -Value 0 -Type DWord

                    New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\GameDVR' -Force | Out-Null
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\GameDVR' -Name 'AllowGameDVR' -Value 0 -Type DWord
                    Write-Output 'Game DVR et capture d''écran en arrière-plan désactivés.'
                    """
            },
            new()
            {
                Id = "perf_hibernation",
                TitleKey = "debloat_task_hibernation",
                DefaultTitle = "Désactiver la veille prolongée (libère hiberfil.sys)",
                Category = DebloatCategory.PerformanceTweaks,
                IncludedInRecommended = false,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled") == 0,
                PowerShellScript = """
                    powercfg.exe /hibernate off
                    Write-Output 'Veille prolongée désactivée (hiberfil.sys supprimé).'
                    """
            },
			// --- 4. PRÉ-RÉGLAGES POSTE DE TRAVAIL ---
            new()
            {
                Id = "ws_explorer_extensions",
                TitleKey = "debloat_task_explorer_ext",
                DefaultTitle = "Afficher les extensions de fichiers et les dossiers masqués dans l'Explorateur",
                Category = DebloatCategory.WorkstationTweaks,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt") == 0 &&
                    ReadDword(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Hidden") == 1,
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    $adv = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
                    New-Item -Path $adv -Force | Out-Null
                    Set-ItemProperty -Path $adv -Name 'HideFileExt' -Value 0 -Type DWord
                    Set-ItemProperty -Path $adv -Name 'Hidden' -Value 1 -Type DWord
                    Write-Output 'Extensions de fichiers et éléments masqués activés dans l''Explorateur.'
                    """
            },
            new()
            {
                Id = "ws_explorer_this_pc",
                TitleKey = "debloat_task_explorer_thispc",
                DefaultTitle = "Ouvrir l'Explorateur de fichiers directement sur « Ce PC »",
                Category = DebloatCategory.WorkstationTweaks,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "LaunchTo") == 1,
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    $adv = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
                    New-Item -Path $adv -Force | Out-Null
                    Set-ItemProperty -Path $adv -Name 'LaunchTo' -Value 1 -Type DWord
                    Write-Output 'Ouverture par défaut de l''Explorateur sur Ce PC configurée.'
                    """
            },
            new()
            {
                Id = "ws_win11_context_menu",
                TitleKey = "debloat_task_win11_context",
                DefaultTitle = "Restaurer le menu contextuel complet (classique) sur Windows 11",
                Category = DebloatCategory.WorkstationTweaks,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    SubKeyExists(RegistryHive.CurrentUser, @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32"),
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    $clsidPath = 'HKCU:\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32'
                    New-Item -Path $clsidPath -Force | Out-Null
                    Set-ItemProperty -Path $clsidPath -Name '(Default)' -Value '' -Type String
                    Write-Output 'Menu contextuel classique Windows 11 activé (effectif au redémarrage de l''Explorateur ou de la session).'
                    """
            },
            new()
            {
                Id = "ws_disable_fast_startup",
                TitleKey = "debloat_task_fast_startup",
                DefaultTitle = "Désactiver le démarrage rapide Windows (Fast Startup)",
                Category = DebloatCategory.WorkstationTweaks,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled") == 0,
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    $pwrPath = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power'
                    New-Item -Path $pwrPath -Force | Out-Null
                    Set-ItemProperty -Path $pwrPath -Name 'HiberbootEnabled' -Value 0 -Type DWord
                    Write-Output 'Démarrage rapide Windows (Fast Startup) désactivé.'
                    """
            },
            new()
            {
                Id = "ws_power_high_perf_no_sleep",
                TitleKey = "debloat_task_power_high_perf",
                DefaultTitle = "Activer le mode Performances élevées et désactiver la veille sur secteur",
                Category = DebloatCategory.WorkstationTweaks,
                IncludedInRecommended = false,
                CheckIsApplied = () =>
                {
                    try
                    {
                        using RegistryKey? activeScheme = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes");
                        string? current = activeScheme?.GetValue("ActivePowerScheme") as string;
                        return string.Equals(current, "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", StringComparison.OrdinalIgnoreCase);
                    }
                    catch
                    {
                        return false;
                    }
                },
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    $highPerfGuid = '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c'
                    powercfg.exe -duplicatescheme $highPerfGuid | Out-Null
                    powercfg.exe /setactive $highPerfGuid
                    powercfg.exe /change standby-timeout-ac 0
                    powercfg.exe /change hibernate-timeout-ac 0
                    Write-Output 'Mode Performances élevées activé et mise en veille sur secteur désactivée.'
                    """
            },
			new()
            {
                Id = "ws_taskbar_clean_items",
                TitleKey = "debloat_task_taskbar_items",
                DefaultTitle = "Désactiver Vue tâches, Widgets et « Reprendre » dans la barre des tâches",
                Category = DebloatCategory.WorkstationTweaks,
                IncludedInRecommended = true,
                CheckIsApplied = () =>
                    ReadDword(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowTaskViewButton") == 0 &&
                    ReadDword(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "TaskbarDa") == 0 &&
                    ReadDword(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\CrossDeviceResume\Configuration", "IsResumeAllowed") == 0,
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    $adv = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'
                    New-Item -Path $adv -Force | Out-Null
                    Set-ItemProperty -Path $adv -Name 'ShowTaskViewButton' -Value 0 -Type DWord
                    Set-ItemProperty -Path $adv -Name 'TaskbarDa' -Value 0 -Type DWord

                    New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Dsh' -Force | Out-Null
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Dsh' -Name 'AllowNewsAndInterests' -Value 0 -Type DWord

                    $cdr = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\CrossDeviceResume\Configuration'
                    New-Item -Path $cdr -Force | Out-Null
                    Set-ItemProperty -Path $cdr -Name 'IsResumeAllowed' -Value 0 -Type DWord

                    New-Item -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System' -Force | Out-Null
                    Set-ItemProperty -Path 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\System' -Name 'EnableCrossDeviceResume' -Value 0 -Type DWord

                    Write-Output 'Vue tâches, Widgets et Reprendre désactivés dans la barre des tâches.'
                    """
            },
            new()
            {
                Id = "ws_taskbar_pins_firefox_explorer",
                TitleKey = "debloat_task_taskbar_pins",
                DefaultTitle = "Ne garder épinglés que Firefox et l'Explorateur Windows dans la barre des tâches",
                Category = DebloatCategory.WorkstationTweaks,
                IncludedInRecommended = false,
                CheckIsApplied = () =>
                {
                    try
                    {
                        string pinnedDir = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
                        if (!Directory.Exists(pinnedDir))
                            return false;

                        string[] links = Directory.GetFiles(pinnedDir, "*.lnk");
                        return links.Length > 0 &&
                               links.Length <= 2 &&
                               links.All(f =>
                               {
                                   string name = Path.GetFileNameWithoutExtension(f);
                                   return name.Contains("Explorer", StringComparison.OrdinalIgnoreCase) ||
                                          name.Contains("Explorateur", StringComparison.OrdinalIgnoreCase) ||
                                          name.Contains("Firefox", StringComparison.OrdinalIgnoreCase);
                               });
                    }
                    catch
                    {
                        return false;
                    }
                },
                PowerShellScript = """
                    $ErrorActionPreference = 'SilentlyContinue'
                    $shell = New-Object -ComObject Shell.Application
                    $appsFolder = $shell.Namespace('shell:::{4234d49b-0245-4df3-b780-3893943456e1}')

                    if ($null -ne $appsFolder) {
                        foreach ($item in @($appsFolder.Items())) {
                            $isTarget = $item.Name -match '^(Mozilla Firefox|Firefox|File Explorer|Explorateur de fichiers|Explorateur Windows)$'
                            foreach ($verb in @($item.Verbs())) {
                                $vName = $verb.Name.Replace('&', '')
                                if (-not $isTarget -and ($vName -match 'Unpin from taskbar|Désépingler de la barre des tâches')) {
                                    $verb.DoIt()
                                }
                                if ($isTarget -and ($vName -match '^(Pin to taskbar|Épingler à la barre des tâches)$')) {
                                    $verb.DoIt()
                                }
                            }
                        }
                    }

                    $pinnedDir = Join-Path $env:APPDATA 'Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar'
                    New-Item -ItemType Directory -Path $pinnedDir -Force | Out-Null

                    Get-ChildItem -Path $pinnedDir -Filter '*.lnk' | Where-Object {
                        $_.BaseName -notmatch 'Explorer|Explorateur|Firefox'
                    } | ForEach-Object {
                        Remove-Item -Path $_.FullName -Force -ErrorAction SilentlyContinue
                    }

                    $ffExe = @(
                        (Join-Path $env:ProgramFiles 'Mozilla Firefox\firefox.exe'),
                        (Join-Path ${env:ProgramFiles(x86)} 'Mozilla Firefox\firefox.exe'),
                        (Join-Path $env:LOCALAPPDATA 'Mozilla Firefox\firefox.exe')
                    ) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

                    if ($ffExe -and @(Get-ChildItem -Path $pinnedDir -Filter '*.lnk' | Where-Object { $_.BaseName -match 'Firefox' }).Count -eq 0) {
                        $wsh = New-Object -ComObject WScript.Shell
                        $ffLnk = $wsh.CreateShortcut((Join-Path $pinnedDir 'Firefox.lnk'))
                        $ffLnk.TargetPath = $ffExe
                        $ffLnk.WorkingDirectory = (Split-Path $ffExe -Parent)
                        $ffLnk.Save()
                    }

                    New-Item -Path 'HKCU:\Software\Policies\Microsoft\Windows\Explorer' -Force | Out-Null
                    Set-ItemProperty -Path 'HKCU:\Software\Policies\Microsoft\Windows\Explorer' -Name 'NoPinningStoreToTaskbar' -Value 1 -Type DWord

                    Write-Output 'Barre des tâches configurée : uniquement Firefox et Explorateur Windows épinglés.'
                    """
            }
        };
    }
	
	public async Task<bool> CreateSystemRestorePointAsync(
        string description,
        Action<string>? onOutputLine,
        CancellationToken ct)
    {
        string safeDesc = (description ?? "Nunute Debloat").Replace("'", "''");
        string script = $$"""
            $ErrorActionPreference = 'Stop'
            $srRegPath = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore'
            $hadFreq = $false
            $oldFreq = $null

            try {
                Write-Output 'Vérification de la protection système sur le lecteur Windows...'
                Enable-ComputerRestore -Drive $env:SystemDrive -ErrorAction SilentlyContinue

                if (Test-Path $srRegPath) {
                    $prop = Get-ItemProperty -Path $srRegPath -Name 'SystemRestorePointCreationFrequency' -ErrorAction SilentlyContinue
                    if ($null -ne $prop) {
                        $hadFreq = $true
                        $oldFreq = $prop.SystemRestorePointCreationFrequency
                    }
                    Set-ItemProperty -Path $srRegPath -Name 'SystemRestorePointCreationFrequency' -Value 0 -Type DWord -Force
                }

                Write-Output 'Création du point de restauration : {{safeDesc}}...'
                Checkpoint-Computer -Description '{{safeDesc}}' -RestorePointType 'MODIFY_SETTINGS' -ErrorAction Stop
                Write-Output 'Point de restauration système créé avec succès.'
                exit 0
            } catch {
                Write-Output "[ERREUR] Impossible de créer le point de restauration : $($_.Exception.Message)"
                exit 1
            } finally {
                if (Test-Path $srRegPath) {
                    if ($hadFreq) {
                        Set-ItemProperty -Path $srRegPath -Name 'SystemRestorePointCreationFrequency' -Value $oldFreq -Type DWord -Force -ErrorAction SilentlyContinue
                    } else {
                        Remove-ItemProperty -Path $srRegPath -Name 'SystemRestorePointCreationFrequency' -Force -ErrorAction SilentlyContinue
                    }
                }
            }
            """;

        return await RunPowerShellSnippetAsync(script, onOutputLine, ct);
    }
}