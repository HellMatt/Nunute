using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Nunute.Services;

namespace Nunute;

public partial class MainWindow
{
    private const int WmHotKey = 0x0312;
    private const int OverlayHotKeyId = 0x4E55; // "NU"
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkO = 0x4F;
    private const uint VkN = 0x4E;

    private HwndSource? _overlayHotKeySource;
    private QuickOverlayWindow? _quickOverlayWindow;

    public string ActiveOverlayHotkeyLabel { get; private set; } = "Ctrl + Alt + O";

    private void InitializeOverlayHotkey()
    {
        SourceInitialized += OnOverlayHotkeySourceInitialized;
        Closed += OnOverlayHotkeyClosed;
    }

    private void OnOverlayHotkeySourceInitialized(object? sender, EventArgs e)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        _overlayHotKeySource = HwndSource.FromHwnd(handle);
        _overlayHotKeySource?.AddHook(OverlayHotKeyWndProc);

        bool hasSavedFile = OverlaySettingsService.HasSavedFile();
        OverlaySettings settings = OverlaySettingsService.Load();

        if (!settings.HotkeyEnabled || settings.HotkeyVirtualKey == 0)
        {
            ActiveOverlayHotkeyLabel = string.Empty;
            return;
        }

        if (TryApplyOverlayHotkey(settings.HotkeyModifiers, settings.HotkeyVirtualKey, settings.HotkeyDisplay))
            return;

        // Repli automatique au tout premier lancement si Ctrl + Alt + O est occupé
        if (!hasSavedFile &&
            settings.HotkeyModifiers == (ModControl | ModAlt) &&
            settings.HotkeyVirtualKey == VkO &&
            TryApplyOverlayHotkey(ModControl | ModAlt, VkN, "Ctrl + Alt + N"))
        {
            settings.HotkeyVirtualKey = VkN;
            settings.HotkeyDisplay = "Ctrl + Alt + N";
            OverlaySettingsService.Save(settings, notifyListeners: false);
            return;
        }

        ActiveOverlayHotkeyLabel = string.Empty;
        App.Logs.Info($"[Overlay] Impossible d'enregistrer le raccourci global {settings.HotkeyDisplay}.");
    }

    public bool TryApplyOverlayHotkey(uint modifiers, uint virtualKey, string displayLabel)
    {
        if (_overlayHotKeySource is null || _overlayHotKeySource.Handle == IntPtr.Zero)
            return false;

        UnregisterHotKey(_overlayHotKeySource.Handle, OverlayHotKeyId);

        if (RegisterHotKey(_overlayHotKeySource.Handle, OverlayHotKeyId, modifiers | ModNoRepeat, virtualKey))
        {
            ActiveOverlayHotkeyLabel = displayLabel;
            return true;
        }

        ActiveOverlayHotkeyLabel = string.Empty;
        return false;
    }

    public void DisableOverlayHotkey()
    {
        if (_overlayHotKeySource is not null && _overlayHotKeySource.Handle != IntPtr.Zero)
            UnregisterHotKey(_overlayHotKeySource.Handle, OverlayHotKeyId);

        ActiveOverlayHotkeyLabel = string.Empty;
    }

    private void OnOverlayHotkeyClosed(object? sender, EventArgs e)
    {
        if (_overlayHotKeySource is not null)
        {
            UnregisterHotKey(_overlayHotKeySource.Handle, OverlayHotKeyId);
            _overlayHotKeySource.RemoveHook(OverlayHotKeyWndProc);
            _overlayHotKeySource = null;
        }
    }

    private IntPtr OverlayHotKeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotKey && wParam.ToInt32() == OverlayHotKeyId)
        {
            ToggleQuickOverlay();
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void ToggleQuickOverlay()
    {
        try
        {
            if (_quickOverlayWindow is null || !_quickOverlayWindow.IsLoaded)
            {
                _quickOverlayWindow = new QuickOverlayWindow();
                _quickOverlayWindow.Closed += (_, _) => _quickOverlayWindow = null;
                _quickOverlayWindow.Show();
                _quickOverlayWindow.Activate();
                return;
            }

            if (_quickOverlayWindow.IsVisible)
            {
                _quickOverlayWindow.Hide();
            }
            else
            {
                _quickOverlayWindow.Show();
                _quickOverlayWindow.Activate();
            }
        }
        catch (Exception ex)
        {
            App.Logs.Info($"[ERREUR] Bascule overlay : {ex}");
        }
    }

    private void ShowOrFocusQuickOverlay()
    {
        try
        {
            if (_quickOverlayWindow is null || !_quickOverlayWindow.IsLoaded)
            {
                _quickOverlayWindow = new QuickOverlayWindow();
                _quickOverlayWindow.Closed += (_, _) => _quickOverlayWindow = null;
                _quickOverlayWindow.Show();
            }
            else if (!_quickOverlayWindow.IsVisible)
            {
                _quickOverlayWindow.Show();
            }

            _quickOverlayWindow.Activate();
        }
        catch (Exception ex)
        {
            App.Logs.Info($"[ERREUR] Ouverture overlay : {ex}");
            MessageBox.Show(this, ex.Message, "Nunute — Erreur Overlay", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}