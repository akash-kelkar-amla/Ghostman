using CommunityToolkit.Mvvm.ComponentModel;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>A place in the chosen collection a request can be saved to: a folder, or the collection itself when <see cref="Folder"/> is null.</summary>
public record FolderChoice(Folder? Folder, string Label)
{
    public override string ToString() => Label;   // what screen readers and UI Automation call the item
}

/// <summary>State and validity rule of the "save request" dialog.</summary>
public partial class SaveRequestViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    string name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyPropertyChangedFor(nameof(CanPickFolder))]
    string newCollectionName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    Collection? selectedCollection;

    [ObservableProperty]
    FolderChoice? selectedFolder;

    public SaveRequestViewModel(IReadOnlyList<Collection> collections, Collection? preselected, string name, Folder? preselectedFolder = null)
    {
        Collections = collections;
        this.name = name;
        selectedCollection = preselected != null && collections.Contains(preselected) ? preselected : collections.FirstOrDefault();
        LoadFolders(preselectedFolder);
    }

    public IReadOnlyList<Collection> Collections { get; }

    partial void OnSelectedCollectionChanged(Collection? value)
    {
        LoadFolders(null);
    }

    /// <summary>The collection itself, then each of its folders by path.</summary>
    public IReadOnlyList<FolderChoice> FolderChoices { get; private set; } = [];

    /// <summary>A new collection has no folders yet, so the picker only applies to an existing one.</summary>
    public bool CanPickFolder => NewCollectionName.Trim() == "";

    /// <summary>The folder to save into, or null for the collection itself (always null when a new collection is created).</summary>
    public Folder? TargetFolder => CanPickFolder ? SelectedFolder?.Folder : null;

    public bool CanSave => Name.Trim() != "" && (NewCollectionName.Trim() != "" || SelectedCollection != null);

    void LoadFolders(Folder? preselected)
    {
        FolderChoices = SelectedCollection == null ? [] :
            new[] { new FolderChoice(null, "(collection root)") }
                .Concat(SelectedCollection.Folders.Select(f => new FolderChoice(f, FolderTree.PathOf(SelectedCollection, f)))).ToList();
        SelectedFolder = FolderChoices.FirstOrDefault(c => c.Folder != null && c.Folder == preselected) ?? FolderChoices.FirstOrDefault();
        OnPropertyChanged(nameof(FolderChoices));
        OnPropertyChanged(nameof(SelectedFolder));
    }
}
