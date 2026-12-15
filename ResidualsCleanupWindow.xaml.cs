using System.Windows;
using Nunute.Services;

namespace Nunute;

public partial class ResidualsCleanupWindow : Window
{
    private readonly AppResidualsService _service = new();
    private readonly List<ResidualCleanupItem> _items;

    public ResidualsCleanupWindow(List<ResidualCleanupItem> items)
    {
        InitializeComponent();
        _items = items;
        ResidualsItemsGrid.ItemsSource = _items;
        UpdateSummary();
    }

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private void UpdateSummary()
    {
        int checkedCount = _items.Count(i => i.IsChecked);
        long totalBytes = _items.Where(i => i.IsChecked && i.Kind == ResidualKind.Folder).Sum(i => i.SizeBytes);

        CleanResidualsBtn.IsEnabled = checkedCount > 0;
        ResidualsSummaryText.Text = string.Format(
            Res("res_summary_fmt"),
            checkedCount,
            _items.Count,
            SystemInventoryService.FormatBytes(totalBytes));
    }

    private void OnItemCheckChanged(object sender, RoutedEventArgs e) =>
        UpdateSummary();

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (ResidualCleanupItem item in _items)
            item.IsChecked = true;
        UpdateSummary();
    }

    private void OnDeselectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (ResidualCleanupItem item in _items)
            item.IsChecked = false;
        UpdateSummary();
    }

    private async void OnCleanSelectedClick(object sender, RoutedEventArgs e)
    {
        var selected = _items.Where(i => i.IsChecked).ToList();
        if (selected.Count == 0)
            return;

        CleanResidualsBtn.IsEnabled = false;
        (int folders, int regKeys, int errors) = await _service.CleanSelectedAsync(selected);

        string msg = string.Format(Res("res_done_status"), folders, regKeys, errors);
        MessageBox.Show(this, msg, Res("res_window_title"), MessageBoxButton.OK, MessageBoxImage.Information);
        DialogResult = true;
        Close();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}