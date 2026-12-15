using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nunute.Services;

namespace Nunute;

public partial class IpProfileSwitcherWindow : Window
{
    private readonly IpProfileSwitcherService _service = new();
    private readonly ObservableCollection<SavedIpProfile> _profiles = new();

    public IpProfileSwitcherWindow()
    {
        InitializeComponent();
        ProfilesGrid.ItemsSource = _profiles;
        Loaded += async (_, _) =>
        {
            foreach (SavedIpProfile p in _service.LoadProfiles())
                _profiles.Add(p);

            await RefreshAdaptersAsync();
        };
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private async Task RefreshAdaptersAsync()
    {
        string? previousSelectedName = (AdaptersCombo.SelectedItem as NetworkAdapterSummary)?.Name;
        List<NetworkAdapterSummary> adapters = await _service.GetNetworkAdaptersAsync(IsFrench);

        AdaptersCombo.ItemsSource = adapters;
        NetworkAdapterSummary? match = adapters.FirstOrDefault(a => a.Name == previousSelectedName)
                                       ?? adapters.FirstOrDefault();
        AdaptersCombo.SelectedItem = match;
        UpdateCurrentAdapterReadout();
    }

    private void UpdateCurrentAdapterReadout()
    {
        if (AdaptersCombo.SelectedItem is not NetworkAdapterSummary nic)
        {
            CurrentModeText.Text = "—";
            CurrentIpMaskText.Text = "—";
            CurrentGatewayText.Text = "—";
            CurrentDnsMacText.Text = "—";
            ApplyProfileBtn.IsEnabled = false;
            SwitchDhcpBtn.IsEnabled = false;
            return;
        }

        CurrentModeText.Text = nic.IsDhcpEnabled
            ? "DHCP (Auto)"
            : (IsFrench ? "IP Statique" : "Static IP");
        CurrentIpMaskText.Text = $"{nic.CurrentIp} / {nic.CurrentMask}";
        CurrentGatewayText.Text = nic.CurrentGateway;
        CurrentDnsMacText.Text = $"{nic.CurrentDnsDisplay}  ({nic.MacAddress})";

        SwitchDhcpBtn.IsEnabled = true;
        ApplyProfileBtn.IsEnabled = ProfilesGrid.SelectedItem is SavedIpProfile;
    }

    private void OnAdapterSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateCurrentAdapterReadout();

    private void OnProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfilesGrid.SelectedItem is SavedIpProfile profile)
        {
            ProfileNameBox.Text = profile.ProfileName;
            IpAddressBox.Text = profile.IpAddress;
            SubnetMaskBox.Text = profile.SubnetMask;
            GatewayBox.Text = profile.Gateway;
            PrimaryDnsBox.Text = profile.PrimaryDns;
            SecondaryDnsBox.Text = profile.SecondaryDns;

            SaveProfileBtn.IsEnabled = true;
            DeleteProfileBtn.IsEnabled = true;
            ApplyProfileBtn.IsEnabled = AdaptersCombo.SelectedItem is NetworkAdapterSummary;
        }
        else
        {
            SaveProfileBtn.IsEnabled = false;
            DeleteProfileBtn.IsEnabled = false;
            ApplyProfileBtn.IsEnabled = false;
        }
    }

    private static bool IsValidIpv4(string text) =>
        !string.IsNullOrWhiteSpace(text) &&
        IPAddress.TryParse(text.Trim(), out IPAddress? addr) &&
        addr.AddressFamily == AddressFamily.InterNetwork;

    private bool TryBuildProfileFromEditor(out SavedIpProfile profile)
    {
        profile = new SavedIpProfile();
        string name = ProfileNameBox.Text.Trim();
        string ip = IpAddressBox.Text.Trim();
        string mask = SubnetMaskBox.Text.Trim();
        string gw = GatewayBox.Text.Trim();
        string dns1 = PrimaryDnsBox.Text.Trim();
        string dns2 = SecondaryDnsBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(name) || !IsValidIpv4(ip) || !IsValidIpv4(mask))
        {
            MessageBox.Show(this, Res("ip_invalid_input_msg"), Res("ip_window_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        if ((!string.IsNullOrWhiteSpace(gw) && !IsValidIpv4(gw)) ||
            (!string.IsNullOrWhiteSpace(dns1) && !IsValidIpv4(dns1)) ||
            (!string.IsNullOrWhiteSpace(dns2) && !IsValidIpv4(dns2)))
        {
            MessageBox.Show(this, Res("ip_invalid_input_msg"), Res("ip_window_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        profile = new SavedIpProfile
        {
            ProfileName = name,
            IpAddress = ip,
            SubnetMask = mask,
            Gateway = gw,
            PrimaryDns = dns1,
            SecondaryDns = dns2
        };
        return true;
    }

    private void OnAddProfileClick(object sender, RoutedEventArgs e)
    {
        if (!TryBuildProfileFromEditor(out SavedIpProfile created))
            return;

        _profiles.Add(created);
        _service.SaveProfiles(_profiles);
        ProfilesGrid.SelectedItem = created;
        IpStatusText.Text = string.Format(Res("ip_profile_saved_status"), created.ProfileName);
    }

    private void OnSaveProfileClick(object sender, RoutedEventArgs e)
    {
        if (ProfilesGrid.SelectedItem is not SavedIpProfile existing)
            return;

        if (!TryBuildProfileFromEditor(out SavedIpProfile updated))
            return;

        updated.Id = existing.Id;
        int idx = _profiles.IndexOf(existing);
        if (idx >= 0)
        {
            _profiles[idx] = updated;
            _service.SaveProfiles(_profiles);
            ProfilesGrid.SelectedItem = updated;
            IpStatusText.Text = string.Format(Res("ip_profile_saved_status"), updated.ProfileName);
        }
    }

    private void OnDeleteProfileClick(object sender, RoutedEventArgs e)
    {
        if (ProfilesGrid.SelectedItem is not SavedIpProfile selected)
            return;

        _profiles.Remove(selected);
        _service.SaveProfiles(_profiles);
        IpStatusText.Text = Res("ip_profile_deleted_status");
    }

    private void OnCaptureCurrentConfigClick(object sender, RoutedEventArgs e)
    {
        if (AdaptersCombo.SelectedItem is not NetworkAdapterSummary nic || nic.CurrentIp == "—")
            return;

        ProfileNameBox.Text = $"{nic.Name} ({nic.CurrentIp})";
        IpAddressBox.Text = nic.CurrentIp;
        SubnetMaskBox.Text = nic.CurrentMask == "—" ? "255.255.255.0" : nic.CurrentMask;
        GatewayBox.Text = nic.CurrentGateway == "—" ? string.Empty : nic.CurrentGateway;
        PrimaryDnsBox.Text = nic.CurrentPrimaryDns == "—" ? string.Empty : nic.CurrentPrimaryDns;
        SecondaryDnsBox.Text = nic.CurrentSecondaryDns;
    }

    private async void OnApplySelectedProfileClick(object sender, RoutedEventArgs e) =>
        await ApplySelectedProfileAsync();

    private async void OnProfileDoubleClick(object sender, MouseButtonEventArgs e) =>
        await ApplySelectedProfileAsync();

    private async Task ApplySelectedProfileAsync()
    {
        if (AdaptersCombo.SelectedItem is not NetworkAdapterSummary nic ||
            ProfilesGrid.SelectedItem is not SavedIpProfile profile)
        {
            return;
        }

        ApplyProfileBtn.IsEnabled = false;
        SwitchDhcpBtn.IsEnabled = false;
        IpStatusText.Text = string.Format(Res("ip_applying_status"), profile.ProfileName, nic.Name);

        try
        {
            (bool ok, string err) = await _service.ApplyStaticProfileAsync(nic.Name, profile, IsFrench);
            if (!ok)
            {
                MessageBox.Show(this, err, Res("ip_window_title"), MessageBoxButton.OK, MessageBoxImage.Error);
                IpStatusText.Text = string.Empty;
                return;
            }

            await Task.Delay(800);
            await RefreshAdaptersAsync();
            IpStatusText.Text = string.Format(Res("ip_applied_done_status"), profile.ProfileName, nic.Name);
        }
        finally
        {
            UpdateCurrentAdapterReadout();
        }
    }

    private async void OnSwitchToDhcpClick(object sender, RoutedEventArgs e)
    {
        if (AdaptersCombo.SelectedItem is not NetworkAdapterSummary nic)
            return;

        ApplyProfileBtn.IsEnabled = false;
        SwitchDhcpBtn.IsEnabled = false;
        IpStatusText.Text = string.Format(Res("ip_dhcp_applying_status"), nic.Name);

        try
        {
            (bool ok, string err) = await _service.ApplyDhcpAsync(nic.Name, IsFrench);
            if (!ok)
            {
                MessageBox.Show(this, err, Res("ip_window_title"), MessageBoxButton.OK, MessageBoxImage.Error);
                IpStatusText.Text = string.Empty;
                return;
            }

            await Task.Delay(1200);
            await RefreshAdaptersAsync();
            IpStatusText.Text = string.Format(Res("ip_dhcp_done_status"), nic.Name);
        }
        finally
        {
            UpdateCurrentAdapterReadout();
        }
    }

    private async void OnTestPingClick(object sender, RoutedEventArgs e)
    {
        string gw = (AdaptersCombo.SelectedItem as NetworkAdapterSummary)?.CurrentGateway ?? string.Empty;
        TestPingBtn.IsEnabled = false;
        IpStatusText.Text = Res("ip_ping_running");

        try
        {
            IpStatusText.Text = await _service.TestConnectivityAsync(gw, IsFrench);
        }
        finally
        {
            TestPingBtn.IsEnabled = true;
        }
    }

    private async void OnRefreshAdaptersClick(object sender, RoutedEventArgs e) =>
        await RefreshAdaptersAsync();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}