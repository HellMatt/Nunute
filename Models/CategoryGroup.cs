using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Nunute.Models;

public class CategoryGroup : INotifyPropertyChanged
{
    private bool? _isGroupChecked = false;
    private bool _isExpanded = true;
    private string _countSummary = string.Empty;

    public string Name { get; set; } = string.Empty;
    public List<AppEntry> Apps { get; set; } = new();

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded != value)
            {
                _isExpanded = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ExpandGlyph));
            }
        }
    }

    public string ExpandGlyph => IsExpanded ? "▾" : "▸";

    public string CountSummary
    {
        get => _countSummary;
        private set
        {
            if (_countSummary != value)
            {
                _countSummary = value;
                OnPropertyChanged();
            }
        }
    }

    public void UpdateCountSummary()
    {
        int total = Apps.Count;
        int installed = Apps.Count(a => a.IsInstalled);
        CountSummary = $"({installed}/{total})";
    }

    public bool? IsGroupChecked
    {
        get => _isGroupChecked;
        private set
        {
            if (_isGroupChecked != value)
            {
                _isGroupChecked = value;
                OnPropertyChanged();
            }
        }
    }

    public void ToggleAll()
    {
        if (Apps.Count == 0)
            return;

        bool targetState = _isGroupChecked != true;
        foreach (AppEntry app in Apps)
            app.IsChecked = targetState;

        RefreshCheckState();
    }

    public void RefreshCheckState()
    {
        if (Apps.Count == 0)
        {
            IsGroupChecked = false;
            return;
        }

        int checkedCount = Apps.Count(a => a.IsChecked);
        if (checkedCount == 0)
            IsGroupChecked = false;
        else if (checkedCount == Apps.Count)
            IsGroupChecked = true;
        else
            IsGroupChecked = null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}