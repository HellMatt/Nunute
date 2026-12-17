using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Nunute.Controls;

public partial class HardwareTestPanel : UserControl
{
    private sealed record ScreenPatternDef(
        int Index,
        string Title,
        string Description,
        Brush PreviewBrush,
        Func<Brush> CreateFullscreenBrush);

    private sealed record KeyDef(
        string Label,
        Key? KeyCode,
        int Row,
        int Col,
        int ColSpan,
        int RowSpan = 1,
        string? SecondaryLabel = null);

    private sealed class MouseButtonStats
    {
        public string Label { get; init; } = string.Empty;
        public Border Card { get; init; } = null!;
        public TextBlock CountText { get; init; } = null!;
        public TextBlock DeltaText { get; init; } = null!;
        public TextBlock BounceText { get; init; } = null!;

        public int ClickCount;
        public int BounceCount;
        public long LastDownTicks;
        public double? LastDeltaMs;
        public double? MinDeltaMs;
    }

    private const int MaxMouseLogLines = 80;

    private readonly List<ScreenPatternDef> _patterns;
    private readonly Dictionary<Key, List<Border>> _keyVisuals = new();
    private readonly HashSet<Key> _testedKeys = new();
    private readonly HashSet<Key> _activeKeys = new();
    private readonly List<string> _mouseLogLines = new();
    private readonly Dictionary<MouseButton, MouseButtonStats> _mouseStats = new();

    private Window? _hostWindow;
    private Window? _fullscreenWindow;
    private bool _isInitialized;
    private int _maxSimultaneousKeys;
    private double _bounceThresholdMs = 80;
    private int _wheelUpCount;
    private int _wheelDownCount;
    private Point? _lastCursorPos;
    private double _totalCursorDistance;

    public HardwareTestPanel()
    {
        InitializeComponent();

        _patterns = BuildScreenPatterns();
        PatternsItemsControl.ItemsSource = _patterns;

        InitializeMouseStats();
        BuildKeyboardLayout(isAzerty: true);

        _isInitialized = true;
    }

    #region Cycle de vie & interception clavier limitée au panneau actif

    private void OnPanelIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
            AttachHostKeyboardHandlers();
        else
            DetachHostKeyboardHandlers();
    }

    private void OnPanelUnloaded(object sender, RoutedEventArgs e)
    {
        DetachHostKeyboardHandlers();
        CloseFullscreenWindowIfOpen();
    }

    private void AttachHostKeyboardHandlers()
    {
        if (_hostWindow is not null)
            return;

        Window? parent = Window.GetWindow(this);
        if (parent is null)
            return;

        _hostWindow = parent;
        _hostWindow.PreviewKeyDown += OnHostPreviewKeyDown;
        _hostWindow.PreviewKeyUp += OnHostPreviewKeyUp;
    }

    private void DetachHostKeyboardHandlers()
    {
        if (_hostWindow is null)
            return;

        _hostWindow.PreviewKeyDown -= OnHostPreviewKeyDown;
        _hostWindow.PreviewKeyUp -= OnHostPreviewKeyUp;
        _hostWindow = null;
        _activeKeys.Clear();
    }

    private void OnTestModeChanged(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
            return;

        bool screen = ModeScreenRadio.IsChecked == true;
        bool keyboard = ModeKeyboardRadio.IsChecked == true;
        bool mouse = ModeMouseRadio.IsChecked == true;

        ScreenTestSection.Visibility = screen ? Visibility.Visible : Visibility.Collapsed;
        KeyboardTestSection.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
        MouseTestSection.Visibility = mouse ? Visibility.Visible : Visibility.Collapsed;

        _activeKeys.Clear();
        RefreshAllKeyVisuals();

        StatusText.Text = screen
            ? "Mode Écran : sélectionnez une mire ou lancez la séquence plein écran."
            : keyboard
                ? "Mode Clavier : appuyez sur vos touches pour les vérifier en direct."
                : "Mode Souris : testez tous les boutons et la molette dans la zone dédiée.";
    }

    #endregion

    #region 1. Mires écran plein écran

    private static List<ScreenPatternDef> BuildScreenPatterns()
    {
        static Brush Solid(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        static Brush GrayGradient()
        {
            var b = new LinearGradientBrush(Colors.Black, Colors.White, new Point(0, 0), new Point(1, 0));
            b.Freeze();
            return b;
        }

        static Brush Checkerboard(double cellSize)
        {
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, cellSize * 2, cellSize * 2))));
            var dark = new GeometryGroup();
            dark.Children.Add(new RectangleGeometry(new Rect(0, 0, cellSize, cellSize)));
            dark.Children.Add(new RectangleGeometry(new Rect(cellSize, cellSize, cellSize, cellSize)));
            group.Children.Add(new GeometryDrawing(Brushes.Black, null, dark));

            var brush = new DrawingBrush(group)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, cellSize * 2, cellSize * 2),
                ViewportUnits = BrushMappingMode.Absolute
            };
            brush.Freeze();
            return brush;
        }

        static Brush AlignmentGrid(double step)
        {
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(Solid("#0A0A0A"), null, new RectangleGeometry(new Rect(0, 0, step, step))));
            var pen = new Pen(Solid("#475569"), 1);
            pen.Freeze();
            group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, 0), new Point(step, 0))));
            group.Children.Add(new GeometryDrawing(null, pen, new LineGeometry(new Point(0, 0), new Point(0, step))));

            var brush = new DrawingBrush(group)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, step, step),
                ViewportUnits = BrushMappingMode.Absolute
            };
            brush.Freeze();
            return brush;
        }

        return
        [
            new(0, "Noir pur", "Fuites de rétroéclairage et pixels bloqués allumés", Solid("#000000"), () => Solid("#000000")),
            new(1, "Blanc pur", "Pixels morts noirs et uniformité de luminosité", Solid("#FFFFFF"), () => Solid("#FFFFFF")),
            new(2, "Rouge pur", "Contrôle des sous-pixels rouges", Solid("#FF0000"), () => Solid("#FF0000")),
            new(3, "Vert pur", "Contrôle des sous-pixels verts", Solid("#00FF00"), () => Solid("#00FF00")),
            new(4, "Bleu pur", "Contrôle des sous-pixels bleus", Solid("#0000FF"), () => Solid("#0000FF")),
            new(5, "Cyan", "Sous-pixels vert + bleu", Solid("#00FFFF"), () => Solid("#00FFFF")),
            new(6, "Magenta", "Sous-pixels rouge + bleu", Solid("#FF00FF"), () => Solid("#FF00FF")),
            new(7, "Jaune", "Sous-pixels rouge + vert", Solid("#FFFF00"), () => Solid("#FFFF00")),
            new(8, "Gris 50 %", "Uniformité et tâches d'écran", Solid("#808080"), () => Solid("#808080")),
            new(9, "Dégradé gris", "Détection du banding (transitions 8/10 bits)", GrayGradient(), GrayGradient),
            new(10, "Damier fin", "Netteté et scintillement (pixel walk)", Checkerboard(8), () => Checkerboard(12)),
            new(11, "Grille", "Géométrie, alignement et bords d'affichage", AlignmentGrid(16), () => AlignmentGrid(48))
        ];
    }

    private void OnPatternTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is int index)
            OpenFullscreenPattern(index);
    }

    private void OnLaunchAllPatternsClick(object sender, RoutedEventArgs e) =>
        OpenFullscreenPattern(0);

    private void OpenFullscreenPattern(int startIndex)
    {
        CloseFullscreenWindowIfOpen();

        int currentIndex = Math.Clamp(startIndex, 0, _patterns.Count - 1);
        bool showHud = true;
        bool autoAdvance = AutoSlideCheck.IsChecked == true;

        var parent = Window.GetWindow(this);
        var win = new Window
        {
            Title = "Test écran Nunute",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false,
            Topmost = true,
            Cursor = Cursors.Hand,
            Left = parent is not null ? parent.Left + 24 : 0,
            Top = parent is not null ? parent.Top + 24 : 0,
            Width = 600,
            Height = 400
        };

        var rootGrid = new Grid { SnapsToDevicePixels = true, UseLayoutRounding = true };
        var surface = new Border();

        var hudText = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center
        };

        var hudBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(185, 15, 23, 42)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(140, 148, 163, 184)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 10, 16, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 28),
            Child = hudText,
            IsHitTestVisible = false
        };

        rootGrid.Children.Add(surface);
        rootGrid.Children.Add(hudBorder);
        win.Content = rootGrid;

        var autoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        void RenderCurrent()
        {
            ScreenPatternDef def = _patterns[currentIndex];
            surface.Background = def.CreateFullscreenBrush();
            string autoLabel = autoAdvance ? "Auto : ON" : "Auto : OFF";
            hudText.Text =
                $"{currentIndex + 1}/{_patterns.Count} — {def.Title} ({def.Description})\n" +
                $"Clic gauche / → / Espace : suivante  •  Clic droit / ← : précédente  •  H : masquer aide  •  A : {autoLabel}  •  Échap : quitter";
            hudBorder.Visibility = showHud ? Visibility.Visible : Visibility.Collapsed;
        }

        void NextPattern()
        {
            currentIndex = (currentIndex + 1) % _patterns.Count;
            RenderCurrent();
        }

        void PrevPattern()
        {
            currentIndex = (currentIndex - 1 + _patterns.Count) % _patterns.Count;
            RenderCurrent();
        }

        autoTimer.Tick += (_, _) => NextPattern();

        win.MouseLeftButtonDown += (_, _) => NextPattern();
        win.MouseRightButtonDown += (_, e) =>
        {
            e.Handled = true;
            PrevPattern();
        };

        win.PreviewKeyDown += (_, e) =>
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            switch (key)
            {
                case Key.Escape:
                    e.Handled = true;
                    win.Close();
                    break;
                case Key.Right:
                case Key.Space:
                case Key.Return:
                    e.Handled = true;
                    NextPattern();
                    break;
                case Key.Left:
                case Key.Back:
                    e.Handled = true;
                    PrevPattern();
                    break;
                case Key.H:
                    e.Handled = true;
                    showHud = !showHud;
                    RenderCurrent();
                    break;
                case Key.A:
                    e.Handled = true;
                    autoAdvance = !autoAdvance;
                    if (autoAdvance) autoTimer.Start(); else autoTimer.Stop();
                    RenderCurrent();
                    break;
            }
        };

        win.Closed += (_, _) =>
        {
            autoTimer.Stop();
            _fullscreenWindow = null;
        };

        _fullscreenWindow = win;
        RenderCurrent();
        win.Show();
        win.WindowState = WindowState.Maximized;
        win.Activate();

        if (autoAdvance)
            autoTimer.Start();

        StatusText.Text = $"Mire plein écran ouverte ({_patterns[currentIndex].Title}). Appuyez sur Échap pour quitter.";
    }

    private void CloseFullscreenWindowIfOpen()
    {
        if (_fullscreenWindow is not null)
        {
            _fullscreenWindow.Close();
            _fullscreenWindow = null;
        }
    }

    #endregion

    #region 2. Testeur de clavier virtuel (AZERTY / QWERTY)

    private void OnKeyboardLayoutChanged(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
            return;

        BuildKeyboardLayout(isAzerty: LayoutAzertyRadio.IsChecked == true);
    }

    private void OnResetKeyboardClick(object sender, RoutedEventArgs e)
    {
        _testedKeys.Clear();
        _activeKeys.Clear();
        _maxSimultaneousKeys = 0;
        RefreshAllKeyVisuals();
        UpdateKeyboardStats();
        LastKeyInfoText.Text = "Compteurs réinitialisés. Appuyez sur vos touches pour recommencer.";
    }

    private void BuildKeyboardLayout(bool isAzerty)
    {
        KeyboardGrid.Children.Clear();
        KeyboardGrid.RowDefinitions.Clear();
        KeyboardGrid.ColumnDefinitions.Clear();
        _keyVisuals.Clear();

        // Grille 6 lignes x 90 quarts d'unité : Main (60) + gap (1) + Nav (12) + gap (1) + Pavé num (16)
        for (int r = 0; r < 6; r++)
            KeyboardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        for (int c = 0; c < 90; c++)
            KeyboardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        List<KeyDef> defs = isAzerty ? BuildAzertyKeys() : BuildQwertyKeys();
        AddNavigationAndNumpadKeys(defs);

        foreach (KeyDef def in defs)
        {
            var labelStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (!string.IsNullOrEmpty(def.SecondaryLabel))
            {
                labelStack.Children.Add(new TextBlock
                {
                    Text = def.SecondaryLabel,
                    FontSize = 9.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Opacity = 0.75
                });
            }

            labelStack.Children.Add(new TextBlock
            {
                Text = def.Label,
                FontSize = def.Label.Length > 4 ? 10 : 12,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center
            });

            var keyBorder = new Border
            {
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                Child = labelStack
            };

            Grid.SetRow(keyBorder, def.Row);
            Grid.SetColumn(keyBorder, def.Col);
            Grid.SetColumnSpan(keyBorder, def.ColSpan);
            Grid.SetRowSpan(keyBorder, def.RowSpan);

            KeyboardGrid.Children.Add(keyBorder);

            if (def.KeyCode.HasValue)
            {
                Key k = def.KeyCode.Value;
                if (!_keyVisuals.TryGetValue(k, out List<Border>? list))
                {
                    list = new List<Border>();
                    _keyVisuals[k] = list;
                }
                list.Add(keyBorder);
                ApplyKeyVisual(keyBorder, k);
            }
        }

        UpdateKeyboardStats();
    }

    private static List<KeyDef> BuildAzertyKeys() =>
    [
        // Ligne 0 : Fonctions
        new("Échap", Key.Escape, 0, 0, 4),
        new("F1", Key.F1, 0, 8, 4), new("F2", Key.F2, 0, 12, 4), new("F3", Key.F3, 0, 16, 4), new("F4", Key.F4, 0, 20, 4),
        new("F5", Key.F5, 0, 26, 4), new("F6", Key.F6, 0, 30, 4), new("F7", Key.F7, 0, 34, 4), new("F8", Key.F8, 0, 38, 4),
        new("F9", Key.F9, 0, 44, 4), new("F10", Key.F10, 0, 48, 4), new("F11", Key.F11, 0, 52, 4), new("F12", Key.F12, 0, 56, 4),

        // Ligne 1 : Chiffres
        new("²", Key.Oem7, 1, 0, 4),
        new("&", Key.D1, 1, 4, 4, SecondaryLabel: "1"),
        new("é", Key.D2, 1, 8, 4, SecondaryLabel: "2"),
        new("\"", Key.D3, 1, 12, 4, SecondaryLabel: "3"),
        new("'", Key.D4, 1, 16, 4, SecondaryLabel: "4"),
        new("(", Key.D5, 1, 20, 4, SecondaryLabel: "5"),
        new("-", Key.D6, 1, 24, 4, SecondaryLabel: "6"),
        new("è", Key.D7, 1, 28, 4, SecondaryLabel: "7"),
        new("_", Key.D8, 1, 32, 4, SecondaryLabel: "8"),
        new("ç", Key.D9, 1, 36, 4, SecondaryLabel: "9"),
        new("à", Key.D0, 1, 40, 4, SecondaryLabel: "0"),
        new(")", Key.Oem4, 1, 44, 4, SecondaryLabel: "°"),
        new("=", Key.OemPlus, 1, 48, 4, SecondaryLabel: "+"),
        new("⌫", Key.Back, 1, 52, 8),

        // Ligne 2 : AZERTY
        new("Tab", Key.Tab, 2, 0, 6),
        new("A", Key.A, 2, 6, 4), new("Z", Key.Z, 2, 10, 4), new("E", Key.E, 2, 14, 4), new("R", Key.R, 2, 18, 4),
        new("T", Key.T, 2, 22, 4), new("Y", Key.Y, 2, 26, 4), new("U", Key.U, 2, 30, 4), new("I", Key.I, 2, 34, 4),
        new("O", Key.O, 2, 38, 4), new("P", Key.P, 2, 42, 4),
        new("^", Key.Oem6, 2, 46, 4, SecondaryLabel: "¨"),
        new("$", Key.Oem1, 2, 50, 4, SecondaryLabel: "£"),
        new("Entrée", Key.Return, 2, 54, 6, RowSpan: 2),

        // Ligne 3 : QSDFG
        new("Verr M", Key.CapsLock, 3, 0, 6),
        new("Q", Key.Q, 3, 6, 4), new("S", Key.S, 3, 10, 4), new("D", Key.D, 3, 14, 4), new("F", Key.F, 3, 18, 4),
        new("G", Key.G, 3, 22, 4), new("H", Key.H, 3, 26, 4), new("J", Key.J, 3, 30, 4), new("K", Key.K, 3, 34, 4),
        new("L", Key.L, 3, 38, 4), new("M", Key.M, 3, 42, 4),
        new("ù", Key.Oem3, 3, 46, 4, SecondaryLabel: "%"),
        new("*", Key.Oem5, 3, 50, 4, SecondaryLabel: "µ"),

        // Ligne 4 : WXCVB
        new("Maj G", Key.LeftShift, 4, 0, 5),
        new("<", Key.Oem102, 4, 5, 4, SecondaryLabel: ">"),
        new("W", Key.W, 4, 9, 4), new("X", Key.X, 4, 13, 4), new("C", Key.C, 4, 17, 4),
        new("V", Key.V, 4, 21, 4), new("B", Key.B, 4, 25, 4), new("N", Key.N, 4, 29, 4),
        new(",", Key.OemComma, 4, 33, 4, SecondaryLabel: "?"),
        new(";", Key.OemPeriod, 4, 37, 4, SecondaryLabel: "."),
        new(":", Key.Oem2, 4, 41, 4, SecondaryLabel: "/"),
        new("!", Key.Oem8, 4, 45, 4, SecondaryLabel: "§"),
        new("Maj D", Key.RightShift, 4, 49, 11),

        // Ligne 5 : Modificateurs
        new("Ctrl", Key.LeftCtrl, 5, 0, 5),
        new("Win", Key.LWin, 5, 5, 5),
        new("Alt", Key.LeftAlt, 5, 10, 5),
        new("Espace", Key.Space, 5, 15, 25),
        new("AltGr", Key.RightAlt, 5, 40, 5),
        new("Win", Key.RWin, 5, 45, 5),
        new("Menu", Key.Apps, 5, 50, 5),
        new("Ctrl", Key.RightCtrl, 5, 55, 5)
    ];

    private static List<KeyDef> BuildQwertyKeys() =>
    [
        // Ligne 0
        new("Esc", Key.Escape, 0, 0, 4),
        new("F1", Key.F1, 0, 8, 4), new("F2", Key.F2, 0, 12, 4), new("F3", Key.F3, 0, 16, 4), new("F4", Key.F4, 0, 20, 4),
        new("F5", Key.F5, 0, 26, 4), new("F6", Key.F6, 0, 30, 4), new("F7", Key.F7, 0, 34, 4), new("F8", Key.F8, 0, 38, 4),
        new("F9", Key.F9, 0, 44, 4), new("F10", Key.F10, 0, 48, 4), new("F11", Key.F11, 0, 52, 4), new("F12", Key.F12, 0, 56, 4),

        // Ligne 1
        new("`", Key.Oem3, 1, 0, 4, SecondaryLabel: "~"),
        new("1", Key.D1, 1, 4, 4), new("2", Key.D2, 1, 8, 4), new("3", Key.D3, 1, 12, 4), new("4", Key.D4, 1, 16, 4),
        new("5", Key.D5, 1, 20, 4), new("6", Key.D6, 1, 24, 4), new("7", Key.D7, 1, 28, 4), new("8", Key.D8, 1, 32, 4),
        new("9", Key.D9, 1, 36, 4), new("0", Key.D0, 1, 40, 4),
        new("-", Key.OemMinus, 1, 44, 4),
        new("=", Key.OemPlus, 1, 48, 4),
        new("⌫", Key.Back, 1, 52, 8),

        // Ligne 2
        new("Tab", Key.Tab, 2, 0, 6),
        new("Q", Key.Q, 2, 6, 4), new("W", Key.W, 2, 10, 4), new("E", Key.E, 2, 14, 4), new("R", Key.R, 2, 18, 4),
        new("T", Key.T, 2, 22, 4), new("Y", Key.Y, 2, 26, 4), new("U", Key.U, 2, 30, 4), new("I", Key.I, 2, 34, 4),
        new("O", Key.O, 2, 38, 4), new("P", Key.P, 2, 42, 4),
        new("[", Key.Oem4, 2, 46, 4),
        new("]", Key.Oem6, 2, 50, 4),
        new("\\", Key.Oem5, 2, 54, 6),

        // Ligne 3
        new("Caps", Key.CapsLock, 3, 0, 7),
        new("A", Key.A, 3, 7, 4), new("S", Key.S, 3, 11, 4), new("D", Key.D, 3, 15, 4), new("F", Key.F, 3, 19, 4),
        new("G", Key.G, 3, 23, 4), new("H", Key.H, 3, 27, 4), new("J", Key.J, 3, 31, 4), new("K", Key.K, 3, 35, 4),
        new("L", Key.L, 3, 39, 4),
        new(";", Key.Oem1, 3, 43, 4),
        new("'", Key.Oem7, 3, 47, 4),
        new("Enter", Key.Return, 3, 51, 9),

        // Ligne 4
        new("LShift", Key.LeftShift, 4, 0, 9),
        new("Z", Key.Z, 4, 9, 4), new("X", Key.X, 4, 13, 4), new("C", Key.C, 4, 17, 4), new("V", Key.V, 4, 21, 4),
        new("B", Key.B, 4, 25, 4), new("N", Key.N, 4, 29, 4), new("M", Key.M, 4, 33, 4),
        new(",", Key.OemComma, 4, 37, 4),
        new(".", Key.OemPeriod, 4, 41, 4),
        new("/", Key.Oem2, 4, 45, 4),
        new("RShift", Key.RightShift, 4, 49, 11),

        // Ligne 5
        new("Ctrl", Key.LeftCtrl, 5, 0, 5),
        new("Win", Key.LWin, 5, 5, 5),
        new("Alt", Key.LeftAlt, 5, 10, 5),
        new("Space", Key.Space, 5, 15, 25),
        new("RAlt", Key.RightAlt, 5, 40, 5),
        new("Win", Key.RWin, 5, 45, 5),
        new("Menu", Key.Apps, 5, 50, 5),
        new("Ctrl", Key.RightCtrl, 5, 55, 5)
    ];

    private static void AddNavigationAndNumpadKeys(List<KeyDef> defs)
    {
        // Bloc Navigation (colonnes 61..72)
        defs.AddRange(
        [
            new("Impr", Key.Snapshot, 0, 61, 4),
            new("Arrêt", Key.Scroll, 0, 65, 4),
            new("Pause", Key.Pause, 0, 69, 4),

            new("Ins", Key.Insert, 1, 61, 4),
            new("Déb", Key.Home, 1, 65, 4),
            new("Pg▲", Key.PageUp, 1, 69, 4),

            new("Sup", Key.Delete, 2, 61, 4),
            new("Fin", Key.End, 2, 65, 4),
            new("Pg▼", Key.PageDown, 2, 69, 4),

            new("▲", Key.Up, 4, 65, 4),
            new("◄", Key.Left, 5, 61, 4),
            new("▼", Key.Down, 5, 65, 4),
            new("►", Key.Right, 5, 69, 4)
        ]);

        // Pavé numérique (colonnes 74..89)
        defs.AddRange(
        [
            new("VerrN", Key.NumLock, 1, 74, 4),
            new("/", Key.Divide, 1, 78, 4),
            new("*", Key.Multiply, 1, 82, 4),
            new("-", Key.Subtract, 1, 86, 4),

            new("7", Key.NumPad7, 2, 74, 4),
            new("8", Key.NumPad8, 2, 78, 4),
            new("9", Key.NumPad9, 2, 82, 4),
            new("+", Key.Add, 2, 86, 4, RowSpan: 2),

            new("4", Key.NumPad4, 3, 74, 4),
            new("5", Key.NumPad5, 3, 78, 4),
            new("6", Key.NumPad6, 3, 82, 4),

            new("1", Key.NumPad1, 4, 74, 4),
            new("2", Key.NumPad2, 4, 78, 4),
            new("3", Key.NumPad3, 4, 82, 4),
            new("Entr.", Key.Return, 4, 86, 4, RowSpan: 2),

            new("0", Key.NumPad0, 5, 74, 8),
            new(".", Key.Decimal, 5, 82, 4)
        ]);
    }

    private void OnHostPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsVisible || ModeKeyboardRadio.IsChecked != true || _fullscreenWindow is not null)
            return;

        Key key = ResolveEffectiveKey(e);
        if (key == Key.None)
            return;

        e.Handled = true;
        _testedKeys.Add(key);
        _activeKeys.Add(key);

        if (_activeKeys.Count > _maxSimultaneousKeys)
            _maxSimultaneousKeys = _activeKeys.Count;

        UpdateKeyVisualsFor(key);
        UpdateKeyboardStats();

        int vk = KeyInterop.VirtualKeyFromKey(key);
        LastKeyInfoText.Text = $"Dernière touche : {key}  (VK 0x{vk:X2})  •  Maintenues : {_activeKeys.Count}";
    }

    private void OnHostPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!IsVisible || ModeKeyboardRadio.IsChecked != true || _fullscreenWindow is not null)
            return;

        Key key = ResolveEffectiveKey(e);
        if (key == Key.None)
            return;

        e.Handled = true;
        _testedKeys.Add(key); // Attrape Impr Écran souvent émis uniquement au relâchement
        _activeKeys.Remove(key);

        UpdateKeyVisualsFor(key);
        UpdateKeyboardStats();
    }

    private static Key ResolveEffectiveKey(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.DeadCharProcessed => e.DeadCharProcessedKey,
        _ => e.Key
    };

    private void UpdateKeyVisualsFor(Key key)
    {
        if (!_keyVisuals.TryGetValue(key, out List<Border>? borders))
            return;

        foreach (Border b in borders)
            ApplyKeyVisual(b, key);
    }

    private void RefreshAllKeyVisuals()
    {
        foreach (var (key, borders) in _keyVisuals)
        {
            foreach (Border b in borders)
                ApplyKeyVisual(b, key);
        }
    }

    private void ApplyKeyVisual(Border border, Key key)
    {
        if (_activeKeys.Contains(key))
        {
            border.Background = BrushFromHex("#0284C7");
            border.BorderBrush = BrushFromHex("#38BDF8");
            SetKeyTextColor(border, Brushes.White);
        }
        else if (_testedKeys.Contains(key))
        {
            border.Background = BrushFromHex("#15803D");
            border.BorderBrush = BrushFromHex("#22C55E");
            SetKeyTextColor(border, Brushes.White);
        }
        else
        {
            border.SetResourceReference(Border.BackgroundProperty, "ControlBgBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            if (border.Child is Panel p)
            {
                foreach (TextBlock tb in p.Children.OfType<TextBlock>())
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            }
        }
    }

    private static void SetKeyTextColor(Border border, Brush brush)
    {
        if (border.Child is not Panel p)
            return;

        foreach (TextBlock tb in p.Children.OfType<TextBlock>())
            tb.Foreground = brush;
    }

    private void UpdateKeyboardStats()
    {
        int totalTracked = _keyVisuals.Count;
        int testedCount = _keyVisuals.Keys.Count(k => _testedKeys.Contains(k));
        KeyboardStatsText.Text =
            $"Testées : {testedCount} / {totalTracked}  •  Maintenues : {_activeKeys.Count}  •  Max simultanées (rollover) : {_maxSimultaneousKeys}";
    }

    #endregion

    #region 3. Testeur de souris & détecteur de double-clic parasite

    private void InitializeMouseStats()
    {
        _mouseStats[MouseButton.Left] = new MouseButtonStats
        {
            Label = "Gauche",
            Card = CardMouseLeft,
            CountText = CountMouseLeftText,
            DeltaText = DeltaMouseLeftText,
            BounceText = BounceMouseLeftText
        };
        _mouseStats[MouseButton.Middle] = new MouseButtonStats
        {
            Label = "Molette",
            Card = CardMouseMiddle,
            CountText = CountMouseMiddleText,
            DeltaText = DeltaMouseMiddleText,
            BounceText = BounceMouseMiddleText
        };
        _mouseStats[MouseButton.Right] = new MouseButtonStats
        {
            Label = "Droit",
            Card = CardMouseRight,
            CountText = CountMouseRightText,
            DeltaText = DeltaMouseRightText,
            BounceText = BounceMouseRightText
        };
        _mouseStats[MouseButton.XButton1] = new MouseButtonStats
        {
            Label = "X1 (Préc.)",
            Card = CardMouseX1,
            CountText = CountMouseX1Text,
            DeltaText = DeltaMouseX1Text,
            BounceText = BounceMouseX1Text
        };
        _mouseStats[MouseButton.XButton2] = new MouseButtonStats
        {
            Label = "X2 (Suiv.)",
            Card = CardMouseX2,
            CountText = CountMouseX2Text,
            DeltaText = DeltaMouseX2Text,
            BounceText = BounceMouseX2Text
        };
    }

    private void OnBounceThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_isInitialized)
            return;

        _bounceThresholdMs = BounceThresholdSlider.Value;
        BounceThresholdText.Text = $"{_bounceThresholdMs:F0} ms";
    }

    private void OnMousePadDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_mouseStats.TryGetValue(e.ChangedButton, out MouseButtonStats? stat))
            return;

        long nowTicks = Stopwatch.GetTimestamp();
        bool isBounce = false;
        double? deltaMs = null;

        if (stat.LastDownTicks > 0)
        {
            deltaMs = (nowTicks - stat.LastDownTicks) * 1000.0 / Stopwatch.Frequency;
            stat.LastDeltaMs = deltaMs;
            if (!stat.MinDeltaMs.HasValue || deltaMs < stat.MinDeltaMs)
                stat.MinDeltaMs = deltaMs;

            if (deltaMs < _bounceThresholdMs)
            {
                stat.BounceCount++;
                isBounce = true;
            }
        }

        stat.LastDownTicks = nowTicks;
        stat.ClickCount++;

        stat.Card.BorderBrush = BrushFromHex(isBounce ? "#EF4444" : "#0284C7");
        stat.Card.BorderThickness = new Thickness(2);
        UpdateMouseStatCard(stat);

        string deltaLabel = deltaMs.HasValue ? FormatDelta(deltaMs.Value) : "premier clic";
        string entry = isBounce
            ? $"[{DateTime.Now:HH:mm:ss.fff}] {stat.Label} : Δ {deltaLabel}  ⚠ REBOND (< {_bounceThresholdMs:F0} ms)"
            : $"[{DateTime.Now:HH:mm:ss.fff}] {stat.Label} : Δ {deltaLabel}";

        AppendMouseLog(entry);
        StatusText.Text = isBounce
            ? $"Double-clic parasite détecté sur {stat.Label} (Δ = {deltaLabel}) !"
            : $"Clic {stat.Label} enregistré (Δ = {deltaLabel}).";
    }

    private void OnMousePadUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_mouseStats.TryGetValue(e.ChangedButton, out MouseButtonStats? stat))
            return;

        stat.Card.BorderThickness = new Thickness(1);
        if (stat.BounceCount > 0)
            stat.Card.BorderBrush = BrushFromHex("#EF4444");
        else
            stat.Card.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
    }

    private void OnMousePadWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;
        if (e.Delta > 0)
            _wheelUpCount++;
        else if (e.Delta < 0)
            _wheelDownCount++;

        WheelStatsText.Text = $"▲ {_wheelUpCount}  •  ▼ {_wheelDownCount}";
    }

    private void OnMousePadMove(object sender, MouseEventArgs e)
    {
        Point pos = e.GetPosition(MouseTestPad);
        CursorPosText.Text = $"X : {pos.X:F0}  •  Y : {pos.Y:F0}";

        if (_lastCursorPos.HasValue)
        {
            double dx = pos.X - _lastCursorPos.Value.X;
            double dy = pos.Y - _lastCursorPos.Value.Y;
            _totalCursorDistance += Math.Sqrt(dx * dx + dy * dy);
            MouseDistanceText.Text = $"Trajet : {_totalCursorDistance:F0} px";
        }
        _lastCursorPos = pos;

        Canvas.SetLeft(CursorDot, pos.X - CursorDot.Width / 2);
        Canvas.SetTop(CursorDot, pos.Y - CursorDot.Height / 2);
        CursorDot.Visibility = Visibility.Visible;
    }

    private void OnMousePadLeave(object sender, MouseEventArgs e)
    {
        CursorDot.Visibility = Visibility.Collapsed;
        _lastCursorPos = null;

        foreach (MouseButtonStats stat in _mouseStats.Values)
        {
            stat.Card.BorderThickness = new Thickness(1);
            if (stat.BounceCount > 0)
                stat.Card.BorderBrush = BrushFromHex("#EF4444");
            else
                stat.Card.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
        }
    }

    private void OnResetMouseClick(object sender, RoutedEventArgs e)
    {
        foreach (MouseButtonStats stat in _mouseStats.Values)
        {
            stat.ClickCount = 0;
            stat.BounceCount = 0;
            stat.LastDownTicks = 0;
            stat.LastDeltaMs = null;
            stat.MinDeltaMs = null;
            stat.Card.BorderThickness = new Thickness(1);
            stat.Card.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            UpdateMouseStatCard(stat);
        }

        _wheelUpCount = 0;
        _wheelDownCount = 0;
        _totalCursorDistance = 0;
        _lastCursorPos = null;
        WheelStatsText.Text = "▲ 0  •  ▼ 0";
        CursorPosText.Text = "X : —  •  Y : —";
        MouseDistanceText.Text = "Trajet : 0 px";

        _mouseLogLines.Clear();
        MouseLogBox.Clear();
        StatusText.Text = "Compteurs souris réinitialisés.";
    }

    private static void UpdateMouseStatCard(MouseButtonStats stat)
    {
        stat.CountText.Text = stat.ClickCount == 1 ? "1 clic" : $"{stat.ClickCount} clics";
        string minStr = stat.MinDeltaMs.HasValue ? FormatDelta(stat.MinDeltaMs.Value) : "—";
        string lastStr = stat.LastDeltaMs.HasValue ? FormatDelta(stat.LastDeltaMs.Value) : "—";
        stat.DeltaText.Text = $"Min : {minStr}  •  Dern. : {lastStr}";
        stat.BounceText.Text = $"Rebonds : {stat.BounceCount}";
        stat.BounceText.Foreground = BrushFromHex(stat.BounceCount > 0 ? "#EF4444" : "#22C55E");
    }

    private void AppendMouseLog(string line)
    {
        _mouseLogLines.Add(line);
        if (_mouseLogLines.Count > MaxMouseLogLines)
            _mouseLogLines.RemoveRange(0, _mouseLogLines.Count - MaxMouseLogLines);

        MouseLogBox.Text = string.Join(Environment.NewLine, _mouseLogLines);
        MouseLogBox.ScrollToEnd();
    }

    private static string FormatDelta(double ms) =>
        ms >= 1000 ? $"{ms / 1000.0:F2} s" : $"{ms:F1} ms";

    #endregion

    private static Brush BrushFromHex(string hex) =>
        new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
}