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

public partial class PrintSpoolerPanel : UserControl
{
    private readonly PrintSpoolerService _service = new();
    private readonly bool _isAdmin = PrintSpoolerService.IsAdministrator();

    private List<PrinterItem> _allPrinters = new();
    private List<PrintJobItem> _allJobs = new();
    private bool _initialLoadDone;
    private bool _isBusy;

    public PrintSpoolerPanel()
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

    private async Task RefreshAllAsync()
    {
        if (_isBusy)
            return;

        SetBusy(true, "Lecture du spouleur, des imprimantes et des travaux...");
        try
        {
            string? selectedPrinterName = (PrintersListBox.SelectedItem as PrinterItem)?.Name;

            SpoolerStatusInfo spoolerStatus = await _service.GetSpoolerStatusAsync(CancellationToken.None);
            SpoolerDot.Fill = BrushFromHex(spoolerStatus.ColorHex);
            SpoolerStateText.Text = spoolerStatus.Label;

            SpoolFolderInfo folder = await Task.Run(() => _service.InspectSpoolFolder());
            SpoolFolderText.Text = folder.Accessible
                ? $"Dossier {folder.FolderPath} : {folder.FileCount} fichier(s) ({OptimizationService.FormatBytes(folder.TotalBytes)})"
                : $"Dossier {folder.FolderPath} : accès restreint (lancez Nunute en administrateur pour inspecter/purger)";

            (_allPrinters, _allJobs) = await _service.LoadPrintersAndJobsAsync(CancellationToken.None);

            PrintersListBox.ItemsSource = _allPrinters;
            PrintersHeaderText.Text = $"Imprimantes installées ({_allPrinters.Count})";

            if (!string.IsNullOrEmpty(selectedPrinterName))
            {
                PrintersListBox.SelectedItem = _allPrinters
                    .FirstOrDefault(p => p.Name.Equals(selectedPrinterName, StringComparison.OrdinalIgnoreCase));
            }

            ApplyJobsFilter();
            SetStatus($"{_allPrinters.Count} imprimante(s) et {_allJobs.Count} travail(s) détecté(s).", "#94A3B8");
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur lors de l'actualisation : {ex.Message}", "#EF4444");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ApplyJobsFilter()
    {
        IEnumerable<PrintJobItem> query = _allJobs;
        if (FilterByPrinterCheck.IsChecked == true && PrintersListBox.SelectedItem is PrinterItem selected)
            query = query.Where(j => j.PrinterName.Equals(selected.Name, StringComparison.OrdinalIgnoreCase));

        var filtered = query.ToList();
        JobsListBox.ItemsSource = filtered;
        JobsHeaderText.Text = $"Travaux en file d'attente ({filtered.Count})";
        EmptyJobsHint.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateButtonsState()
    {
        bool idle = !_isBusy;
        bool hasPrinter = PrintersListBox.SelectedItem is PrinterItem;
        bool hasJob = JobsListBox.SelectedItem is PrintJobItem;

        RefreshBtn.IsEnabled = idle;
        StartSpoolerBtn.IsEnabled = idle && _isAdmin;
        RestartSpoolerBtn.IsEnabled = idle && _isAdmin;
        PurgeSpoolBtn.IsEnabled = idle && _isAdmin;
        ExportBtn.IsEnabled = idle && _allPrinters.Count > 0;

        TestPageBtn.IsEnabled = idle && hasPrinter;
        SetDefaultBtn.IsEnabled = idle && hasPrinter;
        OpenQueueBtn.IsEnabled = idle && hasPrinter;
        OpenPropsBtn.IsEnabled = idle && hasPrinter;

        PauseJobBtn.IsEnabled = idle && hasJob;
        ResumeJobBtn.IsEnabled = idle && hasJob;
        CancelJobBtn.IsEnabled = idle && hasJob;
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
        StatusText.Foreground = BrushFromHex(colorHex);
    }

    private static Brush BrushFromHex(string hex) =>
        new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RefreshAllAsync();

    private async void OnStartSpoolerClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Démarrage du service spouleur...");
        try
        {
            bool ok = await _service.StartSpoolerAsync(CancellationToken.None);
            SetStatus(ok ? "Service spouleur démarré." : "Impossible de démarrer le spouleur.", ok ? "#22C55E" : "#EF4444");
        }
        finally
        {
            SetBusy(false);
        }

        await RefreshAllAsync();
    }

    private async void OnRestartSpoolerClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;
        SetBusy(true, "Redémarrage du spouleur...");
        try
        {
            bool ok = await _service.RestartSpoolerAsync(msg => SetStatus(msg, "#F59E0B"), CancellationToken.None);
            SetStatus(ok ? "Service spouleur redémarré." : "Échec du redémarrage du spouleur.", ok ? "#22C55E" : "#EF4444");
        }
        finally
        {
            SetBusy(false);
        }

        await RefreshAllAsync();
    }

    private async void OnPurgeSpoolClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy) return;

        MessageBoxResult confirm = MessageBox.Show(
            "Cette action arrête temporairement le spouleur et supprime tous les fichiers d'impression en attente (toutes imprimantes et sessions confondues).\n\nContinuer ?",
            "Purger la file d'impression",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        SetBusy(true, "Purge de la file d'impression...");
        SpoolPurgeResult result;
        try
        {
            result = await _service.PurgeSpoolQueueAsync(msg => SetStatus(msg, "#F59E0B"), CancellationToken.None);
        }
        finally
        {
            SetBusy(false);
        }

        await RefreshAllAsync();
        SetStatus(result.Message, result.SpoolerRestarted ? "#22C55E" : "#F59E0B");
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _allPrinters.Count == 0)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Exporter la configuration des imprimantes",
            Filter = "CSV (Excel)|*.csv|JSON|*.json",
            FileName = $"imprimantes-{Environment.MachineName}-{DateTime.Now:yyyyMMdd}.csv"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            await _service.ExportAsync(dialog.FileName, _allPrinters, _allJobs);
            SetStatus($"Export enregistré : {dialog.FileName}", "#22C55E");
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur d'export : {ex.Message}", "#EF4444");
        }
    }

    private void OnPrinterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ApplyJobsFilter();
        UpdateButtonsState();
    }

    private void OnPrinterDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PrintersListBox.SelectedItem is PrinterItem p)
            _service.OpenWindowsPrinterQueue(p.Name);
    }

    private void OnJobSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtonsState();

    private void OnFilterJobsToggled(object sender, RoutedEventArgs e) => ApplyJobsFilter();

    private async void OnPrintTestPageClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || PrintersListBox.SelectedItem is not PrinterItem p) return;
        SetBusy(true, $"Envoi de la page de test vers {p.Name}...");
        try
        {
            var (ok, msg) = await _service.PrintTestPageAsync(p.Name);
            SetStatus(msg, ok ? "#22C55E" : "#EF4444");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnSetDefaultPrinterClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy || PrintersListBox.SelectedItem is not PrinterItem p) return;
        SetBusy(true, $"Définition de {p.Name} par défaut...");
        var (ok, msg) = await _service.SetDefaultPrinterAsync(p.Name);
        SetBusy(false);
        if (ok) await RefreshAllAsync();
        SetStatus(msg, ok ? "#22C55E" : "#EF4444");
    }

    private void OnOpenQueueClick(object sender, RoutedEventArgs e)
    {
        if (PrintersListBox.SelectedItem is PrinterItem p)
            _service.OpenWindowsPrinterQueue(p.Name);
    }

    private void OnOpenPropertiesClick(object sender, RoutedEventArgs e)
    {
        if (PrintersListBox.SelectedItem is PrinterItem p)
            _service.OpenWindowsPrinterProperties(p.Name);
    }

    private void OnOpenWindowsPrintersClick(object sender, RoutedEventArgs e) =>
        _service.OpenWindowsPrintersSettings();

    private async void OnPauseJobClick(object sender, RoutedEventArgs e) => await RunJobActionAsync(cancel: false, pause: true);

    private async void OnResumeJobClick(object sender, RoutedEventArgs e) => await RunJobActionAsync(cancel: false, pause: false);

    private async void OnCancelJobClick(object sender, RoutedEventArgs e) => await RunJobActionAsync(cancel: true, pause: false);

    private async Task RunJobActionAsync(bool cancel, bool pause)
    {
        if (_isBusy || JobsListBox.SelectedItem is not PrintJobItem job)
            return;

        SetBusy(true, $"Action sur le travail #{job.JobId}...");
        var (ok, msg) = await _service.ControlPrintJobAsync(job.PrinterName, job.JobId, cancel, pause);
        SetBusy(false);

        if (ok)
            await RefreshAllAsync();

        SetStatus(msg, ok ? "#22C55E" : "#EF4444");
    }
}