using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Nunute.Services;

namespace Nunute.Controls;

public partial class PasswordGeneratorPanel : UserControl
{
    private const int ClipboardClearDelaySeconds = 30;

    private readonly PasswordGeneratorService _service = new();
    private readonly DispatcherTimer _clipboardTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private List<GeneratedSecretItem> _currentItems = new();
    private string? _lastCopiedSecret;
    private int _clipboardSecondsLeft;
    private bool _isInitialized;
    private bool _initialLoadDone;

    public PasswordGeneratorPanel()
    {
        InitializeComponent();
        _clipboardTimer.Tick += OnClipboardTimerTick;
        _isInitialized = true;
    }

    private void OnPanelIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible || _initialLoadDone)
            return;

        _initialLoadDone = true;
        UpdateWordListInfo();
        Regenerate();
    }

    private void OnPanelUnloaded(object sender, RoutedEventArgs e)
    {
        _clipboardTimer.Stop();
    }

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
            return;

        bool randomMode = ModeRandomRadio.IsChecked == true;
        RandomOptionsPanel.Visibility = randomMode ? Visibility.Visible : Visibility.Collapsed;
        PassphraseOptionsPanel.Visibility = randomMode ? Visibility.Collapsed : Visibility.Visible;
        Regenerate();
    }

    private void OnOptionChanged(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
            return;

        Regenerate();
    }

    private void OnSeparatorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized)
            return;

        Regenerate();
    }

    private void OnBatchCountChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isInitialized)
            return;

        Regenerate();
    }

    private void OnGenerateClick(object sender, RoutedEventArgs e) => Regenerate();

    #region Préréglages rapides

    private void OnPresetPinClick(object sender, RoutedEventArgs e)
    {
        ApplyRandomPreset(length: 6, upper: false, lower: false, digits: true, symbols: false, excludeAmbiguous: false);
    }

    private void OnPresetClientClick(object sender, RoutedEventArgs e)
    {
        ApplyRandomPreset(length: 16, upper: true, lower: true, digits: true, symbols: true, excludeAmbiguous: true);
    }

    private void OnPresetAdminClick(object sender, RoutedEventArgs e)
    {
        ApplyRandomPreset(length: 24, upper: true, lower: true, digits: true, symbols: true, excludeAmbiguous: false);
    }

    private void OnPresetTokenClick(object sender, RoutedEventArgs e)
    {
        ApplyRandomPreset(length: 48, upper: true, lower: true, digits: true, symbols: false, excludeAmbiguous: false);
    }

    private void ApplyRandomPreset(int length, bool upper, bool lower, bool digits, bool symbols, bool excludeAmbiguous)
    {
        bool prev = _isInitialized;
        _isInitialized = false;

        ModeRandomRadio.IsChecked = true;
        RandomOptionsPanel.Visibility = Visibility.Visible;
        PassphraseOptionsPanel.Visibility = Visibility.Collapsed;
        LengthSlider.Value = length;
        IncludeUpperCheck.IsChecked = upper;
        IncludeLowerCheck.IsChecked = lower;
        IncludeDigitsCheck.IsChecked = digits;
        IncludeSymbolsCheck.IsChecked = symbols;
        ExcludeAmbiguousCheck.IsChecked = excludeAmbiguous;
        RequireEachCheck.IsChecked = true;

        _isInitialized = prev;
        Regenerate();
    }

    #endregion

    #region Dictionnaire externe (mode phrase secrète)

    private void OnLoadWordListClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Charger une liste de mots / Diceware",
            Filter = "Fichiers texte|*.txt;*.lst|Tous les fichiers|*.*"
        };

        if (dialog.ShowDialog() != true)
            return;

        var (ok, msg) = _service.LoadCustomWordList(dialog.FileName);
        UpdateWordListInfo();
        if (ok)
            Regenerate();

        SetStatus(msg, ok ? "#22C55E" : "#F59E0B");
    }

    private void OnResetWordListClick(object sender, RoutedEventArgs e)
    {
        _service.ResetToBuiltInWordList();
        UpdateWordListInfo();
        Regenerate();
        SetStatus("Retour à la liste française intégrée (512 mots).", "#94A3B8");
    }

    private void UpdateWordListInfo()
    {
        double bitsPerWord = Math.Log2(_service.ActiveWordListCount);
        WordListInfoText.Text = $"{_service.ActiveWordListName} ({_service.ActiveWordListCount} mots • {bitsPerWord:F1} bits/mot)";
        ResetWordListBtn.Visibility = _service.IsUsingCustomWordList ? Visibility.Visible : Visibility.Collapsed;
    }

    #endregion

    #region Génération & affichage

    private void Regenerate()
    {
        if (!_isInitialized)
            return;

        LengthValueText.Text = $"{(int)LengthSlider.Value} car.";
        WordCountValueText.Text = $"{(int)WordCountSlider.Value} mots";

        int count = GetSelectedBatchCount();
        bool mask = MaskSecretsCheck.IsChecked == true;

        try
        {
            List<string> values;
            EntropyEstimate estimate;

            if (ModeRandomRadio.IsChecked == true)
            {
                var options = new PasswordOptions(
                    Length: (int)LengthSlider.Value,
                    IncludeUppercase: IncludeUpperCheck.IsChecked == true,
                    IncludeLowercase: IncludeLowerCheck.IsChecked == true,
                    IncludeDigits: IncludeDigitsCheck.IsChecked == true,
                    IncludeSymbols: IncludeSymbolsCheck.IsChecked == true,
                    ExcludeAmbiguous: ExcludeAmbiguousCheck.IsChecked == true,
                    RequireEachSelected: RequireEachCheck.IsChecked == true);

                estimate = _service.EstimatePasswordEntropy(options);
                values = _service.GeneratePasswords(options, count);
            }
            else
            {
                string separator = (SeparatorCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "-";
                var options = new PassphraseOptions(
                    WordCount: (int)WordCountSlider.Value,
                    Separator: separator,
                    CapitalizeWords: CapitalizeWordsCheck.IsChecked == true,
                    AppendNumber: AppendNumberCheck.IsChecked == true,
                    AppendSymbol: AppendSymbolCheck.IsChecked == true);

                estimate = _service.EstimatePassphraseEntropy(options);
                values = _service.GeneratePassphrases(options, count);
            }

            _currentItems = values.Select((val, idx) => new GeneratedSecretItem
            {
                Index = idx + 1,
                ClearValue = val,
                IsMasked = mask
            }).ToList();

            ResultsItemsControl.ItemsSource = _currentItems;
            ResultsHeaderText.Text = _currentItems.Count == 1
                ? "Résultat généré (1)"
                : $"Résultats générés ({_currentItems.Count})";
            CopyAllBtn.IsEnabled = _currentItems.Count > 0;

            RenderEstimate(estimate);
            SetStatus($"{_currentItems.Count} secret(s) généré(s) localement.", "#94A3B8");
        }
        catch (Exception ex)
        {
            _currentItems = new List<GeneratedSecretItem>();
            ResultsItemsControl.ItemsSource = _currentItems;
            ResultsHeaderText.Text = "Résultats générés (0)";
            CopyAllBtn.IsEnabled = false;
            RenderEstimate(new EntropyEstimate(0, "Invalide", "#EF4444", 0, "Sélectionnez au moins un type de caractère", "—"));
            SetStatus(ex.Message, "#F59E0B");
        }
    }

    private void RenderEstimate(EntropyEstimate estimate)
    {
        EntropyHeadlineText.Text = $"Entropie estimée : ~{estimate.Bits:F1} bits";
        EntropyMetaText.Text = $"{estimate.PoolSummary}  •  Estimation hors ligne : {estimate.CrackTimeEstimate}";
        StrengthBadgeText.Text = estimate.StrengthLabel;
        Brush color = BrushFromHex(estimate.ColorHex);
        StrengthBadge.Background = color;
        StrengthProgressBar.Foreground = color;
        StrengthProgressBar.Value = estimate.MeterPercent;
    }

    private int GetSelectedBatchCount()
    {
        if (BatchCountCombo.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), out int parsed))
        {
            return parsed;
        }

        return 5;
    }

    private void OnMaskToggled(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
            return;

        bool mask = MaskSecretsCheck.IsChecked == true;
        foreach (GeneratedSecretItem item in _currentItems)
            item.IsMasked = mask;
    }

    #endregion

    #region Presse-papiers sécurisé

    private void OnCopySingleClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string secret || string.IsNullOrEmpty(secret))
            return;

        CopySecretToClipboard(secret, "Mot de passe copié");
    }

    private void OnCopyAllClick(object sender, RoutedEventArgs e)
    {
        if (_currentItems.Count == 0)
            return;

        string payload = string.Join(Environment.NewLine, _currentItems.Select(i => i.ClearValue));
        CopySecretToClipboard(payload, $"{_currentItems.Count} secret(s) copié(s)");
    }

    private void CopySecretToClipboard(string secret, string prefix)
    {
        try
        {
            Clipboard.SetText(secret);
            _lastCopiedSecret = secret;

            if (AutoClearClipboardCheck.IsChecked == true)
            {
                _clipboardSecondsLeft = ClipboardClearDelaySeconds;
                _clipboardTimer.Start();
                SetStatus($"{prefix} (effacement auto dans {_clipboardSecondsLeft} s).", "#22C55E");
            }
            else
            {
                _clipboardTimer.Stop();
                SetStatus($"{prefix} dans le presse-papiers.", "#22C55E");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Impossible d'accéder au presse-papiers : {ex.Message}", "#EF4444");
        }
    }

    private void OnAutoClearUnchecked(object sender, RoutedEventArgs e)
    {
        _clipboardTimer.Stop();
    }

    private void OnClearClipboardClick(object sender, RoutedEventArgs e)
    {
        _clipboardTimer.Stop();
        _lastCopiedSecret = null;
        try
        {
            Clipboard.Clear();
            SetStatus("Presse-papiers vidé.", "#94A3B8");
        }
        catch (Exception ex)
        {
            SetStatus($"Impossible de vider le presse-papiers : {ex.Message}", "#EF4444");
        }
    }

    private void OnClipboardTimerTick(object? sender, EventArgs e)
    {
        _clipboardSecondsLeft--;
        if (_clipboardSecondsLeft > 0)
        {
            SetStatus($"Secret en presse-papiers (effacement auto dans {_clipboardSecondsLeft} s).", "#22C55E");
            return;
        }

        _clipboardTimer.Stop();
        try
        {
            if (_lastCopiedSecret is not null && Clipboard.ContainsText() && Clipboard.GetText() == _lastCopiedSecret)
            {
                Clipboard.Clear();
                SetStatus("Presse-papiers effacé automatiquement.", "#94A3B8");
            }
        }
        catch
        {
            // Presse-papiers verrouillé par un autre processus
        }
        finally
        {
            _lastCopiedSecret = null;
        }
    }

    #endregion

    private void SetStatus(string text, string colorHex)
    {
        StatusText.Text = text;
        StatusText.Foreground = BrushFromHex(colorHex);
    }

    private static Brush BrushFromHex(string hex) =>
        new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
}