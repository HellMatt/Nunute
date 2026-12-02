using System.Collections.ObjectModel;
using Nunute.Models;

namespace Nunute.ViewModels;

/// <summary>
/// Une catégorie du catalogue et ses applications.
/// </summary>
public sealed class CategoryViewModel
{
    public string Name { get; }

    public ObservableCollection<AppItemViewModel> Apps { get; }

    public CategoryViewModel(CategoryGroup group)
    {
        Name = group.Name;
        Apps = [.. group.Apps.Select(app => new AppItemViewModel(app))];
    }
}
