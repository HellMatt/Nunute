using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Nunute.Services;

/// <summary>
/// Résout l'icône à afficher pour une application : le fichier indiqué dans
/// apps.json s'il existe, sinon une tuile arrondie dégradée avec l'initiale du nom.
/// (L'extraction des vraies icônes installées arrive avec le scan winget de l'étape 2.)
/// </summary>
public static class IconProvider
{
    /// <summary>Renvoie l'icône à afficher pour <paramref name="name"/>.</summary>
    public static ImageSource Get(string name, string? iconPath)
    {
        if (!string.IsNullOrWhiteSpace(iconPath))
        {
            var candidate = Path.IsPathRooted(iconPath)
                ? iconPath
                : Path.Combine(AppContext.BaseDirectory, iconPath);

            if (File.Exists(candidate))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.UriSource = new Uri(candidate, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
        }

        return Fallback(name);
    }

    /// <summary>Tuile générique : rectangle arrondi dégradé + initiale centrée.</summary>
    private static ImageSource Fallback(string name)
    {
        var initial = (string.IsNullOrWhiteSpace(name) ? "?" : name.Trim())[0].ToString();
        const double size = 40;
        const double radius = 9;

        var brush = new LinearGradientBrush(
            Color.FromRgb(0x4F, 0x46, 0xE5),
            Color.FromRgb(0x7C, 0x3A, 0xED),
            135);
        brush.Freeze();

        var typeface = new Typeface(
            new FontFamily("Segoe UI"),
            FontStyles.Normal,
            FontWeights.SemiBold,
            FontStretches.Normal);

        var ft = new FormattedText(
            initial,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            typeface,
            18,
            Brushes.White,
            1.0);

        var origin = new Point(
            (size - ft.Width) / 2,
            (size - ft.Height) / 2 + ft.Baseline);

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(brush, null, new RectangleGeometry(new Rect(0, 0, size, size), radius, radius)));
        group.Children.Add(new GlyphRunDrawing(typeface, Brushes.White, ft.BuildGlyphRun(origin)));

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}
