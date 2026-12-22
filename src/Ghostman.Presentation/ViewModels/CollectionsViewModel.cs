using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;
using Ghostman.Core.Storage;

namespace Ghostman.ViewModels;

public partial class CollectionsViewModel : ObservableObject
{
    readonly CollectionTreeFilter treeFilter;
    readonly CollectionOrganizer organizer;
    readonly IFileSystem fileSystem;
    Collection? current;         // collection that Save writes into
    Folder? currentFolder;       // folder inside it that Save defaults to (null = the collection itself)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMove))]
    [NotifyPropertyChangedFor(nameof(MoveTargets))]
    [NotifyPropertyChangedFor(nameof(IsCollectionSelected))]
    [NotifyPropertyChangedFor(nameof(IsFolderSelected))]
    [NotifyPropertyChangedFor(nameof(IsRequestSelected))]
    [NotifyPropertyChangedFor(nameof(CanCreateFolder))]
    object? selected;

    [ObservableProperty]
    string newName = "";

    [ObservableProperty]
    string notice = "";

    [ObservableProperty]
    string filter = "";

    partial void OnFilterChanged(string value)
    {
        treeFilter.Filter = value;
    }

    public CollectionsViewModel(ObservableCollection<Collection> items, IFileSystem? fileSystem = null)
    {
        Items = items;
        this.fileSystem = fileSystem ?? PhysicalFileSystem.Instance;
        treeFilter = new CollectionTreeFilter(items);
        treeFilter.TreeChanged += () => TreeChanged?.Invoke();
        treeFilter.FilterStateChanged += () =>
        {
            OnPropertyChanged(nameof(IsFiltering));
            OnPropertyChanged(nameof(MatchCount));
        };
        organizer = new CollectionOrganizer(items, OwnerOf, (col, folder) =>
        {
            current = col;
            currentFolder = folder;
            OnPropertyChanged(nameof(MoveTargets));
            OnPropertyChanged(nameof(CanMove));
        });

        AddCommand = new(Add);
        DeleteCommand = new(DeleteAsync);
        ImportCommand = new(ImportAsync);
        ExportCommand = new(o => ExportAsync(o as Collection));
        RenameCommand = new(RenameAsync);
        DuplicateCommand = new(Duplicate);
        MoveCommand = new(o => { if (o is MoveTarget t) MoveTo(t); }, o => o is MoveTarget);
        NewFolderCommand = new(NewFolderAsync);
        NewFolderInCommand = new(o => o is Collection c ? NewFolderInAsync(c) : Task.CompletedTask, o => o is Collection);
        NewCollectionCommand = new(NewCollectionAsync);
        SortCommand = new(o => { if (o is RequestSort s) SortRequests(s); }, o => o is RequestSort);
        ShareCommand = new(() => { if (Selected is Collection c) ShareRequested?.Invoke(c); });
        SettingsCommand = new(() => { if (Selected is IRequestParent parent && OwnerOf(parent) is { } owner) SettingsRequested?.Invoke(owner, parent); });
        RunCommand = new(() => { if (Selected is IRequestParent parent && OwnerOf(parent) is { } owner) RunRequested?.Invoke(owner, parent); });
        ViewDocumentationCommand = new(() => RequestDocumentation(autoGenerate: false));
        OpenMockServerCommand = new(RequestMockServer);
        GenerateDocumentationCommand = new(() => RequestDocumentation(autoGenerate: true));
        OpenAiTestRunnerCommand = new(() => RequestAiTests(autoGenerate: false));
        GenerateAiTestsCommand = new(() => RequestAiTests(autoGenerate: true));
        ClearFilterCommand = new(() => Filter = "");
        Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(MoveTargets));
    }

    public ObservableCollection<Collection> Items { get; }

    /// <summary>
    /// What the tree lists: every collection, or while filtering only those with a matching request. Kept in step with
    /// <see cref="Items"/> and the filter here, so no front end needs a filtering view of its own (ADR 0032). Anything
    /// else that lists collections (move targets, the save dialog) binds to <see cref="Items"/> and shows them all.
    /// </summary>
    public ObservableCollection<Collection> VisibleItems => treeFilter.VisibleItems;

    /// <summary>Optional collection-level scope filter (e.g. active team context, ADR 0089).</summary>
    public Func<Collection, bool>? ScopeFilter
    {
        get => treeFilter.ScopeFilter;
        set => treeFilter.ScopeFilter = value;
    }

    /// <summary>Re-evaluates <see cref="VisibleItems"/> against the current <see cref="ScopeFilter"/> and <see cref="Filter"/>.</summary>
    public void RefreshScope() => treeFilter.Refresh();

    /// <summary>Raised after the user creates a new collection via <see cref="NewCollectionCommand"/>.</summary>
    public event Action<Collection>? CollectionCreated;
    public RelayCommand AddCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }
    public AsyncRelayCommand ImportCommand { get; }
    public AsyncRelayCommand<object?> ExportCommand { get; }
    public AsyncRelayCommand RenameCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand<object?> MoveCommand { get; }
    public AsyncRelayCommand NewFolderCommand { get; }
    /// <summary>New folder at the root of the given collection (the sidebar's New menu).</summary>
    public AsyncRelayCommand<object?> NewFolderInCommand { get; }
    /// <summary>Asks for a name and adds a collection (the sidebar's New menu).</summary>
    public AsyncRelayCommand NewCollectionCommand { get; }

    /// <summary>Set by the view: asks for a new collection's name; null when cancelled.</summary>
    public Func<Task<string?>>? AskCollectionName { get; set; }

    async Task NewCollectionAsync()
    {
        var name = (AskCollectionName != null ? await AskCollectionName() : null)?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        var created = Create(UniqueName(name, Items.Select(c => c.Name)));
        created.IsExpanded = true;
        CollectionCreated?.Invoke(created);
    }
    public RelayCommand<object?> SortCommand { get; }
    public RelayCommand ClearFilterCommand { get; }
    public RelayCommand ShareCommand { get; }

    /// <summary>Raised when the user asks to share a collection (its context menu); the owner opens the Share dialog.</summary>
    public event Action<Collection>? ShareRequested;

    /// <summary>Opens the auth and scripts of the selected collection or folder, and a collection's variables (its context menu, ADR 0036): the collection it is in, and itself.</summary>
    public RelayCommand SettingsCommand { get; }
    public event Action<Collection, IRequestParent>? SettingsRequested;

    /// <summary>Opens the Collection Runner for the selected collection or folder.</summary>
    public RelayCommand RunCommand { get; }
    public event Action<Collection, IRequestParent>? RunRequested;

    /// <summary>Opens the local mock server tab for the selected collection (ADR 0081).</summary>
    public RelayCommand OpenMockServerCommand { get; }
    public event Action<Collection>? MockServerRequested;

    void RequestMockServer()
    {
        if (Selected is Collection col)
            MockServerRequested?.Invoke(col);
        else if (Selected != null && OwnerOf(Selected) is { } owner)
            MockServerRequested?.Invoke(owner);
    }

    /// <summary>Opens or AI-generates documentation for the selected collection, folder, or request.</summary>
    public RelayCommand ViewDocumentationCommand { get; }
    public RelayCommand GenerateDocumentationCommand { get; }
    public event Action<Collection, object, bool>? DocumentationRequested;

    void RequestDocumentation(bool autoGenerate)
    {
        if (Selected is IRequestParent parent && OwnerOf(parent) is { } owner)
            DocumentationRequested?.Invoke(owner, parent, autoGenerate);
        else if (Selected is RequestDef req && OwnerOf(req) is { } reqOwner)
            DocumentationRequested?.Invoke(reqOwner, req, autoGenerate);
    }

    /// <summary>Opens the AI Test Generator &amp; Runner or generates AI tests for the selected collection, folder, or request.</summary>
    public RelayCommand OpenAiTestRunnerCommand { get; }
    public RelayCommand GenerateAiTestsCommand { get; }
    public event Action<Collection, object, bool>? AiTestsRequested;

    void RequestAiTests(bool autoGenerate)
    {
        if (Selected is IRequestParent parent && OwnerOf(parent) is { } owner)
            AiTestsRequested?.Invoke(owner, parent, autoGenerate);
        else if (Selected is RequestDef req && OwnerOf(req) is { } reqOwner)
            AiTestsRequested?.Invoke(reqOwner, req, autoGenerate);
    }

    public bool IsFiltering => treeFilter.IsFiltering;

    /// <summary>How many requests match the filter, across all collections.</summary>
    public int MatchCount => treeFilter.MatchCount;

    /// <summary>True when a collection (not a request or folder) is selected; only collections can be sorted or shared.</summary>
    public bool IsCollectionSelected => Selected is Collection;
    public bool IsFolderSelected => Selected is Folder;
    public bool IsRequestSelected => Selected is RequestDef;

    /// <summary>A new folder can go in a selected collection or folder.</summary>
    public bool CanCreateFolder => Selected is Collection or Folder;

    /// <summary>Set by the view: asks for the name of a new folder; null when cancelled.</summary>
    public Func<Task<string?>>? AskFolderName { get; set; }

    /// <summary>Set by the view: asked before deleting a folder that has requests or folders in it (the folder, how many items it holds); false keeps it.</summary>
    public Func<Folder, int, Task<bool>>? ConfirmDeleteFolder { get; set; }

    /// <summary>Set by the view: asked before deleting a request (#47); false keeps it.</summary>
    public Func<RequestDef, Task<bool>>? ConfirmDeleteRequest { get; set; }

    /// <summary>Set by the view: asks user to type the collection name to confirm deletion; returns the entered text or null if cancelled.</summary>
    public Func<Collection, Task<string?>>? ConfirmDeleteCollection { get; set; }

    /// <summary>Alias for ConfirmDeleteCollection.</summary>
    public Func<Collection, Task<string?>>? AskConfirmDeleteCollection
    {
        get => ConfirmDeleteCollection;
        set => ConfirmDeleteCollection = value;
    }

    /// <summary>Set by the view: takes the current name, returns the new one or null when cancelled.</summary>
    public Func<string, Task<string?>>? AskRename { get; set; }

    /// <summary>Raised after a request is renamed so open tabs can follow (request, old name).</summary>
    public event Action<RequestDef, string>? RequestRenamed;

    /// <summary>Set by the view: lets the user pick a Postman file to import; null when cancelled.</summary>
    public Func<Task<string?>>? AskImportPath { get; set; }


    /// <summary>Set by the view: takes a suggested file name, returns where to export; null when cancelled.</summary>
    public Func<string, Task<string?>>? AskExportPath { get; set; }

    public event Action<RequestDef>? RequestOpened;

    /// <summary>True when the selected request or folder could go somewhere else.</summary>
    public bool CanMove => MoveTargets.Count > 0;

    /// <summary>
    /// Where the selected item can go. A request: the root and every folder of every collection except where it is now.
    /// A folder: the root and every folder of its own collection except itself, what is inside it, and where it is now.
    /// </summary>
    public IReadOnlyList<MoveTarget> MoveTargets => organizer.MoveTargets(Selected);

    public void OnSelectionChanged(object? node, bool openTab = true)
    {
        Selected = node;
        switch (node)
        {
            case Collection c:
                current = c; currentFolder = null;
                if (openTab) SettingsRequested?.Invoke(c, c);
                break;
            case Folder f:
                current = OwnerOf(f); currentFolder = f; f.ChangedBy = null; // selecting it is seeing the change (#65)
                if (openTab && current != null) SettingsRequested?.Invoke(current, f);
                break;
            case RequestDef r:
                current = OwnerOf(r);
                currentFolder = r.FolderId is { } id ? current?.Folders.FirstOrDefault(x => x.Id == id) : null;
                if (openTab) RequestOpened?.Invoke(r);
                break;
            case SavedResponse s when OwnerOfExample(s) is { } owner:
                current = OwnerOf(owner);
                currentFolder = owner.FolderId is { } fid ? current?.Folders.FirstOrDefault(x => x.Id == fid) : null;
                if (openTab) ExampleOpened?.Invoke(owner, s);
                break;
        }
    }

    /// <summary>A saved response (example) under a request was picked in the tree: open the request showing it.</summary>
    public event Action<RequestDef, SavedResponse>? ExampleOpened;

    /// <summary>An example was deleted from the tree; open tabs showing it move on.</summary>
    public event Action<RequestDef, SavedResponse>? ExampleDeleted;

    /// <summary>The stored request a saved response (example) belongs to.</summary>
    RequestDef? OwnerOfExample(SavedResponse s) => Items.SelectMany(c => c.Requests).FirstOrDefault(r => r.SavedResponses.Contains(s));

    /// <summary>The collection that holds a request or folder.</summary>
    public Collection? OwnerOf(object item) => item switch
    {
        RequestDef r => Items.FirstOrDefault(c => c.Requests.Contains(r)),
        Folder f => Items.FirstOrDefault(c => c.Folders.Contains(f)),
        Collection c => Items.Contains(c) ? c : null,
        _ => null,
    };

    /// <summary>The folder last selected in the tree (or the one holding the selected request); null = the collection itself. Save defaults to it.</summary>
    public Folder? CurrentFolder => currentFolder != null && Current?.Folders.Contains(currentFolder) == true ? currentFolder : null;

    /// <summary>The collection last selected in the tree (or the parent of the selected request), if it still exists.</summary>
    public Collection? Current => current != null && Items.Contains(current) ? current : null;

    public bool IsStored(RequestDef? request) => request != null && Items.Any(c => c.Requests.Contains(request));

    /// <summary>Updates <paramref name="origin"/> in place with the edited copy (so tabs, the tree and a running sync keep the same object). Returns it, or null if origin is not stored anywhere.</summary>
    public RequestDef? Overwrite(RequestDef copy, RequestDef? origin)
    {
        if (origin == null || !IsStored(origin)) return null;
        copy.SavedResponses = origin.SavedResponses; // edits never touch the stored responses
        copy.FolderId = origin.FolderId;             // nor where it was moved to meanwhile
        origin.CopyFrom(copy);
        return origin;
    }

    public RequestDef AddTo(Collection target, RequestDef copy, Folder? folder = null)
    {
        copy.ResetIdentity(); // a new stored request, even when saved as a copy of one that already has an id
        copy.FolderId = folder != null && target.Folders.Contains(folder) ? folder.Id : null;
        target.Requests.Add(copy);
        current = target;
        currentFolder = folder;
        return copy;
    }

    public Collection Create(string name)
    {
        var collection = new Collection { Name = name.Trim() };
        Items.Add(collection);
        return collection;
    }

    /// <summary>Adds a collection made by the app under a name that is free, and opens it in the tree. Returns the name it got.</summary>
    public string Add(Collection collection)
    {
        collection.Name = UniqueName(collection.Name);
        Items.Add(collection);
        current = collection;
        collection.IsExpanded = true;
        CollectionCreated?.Invoke(collection);
        return collection.Name;
    }

    async Task ImportAsync()
    {
        var path = AskImportPath != null ? await AskImportPath() : null;
        if (path == null) return;
        try
        {
            var result = PostmanImporter.Import(fileSystem.ReadAllText(path));
            result.Collection.Name = UniqueName(result.Collection.Name);
            Items.Add(result.Collection);
            current = result.Collection;
            var warnings = result.Warnings.Count == 0 ? "" : " Skipped: " + string.Join("; ", result.Warnings) + ".";
            var vars = result.Collection.Variables.Count == 0 ? "" : $" {result.Collection.Variables.Count} collection variables.";
            Notice = $"Imported \"{result.Collection.Name}\" ({result.RequestCount} requests).{vars}{warnings}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PostmanFormatException)
        {
            Notice = $"Import failed: {e.Message}";
        }
    }

    async Task ExportAsync(Collection? target = null)
    {
        var collection = target ?? (Selected as Collection) ?? Current;
        if (collection == null) { Notice = "Select a collection to export."; return; }
        var path = AskExportPath != null ? await AskExportPath(FileNameFor(collection.Name)) : null;
        if (path == null) return;
        try
        {
            using var file = fileSystem.Create(path);
            PostmanExporter.Export(collection, file);
            var grpc = collection.Requests.Count(r => r.Kind == RequestKind.Grpc);   // Postman v2.1 has no gRPC form (ADR 0080)
            Notice = $"Exported \"{collection.Name}\" to {path}" + (grpc == 0 ? "" : $". Left out {grpc} gRPC request{(grpc == 1 ? "" : "s")}: Postman v2.1 has no gRPC form.");
            var graphQL = collection.Requests.Count(PostmanExporter.LosesGraphQLSettings);
            if (graphQL > 0) Notice += $". {graphQL} GraphQL request{(graphQL == 1 ? "" : "s")} went without upload files, schema source and subscription or persisted query settings: Postman v2.1 has no place for them.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = $"Export failed: {e.Message}";
        }
    }

    // "Name", then "Name (2)", "Name (3)"... so an import or copy never silently merges with or hides an existing one.
    string UniqueName(string name) => UniqueName(name, Items.Select(c => c.Name));

    internal static string UniqueName(string name, IEnumerable<string> taken)
    {
        var existing = taken.ToHashSet();
        var candidate = name;
        for (var n = 2; existing.Contains(candidate); n++) candidate = $"{name} ({n})";
        return candidate;
    }

    /// <summary>
    /// <paramref name="name"/> with every character replaced by '_' that some operating system refuses in a file name.
    /// The same on every system, so a file exported on macOS or Linux can be opened on Windows.
    /// </summary>
    internal static string SafeFileName(string name) =>
        string.Concat(name.Select(ch => ch < ' ' || "\"<>|:*?\\/".Contains(ch) ? '_' : ch));

    static string FileNameFor(string collectionName)
    {
        var safe = SafeFileName(collectionName).Trim();
        return (safe == "" ? "collection" : safe) + ".postman_collection.json";
    }

    void Add()
    {
        if (NewName.Trim() == "") return;
        Create(NewName);
        NewName = "";
    }

    /// <summary>Raised when an item moves, is added or removed, or a collection, folder or request is renamed - where a request sits, or what its path reads, may have changed.</summary>
    public event Action? TreeChanged;

    async Task RenameAsync()
    {
        switch (Selected)
        {
            case Collection c when await AskAsync(c.Name) is { } name:
                c.Name = name;
                break;
            case Folder f when await AskAsync(f.Name) is { } name:
                f.Name = name;
                break;
            case RequestDef r when await AskAsync(r.Name) is { } name:
                var old = r.Name;
                r.Name = name;
                RequestRenamed?.Invoke(r, old);
                break;
            case SavedResponse s when OwnerOfExample(s) is { } owner && await AskAsync(s.Name) is { } name:
                s.Name = name;
                break;
        }
    }

    // The trimmed new name, or null when cancelled, blank or unchanged.
    async Task<string?> AskAsync(string current)
    {
        var name = (AskRename != null ? await AskRename(current) : null)?.Trim();
        return string.IsNullOrEmpty(name) || name == current ? null : name;
    }

    void Duplicate()
    {
        switch (Selected)
        {
            case Collection c:
                var copy = c.Duplicate();
                copy.Name = UniqueName(c.Name + " (copy)");
                Items.Insert(Items.IndexOf(c) + 1, copy);
                break;
            case RequestDef r:
                var home = Items.First(x => x.Requests.Contains(r));
                var dup = r.Duplicate();
                dup.Name = UniqueName(r.Name + " (copy)", home.Requests.Where(x => x.FolderId == r.FolderId).Select(x => x.Name));
                home.Requests.Insert(home.Requests.IndexOf(r) + 1, dup);
                break;
            case Folder f when OwnerOf(f) is { } owner:
                owner.DuplicateFolder(f, UniqueName(f.Name + " (copy)", owner.Folders.Where(x => x.ParentId == f.ParentId).Select(x => x.Name)));
                break;
        }
    }

    async Task NewFolderAsync()
    {
        var (collection, parent) = Selected switch
        {
            Collection c => (c, (Folder?)null),
            Folder f => (OwnerOf(f), f),
            _ => (null, null),
        };
        if (collection != null) await NewFolderInAsync(collection, parent);
    }

    /// <summary>Asks for a name and adds a folder to <paramref name="collection"/>, inside <paramref name="parent"/> or at its root.</summary>
    public async Task NewFolderInAsync(Collection collection, Folder? parent = null)
    {
        var name = (AskFolderName != null ? await AskFolderName() : null)?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        collection.AddFolder(UniqueName(name, collection.Folders.Where(f => f.ParentId == parent?.Id).Select(f => f.Name)), parent);
        if (parent != null) parent.IsExpanded = true;   // so the new folder is visible
        collection.IsExpanded = true;
    }

    /// <summary>Checks whether <paramref name="source"/> can be dropped onto <paramref name="target"/>.</summary>
    public bool CanDrop(object? source, object? target) => organizer.CanDrop(source, target);

    /// <summary>
    /// Attempts to drop <paramref name="source"/> onto <paramref name="target"/> according to the drag-and-drop validation rules.
    /// Returns true if moved; false if disallowed or invalid.
    /// </summary>
    public bool TryDrop(object? source, object? target) => organizer.TryDrop(source, target);

    // Moves the selected request or folder itself (not a copy), so tabs that have it open stay linked to it.
    // A folder only moves within its own collection (ADR 0021).
    void MoveTo(MoveTarget target)
    {
        if (Selected == null) return;
        TryDrop(Selected, (object?)target.Folder ?? target.Collection);
    }

    void SortRequests(RequestSort mode)
    {
        if (Selected is Collection collection)
            CollectionOrganizer.SortRequests(collection, mode);
    }

    async Task DeleteAsync()
    {
        switch (Selected)
        {
            case Collection { IsShared: true }:
                // Removing it here would only bring it back at the next sync; stopping or leaving is the Share dialog's job.
                Notice = "This collection is shared. Right-click it, choose Share, then stop sharing or leave first.";
                return;
            case Collection c:
                if (ConfirmDeleteCollection != null && await ConfirmDeleteCollection(c) != c.Name) return;
                Items.Remove(c);
                break;
            case RequestDef r:
                if (ConfirmDeleteRequest != null && !await ConfirmDeleteRequest(r)) return;
                Items.First(c => c.Requests.Contains(r)).RemoveRequest(r);
                break;
            case SavedResponse s when OwnerOfExample(s) is { } owner:
                owner.SavedResponses.Remove(s);
                ExampleDeleted?.Invoke(owner, s);
                break;
            case Folder f when OwnerOf(f) is { } owner:
                var inside = FolderTree.SelfAndDescendants(owner, f).Select(x => x.Id).ToHashSet();
                var count = inside.Count - 1 + owner.Requests.Count(r => r.FolderId is { } id && inside.Contains(id));
                if (count > 0 && ConfirmDeleteFolder != null && !await ConfirmDeleteFolder(f, count)) return;
                owner.RemoveFolderTree(f);
                break;
        }
        current = null;
        currentFolder = null;
    }
}

/// <summary>A place a request or folder can be moved to: a folder of a collection, or the collection itself when <see cref="Folder"/> is null.</summary>
public record MoveTarget(Collection Collection, Folder? Folder, string Label)
{
    public override string ToString() => Label;
}
