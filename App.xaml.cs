using System.Windows;
using Nunute.Models;
using Nunute.Services;

namespace Nunute;

public partial class App : Application
{
    public static ConfigService Config { get; } = new();
    public static LanguageService Language { get; } = new();
    public static ThemeService Theme { get; } = new();
    public static LogService Logs { get; } = new();
    public static HistoryService History { get; } = new();
    public static CliOptions Cli { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
	{
		base.OnStartup(e);

		PortablePaths.EnsureInitialized();
		SelfUpdateService.CleanupOldExecutable();

        Cli = CliOptions.Parse(e.Args);
        Config.Load();
        Theme.ApplyTheme(Config.IsDarkMode);
        Language.SetLanguage(Config.Language);

        if (Cli.ShowHelp)
        {
            string helpText =
                "Nunute — Gestionnaire d'applications WinGet\n\n" +
                "Options en ligne de commande :\n" +
                "  --update-all              Met à jour toutes les applications disponibles\n" +
                "  --profile <Nom>           Installe/met à jour les applications d'un profil\n" +
                "  --install <id1,id2,...>   Installe/met à jour les identifiants WinGet spécifiés\n" +
                "  --silent, -s              Exécute sans fenêtre récapitulative finale\n" +
                "  --help, -h, /?            Affiche cette aide";

            MessageBox.Show(helpText, "Nunute CLI", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();
    }
}
