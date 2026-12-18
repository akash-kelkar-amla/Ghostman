using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>
/// Tracks collection tree structure changes and maintains <see cref="VisibleItems"/> according to the active filter.
/// </summary>
internal sealed class CollectionTreeFilter
{
    readonly ObservableCollection<Collection> items;
    readonly Dictionary<Collection, Action> untrackers = new();
    string filter = "";
    Func<Collection, bool>? scopeFilter;

    public CollectionTreeFilter(ObservableCollection<Collection> items)
    {
        this.items = items;
        foreach (var c in items) Track(c);
        items.CollectionChanged += OnCollectionsChanged;
        RefreshFilter();
    }

    public ObservableCollection<Collection> VisibleItems { get; } = new();

    public string Filter
    {
        get => filter;
        set
        {
            if (filter == value) return;
            filter = value;
            RefreshFilter();
        }
    }

    public Func<Collection, bool>? ScopeFilter
    {
        get => scopeFilter;
        set
        {
            if (ReferenceEquals(scopeFilter, value)) return;
            scopeFilter = value;
            RefreshFilter();
        }
    }

    public void Refresh() => RefreshFilter();

    public bool IsFiltering => filter.Trim() != "";

    public int MatchCount => items.Where(InScope).Sum(c => c.Requests.Count(Matches));

    public event Action? TreeChanged;
    public event Action? FilterStateChanged;

    bool InScope(Collection collection) => scopeFilter == null || scopeFilter(collection);

    bool Matches(RequestDef request) =>
        !IsFiltering || request.Name.Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase);

    void OnCollectionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var untrack in untrackers.Values.ToList()) untrack();
            untrackers.Clear();
            foreach (var c in items) Track(c);
            RefreshFilter();
            return;
        }
        if (e.OldItems != null)
            foreach (Collection c in e.OldItems) Untrack(c);
        if (e.NewItems != null)
            foreach (Collection c in e.NewItems) Track(c);
        RefreshFilter();
    }

    void Track(Collection collection)
    {
        if (untrackers.ContainsKey(collection)) return;

        PropertyChangedEventHandler onCollection = (_, e) =>
        {
            if (e.PropertyName == nameof(Collection.Name)) TreeChanged?.Invoke();
        };
        PropertyChangedEventHandler onItem = (sender, e) =>
        {
            if (e.PropertyName is "FolderId" or "ParentId" or "" or null) Rebuild(collection);
            else if (e.PropertyName == nameof(RequestDef.Name) && sender is RequestDef) RefreshFilter();
            else if (e.PropertyName == nameof(Folder.Name) && sender is Folder) TreeChanged?.Invoke();
        };
        void Hook(System.Collections.IEnumerable list) { foreach (INotifyPropertyChanged i in list) i.PropertyChanged += onItem; }
        void Unhook(System.Collections.IEnumerable list) { foreach (INotifyPropertyChanged i in list) i.PropertyChanged -= onItem; }

        collection.PropertyChanged += onCollection;
        Hook(collection.Requests);
        Hook(collection.Folders);
        NotifyCollectionChangedEventHandler changed = (_, e) =>
        {
            if (e.OldItems != null) Unhook(e.OldItems);
            if (e.NewItems != null) Hook(e.NewItems);
            RefreshFilter();
        };
        collection.Requests.CollectionChanged += changed;
        collection.Folders.CollectionChanged += changed;

        untrackers[collection] = () =>
        {
            collection.PropertyChanged -= onCollection;
            collection.Requests.CollectionChanged -= changed;
            collection.Folders.CollectionChanged -= changed;
            Unhook(collection.Requests);
            Unhook(collection.Folders);
        };
        Rebuild(collection);
    }

    void Untrack(Collection collection)
    {
        if (untrackers.Remove(collection, out var untrack)) untrack();
    }

    void Rebuild(Collection collection)
    {
        FolderTree.Rebuild(collection, IsFiltering ? Matches : null);
        TreeChanged?.Invoke();
    }

    void RefreshFilter()
    {
        FilterStateChanged?.Invoke();
        foreach (var c in items) Rebuild(c);
        FolderTree.SyncList(VisibleItems, items.Where(c => InScope(c) && (!IsFiltering || c.Requests.Any(Matches))).ToList());
    }
}
