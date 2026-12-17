using System;
using System.Collections.Generic;
using System.IO;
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

public partial class HashVerifierPanel : UserControl
{
    private static readonly HashSet<string> ChecksumExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".sha256", ".sha512", ".sha1", ".md5", ".sha256sum", ".md5sum"
    };

    private readonly HashVerifierService _service = new();
    private FileVerificationReport? _lastReport;
    private CancellationTokenSource? _activeCts;
    private bool _isInitialized;
    private bool _isBusy;

    public HashVerifierPanel()
    {
        InitializeComponent();
        _isInitialized = true;
    }

    private void OnPanelIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Rien à lancer automatiquement à l'ouverture
    }

    private void OnPanelUnloaded(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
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
        if (!File.Exists(dropped))
        {
            SetStatus("Déposez un fichier (pas un dossier).", "#F59E0B");
            return;
        }

        e.Handled = true;

        // Si un fichier de contrôle (.sha256/.md5...) est déposé alors qu'un fichier cible est déjà chargé
        string ext = Path.GetExtension(dropped);
        if (ChecksumExtensions.Contains(ext) && !string.IsNullOrWhiteSpace(FilePathBox.Text))
        {
            LoadChecksumFile(dropped);
            return;
        }

        FilePathBox.Text = dropped;
        _ = RunVerificationAsync();
    }

    private void OnBrowseFileClick(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
            return;

        var dialog = new OpenFileDialog
        {
            Title = "Choisir le fichier à vérifier",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
        {
            FilePathBox.Text = dialog.FileName;
            _ = RunVerificationAsync();
        }
    }

    private void OnFilePathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            _ = RunVerificationAsync();
    }

    private async void OnComputeClick(object sender, RoutedEventArgs e) => await RunVerificationAsync();

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
        CancelBtn.IsEnabled = false;
        SetStatus("Annulation en cours...", "#F59E0B");
    }

    private async Task RunVerificationAsync()
    {
        if (_isBusy)
            return;

        string rawPath = FilePathBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
        {
            SetStatus("Sélectionnez un fichier valide à analyser.", "#F59E0B");
            return;
        }

        bool md5 = AlgoMd5Check.IsChecked == true;
        bool sha1 = AlgoSha1Check.IsChecked == true;
        bool sha256 = AlgoSha256Check.IsChecked == true;
        bool sha512 = AlgoSha512Check.IsChecked == true;
        bool verifySig = VerifySigCheck.IsChecked == true;
        bool onlineRev = verifySig && OnlineRevocationCheck.IsChecked == true;

        if (!md5 && !sha1 && !sha256 && !sha512 && !verifySig)
        {
            SetStatus("Cochez au moins un algorithme ou la vérification de signature.", "#F59E0B");
            return;
        }

        _activeCts = new CancellationTokenSource();
        SetBusy(true, "Calcul des empreintes en cours...");

        var progress = new Progress<HashProgressInfo>(p =>
        {
            HashProgressBar.Value = p.Percent;
            string speed = p.SpeedBytesPerSecond > 0
                ? $"  •  {OptimizationService.FormatBytes((long)p.SpeedBytesPerSecond)}/s"
                : string.Empty;
            ProgressDetailText.Text =
                $"{p.Percent:F0} %  •  {OptimizationService.FormatBytes(p.ProcessedBytes)} / {OptimizationService.FormatBytes(p.TotalBytes)}{speed}";
        });

        try
        {
            FileVerificationReport report = await _service.VerifyFileAsync(
                rawPath,
                md5,
                sha1,
                sha256,
                sha512,
                verifySig,
                onlineRev,
                progress,
                _activeCts.Token);

            bool upper = UppercaseCheck.IsChecked == true;
            foreach (HashResultItem item in report.Hashes)
                item.Uppercase = upper;

            _lastReport = report;
            HashesItemsControl.ItemsSource = report.Hashes;
            NoHashesHint.Visibility = report.Hashes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            FileMetaText.Text =
                $"{report.FileName}  •  {OptimizationService.FormatBytes(report.FileSizeBytes)} ({report.FileSizeBytes:N0} octets)  •  " +
                $"Modifié le {report.LastModifiedLocal:dd/MM/yyyy HH:mm}  •  Calculé en {report.HashDuration.TotalSeconds:F2} s";
            FileMetaText.Visibility = Visibility.Visible;

            if (report.ZoneInfo is not null)
            {
                ZoneInfoText.Text = report.ZoneInfo.SummaryLine;
                ZoneInfoText.Visibility = Visibility.Visible;
            }
            else
            {
                ZoneInfoText.Visibility = Visibility.Collapsed;
            }

            RenderSignature(report.Signature);
            RefreshComparison();
            ExportBtn.IsEnabled = true;

            SetStatus($"Vérification terminée pour {report.FileName}.", "#22C55E");
        }
        catch (OperationCanceledException)
        {
            SetStatus("Analyse interrompue par l'utilisateur.", "#F59E0B");
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur : {ex.Message}", "#EF4444");
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false);
        }
    }

    private void RenderSignature(AuthenticodeInfo? sig)
    {
        if (sig is null)
        {
            SigStatusBadge.Visibility = Visibility.Collapsed;
            CertDetailsBorder.Visibility = Visibility.Collapsed;
            SigDetailsText.Text = "Vérification Authenticode désactivée.";
            SigDetailsText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            return;
        }

        SigStatusBadge.Background = BrushFromHex(sig.StatusColorHex);
        SigStatusBadgeText.Text = sig.StatusLabel;
        SigStatusBadge.Visibility = Visibility.Visible;

        SigDetailsText.Text = sig.Details;
        SigDetailsText.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");

        if (sig.HasCertificateDetails)
        {
            CertPublisherText.Text = string.IsNullOrWhiteSpace(sig.PublisherName) ? "—" : sig.PublisherName;
            CertSubjectText.Text = string.IsNullOrWhiteSpace(sig.Subject) ? "—" : sig.Subject;
            CertIssuerText.Text = string.IsNullOrWhiteSpace(sig.Issuer) ? "—" : sig.Issuer;

            if (sig.ValidFrom.HasValue && sig.ValidTo.HasValue)
            {
                string stateTag = sig.IsCertificateDateValid == true ? " (valide)" : " (hors période)";
                CertValidityText.Text = $"{sig.ValidFrom:dd/MM/yyyy HH:mm} → {sig.ValidTo:dd/MM/yyyy HH:mm}{stateTag}";
                CertValidityText.Foreground = BrushFromHex(sig.IsCertificateDateValid == true ? "#22C55E" : "#F59E0B");
            }
            else
            {
                CertValidityText.Text = "—";
                CertValidityText.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            }

            CertSerialText.Text = string.IsNullOrWhiteSpace(sig.SerialNumber) ? "—" : sig.SerialNumber;
            CertThumbprintText.Text = string.IsNullOrWhiteSpace(sig.Thumbprint) ? "—" : sig.Thumbprint;
            CertDetailsBorder.Visibility = Visibility.Visible;
        }
        else
        {
            CertDetailsBorder.Visibility = Visibility.Collapsed;
        }
    }

    private void OnUppercaseToggled(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized || _lastReport is null)
            return;

        bool upper = UppercaseCheck.IsChecked == true;
        foreach (HashResultItem item in _lastReport.Hashes)
            item.Uppercase = upper;
    }

    private void OnVerifySigToggled(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
            return;

        OnlineRevocationCheck.IsEnabled = VerifySigCheck.IsChecked == true;
    }

    private void OnExpectedHashTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isInitialized)
            return;

        RefreshComparison();
    }

    private void RefreshComparison()
    {
        IReadOnlyList<HashResultItem> hashes = _lastReport?.Hashes ?? (IReadOnlyList<HashResultItem>)Array.Empty<HashResultItem>();
        var (summary, colorHex, _) = HashVerifierService.EvaluateComparison(hashes, ExpectedHashBox.Text);
        ComparisonResultText.Text = summary;
        ComparisonResultText.Foreground = BrushFromHex(colorHex);
    }

    private void OnPasteExpectedHashClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText())
                ExpectedHashBox.Text = Clipboard.GetText().Trim();
        }
        catch (Exception ex)
        {
            SetStatus($"Presse-papiers indisponible : {ex.Message}", "#EF4444");
        }
    }

    private void OnLoadChecksumFileClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Charger un fichier d'empreintes",
            Filter = "Fichiers de somme|*.sha256;*.sha512;*.sha1;*.md5;*.sha256sum;*.md5sum;*.txt|Tous les fichiers|*.*"
        };

        if (dialog.ShowDialog() == true)
            LoadChecksumFile(dialog.FileName);
    }

    private void LoadChecksumFile(string checksumPath)
    {
        try
        {
            string targetLeaf = _lastReport?.FileName ?? Path.GetFileName(FilePathBox.Text.Trim().Trim('"'));
            var (hash, note) = HashVerifierService.LoadExpectedHashFromFile(checksumPath, targetLeaf);

            if (!string.IsNullOrEmpty(hash))
            {
                ExpectedHashBox.Text = hash;
                SetStatus(note ?? "Empreinte chargée.", "#22C55E");
            }
            else
            {
                SetStatus(note ?? "Impossible d'extraire une empreinte de ce fichier.", "#F59E0B");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur de lecture du fichier d'empreintes : {ex.Message}", "#EF4444");
        }
    }

    private void OnClearExpectedHashClick(object sender, RoutedEventArgs e)
    {
        ExpectedHashBox.Clear();
    }

    private void OnCopyHashClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string hash || string.IsNullOrEmpty(hash))
            return;

        try
        {
            Clipboard.SetText(hash);
            SetStatus("Empreinte copiée dans le presse-papiers.", "#22C55E");
        }
        catch (Exception ex)
        {
            SetStatus($"Impossible de copier : {ex.Message}", "#EF4444");
        }
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_lastReport is null || _isBusy)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Exporter le rapport d'intégrité",
            Filter = "Markdown|*.md|Fichier SHA-256|*.sha256|JSON|*.json|Fichier SHA-512|*.sha512|Fichier SHA-1|*.sha1|Fichier MD5|*.md5",
            FileName = $"{_lastReport.FileName}.md"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            await _service.ExportReportAsync(dialog.FileName, _lastReport, ExpectedHashBox.Text);
            SetStatus($"Export enregistré : {dialog.FileName}", "#22C55E");
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur d'export : {ex.Message}", "#EF4444");
        }
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _isBusy = busy;
        if (status is not null)
            SetStatus(status, "#94A3B8");

        BrowseFileBtn.IsEnabled = !busy;
        ComputeBtn.IsEnabled = !busy;
        FilePathBox.IsEnabled = !busy;
        AlgoMd5Check.IsEnabled = !busy;
        AlgoSha1Check.IsEnabled = !busy;
        AlgoSha256Check.IsEnabled = !busy;
        AlgoSha512Check.IsEnabled = !busy;
        VerifySigCheck.IsEnabled = !busy;
        OnlineRevocationCheck.IsEnabled = !busy && VerifySigCheck.IsChecked == true;
        ExportBtn.IsEnabled = !busy && _lastReport is not null;

        CancelBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        CancelBtn.IsEnabled = busy;

        ProgressRow.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            HashProgressBar.Value = 0;
            ProgressDetailText.Text = string.Empty;
        }
    }

    private void SetStatus(string text, string colorHex)
    {
        StatusText.Text = text;
        StatusText.Foreground = BrushFromHex(colorHex);
    }

    private static Brush BrushFromHex(string hex) =>
        new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
}