using Ghostman.Core.Models;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

/// <summary>State and validity rule of the "save request" dialog.</summary>
public class SaveRequestViewModel : ObservableObject
{
    string name, newCollectionName = "";
    Collection? selected;

    public SaveRequestViewModel(IReadOnlyList<Collection> collections, Collection? preselected, string name)
    {
        Collections = collections;
        this.name = name;
        selected = preselected != null && collections.Contains(preselected) ? preselected : collections.FirstOrDefault();
    }

    public IReadOnlyList<Collection> Collections { get; }

    public string Name { get => name; set { if (Set(ref name, value)) Raise(nameof(CanSave)); } }
    public Collection? SelectedCollection { get => selected; set { if (Set(ref selected, value)) Raise(nameof(CanSave)); } }

    /// <summary>When filled, a new collection with this name is created and used instead of the selected one.</summary>
    public string NewCollectionName { get => newCollectionName; set { if (Set(ref newCollectionName, value)) Raise(nameof(CanSave)); } }

    public bool CanSave => Name.Trim() != "" && (NewCollectionName.Trim() != "" || SelectedCollection != null);
}
