using System.ComponentModel;
using System.Text;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace Nunute.Models;

public enum WingetStatus
{
    NotInstalled,
    UpToDate,
    UpdateAvailable,
    Working
}

public class AppEntry : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _wingetId = string.Empty;
    private string _category = "Utilities";
    private string _iconPath = string.Empty;
    private string _scope = string.Empty;
    private string _overrideArgs = string.Empty;
    private bool _ignoreUpdates;
    private bool _isChecked;
    private WingetStatus _status = WingetStatus.NotInstalled;
    private ImageSource? _icon;
    private long? _sizeBytes;
    private string _sizeText = string.Empty;
    private string _installedVersion = string.Empty;
    private string _availableVersion = string.Empty;

    public string Name
    {
        get => _name;
        set
        {
            if (_name != value)
            {
                _name = value;
                OnPropertyChanged(nameof(Name));
            }
        }
    }

    public string WingetId
    {
        get => _wingetId;
        set
        {
            if (_wingetId != value)
            {
                _wingetId = value;
                OnPropertyChanged(nameof(WingetId));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    public string Category
    {
        get => _category;
        set
        {
            if (_category != value)
            {
                _category = value;
                OnPropertyChanged(nameof(Category));
            }
        }
    }

    public string IconPath
    {
        get => _iconPath;
        set
        {
            if (_iconPath != value)
            {
                _iconPath = value;
                OnPropertyChanged(nameof(IconPath));
            }
        }
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string Scope
    {
        get => _scope;
        set
        {
            string normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
            if (normalized is not ("machine" or "user"))
                normalized = string.Empty;

            if (_scope != normalized)
            {
                _scope = normalized;
                OnPropertyChanged(nameof(Scope));
                OnPropertyChanged(nameof(ScopeDisplay));
            }
        }
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string OverrideArgs
    {
        get => _overrideArgs;
        set
        {
            string clean = value ?? string.Empty;
            if (_overrideArgs != clean)
            {
                _overrideArgs = clean;
                OnPropertyChanged(nameof(OverrideArgs));
            }
        }
    }

    [JsonIgnore]
    public string ScopeDisplay => Scope switch
    {
        "machine" => "Machine",
        "user" => "User",
        _ => "Auto"
    };

    public string AppendCustomWingetArgs(string baseArgs)
    {
        var sb = new StringBuilder(baseArgs);

        if (Scope is "machine" or "user")
            sb.Append($" --scope {Scope}");

        if (!string.IsNullOrWhiteSpace(OverrideArgs))
        {
            string escaped = OverrideArgs.Replace("\"", "\\\"");
            sb.Append($" --override \"{escaped}\"");
        }

        return sb.ToString();
    }

    public bool IgnoreUpdates
    {
        get => _ignoreUpdates;
        set
        {
            if (_ignoreUpdates != value)
            {
                _ignoreUpdates = value;
                OnPropertyChanged(nameof(IgnoreUpdates));
                OnPropertyChanged(nameof(PinVisibility));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    [JsonIgnore]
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

    [JsonIgnore]
    public WingetStatus Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged(nameof(Status));
                OnPropertyChanged(nameof(IsInstalled));
                OnPropertyChanged(nameof(StatusBrush));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    [JsonIgnore]
    public bool IsInstalled => Status is WingetStatus.UpToDate or WingetStatus.UpdateAvailable;

    [JsonIgnore]
    public Brush StatusBrush => Status switch
    {
        WingetStatus.UpToDate => ResolveThemeBrush("StatusUpToDateBrush", "#2E7D32"),
        WingetStatus.UpdateAvailable => ResolveThemeBrush("StatusUpdateBrush", "#EF6C00"),
        WingetStatus.Working => ResolveThemeBrush("StatusWorkingBrush", "#0288D1"),
        _ => ResolveThemeBrush("StatusNotInstalledBrush", "#757575")
    };

    [JsonIgnore]
    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            if (_icon != value)
            {
                _icon = value;
                OnPropertyChanged(nameof(Icon));
            }
        }
    }

    [JsonIgnore]
    public long? SizeBytes
    {
        get => _sizeBytes;
        set
        {
            if (_sizeBytes != value)
            {
                _sizeBytes = value;
                OnPropertyChanged(nameof(SizeBytes));
            }
        }
    }

    [JsonIgnore]
    public string SizeText
    {
        get => _sizeText;
        set
        {
            if (_sizeText != value)
            {
                _sizeText = value;
                OnPropertyChanged(nameof(SizeText));
            }
        }
    }

    [JsonIgnore]
    public string InstalledVersion
    {
        get => _installedVersion;
        set
        {
            if (_installedVersion != value)
            {
                _installedVersion = value;
                OnPropertyChanged(nameof(InstalledVersion));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    [JsonIgnore]
    public string AvailableVersion
    {
        get => _availableVersion;
        set
        {
            if (_availableVersion != value)
            {
                _availableVersion = value;
                OnPropertyChanged(nameof(AvailableVersion));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    [JsonIgnore]
    public Visibility PinVisibility => IgnoreUpdates ? Visibility.Visible : Visibility.Collapsed;

    [JsonIgnore]
    public string ToolTipText
    {
        get
        {
            string idFmt = ResolveText("tooltip_winget_id", "Winget ID: {0}");
            string installedFmt = ResolveText("tooltip_installed_version", "Installed version: {0}");
            string availableFmt = ResolveText("tooltip_available_version", "Available update: {0}");
            string notInstalledTxt = ResolveText("tooltip_not_installed", "Status: Not installed");
            string unknownTxt = ResolveText("tooltip_unknown_version", "Unknown");

            var lines = new List<string>
            {
                string.Format(idFmt, string.IsNullOrWhiteSpace(WingetId) ? "-" : WingetId)
            };

            if (Status == WingetStatus.NotInstalled)
            {
                lines.Add(notInstalledTxt);
            }
            else
            {
                string ver = string.IsNullOrWhiteSpace(InstalledVersion) ? unknownTxt : InstalledVersion;
                lines.Add(string.Format(installedFmt, ver));

                if (Status == WingetStatus.UpdateAvailable && !string.IsNullOrWhiteSpace(AvailableVersion))
                    lines.Add(string.Format(availableFmt, AvailableVersion));
            }

            if (IgnoreUpdates)
                lines.Add(ResolveText("tooltip_updates_ignored", "Updates: Ignored (pinned)"));

            return string.Join(Environment.NewLine, lines);
        }
    }

    public void NotifyThemeChanged() => OnPropertyChanged(nameof(StatusBrush));

    public void NotifyLanguageChanged() => OnPropertyChanged(nameof(ToolTipText));

    private static Brush ResolveThemeBrush(string key, string fallbackHex)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush)
            return brush;

        var fallback = (SolidColorBrush)new BrushConverter().ConvertFromString(fallbackHex)!;
        fallback.Freeze();
        return fallback;
    }

    private static string ResolveText(string key, string fallback) =>
        Application.Current?.TryFindResource(key) as string ?? fallback;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}