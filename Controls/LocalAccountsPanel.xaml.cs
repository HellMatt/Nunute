using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Nunute.Services;

namespace Nunute.Controls;

public partial class LocalAccountsPanel : UserControl
{
    private readonly LocalAccountsService _service = new();
    private readonly bool _isAdmin = LocalAccountsService.IsAdministrator();

    private LocalAccountsSnapshot? _snapshot;
    private CancellationTokenSource? _sizeScanCts;
    private bool _initialLoadDone;
    private bool _isLoading;
    private bool _isScanningSizes;

    public LocalAccountsPanel()
    {
        InitializeComponent();
        UpdateButtonsState();
    }

    private async void OnPanelIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || _initialLoadDone)
            return;

        _initialLoadDone = true;
        await RefreshAllAsync();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (_isScanningSizes)
            _sizeScanCts?.Cancel();

        await RefreshAllAsync();
    }

    private async Task RefreshAllAsync()
    {
        if (_isLoading)
            return;

        _isLoading = true;
        UpdateButtonsState();
        SetStatus("Lecture des comptes locaux, du groupe Administrateurs et de ProfileList...", "#94A3B8");

        try
        {
            string? selectedAccountSid = (AccountsListBox.SelectedItem as LocalUserAccountItem)?.Sid;
            string? selectedProfileSid = (ProfilesListBox.SelectedItem as UserProfileItem)?.Sid;

            _snapshot = await _service.LoadSnapshotAsync(CancellationToken.None);

            AccountsListBox.ItemsSource = _snapshot.Accounts;
            AccountsHeaderText.Text = $"Comptes locaux ({_snapshot.Accounts.Count})";

            if (_snapshot.ExternalAdminMembers.Count > 0)
            {
                ExternalAdminsText.Text = $"Autres membres Administrateurs (domaine/groupe) : {string.Join(", ", _snapshot.ExternalAdminMembers)}";
                ExternalAdminsText.Visibility = Visibility.Visible;
            }
            else
            {
                ExternalAdminsText.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrEmpty(selectedAccountSid))
            {
                AccountsListBox.SelectedItem = _snapshot.Accounts
                    .FirstOrDefault(a => a.Sid.Equals(selectedAccountSid, StringComparison.OrdinalIgnoreCase));
            }

            ApplyProfilesFilter(selectedProfileSid);

            string sessionText = _snapshot.RanAsAdmin ? "Session Administrateur" : "Session standard";
            SummaryText.Text =
                $"{sessionText}  •  {_snapshot.ActiveAccountsCount}/{_snapshot.Accounts.Count} compte(s) actif(s)  •  " +
                $"{_snapshot.AdminAccountsCount} admin(s) local(aux)  •  {_snapshot.AnomalousProfilesCount} anomalie(s) de profil";

            SetStatus($"Lecture terminée ({_snapshot.UsersRootPath}). Cliquez sur « Calculer les tailles » pour mesurer l'espace disque des profils.", "#22C55E");
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur lors du chargement : {ex.Message}", "#EF4444");
        }
        finally
        {
            _isLoading = false;
            UpdateButtonsState();
        }
    }

    private void ApplyProfilesFilter(string? sidToSelect = null)
    {
        if (_snapshot is null)
            return;

        bool hideSystem = HideSystemProfilesCheck.IsChecked == true;
        List<UserProfileItem> filtered = _snapshot.Profiles
            .Where(p => !hideSystem || !p.IsSystemProfile)
            .ToList();

        ProfilesListBox.ItemsSource = filtered;
        ProfilesHeaderText.Text = $"Profils enregistrés & dossiers {_snapshot.UsersRootPath} ({filtered.Count})";

        if (!string.IsNullOrEmpty(sidToSelect))
        {
            ProfilesListBox.SelectedItem = filtered
                .FirstOrDefault(p => p.Sid.Equals(sidToSelect, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void OnHideSystemProfilesToggled(object sender, RoutedEventArgs e)
	{
		if (ProfilesListBox is null || _snapshot is null)
			return;

		string? currentSid = (ProfilesListBox.SelectedItem as UserProfileItem)?.Sid;
		ApplyProfilesFilter(currentSid);
	}

    private async void OnScanSizesClick(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null || _isScanningSizes || _isLoading)
            return;

        var targets = _snapshot.Profiles
            .Where(p => !p.IsSystemProfile && p.ExistsOnDisk && !string.IsNullOrWhiteSpace(p.FolderPath))
            .ToList();

        if (targets.Count == 0)
        {
            SetStatus("Aucun dossier de profil utilisateur à mesurer.", "#94A3B8");
            return;
        }

        _isScanningSizes = true;
        _sizeScanCts = new CancellationTokenSource();
        UpdateButtonsState();

        try
        {
            long totalMeasured = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                if (_sizeScanCts.IsCancellationRequested)
                    break;

                UserProfileItem profile = targets[i];
                profile.SizeState = ProfileSizeState.Scanning;
                SetStatus($"Calcul ({i + 1}/{targets.Count}) : {profile.DisplayName}...", "#94A3B8");

                var (bytes, files, denied, state) = await _service.MeasureProfileSizeAsync(profile.FolderPath, _sizeScanCts.Token);
                profile.SizeBytes = bytes;
                profile.FileCount = files;
                profile.InaccessibleDirs = denied;
                profile.SizeState = state;

                if (state == ProfileSizeState.Scanned)
                    totalMeasured += bytes;
            }

            SetStatus(
                _sizeScanCts.IsCancellationRequested
                    ? "Calcul des tailles interrompu."
                    : $"Tailles calculées — Total cumulé : {OptimizationService.FormatBytes(totalMeasured)}.",
                _sizeScanCts.IsCancellationRequested ? "#F59E0B" : "#22C55E");
        }
        finally
        {
            _sizeScanCts?.Dispose();
            _sizeScanCts = null;
            _isScanningSizes = false;
            UpdateButtonsState();
        }
    }

    private void OnCancelSizesClick(object sender, RoutedEventArgs e)
    {
        _sizeScanCts?.Cancel();
        CancelSizesBtn.IsEnabled = false;
        SetStatus("Arrêt du calcul en cours...", "#F59E0B");
    }

    private async void OnEnableAccountClick(object sender, RoutedEventArgs e) =>
        await ToggleSelectedAccountAsync(enable: true);

    private async void OnDisableAccountClick(object sender, RoutedEventArgs e) =>
        await ToggleSelectedAccountAsync(enable: false);

    private async Task ToggleSelectedAccountAsync(bool enable)
    {
        if (_isLoading || AccountsListBox.SelectedItem is not LocalUserAccountItem acc)
            return;

        string action = enable ? "Activer" : "Désactiver";
        MessageBoxResult confirm = MessageBox.Show(
            $"{action} le compte local « {acc.Name} » ?" +
            (enable ? string.Empty : "\n\nL'utilisateur ne pourra plus ouvrir de session sur ce poste tant que le compte restera désactivé."),
            $"{action} un compte local",
            MessageBoxButton.YesNo,
            enable ? MessageBoxImage.Question : MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        _isLoading = true;
        UpdateButtonsState();
        var (ok, msg) = await _service.SetAccountEnabledAsync(acc, enable);
        _isLoading = false;

        if (ok)
            await RefreshAllAsync();

        SetStatus(msg, ok ? "#22C55E" : "#EF4444");
    }

    private void OnOpenProfileFolderClick(object sender, RoutedEventArgs e)
    {
        if (ProfilesListBox.SelectedItem is UserProfileItem p && p.ExistsOnDisk)
            _service.OpenProfileFolder(p.FolderPath);
    }

    private void OnProfileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ProfilesListBox.SelectedItem is UserProfileItem p && p.ExistsOnDisk)
            _service.OpenProfileFolder(p.FolderPath);
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_snapshot is null || _isLoading)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Exporter les comptes locaux et profils",
            Filter = "CSV (Excel)|*.csv|JSON|*.json",
            FileName = $"comptes-profils-{_snapshot.MachineName}-{_snapshot.GeneratedAt:yyyyMMdd}.csv"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            await _service.ExportSnapshotAsync(dialog.FileName, _snapshot);
            SetStatus($"Export enregistré : {dialog.FileName}", "#22C55E");
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur d'export : {ex.Message}", "#EF4444");
        }
    }

    private void OnOpenUsersConsoleClick(object sender, RoutedEventArgs e)
    {
        bool openedMmc = _service.OpenUsersManagementConsole();
        if (!openedMmc)
            SetStatus("Édition Famille détectée : ouverture de netplwiz (lusrmgr.msc non pris en charge).", "#F59E0B");
    }

    private void OnOpenProfilesSettingsClick(object sender, RoutedEventArgs e) =>
        _service.OpenUserProfilesDialog();

    private void OnOpenOtherUsersSettingsClick(object sender, RoutedEventArgs e) =>
        _service.OpenOtherUsersSettings();

    private void OnAccountSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtonsState();

    private void OnProfileSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtonsState();

    private void UpdateButtonsState()
    {
        bool idle = !_isLoading;
        var selectedAcc = AccountsListBox.SelectedItem as LocalUserAccountItem;
        var selectedProf = ProfilesListBox.SelectedItem as UserProfileItem;

        RefreshBtn.IsEnabled = idle;
        ScanSizesBtn.IsEnabled = idle && !_isScanningSizes && _snapshot is not null;
        CancelSizesBtn.Visibility = _isScanningSizes ? Visibility.Visible : Visibility.Collapsed;
        CancelSizesBtn.IsEnabled = _isScanningSizes;
        ExportBtn.IsEnabled = idle && _snapshot is not null;

        EnableAccountBtn.IsEnabled = idle && _isAdmin && selectedAcc is not null && !selectedAcc.IsEnabled;
        DisableAccountBtn.IsEnabled = idle && _isAdmin && selectedAcc is not null &&
                                      selectedAcc.IsEnabled && !selectedAcc.IsCurrentUser && !selectedAcc.IsLastActiveAdmin;

        OpenProfileFolderBtn.IsEnabled = selectedProf is not null && selectedProf.ExistsOnDisk;
    }

    private void SetStatus(string text, string colorHex)
    {
        StatusText.Text = text;
        StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex));
    }
}