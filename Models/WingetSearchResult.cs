using System.ComponentModel;
using System.Windows.Media;

namespace Nunute.Models;

public class WingetSearchResult : INotifyPropertyChanged
{
    private ImageSource? _icon;
    private long? _sizeBytes;
    private string _sizeText = string.Empty;

    public string Name { get; set; } = string.Empty;
    public string WingetId { get; set; } = string.Empty;
    public string Version { get; set; } = string.Empty;
    public string AvailableVersion { get; set; } = string.Empty;
    public string Source { get; set; } = "winget";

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

    public WingetSearchResult()
    {
    }

    public WingetSearchResult(
        string name,
        string wingetId,
        string version,
        string source,
        string availableVersion = "")
    {
        Name = name;
        WingetId = wingetId;
        Version = version;
        Source = source;
        AvailableVersion = availableVersion;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
