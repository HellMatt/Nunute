using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Nunute.Services;

namespace Nunute;

public partial class AboutWindow : Window
{
    private readonly SelfUpdateService _updater = new();
    private AppUpdateInfo? _latestUpdate;
    private bool _isDownloading;

    public AboutWindow(bool wingetAvailable, string wingetVersion, bool autoInstallUpdate = false)
    {
        InitializeComponent();

        string currentVersion = SelfUpdateService.GetCurrentVersion();
        VersionSubtitleText.Text = $"Version {currentVersion} — .NET 8 WPF Portable";

        string fmt = Res(wingetAvailable ? "about_winget_ok" : "about_winget_ko",
            wingetAvailable ? "Available ({0})" : "Not detected");

        WingetInfoText.Text = string.Format(fmt, wingetVersion);
        PortableDirText.Text = PortablePaths.DataDir;

        Loaded += async (_, _) =>
        {
            await CheckForUpdatesAsync();

            if (autoInstallUpdate &&
                _latestUpdate?.IsUpdateAvailable == true &&
                !string.IsNullOrWhiteSpace(_latestUpdate.AssetDownloadUrl))
            {
                OnInstallUpdateClick(this, new RoutedEventArgs());
            }
        };
    }

    private string Res(string key, string fallback) =>
        TryFindResource(key) as string ?? fallback;

    private async Task CheckForUpdatesAsync()
    {
        if (_isDownloading)
            return;

        CheckUpdateBtn.IsEnabled = false;
        InstallUpdateBtn.Visibility = Visibility.Collapsed;
        OpenReleaseBtn.Visibility = Visibility.Collapsed;
        UpdateStatusText.Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray;
        UpdateStatusText.Text = Res("about_update_checking", "Checking GitHub for updates...");

        try
        {
            AppUpdateInfo info = await _updater.CheckForUpdateAsync();
            _latestUpdate = info;

            OpenReleaseBtn.Visibility = !string.IsNullOrWhiteSpace(info.ReleaseUrl)
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (info.IsUpdateAvailable)
            {
                UpdateStatusText.Foreground = TryFindResource("StatusUpdateBrush") as Brush ?? Brushes.DarkOrange;

                if (!string.IsNullOrWhiteSpace(info.AssetDownloadUrl))
                {
                    bool isFr = string.Equals(App.Language.CurrentLanguage, "fr", StringComparison.OrdinalIgnoreCase);
                    string sizeSuffix = info.AssetSizeBytes is > 0
                        ? $" ({AppSizeService.FormatSize(info.AssetSizeBytes, isFr)})"
                        : string.Empty;

                    UpdateStatusText.Text = string.Format(
                        Res("about_update_available", "New version available: v{0} (current: v{1})"),
                        info.LatestVersion,
                        info.CurrentVersion) + sizeSuffix;

                    InstallUpdateBtn.Visibility = Visibility.Visible;
                }
                else
                {
                    UpdateStatusText.Text = string.Format(
                        Res("about_update_no_asset", "Version v{0} found on GitHub (no .exe attached)."),
                        info.LatestVersion);
                }
            }
            else
            {
                UpdateStatusText.Foreground = TryFindResource("StatusUpToDateBrush") as Brush ?? Brushes.Green;
                UpdateStatusText.Text = string.Format(
                    Res("about_update_up_to_date", "Nunute is up to date (v{0})."),
                    info.CurrentVersion);
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText.Foreground = TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray;
            UpdateStatusText.Text = string.Format(
                Res("about_update_error", "Unable to check for updates: {0}"),
                ex.Message);
        }
        finally
        {
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e) =>
        await CheckForUpdatesAsync();

    private void OnOpenReleaseClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_latestUpdate?.ReleaseUrl))
            return;

        Process.Start(new ProcessStartInfo
        {
            FileName = _latestUpdate.ReleaseUrl,
            UseShellExecute = true
        });
    }

    private async void OnInstallUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_isDownloading || string.IsNullOrWhiteSpace(_latestUpdate?.AssetDownloadUrl))
            return;

        _isDownloading = true;
        CheckUpdateBtn.IsEnabled = false;
        InstallUpdateBtn.IsEnabled = false;
        CloseBtn.IsEnabled = false;
        UpdateProgressBar.Value = 0;
        UpdateProgressBar.Visibility = Visibility.Visible;

        string dlFmt = Res("about_update_downloading", "Downloading update... {0:0}%");
        UpdateStatusText.Foreground = TryFindResource("StatusWorkingBrush") as Brush ?? Brushes.DodgerBlue;
        UpdateStatusText.Text = string.Format(dlFmt, 0);

        var progress = new Progress<double>(pct =>
        {
            UpdateProgressBar.Value = pct;
            UpdateStatusText.Text = string.Format(dlFmt, pct);
        });

        try
        {
            await _updater.DownloadAndApplyUpdateAsync(_latestUpdate.AssetDownloadUrl, progress);

            UpdateProgressBar.Visibility = Visibility.Collapsed;

            string prompt = string.Format(
                Res("about_update_restart_prompt", "Nunute v{0} has been downloaded.\n\nRestart now?"),
                _latestUpdate.LatestVersion);

            if (MessageBox.Show(
                    this,
                    prompt,
                    Res("about_update_restart_title", "Update Installed"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information) == MessageBoxResult.Yes)
            {
                SelfUpdateService.RestartApplication();
            }
            else
            {
                UpdateStatusText.Foreground = TryFindResource("StatusUpToDateBrush") as Brush ?? Brushes.Green;
                UpdateStatusText.Text = string.Format(
                    Res("about_update_up_to_date", "Nunute is up to date (v{0})."),
                    _latestUpdate.LatestVersion);
                InstallUpdateBtn.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            UpdateProgressBar.Visibility = Visibility.Collapsed;
            UpdateStatusText.Foreground = TryFindResource("StatusUpdateBrush") as Brush ?? Brushes.DarkOrange;
            UpdateStatusText.Text = string.Format(
                Res("about_update_error", "Unable to update: {0}"),
                ex.Message);
            InstallUpdateBtn.IsEnabled = true;
        }
        finally
        {
            _isDownloading = false;
            CheckUpdateBtn.IsEnabled = true;
            CloseBtn.IsEnabled = true;
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (!_isDownloading)
            Close();
    }
	
	private void OnOpenChangelogClick(object sender, RoutedEventArgs e)
    {
        var settings = new SettingsWindow(openChangelogTab: true)
        {
            Owner = this
        };
        settings.ShowDialog();
    }
}