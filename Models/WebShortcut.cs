using System.ComponentModel;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Media;

namespace Nunute.Models;

public class WebShortcut : INotifyPropertyChanged
{
    private string _name = string.Empty;
    private string _url = string.Empty;
    private string _iconPath = string.Empty;
    private bool _isChecked;
    private bool _isOnDesktop;
    private ImageSource? _icon;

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

    public string Url
    {
        get => _url;
        set
        {
            if (_url != value)
            {
                _url = value;
                OnPropertyChanged(nameof(Url));
                OnPropertyChanged(nameof(ToolTipText));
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
    public bool IsOnDesktop
    {
        get => _isOnDesktop;
        set
        {
            if (_isOnDesktop != value)
            {
                _isOnDesktop = value;
                OnPropertyChanged(nameof(IsOnDesktop));
                OnPropertyChanged(nameof(DesktopBadgeVisibility));
            }
        }
    }

    [JsonIgnore]
    public Visibility DesktopBadgeVisibility => IsOnDesktop ? Visibility.Visible : Visibility.Collapsed;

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
    public string ToolTipText => string.IsNullOrWhiteSpace(Url) ? Name : $"{Name}\n{Url}";

    public event PropertyChangedEventHandler? PropertyChanged;

    public void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}