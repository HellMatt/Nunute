using System.IO;
using System.Windows;
using Nunute.Models;
using System.Windows.Controls;

namespace Nunute;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // 1) apps.json -> grouped list (categories alphabetical, apps alphabetical).
        var groups = App.Config.Apps
            .GroupBy(a => string.IsNullOrWhiteSpace(a.Category) ? "Other" : a.Category)
            .Select(g => new CategoryGroup
            {
                Name = g.Key,
                Apps = g.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList()
            })
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        AppGroups.ItemsSource = groups;

        // 2) Language switcher — DynamicResource re-resolves on change, no restart.
        LangCombo.ItemsSource = App.Language.AvailableLanguages;
        LangCombo.SelectedItem = App.Language.CurrentLanguage;
        LangCombo.SelectionChanged += OnLanguageSelectionChanged;
    }

    private void OnLanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LangCombo.SelectedItem is string code)
            App.Language.SetLanguage(code);
    }
}
