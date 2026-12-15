using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nunute.Services;

namespace Nunute;

public partial class DiskInfoWindow : Window
{
    private readonly DiskHealthAndBenchmarkService _service = new();
    private readonly string? _preferredDriveLetter;
    private List<PhysicalDiskHealthInfo> _disks = new();
    private bool _playedInitialAlertSound;

    public DiskInfoWindow(string? preferredDriveLetter = null)
    {
        InitializeComponent();
        _preferredDriveLetter = preferredDriveLetter;
        Loaded += async (_, _) => await LoadDisksAsync();
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private async Task LoadDisksAsync()
    {
        RefreshDiskInfoBtn.IsEnabled = false;
        CopyDiskInfoBtn.IsEnabled = false;
        DiskInfoStatusText.Text = Res("sysinfo_loading");

        try
        {
            _disks = await _service.CollectPhysicalDisksAsync(IsFrench);
            DiskTabsList.ItemsSource = _disks;

            if (_disks.Any(d => d.HasAlert) && !_playedInitialAlertSound)
            {
                _playedInitialAlertSound = true;
                SystemSounds.Exclamation.Play();
            }

            if (_disks.Count > 0)
            {
                int selectedIdx = 0;
                if (!string.IsNullOrWhiteSpace(_preferredDriveLetter))
                {
                    string cleanLetter = _preferredDriveLetter.TrimEnd('\\');
                    int match = _disks.FindIndex(d =>
                        d.DriveLetters.Contains(cleanLetter, StringComparison.OrdinalIgnoreCase));
                    if (match >= 0)
                        selectedIdx = match;
                }
                DiskTabsList.SelectedIndex = selectedIdx;
            }

            DiskInfoStatusText.Text = string.Empty;
        }
        finally
        {
            RefreshDiskInfoBtn.IsEnabled = true;
            CopyDiskInfoBtn.IsEnabled = DiskTabsList.SelectedItem is PhysicalDiskHealthInfo;
        }
    }

    private void OnDiskTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DiskTabsList.SelectedItem is not PhysicalDiskHealthInfo disk)
            return;

        DiskHeaderTitleText.Text = disk.HeaderTitle;
        HealthBadgeBorder.Background = disk.BadgeGradientBrush;
        HealthBadgeText.Foreground = disk.BadgeTextBrush;
        HealthBadgeText.Text = disk.HealthDisplay;
        TempBadgeBorder.Background = disk.TempBadgeBrush;
        TempBadgeText.Text = disk.TemperatureDisplay;

        if (disk.HasAlert)
        {
            DiskAlertBanner.Visibility = Visibility.Visible;
            DiskAlertBanner.Background = new SolidColorBrush(disk.HealthLevel == DiskHealthLevel.Bad
                ? Color.FromRgb(153, 27, 27)
                : Color.FromRgb(161, 98, 7));
            DiskAlertBannerText.Foreground = Brushes.White;
            DiskAlertBannerText.Text = $"{disk.HealthStatusText} — {disk.AlertSummaryText}";
        }
        else
        {
            DiskAlertBanner.Visibility = Visibility.Collapsed;
        }

        FirmwareBox.Text = disk.Firmware;
        SerialBox.Text = disk.SerialNumber;
        InterfaceBox.Text = disk.InterfaceType;
        TransferModeBox.Text = disk.TransferMode;
        DriveLettersBox.Text = disk.DriveLetters;
        StandardBox.Text = disk.Standard;
        FeaturesBox.Text = disk.Features;

        HostReadsBox.Text = disk.HostReadsFormatted;
        HostWritesBox.Text = disk.HostWritesFormatted;
        RotationBox.Text = disk.RotationRateText;
        PowerCountBox.Text = disk.PowerOnCountText;
        PowerHoursBox.Text = disk.PowerOnHoursText;

        SmartAttributesGrid.ItemsSource = disk.SmartAttributes;
        CopyDiskInfoBtn.IsEnabled = true;
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        _playedInitialAlertSound = false;
        await LoadDisksAsync();
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (DiskTabsList.SelectedItem is not PhysicalDiskHealthInfo disk)
            return;

        Clipboard.SetText(disk.ToClipboardText(IsFrench));
        DiskInfoStatusText.Text = Res("sysinfo_copied_status");
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}