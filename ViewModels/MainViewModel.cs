using System.Collections.ObjectModel;
using System.Windows.Input;
using Nunute.Services;

namespace Nunute.ViewModels;

/// <summary>
/// ViewModel de la fenêtre principale (étape 1).
/// Charge apps.json et expose les catégories pour l'affichage.
/// Les commandes Download / Désinstaller / Ajouter sont câblées mais restent
/// des stubs : leur logique (moteur winget) arrive aux étapes 2 à 4.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly AppsRepository _repository;
    private string _statusText = string.Empty;

    public ObservableCollection<CategoryViewModel> Categories { get; } = [];

    public string StatusText
    {
        get => _statusText;
        private set => Set(ref _statusText, value);
    }

    /// <summary>Chemin du catalogue utilisé (affiché dans la barre de statut).</summary>
    public string CatalogPath => _repository.JsonPath;

    public ICommand DownloadCommand { get; }
    public ICommand UninstallCommand { get; }
    public ICommand AddAppCommand { get; }
    public ICommand RefreshCommand { get; }

    public MainViewModel(AppsRepository? repository = null)
    {
        _repository = repository ?? new AppsRepository();
        DownloadCommand = new RelayCommand(OnDownload);
        UninstallCommand = new RelayCommand(OnUninstall);
        AddAppCommand = new RelayCommand(OnAddApp);
        RefreshCommand = new RelayCommand(OnRefresh);
        Load();
    }

    private void Load()
    {
        Categories.Clear();
        var data = _repository.Load();
        foreach (var group in data.Categories)
            Categories.Add(new CategoryViewModel(group));

        var appCount = Categories.Sum(c => c.Apps.Count);
        StatusText = $"{appCount} application(s) · {Categories.Count} catégorie(s) — chargées depuis {CatalogPath}";
    }

    // ---- Stub à remplacer aux étapes 2 à 4 (moteur winget) ----
    private void OnDownload() => StatusText = "Étape 2 — Installation / mise à jour silencieuse via winget (bientôt).";
    private void OnUninstall() => StatusText = "Étape 3 — Désinstallation silencieuse via winget (bientôt).";
    private void OnAddApp() => StatusText = "Étape 4 — Ajout d'une application via « winget search » (bientôt).";
    private void OnRefresh() => StatusText = "Étape 2 — Scan silencieux des applications installées (bientôt).";
}
