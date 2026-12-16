using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Nunute.Services;

namespace Nunute.Controls;

public partial class OverlaySettingsPanel : UserControl
{
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;

    private sealed class ComponentRowViewModel
    {
        public string Key { get; init; } = string.Empty;
        public string PositionLabel { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public SolidColorBrush AccentBrush { get; init; } = Brushes.Gray;
        public bool IsEnabled { get; set; }
        public bool CanMoveUp { get; init; }
        public bool CanMoveDown { get; init; }
    }

    private OverlaySettings _settings = new();
    private bool _isBindingList;
    private bool _isCapturingHotkey;

    public OverlaySettingsPanel()
    {
        InitializeComponent();
        Loaded += (_, _) => ReloadFromDisk();
    }

    public void ReloadFromDisk()
    {
        _settings = OverlaySettingsService.Load();
        RefreshComponentsList();
        RefreshHotkeyDisplay();
    }

    private void RefreshComponentsList()
    {
        _isBindingList = true;
        try
        {
            var metaByKey = OverlaySettingsService.AllComponentMetadata
                .ToDictionary(m => m.Key, StringComparer.OrdinalIgnoreCase);

            var rows = new List<ComponentRowViewModel>();
            for (int i = 0; i < _settings.Components.Count; i++)
            {
                OverlayComponentConfig cfg = _settings.Components[i];
                if (!metaByKey.TryGetValue(cfg.Key, out OverlayComponentMetadata? meta))
                    continue;

                rows.Add(new ComponentRowViewModel
                {
                    Key = meta.Key,
                    PositionLabel = $"#{i + 1}",
                    Title = meta.Title,
                    Description = meta.Description,
                    AccentBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(meta.AccentHex)),
                    IsEnabled = cfg.IsEnabled,
                    CanMoveUp = i > 0,
                    CanMoveDown = i < _settings.Components.Count - 1
                });
            }

            ComponentsListControl.ItemsSource = rows;
        }
        finally
        {
            _isBindingList = false;
        }
    }

    private void OnComponentToggled(object sender, RoutedEventArgs e)
    {
        if (_isBindingList || sender is not CheckBox cb || cb.Tag is not string key)
            return;

        OverlayComponentConfig? target = _settings.Components
            .FirstOrDefault(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (target is null)
            return;

        bool desired = cb.IsChecked == true;
        if (!desired && _settings.Components.Count(c => c.IsEnabled) <= 1)
        {
            // Empêche de masquer tous les composants simultanément
            _isBindingList = true;
            cb.IsChecked = true;
            _isBindingList = false;
            return;
        }

        target.IsEnabled = desired;
        OverlaySettingsService.Save(_settings);
    }

    private void OnMoveUpClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string key)
            return;

        int index = _settings.Components.FindIndex(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (index <= 0)
            return;

        (_settings.Components[index - 1], _settings.Components[index]) =
            (_settings.Components[index], _settings.Components[index - 1]);

        OverlaySettingsService.Save(_settings);
        RefreshComponentsList();
    }

    private void OnMoveDownClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string key)
            return;

        int index = _settings.Components.FindIndex(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index >= _settings.Components.Count - 1)
            return;

        (_settings.Components[index], _settings.Components[index + 1]) =
            (_settings.Components[index + 1], _settings.Components[index]);

        OverlaySettingsService.Save(_settings);
        RefreshComponentsList();
    }

    private void OnResetOrderClick(object sender, RoutedEventArgs e)
    {
        _settings.Components = OverlaySettingsService.CreateDefaultComponents();
        OverlaySettingsService.Save(_settings);
        RefreshComponentsList();
    }

    #region Enregistrement du raccourci clavier

    private void OnStartRecordHotkeyClick(object sender, RoutedEventArgs e)
    {
        HotkeyCaptureBox.Focus();
    }

    private void OnHotkeyBoxGotFocus(object sender, RoutedEventArgs e)
    {
        _isCapturingHotkey = true;
        HotkeyCaptureBox.Text = "Appuyez sur une combinaison...";
        HotkeyCaptureBox.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0284C7"));
        HotkeyStatusText.Text = "Maintenez Ctrl, Alt, Maj ou Win puis appuyez sur une touche (Échap pour annuler).";
        HotkeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
    }

    private void OnHotkeyBoxLostFocus(object sender, RoutedEventArgs e)
    {
        _isCapturingHotkey = false;
        HotkeyCaptureBox.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
        RefreshHotkeyDisplay();
    }

    private void OnHotkeyBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isCapturingHotkey)
            return;

        e.Handled = true;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            _isCapturingHotkey = false;
            Keyboard.ClearFocus();
            RefreshHotkeyDisplay();
            return;
        }

        // Ignore l'appui sur une touche modificatrice seule
        if (key is Key.LeftCtrl or Key.RightCtrl or
            Key.LeftAlt or Key.RightAlt or
            Key.LeftShift or Key.RightShift or
            Key.LWin or Key.RWin)
        {
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None)
        {
            HotkeyStatusText.Text = "Ajoutez au moins un modificateur (Ctrl, Alt, Maj ou Win) avant la touche.";
            HotkeyStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F59E0B"));
            return;
        }

        uint win32Mods = 0;
        var parts = new List<string>();

        if (mods.HasFlag(ModifierKeys.Control))
        {
            win32Mods |= ModControl;
            parts.Add("Ctrl");
        }
        if (mods.HasFlag(ModifierKeys.Alt))
        {
            win32Mods |= ModAlt;
            parts.Add("Alt");
        }
        if (mods.HasFlag(ModifierKeys.Shift))
        {
            win32Mods |= ModShift;
            parts.Add("Maj");
        }
        if (mods.HasFlag(ModifierKeys.Windows))
        {
            win32Mods |= ModWin;
            parts.Add("Win");
        }

        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0)
            return;

        parts.Add(FormatKeyName(key));
        string display = string.Join(" + ", parts);

        ApplyAndSaveHotkey(enabled: true, win32Mods, vk, display);

        _isCapturingHotkey = false;
        Keyboard.ClearFocus();
    }

    private void OnDisableHotkeyClick(object sender, RoutedEventArgs e)
    {
        _isCapturingHotkey = false;
        ApplyAndSaveHotkey(enabled: false, _settings.HotkeyModifiers, _settings.HotkeyVirtualKey, "Désactivé");
    }

    private void OnResetHotkeyClick(object sender, RoutedEventArgs e)
    {
        _isCapturingHotkey = false;
        ApplyAndSaveHotkey(enabled: true, ModControl | ModAlt, 0x4F, "Ctrl + Alt + O");
    }

    private void ApplyAndSaveHotkey(bool enabled, uint mods, uint vk, string display)
    {
        // Recharge pour ne pas écraser une position d'overlay modifiée entre-temps
        OverlaySettings latest = OverlaySettingsService.Load();
        latest.HotkeyEnabled = enabled;
        latest.HotkeyModifiers = mods;
        latest.HotkeyVirtualKey = vk;
        latest.HotkeyDisplay = display;
        OverlaySettingsService.Save(latest, notifyListeners: false);
        _settings = latest;

        if (Application.Current.MainWindow is MainWindow mainWin)
        {
            if (!enabled)
            {
                mainWin.DisableOverlayHotkey();
                HotkeyCaptureBox.Text = "Désactivé";
                HotkeyStatusText.Text = "Raccourci clavier global désactivé.";
                HotkeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
                return;
            }

            bool registered = mainWin.TryApplyOverlayHotkey(mods, vk, display);
            HotkeyCaptureBox.Text = display;

            if (registered)
            {
                HotkeyStatusText.Text = $"Raccourci actif : {display}";
                HotkeyStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#22C55E"));
            }
            else
            {
                HotkeyStatusText.Text = $"Impossible d'enregistrer « {display} » (déjà utilisé par une autre application).";
                HotkeyStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EF4444"));
            }
        }
    }

    private void RefreshHotkeyDisplay()
    {
        if (!_settings.HotkeyEnabled || _settings.HotkeyVirtualKey == 0)
        {
            HotkeyCaptureBox.Text = "Désactivé";
            HotkeyStatusText.Text = "Raccourci clavier global désactivé.";
            HotkeyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            return;
        }

        HotkeyCaptureBox.Text = _settings.HotkeyDisplay;

        if (Application.Current.MainWindow is MainWindow mainWin &&
            !string.IsNullOrEmpty(mainWin.ActiveOverlayHotkeyLabel))
        {
            HotkeyStatusText.Text = $"Raccourci actif : {mainWin.ActiveOverlayHotkeyLabel}";
            HotkeyStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#22C55E"));
        }
        else
        {
            HotkeyStatusText.Text = $"Raccourci configuré ({_settings.HotkeyDisplay}) non actif (conflit système).";
            HotkeyStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F59E0B"));
        }
    }

    private static string FormatKeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => $"PavNum {key - Key.NumPad0}",
        Key.OemPlus => "+",
        Key.OemMinus => "-",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.Space => "Espace",
        _ => key.ToString()
    };

    #endregion
}