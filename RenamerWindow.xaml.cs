using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Nunute.Services;

namespace Nunute;

public partial class RenamerWindow : Window
{
    private readonly BatchRenamerService _service = new();
    private readonly ObservableCollection<RenamerItem> _items = new();
    private List<RenameHistoryEntry> _lastHistory = new();

    public RenamerWindow()
    {
        InitializeComponent();
        RenamerGrid.ItemsSource = _items;
        RefreshPreview();
    }

    private bool IsFrench =>
        App.Language.CurrentLanguage.Equals("fr", StringComparison.OrdinalIgnoreCase);

    private string Res(string key) =>
        TryFindResource(key) as string ?? key;

    private (bool IncludeFiles, bool IncludeFolders) GetTargetFilter() =>
        (TargetModeCombo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() switch
        {
            "Folders" => (false, true),
            "Both" => (true, true),
            _ => (true, false)
        };

    private RenameRuleSet BuildCurrentRules()
    {
        _ = int.TryParse(TrimStartBox?.Text.Trim(), out int trimStart);
        _ = int.TryParse(TrimEndBox?.Text.Trim(), out int trimEnd);
        int numStart = int.TryParse(NumStartBox?.Text.Trim(), out int ns) ? ns : 1;
        int numStep = int.TryParse(NumStepBox?.Text.Trim(), out int nst) && nst != 0 ? nst : 1;
        int numPad = int.TryParse(NumPadBox?.Text.Trim(), out int np) ? np : 3;

        NumberingPosition numPos = (NumberPosCombo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() switch
        {
            "Suffix" => NumberingPosition.Suffix,
            "Prefix" => NumberingPosition.Prefix,
            "ReplaceName" => NumberingPosition.ReplaceName,
            _ => NumberingPosition.None
        };

        RenameCaseMode caseMode = (CaseModeCombo?.SelectedItem as ComboBoxItem)?.Tag?.ToString() switch
        {
            "Lowercase" => RenameCaseMode.Lowercase,
            "Uppercase" => RenameCaseMode.Uppercase,
            "TitleCase" => RenameCaseMode.TitleCase,
            "SentenceCase" => RenameCaseMode.SentenceCase,
            _ => RenameCaseMode.Unchanged
        };

        return new RenameRuleSet
        {
            FindText = FindTextBox?.Text ?? string.Empty,
            ReplaceText = ReplaceTextBox?.Text ?? string.Empty,
            CaseSensitive = CaseSensitiveCheckBox?.IsChecked == true,
            UseRegex = UseRegexCheckBox?.IsChecked == true,
            IncludeExtension = IncludeExtCheckBox?.IsChecked == true,
            Prefix = PrefixTextBox?.Text ?? string.Empty,
            Suffix = SuffixTextBox?.Text ?? string.Empty,
            TrimStartChars = Math.Max(0, trimStart),
            TrimEndChars = Math.Max(0, trimEnd),
            NumberPosition = numPos,
            NumberStart = numStart,
            NumberStep = numStep,
            NumberPadding = numPad,
            NumberSeparator = NumSepBox?.Text ?? "_",
            CaseMode = caseMode,
            ReplaceSpacesWithUnderscore = SpacesToUnderscoreCheckBox?.IsChecked == true,
            RemoveAccents = RemoveAccentsCheckBox?.IsChecked == true,
            CollapseMultipleSpaces = CollapseSpacesCheckBox?.IsChecked == true
        };
    }

    private void RefreshPreview()
    {
        if (!IsInitialized)
            return;

        EmptyDropPlaceholder.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        RenameRuleSet rules = BuildCurrentRules();
        int readyCount = _service.ComputePreview(_items, rules, IsFrench);
        int conflictsCount = _items.Count(i =>
            i.IsSelected &&
            i.Status is RenameConflictStatus.ConflictDuplicate or
                        RenameConflictStatus.InvalidCharacters or
                        RenameConflictStatus.AlreadyExistsOnDisk or
                        RenameConflictStatus.Error);

        ApplyRenameBtn.IsEnabled = readyCount > 0 && conflictsCount == 0;
        RenamerSummaryText.Text = _items.Count > 0
            ? string.Format(Res("ren_summary_fmt"), _items.Count, readyCount)
            : string.Empty;

        if (conflictsCount > 0)
            RenamerStatusText.Text = string.Format(Res("ren_conflict_warning"), conflictsCount);
        else if (_items.Count > 0)
            RenamerStatusText.Text = string.Empty;
    }

    private void AddPathsToList(IEnumerable<string> paths)
    {
        (bool incFiles, bool incFolders) = GetTargetFilter();
        bool sub = IncludeSubfoldersCheckBox.IsChecked == true;
        string extFilter = ExtensionFilterBox.Text;

        List<RenamerItem> found = _service.CollectItemsFromPaths(paths, sub, incFiles, incFolders, extFilter);
        var existing = new HashSet<string>(_items.Select(i => i.FullPath), StringComparer.OrdinalIgnoreCase);

        foreach (RenamerItem item in found)
        {
            if (existing.Add(item.FullPath))
                _items.Add(item);
        }

        RefreshPreview();
    }

    private void OnAddFilesClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Title = Res("ren_add_files_btn")
        };

        if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
            AddPathsToList(dlg.FileNames);
    }

    private void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = Res("ren_add_folder_btn")
        };

        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            AddPathsToList(new[] { dlg.FolderName });
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] dropped && dropped.Length > 0)
            AddPathsToList(dropped);
    }

    private void OnRuleChanged(object sender, RoutedEventArgs e) => RefreshPreview();
    private void OnRuleChanged(object sender, TextChangedEventArgs e) => RefreshPreview();
    private void OnRuleChanged(object sender, SelectionChangedEventArgs e) => RefreshPreview();
    private void OnItemCheckChanged(object sender, RoutedEventArgs e) => RefreshPreview();

    private void OnResetRulesClick(object sender, RoutedEventArgs e)
    {
        FindTextBox.Text = string.Empty;
        ReplaceTextBox.Text = string.Empty;
        CaseSensitiveCheckBox.IsChecked = false;
        UseRegexCheckBox.IsChecked = false;
        IncludeExtCheckBox.IsChecked = false;

        PrefixTextBox.Text = string.Empty;
        SuffixTextBox.Text = string.Empty;
        TrimStartBox.Text = "0";
        TrimEndBox.Text = "0";

        NumberPosCombo.SelectedIndex = 0;
        NumStartBox.Text = "1";
        NumStepBox.Text = "1";
        NumPadBox.Text = "3";
        NumSepBox.Text = "_";

        CaseModeCombo.SelectedIndex = 0;
        SpacesToUnderscoreCheckBox.IsChecked = false;
        RemoveAccentsCheckBox.IsChecked = false;
        CollapseSpacesCheckBox.IsChecked = false;

        RefreshPreview();
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (RenamerItem item in _items)
            item.IsSelected = true;
        RefreshPreview();
    }

    private void OnDeselectAllClick(object sender, RoutedEventArgs e)
    {
        foreach (RenamerItem item in _items)
            item.IsSelected = false;
        RefreshPreview();
    }

    private void OnMoveUpClick(object sender, RoutedEventArgs e)
    {
        int idx = RenamerGrid.SelectedIndex;
        if (idx <= 0 || idx >= _items.Count)
            return;

        _items.Move(idx, idx - 1);
        RenamerGrid.SelectedIndex = idx - 1;
        RefreshPreview();
    }

    private void OnMoveDownClick(object sender, RoutedEventArgs e)
    {
        int idx = RenamerGrid.SelectedIndex;
        if (idx < 0 || idx >= _items.Count - 1)
            return;

        _items.Move(idx, idx + 1);
        RenamerGrid.SelectedIndex = idx + 1;
        RefreshPreview();
    }

    private void OnRemoveSelectedClick(object sender, RoutedEventArgs e)
    {
        var selectedRows = RenamerGrid.SelectedItems.Cast<RenamerItem>().ToList();
        if (selectedRows.Count == 0)
            selectedRows = _items.Where(i => i.IsSelected).ToList();

        foreach (RenamerItem item in selectedRows)
            _items.Remove(item);

        RefreshPreview();
    }

    private void OnClearListClick(object sender, RoutedEventArgs e)
    {
        _items.Clear();
        RefreshPreview();
    }

    private async void OnApplyRenameClick(object sender, RoutedEventArgs e)
    {
        int readyCount = _items.Count(i => i.IsSelected && i.Status == RenameConflictStatus.Ready);
        if (readyCount == 0)
            return;

        string confirm = string.Format(Res("ren_confirm_msg"), readyCount);
        if (MessageBox.Show(this, confirm, Res("ren_window_title"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        ApplyRenameBtn.IsEnabled = false;
        UndoRenameBtn.IsEnabled = false;

        (int success, int errors, List<RenameHistoryEntry> history) = await _service.ApplyRenameAsync(_items, IsFrench);

        if (history.Count > 0)
        {
            _lastHistory = history;
            UndoRenameBtn.IsEnabled = true;
        }

        RenamerStatusText.Text = string.Format(Res("ren_done_status"), success, errors);
        RenamerSummaryText.Text = string.Format(Res("ren_summary_fmt"), _items.Count, 0);
    }

    private async void OnUndoRenameClick(object sender, RoutedEventArgs e)
    {
        if (_lastHistory.Count == 0)
            return;

        UndoRenameBtn.IsEnabled = false;
        (int restored, int errors) = await _service.UndoRenameAsync(_lastHistory, IsFrench);

        // Restaurer également les chemins dans la grille affichée
        var reverseMap = _lastHistory.ToDictionary(h => h.NewFullPath, h => h.OriginalFullPath, StringComparer.OrdinalIgnoreCase);
        foreach (RenamerItem item in _items)
        {
            if (reverseMap.TryGetValue(item.FullPath, out string? origPath))
            {
                item.FullPath = origPath;
                item.CurrentName = System.IO.Path.GetFileName(origPath);
                item.Extension = item.Kind == RenameItemKind.File ? System.IO.Path.GetExtension(origPath) : string.Empty;
            }
        }

        _lastHistory.Clear();
        RefreshPreview();
        RenamerStatusText.Text = string.Format(Res("ren_undone_status"), restored, errors);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}