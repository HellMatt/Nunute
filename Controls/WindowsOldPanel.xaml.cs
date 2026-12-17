using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nunute.Services;

namespace Nunute.Controls;

public partial class WindowsOldPanel : UserControl
{
    private readonly WindowsOldService _service = new();
    private readonly bool _isAdmin = WindowsOldService.IsAdministrator();

    private List<WindowsOldItem> _items = new();
    private CancellationTokenSource? _activeCts;
    private bool _isInitialized;
    private bool _initialLoadDone;
    private bool _isBusy;

    public WindowsOldPanel()
    {
        InitializeComponent();
        _isInitialized = true;
    }

    public void CancelPending() => _activeCts?.Cancel();

    private async void OnPanelIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || _initialLoadDone)
            return;

        _initialLoadDone = true;
        await DetectAsync();
    }

    private void OnPanelUnloaded(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        await DetectAsync();
    }

    private async Task DetectAsync()
    {
        SetBusy(true, "Recherche de Windows.old sur les disques fixes…");
        try
        {
            _items = await _service.DetectInstallationsAsync(CancellationToken.None);
            InstallationsList.ItemsSource = _items;

            if (_items.Count == 0)
            {
                PresenceBadge.Background = BrushFromHex("#22C55E");
                PresenceBadgeText.Text = "Absent";
                EmptyStateText.Visibility = Visibility.Visible;
                WarningAndConfirmPanel.Visibility = Visibility.Collapsed;
                ConfirmRollbackCheck.IsChecked = false;
                SetStatus("Aucun dossier Windows.old détecté.", "#22C55E");
            }
            else
            {
                PresenceBadge.Background = BrushFromHex("#F59E0B");
                PresenceBadgeText.Text = _items.Count == 1 ? "Détecté" : $"{_items.Count} détectés";
                EmptyStateText.Visibility = Visibility.Collapsed;
                WarningAndConfirmPanel.Visibility = Visibility.Visible;

                string adminHint = _isAdmin
                    ? "Cochez la confirmation ci-dessus avant de supprimer."
                    : "Relancez Nunute en administrateur pour pouvoir supprimer Windows.old.";
                SetStatus($"{_items.Count} dossier(s) Windows.old trouvé(s). {adminHint}", _isAdmin ? "#94A3B8" : "#F59E0B");
            }
        }
        catch (Exception ex)
        {
            PresenceBadge.Background = BrushFromHex("#EF4444");
            PresenceBadgeText.Text = "Erreur";
            SetStatus($"Erreur de détection : {ex.Message}", "#EF4444");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnScanSizeClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.Tag is not WindowsOldItem item)
            return;

        _activeCts = new CancellationTokenSource();
        item.SizeState = WindowsOldSizeState.Scanning;
        SetBusy(true, $"Analyse de {item.FullPath}…");

        var progress = new Progress<WindowsOldProgressInfo>(p =>
        {
            item.SizeBytes = p.ProcessedBytes;
            item.FileCount = p.ProcessedFiles;
            SetStatus($"{p.Phase} — {OptimizationService.FormatBytes(p.ProcessedBytes)} ({p.ProcessedFiles:N0} fich.)", "#94A3B8");
        });

        try
        {
            await _service.ScanSizeAsync(item, progress, _activeCts.Token);
            SetStatus(
                item.SizeState == WindowsOldSizeState.Cancelled
                    ? "Analyse interrompue."
                    : $"Taille estimée : {item.SizeDisplayText}",
                item.SizeState == WindowsOldSizeState.Cancelled ? "#F59E0B" : "#22C55E");
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false);
        }
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is WindowsOldItem item)
            _service.OpenFolder(item.FullPath);
    }

    private void OnOpenStorageSettingsClick(object sender, RoutedEventArgs e) =>
        _service.OpenStorageSettings();

    private void OnConfirmToggled(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
            return;

        if (ConfirmRollbackCheck.IsChecked == true && !_isAdmin)
            SetStatus("Droits administrateur requis pour supprimer Windows.old.", "#F59E0B");
    }

    private async void OnDeleteCleanMgrClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.Tag is not WindowsOldItem item)
            return;

        if (!EnsureCanDelete(item, "Nettoyage de disque Windows (cleanmgr)"))
            return;

        _activeCts = new CancellationTokenSource();
        SetBusy(true, "Lancement de cleanmgr.exe (Installations précédentes)…");

        var progress = new Progress<WindowsOldProgressInfo>(p => SetStatus(p.Phase, "#F59E0B"));
        WindowsOldDeleteResult result;

        try
        {
            result = await _service.DeleteViaDiskCleanupAsync(item, progress, _activeCts.Token);
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false);
        }

        await DetectAsync();
        SetStatus(result.Message, result.Succeeded ? "#22C55E" : result.WasCancelled ? "#F59E0B" : "#EF4444");
    }

    private async void OnDeleteDirectClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || sender is not Button btn || btn.Tag is not WindowsOldItem item)
            return;

        if (!EnsureCanDelete(item, "Suppression directe forcée"))
            return;

        MessageBoxResult extraConfirm = MessageBox.Show(
            $"La suppression directe va prendre possession de {item.FullPath} et supprimer définitivement ses fichiers.\n\n" +
            "Utilisez-la de préférence uniquement si le nettoyage Windows (cleanmgr) a échoué ou laissé des résidus.\n\n" +
            "Lancer la suppression directe ?",
            "Confirmation — Suppression directe Windows.old",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (extraConfirm != MessageBoxResult.Yes)
            return;

        _activeCts = new CancellationTokenSource();
        SetBusy(true, $"Suppression directe de {item.FullPath} en cours…");

        var progress = new Progress<WindowsOldProgressInfo>(p =>
            SetStatus($"{p.Phase} — {p.ProcessedFiles:N0} fich. (~{OptimizationService.FormatBytes(p.ProcessedBytes)})", "#F59E0B"));

        WindowsOldDeleteResult result;
        try
        {
            result = await _service.DeleteDirectlyAsync(item, progress, _activeCts.Token);
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false);
        }

        await DetectAsync();

        string finalMsg = result.Message;
        if (result.SampleErrors.Count > 0)
            finalMsg += $"\nPremier élément bloqué : {result.SampleErrors[0]}";

        SetStatus(finalMsg, result.Succeeded ? "#22C55E" : result.WasCancelled ? "#F59E0B" : "#EF4444");
    }

    private bool EnsureCanDelete(WindowsOldItem item, string methodName)
    {
        if (!_isAdmin)
        {
            SetStatus("Action refusée : relancez Nunute en administrateur pour supprimer Windows.old.", "#EF4444");
            return false;
        }

        if (ConfirmRollbackCheck.IsChecked != true)
        {
            SetStatus("Cochez d'abord la case de confirmation ci-dessous (suppression irréversible).", "#F59E0B");
            return false;
        }

        MessageBoxResult confirm = MessageBox.Show(
            $"Méthode : {methodName}\nCible : {item.FullPath}\n\n" +
            "Après suppression, il ne sera plus possible de revenir à la version précédente de Windows.\n\nContinuer ?",
            "Supprimer Windows.old",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        return confirm == MessageBoxResult.Yes;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
        CancelBtn.IsEnabled = false;
        SetStatus("Arrêt en cours…", "#F59E0B");
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _isBusy = busy;
        RefreshBtn.IsEnabled = !busy;
        InstallationsList.IsEnabled = !busy;
        ConfirmRollbackCheck.IsEnabled = !busy;
        ProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelBtn.IsEnabled = busy;

        if (status is not null)
            SetStatus(status, "#94A3B8");
    }

    private void SetStatus(string text, string colorHex)
    {
        StatusText.Text = text;
        StatusText.Foreground = BrushFromHex(colorHex);
    }

    private static Brush BrushFromHex(string hex) =>
        new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
}