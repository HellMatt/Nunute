using System.Windows;

namespace Nunute;

public partial class AboutWindow : Window
{
    public AboutWindow(bool wingetAvailable, string wingetVersion)
    {
        InitializeComponent();

        string fmt = TryFindResource(wingetAvailable ? "about_winget_ok" : "about_winget_ko") as string
                     ?? (wingetAvailable ? "Available ({0})" : "Not detected");

        WingetInfoText.Text = string.Format(fmt, wingetVersion);
        PortableDirText.Text = AppContext.BaseDirectory;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
