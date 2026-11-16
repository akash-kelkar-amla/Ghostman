using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using Ghostman.Mvvm;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;

namespace Ghostman.ViewModels;

public class CollectionsViewModel : ObservableObject
{
    Collection? current;         // collection that Save writes into
    Folder? currentFolder;       // folder inside it that Save defaults to (null = the collection itself)
    object? selected;
    IReadOnlyList<MoveTarget> moveTargets = [];
    string newName = "", notice = "", filter = "";

    public CollectionsViewModel(ObservableCollection<Collection> items)
    {
        Items = items;
        AddCommand = new(Add);
        DeleteCommand = new(Delete);
        ImportCommand = new(Import);
        ExportCommand = new(o => Export(o as Collection));
        RenameCommand = new(Rename);
        DuplicateCommand = new(Duplicate);
        MoveCommand = new(MoveTo);
        NewFolderCommand = new(NewFolder);
        NewFolderInCommand = new(c => NewFolderIn(c));
        NewCollectionCommand = new(NewCollection);
        SortCommand = new(SortRequests);
        ShareCommand = new(() => { if (Selected is Collection c) ShareRequested?.Invoke(c); });
        SettingsCommand = new(() => { if (Selected is IRequestParent parent && OwnerOf(parent) is { } owner) SettingsRequested?.Invoke(owner, parent); });
        ClearFilterCommand = new(() => Filter = "");
        Items.CollectionChanged += (_, e) =>
        {
            moveTargets = ComputeMoveTargets();
            Raise(nameof(CanMove));
            Raise(nameof(MoveTargets));
            if (e.NewItems != null) foreach (Collection c in e.NewItems) Track(c);
            RefreshFilter();
        };
        foreach (var c in Items) Track(c);
        RefreshFilter();
    }

    public ObservableCollection<Collection> Items { get; }

    /// <summary>
    /// What the tree lists: every collection, or while filtering only those with a matching request. Kept in step with
    /// <see cref="Items"/> and the filter here, so no front end needs a filtering view of its own (ADR 0032). Anything
    /// else that lists collections (move targets, the save dialog) binds to <see cref="Items"/> and shows them all.
    /// </summary>
    public ObservableCollection<Collection> VisibleItems { get; } = new();
    public string NewName { get => newName; set => Set(ref newName, value); }
    public RelayCommand AddCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand RenameCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand<MoveTarget> MoveCommand { get; }
    public RelayCommand NewFolderCommand { get; }
    /// <summary>New folder at the root of the given collection (the sidebar's New menu).</summary>
    public RelayCommand<Collection> NewFolderInCommand { get; }
    /// <summary>Asks for a name and adds a collection (the sidebar's New menu).</summary>
    public RelayCommand NewCollectionCommand { get; }

    /// <summary>Set by the view: asks for a new collection's name; null when cancelled.</summary>
    public Func<string?>? AskCollectionName { get; set; }

    void NewCollection()
    {
        var name = AskCollectionName?.Invoke()?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        Create(UniqueName(name, Items.Select(c => c.Name))).IsExpanded = true;
    }
    public RelayCommand<RequestSort> SortCommand { get; }
    public RelayCommand ClearFilterCommand { get; }
    public RelayCommand ShareCommand { get; }

    /// <summary>Raised when the user asks to share a collection (its context menu); the owner opens the Share dialog.</summary>
    public event Action<Collection>? ShareRequested;

    /// <summary>Opens the auth and scripts of the selected collection or folder, and a collection's variables (its context menu, ADR 0036): the collection it is in, and itself.</summary>
    public RelayCommand SettingsCommand { get; }
    public event Action<Collection, IRequestParent>? SettingsRequested;

    /// <summary>Case-insensitive text a request name must contain to be listed; empty shows everything.</summary>
    public string Filter
    {
        get => filter;
        set { if (Set(ref filter, value)) RefreshFilter(); }
    }

    public bool IsFiltering => filter.Trim() != "";

    /// <summary>How many requests match the filter, across all collections.</summary>
    public int MatchCount => Items.Sum(c => c.Requests.Count(Matches));

    /// <summary>True when a collection (not a request or folder) is selected; only collections can be sorted or shared.</summary>
    public bool IsCollectionSelected => selected is Collection;
    public bool IsFolderSelected => selected is Folder;
    public bool IsRequestSelected => selected is RequestDef;

    /// <summary>A new folder can go in a selected collection or folder.</summary>
    public bool CanCreateFolder => selected is Collection or Folder;

    /// <summary>Set by the view: asks for the name of a new folder; null when cancelled.</summary>
    public Func<string?>? AskFolderName { get; set; }

    /// <summary>Set by the view: asked before deleting a folder that has requests or folders in it (the folder, how many items it holds); false keeps it.</summary>
    public Func<Folder, int, bool>? ConfirmDeleteFolder { get; set; }

    /// <summary>Set by the view: asks user to type the collection name to confirm deletion; returns the entered text or null if cancelled.</summary>
    public Func<Collection, string?>? ConfirmDeleteCollection { get; set; }

    /// <summary>Alias for ConfirmDeleteCollection.</summary>
    public Func<Collection, string?>? AskConfirmDeleteCollection
    {
        get => ConfirmDeleteCollection;
        set => ConfirmDeleteCollection = value;
    }

    /// <summary>Set by the view: takes the current name, returns the new one or null when cancelled.</summary>
    public Func<string, string?>? AskRename { get; set; }

    /// <summary>Raised after a request is renamed so open tabs can follow (request, old name).</summary>
    public event Action<RequestDef, string>? RequestRenamed;

    /// <summary>Set by the view: lets the user pick a Postman file to import; null when cancelled.</summary>
    public Func<string?>? AskImportPath { get; set; }


    /// <summary>Set by the view: takes a suggested file name, returns where to export; null when cancelled.</summary>
    public Func<string, string?>? AskExportPath { get; set; }

    /// <summary>One-line result of the last import or export, including anything that could not be carried over.</summary>
    public string Notice { get => notice; private set => Set(ref notice, value); }
    public event Action<RequestDef>? RequestOpened;

    /// <summary>The tree's selected node: a collection, a folder or a request.</summary>
    public object? Selected
    {
        get => selected;
        set
        {
            if (ReferenceEquals(selected, value)) return;
            selected = value;
            moveTargets = ComputeMoveTargets();
            Raise();
            Raise(nameof(CanMove));
            Raise(nameof(MoveTargets));
            Raise(nameof(IsCollectionSelected));
            Raise(nameof(IsFolderSelected));
            Raise(nameof(IsRequestSelected));
            Raise(nameof(CanCreateFolder));
        }
    }

    /// <summary>True when the selected request or folder could go somewhere else.</summary>
    public bool CanMove => moveTargets.Count > 0;

    /// <summary>
    /// Where the selected item can go. A request: the root and every folder of every collection except where it is now.
    /// A folder: the root and every folder of its own collection except itself, what is inside it, and where it is now.
    /// </summary>
    public IReadOnlyList<MoveTarget> MoveTargets => moveTargets;

    IReadOnlyList<MoveTarget> ComputeMoveTargets() => selected switch
    {
        RequestDef r when OwnerOf(r) is { } home =>
            Items.SelectMany(c => Targets(c)).Where(t => !(t.Collection == home && t.Folder?.Id == r.FolderId)).ToList(),
        Folder f when OwnerOf(f) is { } home =>
            Targets(home).Where(t => home.CanMoveFolder(f, t.Folder) && t.Folder?.Id != f.ParentId).ToList(),
        _ => [],
    };

    // The collection's root, then each of its folders by path.
    static IEnumerable<MoveTarget> Targets(Collection c)
    {
        var paths = FolderTree.FolderPathsOf(c);
        yield return new MoveTarget(c, null, c.Name);
        foreach (var f in c.Folders)
            if (paths.TryGetValue(f.Id, out var path))
                yield return new MoveTarget(c, f, $"{c.Name} / {path}");
    }

    public void OnSelectionChanged(object? node)
    {
        Selected = node;
        switch (node)
        {
            case Collection c: current = c; currentFolder = null; break;
            case Folder f: current = OwnerOf(f); currentFolder = f; break;
            case RequestDef r:
                current = OwnerOf(r);
                currentFolder = r.FolderId is { } id ? current?.Folders.FirstOrDefault(x => x.Id == id) : null;
                RequestOpened?.Invoke(r);
                break;
            case SavedResponse s when OwnerOfExample(s) is { } owner:
                current = OwnerOf(owner);
                currentFolder = owner.FolderId is { } fid ? current?.Folders.FirstOrDefault(x => x.Id == fid) : null;
                ExampleOpened?.Invoke(owner, s);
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

    void Import()
    {
        var path = AskImportPath?.Invoke();
        if (path == null) return;
        try
        {
            var result = PostmanImporter.Import(File.ReadAllText(path));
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

    void Export(Collection? target = null)
    {
        var collection = target ?? (Selected as Collection) ?? Current;
        if (collection == null) { Notice = "Select a collection to export."; return; }
        var path = AskExportPath?.Invoke(FileNameFor(collection.Name));
        if (path == null) return;
        try
        {
            using var file = File.Create(path);
            PostmanExporter.Export(collection, file);
            Notice = $"Exported \"{collection.Name}\" to {path}";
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

    // The tree shows Collection.Children, which FolderTree derives from the flat request and folder lists (ADR 0021).
    // It is rebuilt whenever those lists change, whenever something that decides where an item sits changes
    // (a request's FolderId, a folder's ParentId), and when the filter changes; the lists themselves, and every
    // command that works on them, stay complete while filtering.
    void Track(Collection collection)
    {
        PropertyChangedEventHandler onItem = (_, e) =>
        {
            if (e.PropertyName is "FolderId" or "ParentId" or "" or null) Rebuild(collection);
            else if (e.PropertyName == nameof(Folder.Name)) TreeChanged?.Invoke();
        };
        void Hook(System.Collections.IEnumerable items) { foreach (INotifyPropertyChanged i in items) i.PropertyChanged += onItem; }
        void Unhook(System.Collections.IEnumerable items) { foreach (INotifyPropertyChanged i in items) i.PropertyChanged -= onItem; }

        Hook(collection.Requests);
        Hook(collection.Folders);
        System.Collections.Specialized.NotifyCollectionChangedEventHandler changed = (_, e) =>
        {
            if (e.OldItems != null) Unhook(e.OldItems);
            if (e.NewItems != null) Hook(e.NewItems);
            RefreshFilter();
        };
        collection.Requests.CollectionChanged += changed;
        collection.Folders.CollectionChanged += changed;
        Rebuild(collection);
    }

    void Rebuild(Collection collection)
    {
        FolderTree.Rebuild(collection, IsFiltering ? Matches : null);
        TreeChanged?.Invoke();
    }

    /// <summary>Raised when an item moves, is added or removed, or a collection, folder or request is renamed - where a request sits, or what its path reads, may have changed.</summary>
    public event Action? TreeChanged;

    bool Matches(RequestDef request) => !IsFiltering || request.Name.Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase);

    void RefreshFilter()
    {
        Raise(nameof(IsFiltering));
        Raise(nameof(MatchCount));
        foreach (var c in Items) Rebuild(c);
        FolderTree.SyncList(VisibleItems, Items.Where(c => !IsFiltering || c.Requests.Any(Matches)).ToList());
    }

    void Rename()
    {
        switch (Selected)
        {
            case Collection c when Ask(c.Name) is { } name:
                c.Name = name;
                TreeChanged?.Invoke();
                break;
            case Folder f when Ask(f.Name) is { } name:
                f.Name = name;
                break;
            case RequestDef r when Ask(r.Name) is { } name:
                var old = r.Name;
                r.Name = name;
                RequestRenamed?.Invoke(r, old);
                RefreshFilter();
                break;
            case SavedResponse s when OwnerOfExample(s) is { } owner && Ask(s.Name) is { } name:
                s.Name = name;
                break;
        }
    }

    // The trimmed new name, or null when cancelled, blank or unchanged.
    string? Ask(string current)
    {
        var name = AskRename?.Invoke(current)?.Trim();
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

    void NewFolder()
    {
        var (collection, parent) = Selected switch
        {
            Collection c => (c, (Folder?)null),
            Folder f => (OwnerOf(f), f),
            _ => (null, null),
        };
        if (collection != null) NewFolderIn(collection, parent);
    }

    /// <summary>Asks for a name and adds a folder to <paramref name="collection"/>, inside <paramref name="parent"/> or at its root.</summary>
    public void NewFolderIn(Collection collection, Folder? parent = null)
    {
        var name = AskFolderName?.Invoke()?.Trim();
        if (string.IsNullOrEmpty(name)) return;
        collection.AddFolder(UniqueName(name, collection.Folders.Where(f => f.ParentId == parent?.Id).Select(f => f.Name)), parent);
        if (parent != null) parent.IsExpanded = true;   // so the new folder is visible
        collection.IsExpanded = true;
    }

    /// <summary>Checks whether <paramref name="source"/> can be dropped onto <paramref name="target"/>.</summary>
    public bool CanDrop(object? source, object? target)
    {
        if (source == null || target == null) return false;
        if (ReferenceEquals(source, target)) return false;

        switch (source)
        {
            case RequestDef r when OwnerOf(r) is { } from:
                return target switch
                {
                    Collection c => Items.Contains(c),
                    Folder f => OwnerOf(f) is { } targetC && Items.Contains(targetC),
                    RequestDef targetR => !ReferenceEquals(r, targetR) && OwnerOf(targetR) is { } targetC && Items.Contains(targetC),
                    _ => false,
                };

            case Folder f when OwnerOf(f) is { } from:
                return target switch
                {
                    Collection c => c == from,
                    Folder targetF => OwnerOf(targetF) == from && from.CanMoveFolder(f, targetF),
                    _ => false,
                };

            default:
                return false;
        }
    }

    /// <summary>
    /// Attempts to drop <paramref name="source"/> onto <paramref name="target"/> according to the drag-and-drop validation rules.
    /// Returns true if moved; false if disallowed or invalid.
    /// </summary>
    public bool TryDrop(object? source, object? target)
    {
        if (!CanDrop(source, target)) return false;

        switch (source)
        {
            case RequestDef r when OwnerOf(r) is { } from:
                Collection? targetCollection = null;
                Folder? targetFolder = null;
                RequestDef? targetRequest = null;

                switch (target)
                {
                    case Collection c:
                        targetCollection = c;
                        targetFolder = null;
                        break;
                    case Folder f:
                        targetCollection = OwnerOf(f);
                        targetFolder = f;
                        break;
                    case RequestDef tr:
                        targetCollection = OwnerOf(tr);
                        targetFolder = tr.FolderId is { } fid ? targetCollection?.Folders.FirstOrDefault(x => x.Id == fid) : null;
                        targetRequest = tr;
                        break;
                    default:
                        return false;
                }

                if (targetCollection == null || !Items.Contains(targetCollection)) return false;

                if (from == targetCollection)
                {
                    if (!from.MoveRequest(r, targetFolder)) return false;

                    if (targetRequest != null)
                    {
                        var oldIndex = targetCollection.Requests.IndexOf(r);
                        var newIndex = targetCollection.Requests.IndexOf(targetRequest);
                        if (oldIndex >= 0 && newIndex >= 0 && oldIndex != newIndex)
                        {
                            targetCollection.Requests.Move(oldIndex, newIndex);
                        }
                    }
                }
                else
                {
                    from.RemoveRequest(r);
                    r.ResetIdentity();
                    r.FolderId = targetFolder?.Id;
                    if (targetRequest != null)
                    {
                        var targetIndex = targetCollection.Requests.IndexOf(targetRequest);
                        if (targetIndex >= 0)
                            targetCollection.Requests.Insert(targetIndex, r);
                        else
                            targetCollection.Requests.Add(r);
                    }
                    else
                    {
                        targetCollection.Requests.Add(r);
                    }
                }

                if (targetFolder != null) targetFolder.IsExpanded = true;
                targetCollection.IsExpanded = true;
                current = targetCollection;
                currentFolder = targetFolder;
                moveTargets = ComputeMoveTargets();
                Raise(nameof(MoveTargets));
                Raise(nameof(CanMove));
                return true;

            case Folder f when OwnerOf(f) is { } from:
                switch (target)
                {
                    case Collection c when c == from:
                        if (!from.MoveFolder(f, null)) return false;
                        break;
                    case Folder targetF when OwnerOf(targetF) == from:
                        if (!from.MoveFolder(f, targetF)) return false;
                        targetF.IsExpanded = true;
                        break;
                    default:
                        return false;
                }

                from.IsExpanded = true;
                current = from;
                currentFolder = target as Folder;
                moveTargets = ComputeMoveTargets();
                Raise(nameof(MoveTargets));
                Raise(nameof(CanMove));
                return true;

            default:
                return false;
        }
    }

    // Moves the selected request or folder itself (not a copy), so tabs that have it open stay linked to it.
    // A folder only moves within its own collection (ADR 0021).
    void MoveTo(MoveTarget target)
    {
        if (selected == null) return;
        TryDrop(selected, (object?)target.Folder ?? target.Collection);
    }

    // Reorders the selected collection's requests in place (so the tree and open tabs keep their items).
    // The sort is stable and the new order is what gets saved.
    void SortRequests(RequestSort mode)
    {
        if (Selected is not Collection collection) return;

        var names = StringComparer.CurrentCultureIgnoreCase;
        IOrderedEnumerable<RequestDef> sorted = mode switch
        {
            RequestSort.NameAscending => collection.Requests.OrderBy(r => r.Name, names),
            RequestSort.NameDescending => collection.Requests.OrderByDescending(r => r.Name, names),
            _ => collection.Requests.OrderBy(r => MethodRank(r.Method)).ThenBy(r => r.Name, names),
        };

        Reorder(collection.Requests, sorted.ToList());
        if (mode != RequestSort.Method)   // folders sort by name only
            Reorder(collection.Folders, (mode == RequestSort.NameAscending
                ? collection.Folders.OrderBy(f => f.Name, names) : collection.Folders.OrderByDescending(f => f.Name, names)).ToList());
    }

    static void Reorder<T>(ObservableCollection<T> list, List<T> target)
    {
        for (var i = 0; i < target.Count; i++)
        {
            var at = list.IndexOf(target[i]);
            if (at != i) list.Move(at, i);
        }
    }

    // Unknown methods go after the standard ones.
    static int MethodRank(string method)
    {
        var rank = Array.IndexOf(RequestEditorViewModel.Methods, method.ToUpperInvariant());
        return rank < 0 ? RequestEditorViewModel.Methods.Length : rank;
    }

    void Delete()
    {
        switch (Selected)
        {
            case Collection { IsShared: true }:
                // Removing it here would only bring it back at the next sync; stopping or leaving is the Share dialog's job.
                Notice = "This collection is shared. Right-click it, choose Share..., then stop sharing or leave first.";
                return;
            case Collection c:
                if (ConfirmDeleteCollection != null && ConfirmDeleteCollection(c) != c.Name) return;
                Items.Remove(c);
                break;
            case RequestDef r: Items.First(c => c.Requests.Contains(r)).RemoveRequest(r); break;
            case SavedResponse s when OwnerOfExample(s) is { } owner:
                owner.SavedResponses.Remove(s);
                ExampleDeleted?.Invoke(owner, s);
                break;
            case Folder f when OwnerOf(f) is { } owner:
                var inside = FolderTree.SelfAndDescendants(owner, f).Select(x => x.Id).ToHashSet();
                var count = inside.Count - 1 + owner.Requests.Count(r => r.FolderId is { } id && inside.Contains(id));
                if (count > 0 && ConfirmDeleteFolder?.Invoke(f, count) == false) return;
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
