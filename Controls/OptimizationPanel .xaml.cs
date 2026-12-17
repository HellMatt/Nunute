using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nunute.Services;

namespace Nunute.Controls;

public partial class OptimizationPanel : UserControl
{
    private const int MaxConsoleLines = 500;

    private sealed class CleanupRowVm
    {
        public string Id { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string SizeLabel { get; init; } = "—";
        public bool IsSelected { get; set; }
        public bool CanToggle { get; init; }
        public Visibility AdminBadgeVisibility { get; init; }
    }

    private sealed class TweakRowVm
    {
        public string Id { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string ScopeLabel { get; init; } = string.Empty;
        public bool IsApplied { get; set; }
        public bool CanToggle { get; init; }
        public Visibility AdminBadgeVisibility { get; init; }
        public Visibility ExplorerBadgeVisibility { get; init; }
        public Visibility BackedUpBadgeVisibility { get; init; }
    }

    private readonly OptimizationService _service = new();
    private readonly List<CleanupCategory> _cleanupCategories;
    private readonly IReadOnlyList<RegistryTweakDefinition> _tweaks;
    private readonly List<string> _consoleLines = new();
    private readonly bool _isAdmin = OptimizationService.IsAdministrator();

    private CancellationTokenSource? _activeCts;
    private bool _isBusy;
    private bool _isBindingCleanup;
    private bool _isBindingTweaks;
    private bool _lastLineWasProgress;

    public OptimizationPanel()
    {
        InitializeComponent();

        _cleanupCategories = _service.CreateDefaultCleanupCategories();
        _tweaks = _service.GetRegistryTweaks();

        UpdateAdminBanner();
        RefreshCleanupList();
        RefreshTweaksList();
        UpdateActionButtonsState();
    }

    private void UpdateAdminBanner()
    {
        if (_isAdmin)
        {
            AdminStatusText.Text = "Session élevée (Administrateur) : toutes les actions système, DISM/SFC et clés HKLM sont disponibles.";
            AdminStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#22C55E"));
        }
        else
        {
            AdminStatusText.Text = "Session standard : relancez Nunute en administrateur pour activer DISM, SFC, Windows\\Temp, Windows Update et HKLM.";
            AdminStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F59E0B"));
        }
    }

    private void UpdateActionButtonsState()
    {
        bool idle = !_isBusy;

        ScanCleanupBtn.IsEnabled = idle;
        RunCleanupBtn.IsEnabled = idle;
        RestartExplorerBtn.IsEnabled = idle;
        FlushDnsBtn.IsEnabled = idle;
        RestoreAllTweaksBtn.IsEnabled = idle;

        RestorePointBtn.IsEnabled = idle && _isAdmin;
        DismCheckBtn.IsEnabled = idle && _isAdmin;
        DismRestoreBtn.IsEnabled = idle && _isAdmin;
        SfcBtn.IsEnabled = idle && _isAdmin;
        DismThenSfcBtn.IsEnabled = idle && _isAdmin;
        WuResetBtn.IsEnabled = idle && _isAdmin;
        NetResetBtn.IsEnabled = idle && _isAdmin;

        CancelTaskBtn.IsEnabled = _isBusy;
        TaskProgressBar.IsIndeterminate = _isBusy;
        TaskProgressBar.Visibility = _isBusy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _isBusy = busy;
        if (status is not null)
            TaskStatusText.Text = status;

        UpdateActionButtonsState();
    }

    #region 1. Nettoyage des fichiers temporaires

    private void RefreshCleanupList()
    {
        _isBindingCleanup = true;
        try
        {
            var rows = _cleanupCategories.Select(c => new CleanupRowVm
            {
                Id = c.Id,
                Title = c.Title,
                Description = c.Description,
                SizeLabel = !c.IsScanned
                    ? "Non analysé"
                    : $"{OptimizationService.FormatBytes(c.EstimatedBytes)} ({c.ItemCount})",
                IsSelected = c.IsSelected,
                CanToggle = _isAdmin || !c.RequiresAdmin,
                AdminBadgeVisibility = c.RequiresAdmin ? Visibility.Visible : Visibility.Collapsed
            }).ToList();

            CleanupListControl.ItemsSource = rows;
        }
        finally
        {
            _isBindingCleanup = false;
        }
    }

    private void OnCleanupCategoryToggled(object sender, RoutedEventArgs e)
    {
        if (_isBindingCleanup || sender is not CheckBox cb || cb.Tag is not string id)
            return;

        CleanupCategory? target = _cleanupCategories.FirstOrDefault(c => c.Id == id);
        if (target is not null)
            target.IsSelected = cb.IsChecked == true;
    }

    private async void OnScanCleanupClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        _activeCts = new CancellationTokenSource();
        SetBusy(true, "Analyse des emplacements temporaires en cours...");
        CleanupSummaryText.Text = "Calcul de la taille récupérable...";

        try
        {
            await _service.ScanCleanupCategoriesAsync(_cleanupCategories, _activeCts.Token);
            RefreshCleanupList();

            long totalSelectedBytes = _cleanupCategories.Where(c => c.IsSelected).Sum(c => c.EstimatedBytes);
            long totalAllBytes = _cleanupCategories.Sum(c => c.EstimatedBytes);
            CleanupSummaryText.Text =
                $"Total détecté : {OptimizationService.FormatBytes(totalAllBytes)}  •  Sélection : {OptimizationService.FormatBytes(totalSelectedBytes)}";
            SetBusy(false, "Analyse terminée.");
        }
        catch (OperationCanceledException)
        {
            CleanupSummaryText.Text = "Analyse annulée.";
            SetBusy(false, "Analyse annulée.");
        }
        catch (Exception ex)
        {
            CleanupSummaryText.Text = $"Erreur d'analyse : {ex.Message}";
            SetBusy(false, "Erreur lors de l'analyse.");
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    private async void OnRunCleanupClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        if (!_cleanupCategories.Any(c => c.IsSelected))
        {
            CleanupSummaryText.Text = "Sélectionnez au moins un emplacement à nettoyer.";
            return;
        }

        _activeCts = new CancellationTokenSource();
        SetBusy(true, "Nettoyage des fichiers temporaires en cours...");

        try
        {
            CleanupResult result = await _service.CleanSelectedCategoriesAsync(
                _cleanupCategories,
                AppendConsoleLine,
                _activeCts.Token);

            CleanupSummaryText.Text =
                $"Espace libéré : {OptimizationService.FormatBytes(result.FreedBytes)} ({result.DeletedCount} supprimé(s), {result.SkippedCount} verrouillé(s)/ignoré(s)).";

            await _service.ScanCleanupCategoriesAsync(_cleanupCategories, _activeCts.Token);
            RefreshCleanupList();
            SetBusy(false, "Nettoyage terminé.");
        }
        catch (OperationCanceledException)
        {
            SetBusy(false, "Nettoyage annulé.");
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[Erreur] {ex.Message}", false);
            SetBusy(false, "Erreur lors du nettoyage.");
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    #endregion

    #region 2. Réparation Windows, Réseau et Point de restauration

    private Task RunConsoleOperationAsync(string startStatus, Func<CancellationToken, Task> action)
    {
        return RunConsoleOperationInternalAsync(startStatus, action);
    }

    private async Task RunConsoleOperationInternalAsync(string startStatus, Func<CancellationToken, Task> action)
    {
        if (_isBusy)
            return;

        _activeCts = new CancellationTokenSource();
        SetBusy(true, startStatus);

        try
        {
            await action(_activeCts.Token);
            SetBusy(false, "Opération terminée.");
        }
        catch (OperationCanceledException)
        {
            AppendConsoleLine("[Annulé] Opération interrompue.", false);
            SetBusy(false, "Opération annulée.");
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[Erreur] {ex.Message}", false);
            SetBusy(false, "Opération terminée avec erreur.");
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
        }
    }

    private async void OnDismCheckHealthClick(object sender, RoutedEventArgs e) =>
        await RunConsoleOperationAsync("Vérification rapide DISM en cours...",
            ct => _service.RunDismCheckHealthAsync(AppendConsoleLine, ct));

    private async void OnDismRestoreHealthClick(object sender, RoutedEventArgs e) =>
        await RunConsoleOperationAsync("Réparation du magasin de composants (DISM) en cours...",
            ct => _service.RunDismRestoreHealthAsync(AppendConsoleLine, ct));

    private async void OnSfcScanNowClick(object sender, RoutedEventArgs e) =>
        await RunConsoleOperationAsync("Analyse et réparation des fichiers système (SFC) en cours...",
            ct => _service.RunSfcScanNowAsync(AppendConsoleLine, ct));

    private async void OnDismThenSfcClick(object sender, RoutedEventArgs e) =>
        await RunConsoleOperationAsync("Enchaînement DISM RestoreHealth puis SFC /scannow...", async ct =>
        {
            AppendConsoleLine("=== Étape 1/2 : DISM RestoreHealth ===", false);
            ProcessRunResult dism = await _service.RunDismRestoreHealthAsync(AppendConsoleLine, ct);
            if (dism.WasCancelled)
                return;

            AppendConsoleLine("=== Étape 2/2 : SFC /scannow ===", false);
            await _service.RunSfcScanNowAsync(AppendConsoleLine, ct);
        });

    private async void OnFlushDnsClick(object sender, RoutedEventArgs e) =>
        await RunConsoleOperationAsync("Vidage du cache DNS...",
            ct => _service.RunFlushDnsAsync(AppendConsoleLine, ct));

    private async void OnResetWuCacheClick(object sender, RoutedEventArgs e) =>
        await RunConsoleOperationAsync("Vidage du cache Windows Update...", async ct =>
        {
            await _service.ClearWindowsUpdateCacheAsync(AppendConsoleLine, ct);
            await _service.ScanCleanupCategoriesAsync(_cleanupCategories, ct);
            RefreshCleanupList();
        });

    private async void OnResetNetworkStackClick(object sender, RoutedEventArgs e) =>
        await RunConsoleOperationAsync("Réinitialisation de la pile réseau...",
            ct => _service.RunNetworkStackResetAsync(AppendConsoleLine, ct));

    private async void OnCreateRestorePointClick(object sender, RoutedEventArgs e) =>
        await RunConsoleOperationAsync("Création du point de restauration système...",
            ct => _service.CreateRestorePointAsync(AppendConsoleLine, ct));

    private async void OnRestartExplorerClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        SetBusy(true, "Redémarrage de l'Explorateur Windows...");
        try
        {
            await _service.RestartExplorerAsync(AppendConsoleLine);
            SetBusy(false, "Explorateur redémarré.");
        }
        catch (Exception ex)
        {
            AppendConsoleLine($"[Erreur] {ex.Message}", false);
            SetBusy(false, "Impossible de redémarrer l'Explorateur.");
        }
    }

    private void OnCancelTaskClick(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
        CancelTaskBtn.IsEnabled = false;
        TaskStatusText.Text = "Arrêt en cours...";
    }

    private void OnCopyConsoleClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(ConsoleOutputBox.Text))
            Clipboard.SetText(ConsoleOutputBox.Text);
    }

    private void OnClearConsoleClick(object sender, RoutedEventArgs e)
    {
        _consoleLines.Clear();
        _lastLineWasProgress = false;
        ConsoleOutputBox.Clear();
    }

    private void AppendConsoleLine(string line, bool isProgressUpdate)
    {
        if (Dispatcher.HasShutdownStarted)
            return;

        Dispatcher.InvokeAsync(() =>
        {
            if (isProgressUpdate && _lastLineWasProgress && _consoleLines.Count > 0)
                _consoleLines[^1] = line;
            else
                _consoleLines.Add(line);

            _lastLineWasProgress = isProgressUpdate;

            if (_consoleLines.Count > MaxConsoleLines)
                _consoleLines.RemoveRange(0, _consoleLines.Count - MaxConsoleLines);

            ConsoleOutputBox.Text = string.Join(Environment.NewLine, _consoleLines);
            ConsoleOutputBox.ScrollToEnd();
        });
    }

    #endregion

    #region 3. Interrupteurs de registre réversibles

    private void RefreshTweaksList()
    {
        _isBindingTweaks = true;
        try
        {
            TweaksBackupFile backup = _service.LoadBackup();

            var rows = _tweaks.Select(t => new TweakRowVm
            {
                Id = t.Id,
                Title = t.Title,
                Description = t.Description,
                ScopeLabel = t.ScopeLabel,
                IsApplied = _service.IsTweakApplied(t),
                CanToggle = _isAdmin || !t.RequiresAdmin,
                AdminBadgeVisibility = t.RequiresAdmin ? Visibility.Visible : Visibility.Collapsed,
                ExplorerBadgeVisibility = t.RequiresExplorerRestart ? Visibility.Visible : Visibility.Collapsed,
                BackedUpBadgeVisibility = backup.Originals.ContainsKey(t.Id) ? Visibility.Visible : Visibility.Collapsed
            }).ToList();

            TweaksListControl.ItemsSource = rows;
        }
        finally
        {
            _isBindingTweaks = false;
        }
    }

    private void OnTweakToggled(object sender, RoutedEventArgs e)
    {
        if (_isBindingTweaks || sender is not CheckBox cb || cb.Tag is not string id)
            return;

        RegistryTweakDefinition? tweak = _tweaks.FirstOrDefault(t => t.Id == id);
        if (tweak is null)
            return;

        bool enable = cb.IsChecked == true;
        try
        {
            if (enable)
            {
                _service.ApplyTweak(tweak);
                TweaksStatusText.Text = tweak.RequiresExplorerRestart
                    ? $"« {tweak.Title} » activé. Redémarrez l'Explorateur si le changement n'apparaît pas."
                    : $"« {tweak.Title} » activé (état d'origine sauvegardé).";
            }
            else
            {
                bool restoredFromBackup = _service.RevertTweak(tweak);
                TweaksStatusText.Text = restoredFromBackup
                    ? $"« {tweak.Title} » restauré à son état d'origine."
                    : $"Aucune sauvegarde préalable trouvée pour « {tweak.Title} ».";

                if (!restoredFromBackup)
                {
                    _isBindingTweaks = true;
                    cb.IsChecked = _service.IsTweakApplied(tweak);
                    _isBindingTweaks = false;
                    return;
                }
            }

            TweaksStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            RefreshTweaksList();
        }
        catch (UnauthorizedAccessException)
        {
            RevertCheckboxVisual(cb, !enable);
            TweaksStatusText.Text = $"Accès refusé pour « {tweak.Title} » : relancez Nunute en administrateur.";
            TweaksStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EF4444"));
        }
        catch (Exception ex)
        {
            RevertCheckboxVisual(cb, !enable);
            TweaksStatusText.Text = $"Erreur registre sur « {tweak.Title} » : {ex.Message}";
            TweaksStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EF4444"));
        }
    }

    private void OnRestoreAllTweaksClick(object sender, RoutedEventArgs e)
    {
        int restored = _service.RestoreAllBackedUpTweaks();
        RefreshTweaksList();

        TweaksStatusText.Text = restored > 0
            ? $"{restored} réglage(s) restauré(s) à leur état d'origine."
            : "Aucune sauvegarde registre active à restaurer.";
    }

    private void RevertCheckboxVisual(CheckBox cb, bool previousState)
    {
        _isBindingTweaks = true;
        cb.IsChecked = previousState;
        _isBindingTweaks = false;
    }

    #endregion
}