using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Nunute.Services;

namespace Nunute.Controls;

public partial class ProfileBackupPanel : UserControl
{
    private readonly ProfileBackupService _service = new();
    private List<UserProfileTarget> _profiles = new();
    private List<BackupItemEntry> _backupItems = new();
    private List<RestoreItemEntry> _restoreItems = new();

    private ProfileBackupManifest? _loadedManifest;
    private string _loadedBackupFolder = string.Empty;
    private string _lastCreatedBackupFolder = string.Empty;
    private CancellationTokenSource? _activeCts;

    private bool _isInitialized;
    private bool _initialLoadDone;
    private bool _isBusy;

    public ProfileBackupPanel()
    {
        InitializeComponent();
        _isInitialized = true;
    }

    #region Cycle de vie & navigation

    private void OnPanelIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || _initialLoadDone)
            return;

        _initialLoadDone = true;
        LoadProfiles();
    }

    private void OnPanelUnloaded(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
    }

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
            return;

        bool backupMode = ModeBackupRadio.IsChecked == true;
        BackupSection.Visibility = backupMode ? Visibility.Visible : Visibility.Collapsed;
        RestoreSection.Visibility = backupMode ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnPanelDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void OnPanelDrop(object sender, DragEventArgs e)
    {
        if (_isBusy || !e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
            return;

        string dropped = paths[0];
        if (!Directory.Exists(dropped))
            return;

        e.Handled = true;
        if (File.Exists(Path.Combine(dropped, ProfileBackupService.ManifestFileName)))
        {
            ModeRestoreRadio.IsChecked = true;
            RestoreSourceBox.Text = dropped;
            LoadRestoreManifest(dropped);
        }
        else if (ModeBackupRadio.IsChecked == true)
        {
            BackupDestBox.Text = dropped;
        }
        else
        {
            RestoreSourceBox.Text = dropped;
            LoadRestoreManifest(dropped);
        }
    }

    #endregion

    #region Chargement profils & mode Sauvegarde

    private void LoadProfiles()
    {
        _profiles = _service.GetAvailableProfiles();
        SourceProfileCombo.ItemsSource = _profiles;
        TargetProfileCombo.ItemsSource = _profiles;

        if (_profiles.Count > 0)
        {
            SourceProfileCombo.SelectedIndex = 0;
            TargetProfileCombo.SelectedIndex = 0;
        }
        else
        {
            SetStatus("Aucun profil utilisateur accessible détecté.", "#F59E0B");
        }
    }

    private void OnRefreshProfilesClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        LoadProfiles();
        SetStatus($"{_profiles.Count} profil(s) utilisateur chargé(s).", "#22C55E");
    }

    private void OnSourceProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized || SourceProfileCombo.SelectedItem is not UserProfileTarget profile)
            return;

        _backupItems = _service.DiscoverBackupItems(profile);
        BackupItemsList.ItemsSource = _backupItems;
        UpdateBackupSelectionSummary();

        SetStatus(
            $"Profil « {profile.UserName} » sélectionné ({_backupItems.Count} élément(s) détecté(s)).",
            "#94A3B8");
    }

    private void OnBrowseDestClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choisir le dossier de destination de la sauvegarde"
        };

        if (dialog.ShowDialog() == true)
            BackupDestBox.Text = dialog.FolderName;
    }

    private void OnBackupDestTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isInitialized)
            return;

        UpdateDestinationSpaceInfo();
    }

    private void UpdateDestinationSpaceInfo()
    {
        string raw = BackupDestBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(raw))
        {
            DestFreeSpaceText.Text = "Choisissez un disque ou dossier de destination (ex. disque externe ou clé USB).";
            DestFreeSpaceText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            return;
        }

        long? free = ProfileBackupService.GetDestinationFreeBytes(raw);
        if (!free.HasValue)
        {
            DestFreeSpaceText.Text = "Espace libre indéterminé pour ce chemin.";
            DestFreeSpaceText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            return;
        }

        long selectedBytes = _backupItems.Where(i => i.IsSelected && i.IsScanned).Sum(i => i.EstimatedBytes);
        if (selectedBytes > 0 && selectedBytes > free.Value)
        {
            DestFreeSpaceText.Text = $"⚠ Espace libre insuffisant : {OptimizationService.FormatBytes(free.Value)} disponibles pour ~{OptimizationService.FormatBytes(selectedBytes)} sélectionnés.";
            DestFreeSpaceText.Foreground = BrushFromHex("#EF4444");
        }
        else
        {
            DestFreeSpaceText.Text = $"Espace libre sur le lecteur cible : {OptimizationService.FormatBytes(free.Value)}.";
            DestFreeSpaceText.Foreground = BrushFromHex("#22C55E");
        }
    }

    private void OnBackupItemToggled(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
            return;

        UpdateBackupSelectionSummary();
        UpdateDestinationSpaceInfo();
    }

    private void OnSelectAllBackupClick(object sender, RoutedEventArgs e)
    {
        foreach (BackupItemEntry item in _backupItems)
            item.IsSelected = true;

        UpdateBackupSelectionSummary();
        UpdateDestinationSpaceInfo();
    }

    private void OnDeselectAllBackupClick(object sender, RoutedEventArgs e)
    {
        foreach (BackupItemEntry item in _backupItems)
            item.IsSelected = false;

        UpdateBackupSelectionSummary();
        UpdateDestinationSpaceInfo();
    }

    private void UpdateBackupSelectionSummary()
    {
        var selected = _backupItems.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0)
        {
            BackupSelectionSummaryText.Text = "0 élément sélectionné";
            return;
        }

        var fileItems = selected.Where(i => i.Kind is not ("Printers" or "InstalledApps")).ToList();
        bool allScanned = fileItems.All(i => i.IsScanned);

        if (allScanned && fileItems.Count > 0)
        {
            long bytes = fileItems.Sum(i => i.EstimatedBytes);
            long files = fileItems.Sum(i => i.EstimatedFiles);
            BackupSelectionSummaryText.Text = $"{selected.Count} élément(s)  •  ~{OptimizationService.FormatBytes(bytes)} ({files} fichier(s))";
        }
        else
        {
            BackupSelectionSummaryText.Text = $"{selected.Count} élément(s) sélectionné(s)";
        }
    }

    private async void OnScanSizesClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _backupItems.Count == 0)
            return;

        bool skipCloud = SkipCloudCheck.IsChecked == true;
        _activeCts = new CancellationTokenSource();
        SetBusy(true, isRestore: false, "Analyse de la taille des dossiers et favoris...", indeterminate: true);

        try
        {
            await _service.ScanItemSizesAsync(_backupItems, skipCloud, _activeCts.Token);
            UpdateBackupSelectionSummary();
            UpdateDestinationSpaceInfo();
            SetStatus("Analyse des tailles terminée.", "#22C55E");
        }
        catch (OperationCanceledException)
        {
            SetStatus("Analyse interrompue.", "#F59E0B");
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur d'analyse : {ex.Message}", "#EF4444");
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false, isRestore: false);
        }
    }

    private async void OnStartBackupClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        if (SourceProfileCombo.SelectedItem is not UserProfileTarget profile)
        {
            SetStatus("Sélectionnez un profil source.", "#F59E0B");
            return;
        }

        string destRoot = BackupDestBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(destRoot))
        {
            SetStatus("Choisissez un dossier de destination.", "#F59E0B");
            return;
        }

        var selected = _backupItems.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0)
        {
            SetStatus("Cochez au moins un élément à sauvegarder.", "#F59E0B");
            return;
        }

        // Prévention : ne pas sauvegarder un profil à l'intérieur de lui-même
        try
        {
            string fullDest = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destRoot));
            string fullSrc = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile.ProfilePath));
            if (fullDest.Equals(fullSrc, StringComparison.OrdinalIgnoreCase) ||
                fullDest.StartsWith(fullSrc + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                MessageBoxResult insideConfirm = MessageBox.Show(
                    "Le dossier de destination se trouve à l'intérieur du profil source. Cela risque de créer une boucle ou de copier la sauvegarde sur elle-même.\n\nChoisir un autre emplacement est fortement recommandé. Continuer quand même ?",
                    "Emplacement de destination déconseillé",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (insideConfirm != MessageBoxResult.Yes)
                    return;
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Chemin de destination invalide : {ex.Message}", "#EF4444");
            return;
        }

        if (selected.Any(i => i.BrowserName == "Firefox"))
        {
            List<string> running = ProfileBackupService.GetRunningBrowsers();
            if (running.Contains("Mozilla Firefox"))
            {
                MessageBoxResult ffConfirm = MessageBox.Show(
                    "Mozilla Firefox est actuellement ouvert. La copie de places.sqlite peut être incomplète.\n\nContinuer quand même ?",
                    "Firefox en cours d'exécution",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (ffConfirm != MessageBoxResult.Yes)
                    return;
            }
        }

        bool skipCloud = SkipCloudCheck.IsChecked == true;
        bool hasKnownTotal = selected.All(i => i.IsScanned);

        _activeCts = new CancellationTokenSource();
        SetBusy(true, isRestore: false, "Démarrage de la sauvegarde...", indeterminate: !hasKnownTotal);
        OpenLastBackupBtn.Visibility = Visibility.Collapsed;

        var progress = new Progress<BackupProgressInfo>(UpdateProgressUi);

        try
        {
            BackupOperationResult result = await _service.RunBackupAsync(
                profile,
                selected,
                destRoot,
                skipCloud,
                progress,
                _activeCts.Token);

            _lastCreatedBackupFolder = result.OutputFolder;
            if (Directory.Exists(_lastCreatedBackupFolder))
                OpenLastBackupBtn.Visibility = Visibility.Visible;

            if (result.WasCancelled)
            {
                SetStatus($"Sauvegarde annulée ({result.CopiedFiles} fichier(s) copié(s)).", "#F59E0B");
            }
            else
            {
                string color = result.ErrorCount > 0 ? "#F59E0B" : "#22C55E";
                SetStatus(
                    $"Sauvegarde terminée : {result.CopiedFiles} fichier(s) ({OptimizationService.FormatBytes(result.CopiedBytes)}), " +
                    $"{result.SkippedCount} ignoré(s), {result.ErrorCount} erreur(s).",
                    color);
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur de sauvegarde : {ex.Message}", "#EF4444");
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false, isRestore: false);
            UpdateDestinationSpaceInfo();
        }
    }

    private void OnOpenLastBackupClick(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(_lastCreatedBackupFolder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_lastCreatedBackupFolder}\"") { UseShellExecute = true });
    }

    #endregion

    #region Mode Restauration / Migration

    private void OnBrowseRestoreClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Sélectionner le dossier de sauvegarde (NunuteBackup_...)"
        };

        if (dialog.ShowDialog() == true)
        {
            RestoreSourceBox.Text = dialog.FolderName;
            LoadRestoreManifest(dialog.FolderName);
        }
    }

    private void OnLoadManifestClick(object sender, RoutedEventArgs e)
    {
        string path = RestoreSourceBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path))
        {
            SetStatus("Indiquez le chemin du dossier de sauvegarde.", "#F59E0B");
            return;
        }

        LoadRestoreManifest(path);
    }

    private void LoadRestoreManifest(string folderPath)
    {
        try
        {
            _loadedManifest = ProfileBackupService.LoadManifest(folderPath);
            _loadedBackupFolder = Path.GetFullPath(folderPath.Trim().Trim('"'));

            _restoreItems = _loadedManifest.Items
                .Select(i => new RestoreItemEntry { ManifestItem = i, IsSelected = i.Kind is "Folder" or "ChromiumBookmarks" or "FirefoxBookmarks" })
                .ToList();

            RestoreItemsList.ItemsSource = _restoreItems;
            RestoreEmptyHint.Visibility = _restoreItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            ManifestInfoText.Text =
                $"Source : {_loadedManifest.SourceUserName} sur {_loadedManifest.SourceMachineName}  •  " +
                $"Créée le {_loadedManifest.CreatedAt:dd/MM/yyyy HH:mm}";
            ManifestInfoBorder.Visibility = Visibility.Visible;

            bool hasPrintersTxt = File.Exists(Path.Combine(_loadedBackupFolder, "System", "printers.txt"));
            bool hasAppsCsv = File.Exists(Path.Combine(_loadedBackupFolder, "System", "installed-apps.csv"));
            ViewBackupPrintersBtn.Visibility = hasPrintersTxt ? Visibility.Visible : Visibility.Collapsed;
            OpenBackupAppsBtn.Visibility = hasAppsCsv ? Visibility.Visible : Visibility.Collapsed;

            UpdateRestoreSelectionSummary();
            SetStatus($"Sauvegarde chargée ({_restoreItems.Count} élément(s)).", "#22C55E");
        }
        catch (Exception ex)
        {
            _loadedManifest = null;
            _loadedBackupFolder = string.Empty;
            _restoreItems = new List<RestoreItemEntry>();
            RestoreItemsList.ItemsSource = _restoreItems;
            ManifestInfoBorder.Visibility = Visibility.Collapsed;
            RestoreEmptyHint.Visibility = Visibility.Visible;
            StartRestoreBtn.IsEnabled = false;
            RestoreSelectionSummaryText.Text = "Aucune sauvegarde valide chargée.";
            SetStatus($"Erreur de chargement : {ex.Message}", "#EF4444");
        }
    }

    private void OnRestoreItemToggled(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
            return;

        UpdateRestoreSelectionSummary();
    }

    private void UpdateRestoreSelectionSummary()
    {
        var selected = _restoreItems.Where(i => i.CanRestoreFiles && i.IsSelected).ToList();
        StartRestoreBtn.IsEnabled = !_isBusy && _loadedManifest is not null && selected.Count > 0;

        if (_loadedManifest is null)
        {
            RestoreSelectionSummaryText.Text = "Aucune sauvegarde chargée.";
            return;
        }

        long bytes = selected.Sum(i => i.ManifestItem.TotalBytes);
        long files = selected.Sum(i => i.ManifestItem.FileCount);
        RestoreSelectionSummaryText.Text = $"{selected.Count} élément(s) à restaurer  •  ~{OptimizationService.FormatBytes(bytes)} ({files} fichier(s))";
    }

    private async void OnStartRestoreClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _loadedManifest is null)
            return;

        if (TargetProfileCombo.SelectedItem is not UserProfileTarget target)
        {
            SetStatus("Sélectionnez un profil cible.", "#F59E0B");
            return;
        }

        var selected = _restoreItems.Where(i => i.CanRestoreFiles && i.IsSelected).Select(i => i.ManifestItem).ToList();
        if (selected.Count == 0)
        {
            SetStatus("Cochez au moins un dossier ou navigateur à restaurer.", "#F59E0B");
            return;
        }

        RestoreConflictMode mode = ConflictModeCombo.SelectedIndex switch
        {
            1 => RestoreConflictMode.OverwriteIfNewer,
            2 => RestoreConflictMode.OverwriteAll,
            _ => RestoreConflictMode.SkipExisting
        };

        if (mode == RestoreConflictMode.OverwriteAll)
        {
            MessageBoxResult confirm = MessageBox.Show(
                $"Les fichiers déjà présents dans le profil « {target.UserName} » portant le même nom seront écrasés.\n\nContinuer ?",
                "Confirmation d'écrasement",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes)
                return;
        }

        if (selected.Any(i => i.Kind is "ChromiumBookmarks" or "FirefoxBookmarks"))
        {
            List<string> running = ProfileBackupService.GetRunningBrowsers();
            if (running.Count > 0)
            {
                MessageBoxResult brConfirm = MessageBox.Show(
                    $"Les navigateurs suivants sont ouverts : {string.Join(", ", running)}.\n\nFermez-les avant la restauration pour éviter tout écrasement à la fermeture. Continuer quand même ?",
                    "Navigateurs ouverts",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (brConfirm != MessageBoxResult.Yes)
                    return;
            }
        }

        _activeCts = new CancellationTokenSource();
        SetBusy(true, isRestore: true, "Restauration en cours...", indeterminate: false);

        var progress = new Progress<BackupProgressInfo>(UpdateProgressUi);

        try
        {
            BackupOperationResult result = await _service.RunRestoreAsync(
                _loadedBackupFolder,
                _loadedManifest,
                selected,
                target,
                mode,
                progress,
                _activeCts.Token);

            if (result.WasCancelled)
            {
                SetStatus($"Restauration annulée ({result.CopiedFiles} fichier(s) copié(s)).", "#F59E0B");
            }
            else
            {
                string extra = result.Notes.Count > 0 ? $"  •  Note : {result.Notes[0]}" : string.Empty;
                string color = result.ErrorCount > 0 ? "#F59E0B" : "#22C55E";
                SetStatus(
                    $"Restauration terminée : {result.CopiedFiles} restauré(s) ({OptimizationService.FormatBytes(result.CopiedBytes)}), " +
                    $"{result.SkippedCount} ignoré(s), {result.ErrorCount} erreur(s).{extra}",
                    color);
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur de restauration : {ex.Message}", "#EF4444");
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false, isRestore: true);
        }
    }

    private void OnViewBackupPrintersClick(object sender, RoutedEventArgs e)
    {
        string path = Path.Combine(_loadedBackupFolder, "System", "printers.txt");
        if (!File.Exists(path))
            return;

        string content = File.ReadAllText(path);
        var win = new Window
        {
            Title = "Imprimantes sauvegardées",
            Width = 640,
            Height = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            Background = TryFindResource("WindowBgBrush") as Brush
        };

        var dock = new DockPanel { Margin = new Thickness(12) };
        var copyBtn = new Button
        {
            Content = "Copier tout",
            Height = 30,
            Padding = new Thickness(14, 0, 14, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        copyBtn.Click += (_, _) => Clipboard.SetText(content);
        DockPanel.SetDock(copyBtn, Dock.Bottom);

        var box = new TextBox
        {
            Text = content,
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(8)
        };

        dock.Children.Add(copyBtn);
        dock.Children.Add(box);
        win.Content = dock;
        win.ShowDialog();
    }

    private void OnOpenBackupAppsClick(object sender, RoutedEventArgs e)
    {
        string path = Path.Combine(_loadedBackupFolder, "System", "installed-apps.csv");
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void OnOpenRestoreFolderClick(object sender, RoutedEventArgs e)
    {
        if (Directory.Exists(_loadedBackupFolder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_loadedBackupFolder}\"") { UseShellExecute = true });
    }

    #endregion

    #region Progression & utilitaires UI

    private void OnCancelOperationClick(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
        CancelBackupBtn.IsEnabled = false;
        CancelRestoreBtn.IsEnabled = false;
        SetStatus("Arrêt en cours...", "#F59E0B");
    }

    private void UpdateProgressUi(BackupProgressInfo info)
    {
        if (info.TotalExpectedBytes.HasValue && info.TotalExpectedBytes.Value > 0)
        {
            OperationProgressBar.IsIndeterminate = false;
            double pct = Math.Clamp(info.CopiedBytes * 100.0 / info.TotalExpectedBytes.Value, 0, 100);
            OperationProgressBar.Value = pct;
            OperationProgressText.Text = $"{pct:F0} %  •  {info.CopiedFiles} fich.  •  {OptimizationService.FormatBytes(info.CopiedBytes)}";
        }
        else
        {
            OperationProgressBar.IsIndeterminate = true;
            OperationProgressText.Text = $"{info.CopiedFiles} fich.  •  {OptimizationService.FormatBytes(info.CopiedBytes)}";
        }

        StatusText.Text = $"{info.CurrentAction} — {info.CurrentRelativePath}";
    }

    private void SetBusy(bool busy, bool isRestore, string? status = null, bool indeterminate = false)
    {
        _isBusy = busy;
        if (status is not null)
            SetStatus(status, "#94A3B8");

        ModeBackupRadio.IsEnabled = !busy;
        ModeRestoreRadio.IsEnabled = !busy;

        SourceProfileCombo.IsEnabled = !busy;
        RefreshProfilesBtn.IsEnabled = !busy;
        BrowseDestBtn.IsEnabled = !busy;
        BackupDestBox.IsEnabled = !busy;
        SelectAllBackupBtn.IsEnabled = !busy;
        DeselectAllBackupBtn.IsEnabled = !busy;
        ScanSizesBtn.IsEnabled = !busy;
        StartBackupBtn.IsEnabled = !busy;
        CancelBackupBtn.Visibility = busy && !isRestore ? Visibility.Visible : Visibility.Collapsed;
        CancelBackupBtn.IsEnabled = busy && !isRestore;

        BrowseRestoreBtn.IsEnabled = !busy;
        LoadManifestBtn.IsEnabled = !busy;
        RestoreSourceBox.IsEnabled = !busy;
        TargetProfileCombo.IsEnabled = !busy;
        ConflictModeCombo.IsEnabled = !busy;
        CancelRestoreBtn.Visibility = busy && isRestore ? Visibility.Visible : Visibility.Collapsed;
        CancelRestoreBtn.IsEnabled = busy && isRestore;

        ProgressRow.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        OperationProgressBar.IsIndeterminate = busy && indeterminate;
        if (!busy)
        {
            OperationProgressBar.Value = 0;
            OperationProgressText.Text = string.Empty;
        }

        UpdateRestoreSelectionSummary();
    }

    private void SetStatus(string text, string colorHex)
    {
        StatusText.Text = text;
        StatusText.Foreground = BrushFromHex(colorHex);
    }

    private static Brush BrushFromHex(string hex) =>
        new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    #endregion
}