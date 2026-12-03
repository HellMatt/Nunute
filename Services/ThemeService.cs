using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Nunute.Services;

public class ThemeService
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private ResourceDictionary? _currentThemeDict;

    public bool IsDarkMode { get; private set; }

    public ThemeService()
    {
        EventManager.RegisterClassHandler(
            typeof(Window),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window window)
                    ApplyTitleBarTheme(window);
            }));
    }

    public void ToggleTheme() => ApplyTheme(!IsDarkMode);

    public void ApplyTheme(bool isDark)
    {
        IsDarkMode = isDark;

        if (App.Config is not null && App.Config.IsDarkMode != isDark)
        {
            App.Config.IsDarkMode = isDark;
            App.Config.Save();
        }

        ResourceDictionary dict = isDark ? CreateDarkDictionary() : CreateLightDictionary();

        if (Application.Current is not null)
        {
            var merged = Application.Current.Resources.MergedDictionaries;
            if (_currentThemeDict is not null)
                merged.Remove(_currentThemeDict);

            _currentThemeDict = dict;
            merged.Add(dict);

            if (App.Config?.Apps is not null)
            {
                foreach (var app in App.Config.Apps)
                    app.NotifyThemeChanged();
            }

            foreach (Window window in Application.Current.Windows)
                ApplyTitleBarTheme(window);
        }
    }

    public void ApplyTitleBarTheme(Window window)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
                return;

            int useDark = IsDarkMode ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref useDark, sizeof(int));
        }
        catch
        {
            // Ignoré sur versions antérieures de Windows
        }
    }

    private static SolidColorBrush Brush(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private static ResourceDictionary CreateLightDictionary() => new()
    {
        ["WindowBgBrush"] = Brush("#F3F4F6"),
        ["CardBgBrush"] = Brush("#FFFFFF"),
        ["CardBorderBrush"] = Brush("#CBD5E1"),
        ["PrimaryTextBrush"] = Brush("#1E293B"),
        ["SecondaryTextBrush"] = Brush("#64748B"),
        ["ControlBgBrush"] = Brush("#FFFFFF"),
        ["ControlHoverBgBrush"] = Brush("#E2E8F0"),
        ["ControlCheckedBgBrush"] = Brush("#DBEAFE"),
        ["ControlCheckedBorderBrush"] = Brush("#2563EB"),
        ["ControlDisabledTextBrush"] = Brush("#94A3B8"),
        ["InputBgBrush"] = Brush("#FFFFFF"),
        ["InputBorderBrush"] = Brush("#CBD5E1"),
        ["WarningBgBrush"] = Brush("#FEF3C7"),
        ["WarningBorderBrush"] = Brush("#F59E0B"),
        ["WarningTextBrush"] = Brush("#92400E"),
        ["StatusNotInstalledBrush"] = Brush("#64748B"),
        ["StatusUpToDateBrush"] = Brush("#2E7D32"),
        ["StatusUpdateBrush"] = Brush("#EF6C00"),
        ["StatusWorkingBrush"] = Brush("#0288D1"),
		["PrimaryAccentBrush"] = Brush("#2563EB"),
        ["PrimaryAccentHoverBrush"] = Brush("#1D4ED8"),
		["DangerBrush"] = Brush("#DC2626"),
        ["DangerHoverBrush"] = Brush("#B91C1C"),
        ["SelectionBgBrush"] = Brush("#DBEAFE")
    };

    private static ResourceDictionary CreateDarkDictionary() => new()
    {
        ["WindowBgBrush"] = Brush("#0F172A"),
        ["CardBgBrush"] = Brush("#1E293B"),
        ["CardBorderBrush"] = Brush("#334155"),
        ["PrimaryTextBrush"] = Brush("#F1F5F9"),
        ["SecondaryTextBrush"] = Brush("#94A3B8"),
        ["ControlBgBrush"] = Brush("#1E293B"),
        ["ControlHoverBgBrush"] = Brush("#334155"),
        ["ControlCheckedBgBrush"] = Brush("#1E3A8A"),
        ["ControlCheckedBorderBrush"] = Brush("#38BDF8"),
        ["ControlDisabledTextBrush"] = Brush("#64748B"),
        ["InputBgBrush"] = Brush("#0F172A"),
        ["InputBorderBrush"] = Brush("#475569"),
        ["WarningBgBrush"] = Brush("#451A03"),
        ["WarningBorderBrush"] = Brush("#D97706"),
        ["WarningTextBrush"] = Brush("#FDE68A"),
        ["StatusNotInstalledBrush"] = Brush("#94A3B8"),
        ["StatusUpToDateBrush"] = Brush("#4ADE80"),
        ["StatusUpdateBrush"] = Brush("#FB923C"),
        ["StatusWorkingBrush"] = Brush("#38BDF8"),
		["PrimaryAccentBrush"] = Brush("#0284C7"),
        ["PrimaryAccentHoverBrush"] = Brush("#0369A1"),
		["DangerBrush"] = Brush("#DC2626"),
        ["DangerHoverBrush"] = Brush("#B91C1C"),
        ["SelectionBgBrush"] = Brush("#1E3A8A")
    };
}
