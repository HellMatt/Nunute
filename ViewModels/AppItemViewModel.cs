using System.Windows.Media;
using Nunute.Models;
using Nunute.Services;

namespace Nunute.ViewModels;

/// <summary>
/// Une ligne de la liste : case à cocher + icône + nom + état.
/// L'état (installée / à jour) est neutralisé ici et rempli par le scan
/// winget de l'étape 2 (vert = installée et à jour, orange = MAJ dispo).
/// </summary>
public sealed class AppItemViewModel : ObservableObject
{
    private bool _isChecked = true;
    private string _statusText = "En attente du scan";
    private Brush _statusBrush = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));

    /// <summary>Entrée du catalogue (source de vérité dans apps.json).</summary>
    public AppEntry Entry { get; }

    public string Name => Entry.Name;
    public string WingetId => Entry.WingetId;

    /// <summary>icône résolue (fichier ou tuile de repli).</summary>
    public ImageSource Icon { get; }

    /// <summary>Sélectionné pour « Download » / « Désinstaller ».</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => Set(ref _statusText, value);
    }

    public Brush StatusBrush
    {
        get => _statusBrush;
        set => Set(ref _statusBrush, value);
    }

    public AppItemViewModel(AppEntry entry)
    {
        Entry = entry;
        Icon = IconProvider.Get(entry.Name, entry.Icon);
    }
}
