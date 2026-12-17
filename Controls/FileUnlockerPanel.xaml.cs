using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Nunute.Services;

namespace Nunute.Controls;

public partial class FileUnlockerPanel : UserControl
{
    private readonly FileUnlockerService _service = new();
    private readonly bool _isAdmin = FileUnlockerService.IsAdministrator();

    private List<LockingProcessItem> _currentLocks = new();
    private bool _isBusy;

    public FileUnlockerPanel()
    {
        InitializeComponent();
        UpdateButtonsState();
    }

    private void OnBrowseFileClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Sélectionner un fichier à analyser",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
        {
            TargetPathBox.Text = dialog.FileName;
            _ = ScanCurrentPathAsync();
        }
    }

    private void OnBrowseFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Sélectionner un dossier à analyser"
        };

        if (dialog.ShowDialog() == true)
        {
            TargetPathBox.Text = dialog.FolderName;
            _ = ScanCurrentPathAsync();
        }
    }

    private void OnPathDragOver(object sender, DragEventArgs e)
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

    private void OnPathDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            TargetPathBox.Text = paths[0];
            e.Handled = true;
            _ = ScanCurrentPathAsync();
        }
    }

    private void OnTargetPathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            _ = ScanCurrentPathAsync();
    }

    private async void OnScanClick(object sender, RoutedEventArgs e) => await ScanCurrentPathAsync();

    private async Task ScanCurrentPathAsync()
    {
        if (_isBusy)
            return;

        string path = TargetPathBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(path))
        {
            SetStatus("Indiquez un chemin de fichier ou de dossier.", "#F59E0B");
            return;
        }

        SetBusy(true, "Recherche des verrous via Restart Manager...");
        ScanMetaText.Text = string.Empty;

        try
        {
            FileLockScanResult result = await _service.ScanPathAsync(path, CancellationToken.None);
            _currentLocks = result.Processes;
            LocksListBox.ItemsSource = _currentLocks;
            ResultsHeaderText.Text = $"Processus bloquant l'élément ({_currentLocks.Count})";

            var metaParts = new List<string>
            {
                result.IsDirectory
                    ? $"Dossier : {result.FilesScanned} fichier(s) inspecté(s)"
                    : "Fichier unique inspecté"
            };
            if (result.Warnings.Count > 0)
                metaParts.Add(string.Join(" | ", result.Warnings));

            ScanMetaText.Text = string.Join("  •  ", metaParts);

            if (_currentLocks.Count == 0)
            {
                EmptyHintText.Text = "Aucun processus bloquant détecté par Restart Manager. Le fichier est probablement libre (ou retenu par un pilote noyau / antivirus).";
                EmptyHintText.Visibility = Visibility.Visible;
                SetStatus("Aucun verrou détecté.", "#22C55E");
            }
            else
            {
                EmptyHintText.Visibility = Visibility.Collapsed;
                SetStatus($"{_currentLocks.Count} processus bloque(nt) cet élément.", "#F59E0B");
            }
        }
        catch (Exception ex)
        {
            _currentLocks = new List<LockingProcessItem>();
            LocksListBox.ItemsSource = _currentLocks;
            ResultsHeaderText.Text = "Processus bloquant l'élément (0)";
            EmptyHintText.Text = ex.Message;
            EmptyHintText.Visibility = Visibility.Visible;
            SetStatus($"Erreur : {ex.Message}", "#EF4444");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnOpenContainingFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _service.OpenContainingFolder(TargetPathBox.Text);
        }
        catch (Exception ex)
        {
            SetStatus($"Impossible d'ouvrir l'emplacement : {ex.Message}", "#EF4444");
        }
    }

    private async void OnCloseGracefullyClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || LocksListBox.SelectedItem is not LockingProcessItem item)
            return;

        if (item.IsExplorer)
        {
            MessageBoxResult confirm = MessageBox.Show(
                "L'Explorateur Windows va être arrêté puis relancé immédiatement (les fenêtres de dossiers ouvertes seront fermées).\n\nContinuer ?",
                "Redémarrer l'Explorateur",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes)
                return;
        }

        SetBusy(true, $"Fermeture propre de {item.DisplayTitle}...");
        var (ok, msg) = await _service.CloseProcessGracefullyAsync(item);
        SetBusy(false);

        if (ok)
            await ScanCurrentPathAsync();

        SetStatus(msg, ok ? "#22C55E" : "#F59E0B");
    }

    private async void OnStopServiceClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || LocksListBox.SelectedItem is not LockingProcessItem item)
            return;

        MessageBoxResult confirm = MessageBox.Show(
            $"Arrêter le service Windows « {item.ServiceShortName} » ?\n\nCertaines fonctions liées à ce service seront momentanément interrompues.",
            "Arrêter le service",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        SetBusy(true, $"Arrêt du service {item.ServiceShortName}...");
        var (ok, msg) = await _service.StopLockingServiceAsync(item, CancellationToken.None);
        SetBusy(false);

        if (ok)
            await ScanCurrentPathAsync();

        SetStatus(msg, ok ? "#22C55E" : "#EF4444");
    }

    private async void OnForceKillClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || LocksListBox.SelectedItem is not LockingProcessItem item)
            return;

        string prompt = item.IsExplorer
            ? "Redémarrer de force l'Explorateur Windows ? Les fenêtres de dossiers ouvertes seront fermées."
            : $"Forcer l'arrêt de « {item.DisplayTitle} » (PID {item.Pid}) ?\n\nToute donnée non enregistrée dans ce programme sera perdue.";

        MessageBoxResult confirm = MessageBox.Show(
            prompt,
            "Confirmer l'arrêt forcé",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        SetBusy(true, $"Arrêt forcé de {item.DisplayTitle}...");
        var (ok, msg) = await _service.ForceKillProcessAsync(item);
        SetBusy(false);

        if (ok)
            await ScanCurrentPathAsync();

        SetStatus(msg, ok ? "#22C55E" : "#EF4444");
    }

    private async void OnDeleteFileClick(object sender, RoutedEventArgs e)
    {
        string path = TargetPathBox.Text.Trim().Trim('"');
        if (_isBusy || !File.Exists(path))
            return;

        MessageBoxResult confirm = MessageBox.Show(
            $"Supprimer définitivement (sans passer par la corbeille) :\n{path}",
            "Supprimer le fichier",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        SetBusy(true, "Suppression du fichier...");
        var (ok, msg) = await _service.DeleteUnlockedFileAsync(path);
        SetBusy(false);

        if (ok)
        {
            _currentLocks = new List<LockingProcessItem>();
            LocksListBox.ItemsSource = _currentLocks;
            ResultsHeaderText.Text = "Processus bloquant l'élément (0)";
            EmptyHintText.Text = "Le fichier a été supprimé.";
            EmptyHintText.Visibility = Visibility.Visible;
        }

        SetStatus(msg, ok ? "#22C55E" : "#EF4444");
    }

    private void OnLockSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtonsState();

    private void UpdateButtonsState()
    {
        bool idle = !_isBusy;
        var selected = LocksListBox.SelectedItem as LockingProcessItem;
        bool canAct = selected is not null && !selected.IsCritical && !selected.IsSelf;
        string path = TargetPathBox.Text.Trim().Trim('"');

        BrowseFileBtn.IsEnabled = idle;
        BrowseFolderBtn.IsEnabled = idle;
        ScanBtn.IsEnabled = idle;
        OpenFolderBtn.IsEnabled = idle;

        CloseGracefulBtn.IsEnabled = idle && canAct && selected!.CanCloseGracefully;
        KillProcessBtn.IsEnabled = idle && canAct;
        StopServiceBtn.IsEnabled = idle && canAct && selected!.IsService && _isAdmin;

        DeleteFileBtn.IsEnabled = idle && File.Exists(path);
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _isBusy = busy;
        if (status is not null)
            SetStatus(status, "#94A3B8");
        UpdateButtonsState();
    }

    private void SetStatus(string text, string colorHex)
    {
        StatusText.Text = text;
        StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex));
    }
}