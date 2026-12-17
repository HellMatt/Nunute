using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using Nunute.Services;

namespace Nunute.Controls;

public partial class ScriptsPanel : UserControl
{
    private readonly ScriptsService _service = new();
    private List<ScriptItem> _allScripts = new();
    private bool _isInitialized;
    private bool _initialLoadDone;

    public ScriptsPanel()
    {
        InitializeComponent();
        ScriptsFolderPathText.Text = $"Dossier : {_service.ScriptsDirectory}";
        _isInitialized = true;
    }

    private void OnPanelIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
            return;

        if (!_initialLoadDone)
        {
            _initialLoadDone = true;
            ReloadScripts();
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        ReloadScripts();
        SetStatus($"Liste actualisée ({_allScripts.Count} script(s) trouvé(s)).", "#94A3B8");
    }

    private void OnOpenFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _service.OpenScriptsFolder();
        }
        catch (Exception ex)
        {
            SetStatus($"Impossible d'ouvrir le dossier : {ex.Message}", "#EF4444");
        }
    }

    private void OnFilterOptionChanged(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized)
            return;

        ReloadScripts();
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isInitialized)
            return;

        ApplyFilter();
    }

    private void ReloadScripts()
    {
        bool includeAll = ShowAllFilesCheck.IsChecked == true;
        _allScripts = _service.LoadScripts(includeAll);
        ScriptsFolderPathText.Text = $"Dossier : {_service.ScriptsDirectory}";
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string query = SearchBox.Text.Trim();
        List<ScriptItem> filtered = string.IsNullOrEmpty(query)
            ? _allScripts
            : _allScripts.Where(s =>
                s.FileName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.TypeLabel.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        ScriptsItemsControl.ItemsSource = filtered;
        ScriptsCountText.Text = filtered.Count == 1 ? "1 script" : $"{filtered.Count} scripts";
        EmptyStateText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateText.Text = _allScripts.Count == 0
            ? "Aucun script dans Nunute\\Scripts. Cliquez sur « + Nouveau script », « Importer... » ou glissez-déposez un fichier ici."
            : $"Aucun script ne correspond à « {query} ».";
    }

    #region Ajout, import & glisser-déposer

    private void OnNewScriptClick(object sender, RoutedEventArgs e)
    {
        if (ShowScriptEditorDialog(existingItem: null))
            ReloadScripts();
    }

    private void OnImportScriptClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Importer un ou plusieurs scripts dans Nunute\\Scripts",
            Filter = "Scripts (*.ps1;*.bat;*.cmd;*.vbs;*.wsf;*.py;*.reg;*.sh)|*.ps1;*.bat;*.cmd;*.vbs;*.wsf;*.py;*.reg;*.sh|Tous les fichiers|*.*",
            Multiselect = true,
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != true)
            return;

        ImportFiles(dialog.FileNames);
    }

    private void OnPanelDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void OnPanelDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            string[] files = paths.Where(File.Exists).ToArray();
            if (files.Length > 0)
            {
                e.Handled = true;
                ImportFiles(files);
            }
        }
    }

    private void ImportFiles(IReadOnlyList<string> filePaths)
    {
        int imported = 0;
        int failed = 0;
        string lastMsg = string.Empty;

        foreach (string src in filePaths)
        {
            var (ok, msg, _) = _service.ImportScript(src, overwriteIfExists: false);
            if (ok) imported++; else failed++;
            lastMsg = msg;
        }

        ReloadScripts();

        if (filePaths.Count == 1)
            SetStatus(lastMsg, failed == 0 ? "#22C55E" : "#EF4444");
        else
            SetStatus($"{imported} script(s) importé(s)" + (failed > 0 ? $", {failed} erreur(s)." : "."), failed == 0 ? "#22C55E" : "#F59E0B");
    }

    #endregion

    #region Actions ligne : Exécuter | Exporter | ...

    private void OnExecuteScriptClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not ScriptItem item)
            return;

        if (!ScriptsService.IsExecutableExtension(item.Extension))
        {
            SetStatus($"Type non exécutable directement : {item.FileName}", "#F59E0B");
            return;
        }

        if (item.Extension.Equals(".reg", StringComparison.OrdinalIgnoreCase))
        {
            MessageBoxResult confirm = MessageBox.Show(
                $"Importer le fichier de registre « {item.FileName} » dans le Registre Windows ?",
                "Confirmation — Fichier .reg",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes)
                return;
        }

        bool keepOpen = KeepWindowOpenCheck.IsChecked == true;
        bool asAdmin = RunAsAdminCheck.IsChecked == true;
        var (ok, msg) = _service.ExecuteScript(item, keepOpen, asAdmin);
        SetStatus(msg, ok ? "#22C55E" : "#F59E0B");
    }

    private void OnExportScriptClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not ScriptItem item)
            return;

        string ext = item.Extension;
        string filter = !string.IsNullOrWhiteSpace(ext)
            ? $"Script ({ext})|*{ext}|Tous les fichiers|*.*"
            : "Tous les fichiers|*.*";

        var dialog = new SaveFileDialog
        {
            Title = $"Exporter « {item.FileName} »",
            FileName = item.FileName,
            Filter = filter
        };

        if (dialog.ShowDialog() != true)
            return;

        var (ok, msg, _) = _service.ExportScript(item, dialog.FileName);
        SetStatus(msg, ok ? "#22C55E" : "#EF4444");
    }

    private void OnMoreActionsClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not ScriptItem item)
            return;

        var menu = new ContextMenu
        {
            PlacementTarget = btn,
            Placement = PlacementMode.Bottom
        };

        var duplicateItem = new MenuItem { Header = "Dupliquer" };
        duplicateItem.Click += (_, _) =>
        {
            var (ok, msg, _) = _service.DuplicateScript(item);
            if (ok)
                ReloadScripts();
            SetStatus(msg, ok ? "#22C55E" : "#EF4444");
        };

        var editItem = new MenuItem { Header = "Modifier" };
        editItem.Click += (_, _) =>
        {
            if (ShowScriptEditorDialog(item))
                ReloadScripts();
        };

        var notepadItem = new MenuItem { Header = "Ouvrir dans le Bloc-notes" };
        notepadItem.Click += (_, _) => _service.OpenInNotepad(item.FullPath);

        var revealItem = new MenuItem { Header = "Afficher dans l'Explorateur" };
        revealItem.Click += (_, _) => _service.RevealInExplorer(item.FullPath);

        var deleteItem = new MenuItem
        {
            Header = "Supprimer",
            FontWeight = FontWeights.SemiBold,
            Foreground = BrushFromHex("#EF4444")
        };
        deleteItem.Click += (_, _) =>
        {
            MessageBoxResult confirm = MessageBox.Show(
                $"Supprimer définitivement le script « {item.FileName} » du dossier Nunute\\Scripts ?",
                "Supprimer le script",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes)
                return;

            var (ok, msg) = _service.DeleteScript(item);
            if (ok)
                ReloadScripts();
            SetStatus(msg, ok ? "#22C55E" : "#EF4444");
        };

        menu.Items.Add(duplicateItem);
        menu.Items.Add(editItem);
        menu.Items.Add(notepadItem);
        menu.Items.Add(revealItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(deleteItem);

        btn.ContextMenu = menu;
        menu.IsOpen = true;
    }

    #endregion

    #region Éditeur / Création de script intégré

    private bool ShowScriptEditorDialog(ScriptItem? existingItem)
    {
        bool isNew = existingItem is null;
        List<ScriptTemplateOption> templates = ScriptsService.GetTemplates();

        string initialContent = string.Empty;
        if (!isNew && existingItem is not null)
        {
            try
            {
                initialContent = _service.ReadScriptContent(existingItem.FullPath);
            }
            catch (Exception ex)
            {
                SetStatus($"Impossible d'ouvrir « {existingItem.FileName} » : {ex.Message}", "#EF4444");
                return false;
            }
        }
        else
        {
            initialContent = templates[0].Content;
        }

        var win = new Window
        {
            Title = isNew ? "Nouveau script — Nunute" : $"Modifier — {existingItem!.FileName}",
            Width = 760,
            Height = 540,
            MinWidth = 520,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this),
            Background = TryFindResource("WindowBgBrush") as Brush,
            Foreground = TryFindResource("PrimaryTextBrush") as Brush,
            FontFamily = new FontFamily("Segoe UI")
        };

        var root = new DockPanel { Margin = new Thickness(14) };

        // En-tête nom + type
        var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(195) });

        var nameStack = new StackPanel();
        nameStack.Children.Add(new TextBlock
        {
            Text = "Nom du script",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        var nameBox = new TextBox
        {
            Text = isNew ? "Mon-Script" : existingItem!.NameWithoutExtension,
            Height = 30,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 0, 8, 0),
            IsReadOnly = !isNew
        };
        nameStack.Children.Add(nameBox);
        Grid.SetColumn(nameStack, 0);
        topGrid.Children.Add(nameStack);

        var typeStack = new StackPanel();
        typeStack.Children.Add(new TextBlock
        {
            Text = "Type de script",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 4)
        });
        var typeCombo = new ComboBox
        {
            Height = 30,
            VerticalContentAlignment = VerticalAlignment.Center,
            DisplayMemberPath = "Label",
            ItemsSource = templates,
            IsEnabled = isNew
        };

        int selectedIdx = isNew
            ? 0
            : Math.Max(0, templates.FindIndex(t => t.Extension.Equals(existingItem!.Extension, StringComparison.OrdinalIgnoreCase)));
        typeCombo.SelectedIndex = selectedIdx;
        typeStack.Children.Add(typeCombo);
        Grid.SetColumn(typeStack, 2);
        topGrid.Children.Add(typeStack);

        DockPanel.SetDock(topGrid, Dock.Top);
        root.Children.Add(topGrid);

        // Barre inférieure
        var bottomBar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var errorText = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = BrushFromHex("#EF4444"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 12, 0)
        };

        var buttonsPanel = new StackPanel { Orientation = Orientation.Horizontal };
        var cancelBtn = new Button
        {
            Content = "Annuler",
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(0, 0, 8, 0),
            IsCancel = true
        };
        if (TryFindResource("SecondaryActionButtonStyle") is Style secStyle)
            cancelBtn.Style = secStyle;

        var saveBtn = new Button
        {
            Content = "Enregistrer",
            Height = 32,
            Padding = new Thickness(16, 0, 16, 0)
        };
        if (TryFindResource("PrimaryAccentButtonStyle") is Style priStyle)
            saveBtn.Style = priStyle;

        buttonsPanel.Children.Add(cancelBtn);
        buttonsPanel.Children.Add(saveBtn);
        DockPanel.SetDock(buttonsPanel, Dock.Right);
        bottomBar.Children.Add(buttonsPanel);
        bottomBar.Children.Add(errorText);
        DockPanel.SetDock(bottomBar, Dock.Bottom);
        root.Children.Add(bottomBar);

        // Zone de code
        var codeBox = new TextBox
        {
            Text = initialContent,
            AcceptsReturn = true,
            AcceptsTab = true,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            Background = BrushFromHex("#0F172A"),
            Foreground = BrushFromHex("#E2E8F0"),
            CaretBrush = Brushes.White,
            BorderBrush = TryFindResource("CardBorderBrush") as Brush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        root.Children.Add(codeBox);

        string lastTemplateText = initialContent;
        typeCombo.SelectionChanged += (_, _) =>
        {
            if (!isNew || typeCombo.SelectedItem is not ScriptTemplateOption tpl)
                return;

            if (string.IsNullOrWhiteSpace(codeBox.Text) || codeBox.Text == lastTemplateText)
            {
                codeBox.Text = tpl.Content;
                lastTemplateText = tpl.Content;
            }
        };

        bool saved = false;
        saveBtn.Click += (_, _) =>
        {
            string targetFileName;
            if (isNew)
            {
                string rawName = nameBox.Text.Trim();
                string chosenExt = (typeCombo.SelectedItem as ScriptTemplateOption)?.Extension ?? ".ps1";
                if (string.IsNullOrWhiteSpace(rawName))
                {
                    errorText.Text = "Indiquez un nom de script.";
                    return;
                }

                targetFileName = Path.HasExtension(rawName) ? rawName : rawName + chosenExt;
            }
            else
            {
                targetFileName = existingItem!.FileName;
            }

            var (ok, msg, _) = _service.SaveScriptContent(
                targetFileName,
                codeBox.Text,
                isNewFile: isNew,
                allowOverwrite: !isNew);

            if (!ok)
            {
                errorText.Text = msg;
                return;
            }

            saved = true;
            SetStatus(msg, "#22C55E");
            win.Close();
        };

        win.Content = root;
        win.ShowDialog();
        return saved;
    }

    #endregion

    private void SetStatus(string text, string colorHex)
    {
        StatusText.Text = text;
        StatusText.Foreground = BrushFromHex(colorHex);
    }

    private static Brush BrushFromHex(string hex) =>
        new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
}