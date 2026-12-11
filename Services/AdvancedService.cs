using System.ComponentModel;
using System.Windows;

namespace Nunute.Services;

public enum AdvancedCategory
{
    RuntimesAndPrereqs,
    PostDeploymentMaintenance
}

public sealed class AdvancedTaskItem : INotifyPropertyChanged
{
    private bool _isChecked;
    private string _title = string.Empty;

    public string Id { get; init; } = string.Empty;
    public string TitleKey { get; init; } = string.Empty;
    public string DefaultTitle { get; init; } = string.Empty;
    public AdvancedCategory Category { get; init; }
    public string? WingetId { get; init; }
    public MaintenanceTaskKind? MaintenanceKind { get; init; }
    public bool RequiresAdmin { get; init; }
    public string BadgeText { get; init; } = string.Empty;

    public Visibility BadgeVisibility =>
        string.IsNullOrWhiteSpace(BadgeText) ? Visibility.Collapsed : Visibility.Visible;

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

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class AdvancedCategoryGroup : INotifyPropertyChanged
{
    private bool _isExpanded = true;
    private bool? _isGroupChecked = false;
    private string _countSummary = string.Empty;

    public AdvancedCategory Category { get; init; }
    public string Title { get; set; } = string.Empty;
    public List<AdvancedTaskItem> Tasks { get; init; } = new();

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
        foreach (AdvancedTaskItem task in Tasks)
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

public class AdvancedService
{
    public IReadOnlyList<AdvancedTaskItem> Tasks { get; } = BuildCatalog();

    private static List<AdvancedTaskItem> BuildCatalog() => new()
    {
        // --- 1. RUNTIMES & PRÉREQUIS SYSTÈME ---
        new()
        {
            Id = "rt_dotnet8",
            TitleKey = "adv_rt_dotnet8",
            DefaultTitle = ".NET Desktop Runtime 8 (x64)",
            Category = AdvancedCategory.RuntimesAndPrereqs,
            WingetId = "Microsoft.DotNet.DesktopRuntime.8",
            BadgeText = "WinGet"
        },
        new()
        {
            Id = "rt_dotnet9",
            TitleKey = "adv_rt_dotnet9",
            DefaultTitle = ".NET Desktop Runtime 9 (x64)",
            Category = AdvancedCategory.RuntimesAndPrereqs,
            WingetId = "Microsoft.DotNet.DesktopRuntime.9",
            BadgeText = "WinGet"
        },
        new()
        {
            Id = "rt_vcredist64",
            TitleKey = "adv_rt_vcredist64",
            DefaultTitle = "Microsoft Visual C++ 2015-2022 Redistributable (x64)",
            Category = AdvancedCategory.RuntimesAndPrereqs,
            WingetId = "Microsoft.VCRedist.2015+.x64",
            BadgeText = "WinGet"
        },
        new()
        {
            Id = "rt_vcredist86",
            TitleKey = "adv_rt_vcredist86",
            DefaultTitle = "Microsoft Visual C++ 2015-2022 Redistributable (x86)",
            Category = AdvancedCategory.RuntimesAndPrereqs,
            WingetId = "Microsoft.VCRedist.2015+.x86",
            BadgeText = "WinGet"
        },
        new()
        {
            Id = "rt_java21",
            TitleKey = "adv_rt_java21",
            DefaultTitle = "Eclipse Temurin JRE 21 (Environnement Java)",
            Category = AdvancedCategory.RuntimesAndPrereqs,
            WingetId = "EclipseAdoptium.Temurin.21.JRE",
            BadgeText = "WinGet"
        },
        new()
        {
            Id = "rt_directx",
            TitleKey = "adv_rt_directx",
            DefaultTitle = "DirectX End-User Runtime",
            Category = AdvancedCategory.RuntimesAndPrereqs,
            WingetId = "Microsoft.DirectX",
            BadgeText = "WinGet"
        },

        // --- 2. ACTIONS POST-DÉPLOIEMENT & MAINTENANCE ---
        new()
        {
            Id = "maint_clean_temp",
            TitleKey = "adv_clean_temp",
            DefaultTitle = "Nettoyer les fichiers temporaires et le cache Update",
            Category = AdvancedCategory.PostDeploymentMaintenance,
            MaintenanceKind = MaintenanceTaskKind.CleanTempFiles,
            BadgeText = "Clean"
        },
        new()
        {
            Id = "maint_dism",
            TitleKey = "adv_dism_cleanup",
            DefaultTitle = "Nettoyer le magasin de composants Windows (DISM)",
            Category = AdvancedCategory.PostDeploymentMaintenance,
            MaintenanceKind = MaintenanceTaskKind.DismComponentCleanup,
            RequiresAdmin = true,
            BadgeText = "DISM"
        },
        new()
        {
            Id = "maint_wu",
            TitleKey = "adv_windows_update",
            DefaultTitle = "Lancer la recherche Windows Update",
            Category = AdvancedCategory.PostDeploymentMaintenance,
            MaintenanceKind = MaintenanceTaskKind.WindowsUpdateScan,
            BadgeText = "Update"
        }
    };
}