using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Globalization;
using System.IO;
using Ghostman.Mvvm;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;

namespace Ghostman.ViewModels;

public class CollectionsViewModel : ObservableObject
{
    Collection? current;         // collection that Save writes into
    object? selected;
    string newName = "", notice = "", filter = "";

    public CollectionsViewModel(ObservableCollection<Collection> items)
    {
        Items = items;
        AddCommand = new(Add);
        DeleteCommand = new(Delete);
        ImportCommand = new(Import);
        ExportCommand = new(Export);
        RenameCommand = new(Rename);
        DuplicateCommand = new(Duplicate);
        MoveCommand = new(MoveTo);
        SortCommand = new(SortRequests);
        ShareCommand = new(() => { if (Selected is Collection c) ShareRequested?.Invoke(c); });
        ClearFilterCommand = new(() => Filter = "");
        Items.CollectionChanged += (_, e) =>
        {
            Raise(nameof(MoveTargets));
            if (e.NewItems != null) foreach (Collection c in e.NewItems) Track(c);
            RefreshFilter(refreshItems: false); // the bound view applies the filter to the Add/Remove itself; a Refresh here lists the item twice
        };
        // Set once, up front: assigning a view's Filter refreshes it, which mid-Add makes a bound tree list the new collection twice.
        CollectionViewSource.GetDefaultView(Items).Filter = o => !IsFiltering || ((Collection)o).Requests.Any(Matches);
        foreach (var c in Items) Track(c);
    }

    public ObservableCollection<Collection> Items { get; }
    public string NewName { get => newName; set => Set(ref newName, value); }
    public RelayCommand AddCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand RenameCommand { get; }
    public RelayCommand DuplicateCommand { get; }
    public RelayCommand<Collection> MoveCommand { get; }
    public RelayCommand<RequestSort> SortCommand { get; }
    public RelayCommand ClearFilterCommand { get; }
    public RelayCommand ShareCommand { get; }

    /// <summary>Raised when the user asks to share a collection (its context menu); the owner opens the Share dialog.</summary>
    public event Action<Collection>? ShareRequested;

    /// <summary>Case-insensitive text a request name must contain to be listed; empty shows everything.</summary>
    public string Filter
    {
        get => filter;
        set { if (Set(ref filter, value)) RefreshFilter(); }
    }

    public bool IsFiltering => filter.Trim() != "";

    /// <summary>How many requests match the filter, across all collections.</summary>
    public int MatchCount => Items.Sum(c => c.Requests.Count(Matches));

    /// <summary>True when a collection (not a request) is selected; only collections can be sorted.</summary>
    public bool IsCollectionSelected => selected is Collection;

    /// <summary>Set by the view: takes the current name, returns the new one or null when cancelled.</summary>
    public Func<string, string?>? AskRename { get; set; }

    /// <summary>Raised after a request is renamed so open tabs can follow (request, old name).</summary>
    public event Action<RequestDef, string>? RequestRenamed;

    /// <summary>Set by the view: lets the user pick a Postman file to import; null when cancelled.</summary>
    public Func<string?>? AskImportPath { get; set; }

    /// <summary>Raised when an imported collection brought variables; the owner turns them into an environment.</summary>
    public event Action<EnvironmentSet>? VariablesImported;

    /// <summary>Set by the view: takes a suggested file name, returns where to export; null when cancelled.</summary>
    public Func<string, string?>? AskExportPath { get; set; }

    /// <summary>One-line result of the last import or export, including anything that could not be carried over.</summary>
    public string Notice { get => notice; private set => Set(ref notice, value); }
    public event Action<RequestDef>? RequestOpened;

    /// <summary>The tree's selected node: a collection or a request.</summary>
    public object? Selected
    {
        get => selected;
        set { selected = value; Raise(); Raise(nameof(CanMove)); Raise(nameof(MoveTargets)); Raise(nameof(IsCollectionSelected)); }
    }

    /// <summary>True when the selected request could go to another collection.</summary>
    public bool CanMove => MoveTargets.Count > 0;

    /// <summary>Collections the selected request can be moved to: every one except the one it is in.</summary>
    public IReadOnlyList<Collection> MoveTargets =>
        selected is RequestDef r ? Items.Where(c => !c.Requests.Contains(r)).ToList() : [];

    public void OnSelectionChanged(object? node)
    {
        Selected = node;
        switch (node)
        {
            case Collection c: current = c; break;
            case RequestDef r:
                current = Items.First(c => c.Requests.Contains(r));
                RequestOpened?.Invoke(r);
                break;
        }
    }

    /// <summary>The collection last selected in the tree (or the parent of the selected request), if it still exists.</summary>
    public Collection? Current => current != null && Items.Contains(current) ? current : null;

    public bool IsStored(RequestDef? request) => request != null && Items.Any(c => c.Requests.Contains(request));

    /// <summary>Updates <paramref name="origin"/> in place with the edited copy (so tabs, the tree and a running sync keep the same object). Returns it, or null if origin is not stored anywhere.</summary>
    public RequestDef? Overwrite(RequestDef copy, RequestDef? origin)
    {
        if (origin == null || !IsStored(origin)) return null;
        copy.SavedResponses = origin.SavedResponses; // edits never touch the stored responses
        origin.CopyFrom(copy);
        return origin;
    }

    public RequestDef AddTo(Collection target, RequestDef copy)
    {
        copy.ResetIdentity(); // a new stored request, even when saved as a copy of one that already has an id
        target.Requests.Add(copy);
        current = target;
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
            if (result.Variables != null) VariablesImported?.Invoke(result.Variables);
            var warnings = result.Warnings.Count == 0 ? "" : " Skipped: " + string.Join("; ", result.Warnings) + ".";
            var vars = result.Variables == null ? "" : $" Variables added as an environment ({result.Variables.Vars.Count}).";
            Notice = $"Imported \"{result.Collection.Name}\" ({result.RequestCount} requests).{vars}{warnings}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PostmanFormatException)
        {
            Notice = $"Import failed: {e.Message}";
        }
    }

    void Export()
    {
        if (Current is not { } collection) { Notice = "Select a collection to export."; return; }
        var path = AskExportPath?.Invoke(FileNameFor(collection.Name));
        if (path == null) return;
        try
        {
            File.WriteAllText(path, PostmanExporter.Export(collection));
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

    static string FileNameFor(string collectionName)
    {
        var safe = string.Concat(collectionName.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();
        return (safe == "" ? "collection" : safe) + ".postman_collection.json";
    }

    void Add()
    {
        if (NewName.Trim() == "") return;
        Create(NewName);
        NewName = "";
    }

    // The tree binds to the default views of these collections, so filtering them filters the tree
    // while the underlying lists (and every command that works on them) stay complete.
    void Track(Collection collection)
    {
        var view = CollectionViewSource.GetDefaultView(collection.Requests);
        view.Filter = o => Matches((RequestDef)o);
        collection.Requests.CollectionChanged += (_, _) => RefreshFilter();
    }

    bool Matches(RequestDef request) => !IsFiltering || request.Name.Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase);

    void RefreshFilter(bool refreshItems = true)
    {
        Raise(nameof(IsFiltering));
        Raise(nameof(MatchCount));
        foreach (var c in Items) CollectionViewSource.GetDefaultView(c.Requests).Refresh();
        if (refreshItems) CollectionViewSource.GetDefaultView(Items).Refresh();
    }

    void Rename()
    {
        switch (Selected)
        {
            case Collection c when Ask(c.Name) is { } name:
                c.Name = name;
                break;
            case RequestDef r when Ask(r.Name) is { } name:
                var old = r.Name;
                r.Name = name;
                RequestRenamed?.Invoke(r, old);
                RefreshFilter();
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
                dup.Name = UniqueName(r.Name + " (copy)", home.Requests.Select(x => x.Name));
                home.Requests.Insert(home.Requests.IndexOf(r) + 1, dup);
                break;
        }
    }

    // Moves the selected request itself (not a copy), so tabs that have it open stay linked to it.
    void MoveTo(Collection target)
    {
        if (Selected is not RequestDef r || !Items.Contains(target)) return;
        var from = Items.FirstOrDefault(c => c.Requests.Contains(r));
        if (from == null || from == target) return;
        from.RemoveRequest(r);
        r.ResetIdentity(); // to the server it is a new request in the other collection
        target.Requests.Add(r);
        current = target;
        Raise(nameof(MoveTargets));
        Raise(nameof(CanMove));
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

        var target = sorted.ToList();
        for (var i = 0; i < target.Count; i++)
        {
            var at = collection.Requests.IndexOf(target[i]);
            if (at != i) collection.Requests.Move(at, i);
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
            case Collection c: Items.Remove(c); break;
            case RequestDef r: Items.First(c => c.Requests.Contains(r)).RemoveRequest(r); break;
        }
        current = null;
    }
}
