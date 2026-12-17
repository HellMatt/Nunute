using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Nunute.Services;

namespace Nunute.Controls;

public partial class SecurityAuditPanel : UserControl
{
    private sealed class RecoveryKeyVm
    {
        public string ProtectorId { get; init; } = string.Empty;
        public string ClearKey { get; init; } = string.Empty;
        public string DisplayKey { get; init; } = string.Empty;
    }

    private sealed class BitLockerVolumeVm
    {
        public string HeaderTitle { get; init; } = string.Empty;
        public string SummaryLine { get; init; } = string.Empty;
        public string ProtectorsLine { get; init; } = string.Empty;
        public string ProtectionLabel { get; init; } = string.Empty;
        public string ProtectionColorHex { get; init; } = "#64748B";
        public List<RecoveryKeyVm> RecoveryKeys { get; init; } = new();
        public Visibility KeysVisibility => RecoveryKeys.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private readonly SecurityAuditService _service = new();
    private SecurityAuditReport? _lastReport;
    private bool _initialLoadDone;
    private bool _isBusy;
    private bool _keysRevealed;

    public SecurityAuditPanel()
    {
        InitializeComponent();
        IncludeKeysExportCheck.IsEnabled = SecurityAuditService.IsAdministrator();
    }

    private async void OnPanelIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || _initialLoadDone)
            return;

        _initialLoadDone = true;
        await RunAuditAsync();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await RunAuditAsync();

    private async Task RunAuditAsync()
    {
        if (_isBusy)
            return;

        _isBusy = true;
        RefreshBtn.IsEnabled = false;
        ExportBtn.IsEnabled = false;
        ToggleRevealKeysBtn.IsEnabled = false;
        SetStatus("Analyse de la sécurité Windows et de BitLocker...", "#94A3B8");

        try
        {
            _lastReport = await _service.RunAuditAsync(CancellationToken.None);
            _keysRevealed = false;
            ToggleRevealKeysBtn.Content = "Afficher les clés";

            ChecksListBox.ItemsSource = _lastReport.Checks;
            ChecksHeaderText.Text = $"Contrôles système & protection ({_lastReport.Checks.Count})";

            var parts = new List<string>
            {
                $"{_lastReport.OkCount} OK",
                $"{_lastReport.WarningCount} Attention",
                $"{_lastReport.CriticalCount} Critique(s)"
            };
            if (_lastReport.AdminSkippedCount > 0)
                parts.Add($"{_lastReport.AdminSkippedCount} Admin requis");

            string sessionInfo = _lastReport.RanAsAdmin ? "Session Administrateur" : "Session standard";
            SummaryText.Text = $"{sessionInfo}  •  {string.Join("  •  ", parts)}";

            BindBitLockerVolumes();

            bool hasAnyKeys = _lastReport.BitLockerVolumes.Any(v => v.RecoveryKeys.Count > 0);
            ToggleRevealKeysBtn.IsEnabled = hasAnyKeys;
            IncludeKeysExportCheck.IsEnabled = hasAnyKeys;
            if (!hasAnyKeys)
                IncludeKeysExportCheck.IsChecked = false;

            ExportBtn.IsEnabled = true;
            SetStatus($"Audit terminé à {_lastReport.GeneratedAt:HH:mm:ss}.", "#22C55E");
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur lors de l'audit : {ex.Message}", "#EF4444");
        }
        finally
        {
            _isBusy = false;
            RefreshBtn.IsEnabled = true;
        }
    }

    private void BindBitLockerVolumes()
    {
        if (_lastReport is null)
            return;

        BitLockerNoteText.Text = _lastReport.BitLockerNote;

        var rows = _lastReport.BitLockerVolumes.Select(v => new BitLockerVolumeVm
        {
            HeaderTitle = v.HeaderTitle,
            SummaryLine = v.SummaryLine,
            ProtectorsLine = v.ProtectorsLine,
            ProtectionLabel = v.ProtectionLabel,
            ProtectionColorHex = v.ProtectionColorHex,
            RecoveryKeys = v.RecoveryKeys.Select(k => new RecoveryKeyVm
            {
                ProtectorId = k.ProtectorId,
                ClearKey = k.ClearKey,
                DisplayKey = _keysRevealed ? k.ClearKey : k.MaskedKey
            }).ToList()
        }).ToList();

        BitLockerListBox.ItemsSource = rows;
        BitLockerEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BitLockerEmptyText.Text = _lastReport.RanAsAdmin
            ? _lastReport.BitLockerNote
            : "Lancez Nunute en administrateur pour inspecter les volumes BitLocker et leurs clés de récupération.";
    }

    private void OnToggleRevealKeysClick(object sender, RoutedEventArgs e)
    {
        if (_lastReport is null)
            return;

        _keysRevealed = !_keysRevealed;
        ToggleRevealKeysBtn.Content = _keysRevealed ? "Masquer les clés" : "Afficher les clés";
        BindBitLockerVolumes();
    }

    private void OnCopyRecoveryKeyClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string clearKey || string.IsNullOrEmpty(clearKey))
            return;

        try
        {
            Clipboard.SetText(clearKey);
            SetStatus("Clé de récupération BitLocker copiée dans le presse-papiers.", "#22C55E");
        }
        catch (Exception ex)
        {
            SetStatus($"Impossible de copier la clé : {ex.Message}", "#EF4444");
        }
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (_lastReport is null || _isBusy)
            return;

        bool includeKeys = IncludeKeysExportCheck.IsChecked == true;
        if (includeKeys)
        {
            MessageBoxResult confirm = MessageBox.Show(
                "L'export va enregistrer les clés de récupération BitLocker en clair dans le fichier.\n\nAssurez-vous de le stocker sur un support sécurisé. Continuer ?",
                "Export sensible — Clés BitLocker",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes)
                return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Exporter le rapport d'audit sécurité",
            Filter = "Markdown|*.md|JSON|*.json|Texte|*.txt",
            FileName = $"audit-securite-{_lastReport.MachineName}-{_lastReport.GeneratedAt:yyyyMMdd-HHmm}.md"
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            await _service.ExportReportAsync(dialog.FileName, _lastReport, includeKeys);
            SetStatus($"Rapport exporté : {dialog.FileName}", "#22C55E");
        }
        catch (Exception ex)
        {
            SetStatus($"Erreur d'export : {ex.Message}", "#EF4444");
        }
    }

    private void OnOpenWindowsSecurityClick(object sender, RoutedEventArgs e) => _service.OpenWindowsSecurity();
    private void OnOpenFirewallClick(object sender, RoutedEventArgs e) => _service.OpenFirewallPanel();
    private void OnOpenTpmClick(object sender, RoutedEventArgs e) => _service.OpenTpmConsole();
    private void OnOpenBitLockerClick(object sender, RoutedEventArgs e) => _service.OpenBitLockerPanel();

    private void SetStatus(string text, string colorHex)
    {
        StatusText.Text = text;
        StatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex));
    }
}