using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nunute.Services;

namespace Nunute;

public partial class KeysAndWifiWindow : Window
{
    private readonly KeysAndWifiService _service = new();
    private WindowsLicenseSnapshot? _license;
    private List<WifiProfileEntry> _wifiProfiles = new();

    public KeysAndWifiWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await LoadDataAsync();
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private async Task LoadDataAsync()
    {
        RefreshKeysBtn.IsEnabled = false;
        KeysStatusText.Text = Res("sysinfo_loading");

        try
        {
            (_license, _wifiProfiles) = await _service.CollectAllAsync(IsFrench);

            bool reveal = RevealKeysCheckBox.IsChecked == true;
            foreach (WifiProfileEntry w in _wifiProfiles)
                w.RevealPassword = reveal;

            WifiProfilesGrid.ItemsSource = _wifiProfiles;
            WifiCountText.Text = string.Format(Res("keys_wifi_count_fmt"), _wifiProfiles.Count);
            UpdateLicenseDisplay();
            KeysStatusText.Text = string.Empty;
        }
        finally
        {
            RefreshKeysBtn.IsEnabled = true;
        }
    }

    private void UpdateLicenseDisplay()
    {
        if (_license is null)
            return;

        bool reveal = RevealKeysCheckBox.IsChecked == true;
        WinEditionBox.Text = $"{_license.Edition} — {_license.ActivationStatus}";
        WinProductIdBox.Text = _license.ProductId;

        InstalledKeyBox.Text = reveal
            ? _license.InstalledProductKey
            : MaskProductKey(_license.InstalledProductKey);

        OemKeyBox.Text = reveal
            ? _license.OemBiosProductKey
            : MaskProductKey(_license.OemBiosProductKey);
    }

    private static string MaskProductKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length != 29 || key.Count(c => c == '-') != 4)
            return key;

        return $"XXXXX-XXXXX-XXXXX-XXXXX-{key[^5..]}";
    }

    private void OnRevealKeysChanged(object sender, RoutedEventArgs e)
    {
        bool reveal = RevealKeysCheckBox.IsChecked == true;
        UpdateLicenseDisplay();
        foreach (WifiProfileEntry w in _wifiProfiles)
            w.RevealPassword = reveal;
    }

    private void OnCopyInstalledKeyClick(object sender, RoutedEventArgs e)
    {
        if (_license is null || string.IsNullOrWhiteSpace(_license.InstalledProductKey))
            return;

        Clipboard.SetText(_license.InstalledProductKey);
        KeysStatusText.Text = Res("sysinfo_copied_status");
    }

    private void OnCopyOemKeyClick(object sender, RoutedEventArgs e)
    {
        if (_license is null || string.IsNullOrWhiteSpace(_license.OemBiosProductKey))
            return;

        Clipboard.SetText(_license.OemBiosProductKey);
        KeysStatusText.Text = Res("sysinfo_copied_status");
    }

    private void OnWifiSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        CopyWifiPwdBtn.IsEnabled = WifiProfilesGrid.SelectedItem is WifiProfileEntry { HasPassword: true };
    }

    private void OnCopySelectedWifiClick(object sender, RoutedEventArgs e)
    {
        if (WifiProfilesGrid.SelectedItem is WifiProfileEntry { HasPassword: true } wifi)
        {
            Clipboard.SetText(wifi.Password);
            KeysStatusText.Text = string.Format(Res("keys_wifi_copied_fmt"), wifi.Ssid);
        }
    }

    private void OnWifiDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WifiProfilesGrid.SelectedItem is WifiProfileEntry { HasPassword: true } wifi)
        {
            Clipboard.SetText(wifi.Password);
            KeysStatusText.Text = string.Format(Res("keys_wifi_copied_fmt"), wifi.Ssid);
        }
    }

    private void OnCopyAllClick(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== Nunute — {(IsFrench ? "Clés Windows & Wi-Fi" : "Windows & Wi-Fi Keys")} ({Environment.MachineName}) ===");
        if (_license is not null)
        {
            sb.AppendLine($"Edition       : {_license.Edition} ({_license.ActivationStatus})");
            sb.AppendLine($"Product ID    : {_license.ProductId}");
            sb.AppendLine($"Installed Key : {_license.InstalledProductKey}");
            sb.AppendLine($"OEM BIOS Key  : {_license.OemBiosProductKey}");
        }
        sb.AppendLine();
        sb.AppendLine("[Wi-Fi]");
        foreach (WifiProfileEntry w in _wifiProfiles)
            sb.AppendLine($"- {w.Ssid} [{w.Authentication}] : {(w.HasPassword ? w.Password : "N/A")}");

        Clipboard.SetText(sb.ToString().TrimEnd());
        KeysStatusText.Text = Res("sysinfo_copied_status");
    }
	
	private void ApplyWifiFilter()
    {
        if (!IsInitialized || WifiProfilesGrid?.ItemsSource is null)
            return;

        string query = WifiSearchBox?.Text.Trim() ?? string.Empty;
        if (ClearWifiSearchBtn is not null)
            ClearWifiSearchBtn.Visibility = string.IsNullOrEmpty(WifiSearchBox?.Text)
                ? Visibility.Collapsed
                : Visibility.Visible;

        System.ComponentModel.ICollectionView view =
            System.Windows.Data.CollectionViewSource.GetDefaultView(WifiProfilesGrid.ItemsSource);
        if (view is null)
            return;

        if (string.IsNullOrEmpty(query))
        {
            view.Filter = null;
            return;
        }

        view.Filter = item =>
        {
            if (item is null)
                return false;

            Type t = item.GetType();
            string? ssid = (t.GetProperty("Ssid") ?? t.GetProperty("Name") ?? t.GetProperty("ProfileName"))
                ?.GetValue(item)?.ToString();
            string? pwd = (t.GetProperty("Password") ?? t.GetProperty("Key") ?? t.GetProperty("PlainPassword"))
                ?.GetValue(item)?.ToString();

            return (!string.IsNullOrEmpty(ssid) && ssid.Contains(query, StringComparison.OrdinalIgnoreCase)) ||
                   (!string.IsNullOrEmpty(pwd) && pwd.Contains(query, StringComparison.OrdinalIgnoreCase));
        };
    }

    private void OnWifiSearchChanged(object sender, TextChangedEventArgs e) =>
        ApplyWifiFilter();

    private void OnClearWifiSearchClick(object sender, RoutedEventArgs e)
    {
        WifiSearchBox.Clear();
        WifiSearchBox.Focus();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) =>
        await LoadDataAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}