using System.Windows;
using Nunute.Services;

namespace Nunute;

public partial class App : Application
{
    // Singletons created once at startup, before MainWindow.
    public static ConfigService Config { get; private set; } = null!;
    public static LanguageService Language { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e); // loads App.xaml resources (the language dictionary slot)

        Config = new ConfigService();
        Config.Load();

        Language = new LanguageService(); // defaults to "en"
    }
}
