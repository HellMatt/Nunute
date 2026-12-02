using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;

namespace Nunute;

public partial class LogWindow : Window
{
    public LogWindow()
    {
        InitializeComponent();

        SessionLogBox.Text = App.Logs.GetAllText();
        SessionLogBox.ScrollToEnd();
        HistoryGrid.ItemsSource = App.History.LoadAll();

        App.Logs.LineAdded += OnLogLineAdded;
        Closed += (_, _) => App.Logs.LineAdded -= OnLogLineAdded;
    }

    private void OnLogLineAdded(string line)
    {
        Dispatcher.InvokeAsync(() =>
        {
            SessionLogBox.AppendText(line + Environment.NewLine);
            SessionLogBox.ScrollToEnd();
        });
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        if (MainTabs.SelectedIndex == 0)
        {
            App.Logs.Clear();
            SessionLogBox.Clear();
        }
        else
        {
            App.History.Clear();
            HistoryGrid.ItemsSource = App.History.LoadAll();
        }
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (MainTabs.SelectedIndex == 0)
        {
            var dlg = new SaveFileDialog { Filter = "Log (*.log)|*.log|Texte (*.txt)|*.txt", FileName = "nunute-session.log" };
            if (dlg.ShowDialog() == true)
                File.WriteAllText(dlg.FileName, SessionLogBox.Text, new UTF8Encoding(false));
        }
        else
        {
            var dlg = new SaveFileDialog { Filter = "Log (*.log)|*.log|CSV (*.csv)|*.csv", FileName = "history.log" };
            if (dlg.ShowDialog() == true && File.Exists(App.History.HistoryFilePath))
                File.Copy(App.History.HistoryFilePath, dlg.FileName, overwrite: true);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
