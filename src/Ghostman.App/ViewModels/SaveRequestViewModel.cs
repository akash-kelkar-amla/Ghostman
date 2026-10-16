using Ghostman.Core.Models;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

/// <summary>A place in the chosen collection a request can be saved to: a folder, or the collection itself when <see cref="Folder"/> is null.</summary>
public record FolderChoice(Folder? Folder, string Label)
{
    public override string ToString() => Label;   // what screen readers and UI Automation call the item
}

/// <summary>State and validity rule of the "save request" dialog.</summary>
public class SaveRequestViewModel : ObservableObject
{
    string name, newCollectionName = "";
    Collection? selected;
    FolderChoice? selectedFolder;

    public SaveRequestViewModel(IReadOnlyList<Collection> collections, Collection? preselected, string name, Folder? preselectedFolder = null)
    {
        Collections = collections;
        this.name = name;
        selected = preselected != null && collections.Contains(preselected) ? preselected : collections.FirstOrDefault();
        LoadFolders(preselectedFolder);
    }

    public IReadOnlyList<Collection> Collections { get; }

    public string Name { get => name; set { if (Set(ref name, value)) Raise(nameof(CanSave)); } }

    public Collection? SelectedCollection
    {
        get => selected;
        set
        {
            if (!Set(ref selected, value)) return;
            LoadFolders(null);
            Raise(nameof(CanSave));
        }
    }

    /// <summary>The collection itself, then each of its folders by path.</summary>
    public IReadOnlyList<FolderChoice> FolderChoices { get; private set; } = [];

    public FolderChoice? SelectedFolder { get => selectedFolder; set => Set(ref selectedFolder, value); }

    /// <summary>When filled, a new collection with this name is created and used instead of the selected one.</summary>
    public string NewCollectionName
    {
        get => newCollectionName;
        set
        {
            if (!Set(ref newCollectionName, value)) return;
            Raise(nameof(CanSave));
            Raise(nameof(CanPickFolder));
        }
    }

    /// <summary>A new collection has no folders yet, so the picker only applies to an existing one.</summary>
    public bool CanPickFolder => NewCollectionName.Trim() == "";

    /// <summary>The folder to save into, or null for the collection itself (always null when a new collection is created).</summary>
    public Folder? TargetFolder => CanPickFolder ? SelectedFolder?.Folder : null;

    public bool CanSave => Name.Trim() != "" && (NewCollectionName.Trim() != "" || SelectedCollection != null);

    void LoadFolders(Folder? preselected)
    {
        FolderChoices = selected == null ? [] :
            new[] { new FolderChoice(null, "(collection root)") }
                .Concat(selected.Folders.Select(f => new FolderChoice(f, FolderTree.PathOf(selected, f)))).ToList();
        selectedFolder = FolderChoices.FirstOrDefault(c => c.Folder != null && c.Folder == preselected) ?? FolderChoices.FirstOrDefault();
        Raise(nameof(FolderChoices));
        Raise(nameof(SelectedFolder));
    }
}
