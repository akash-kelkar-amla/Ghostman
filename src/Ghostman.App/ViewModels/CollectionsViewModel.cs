using System.Collections.ObjectModel;
using Ghostman.Mvvm;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

public class CollectionsViewModel : ObservableObject
{
    Collection? current;         // collection that Save writes into
    string newName = "";

    public CollectionsViewModel(ObservableCollection<Collection> items)
    {
        Items = items;
        AddCommand = new(Add);
        DeleteCommand = new(Delete);
    }

    public ObservableCollection<Collection> Items { get; }
    public string NewName { get => newName; set => Set(ref newName, value); }
    public RelayCommand AddCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public event Action<RequestDef>? RequestOpened;

    /// <summary>The tree's selected node: a collection or a request.</summary>
    public object? Selected { get; set; }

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

    /// <summary>Replaces <paramref name="origin"/> in its collection. Returns the stored copy, or null if origin is not stored anywhere.</summary>
    public RequestDef? Overwrite(RequestDef copy, RequestDef? origin)
    {
        var home = origin == null ? null : Items.FirstOrDefault(c => c.Requests.Contains(origin));
        if (home == null) return null;
        copy.SavedResponses = origin!.SavedResponses; // edits never touch the stored responses
        home.Requests[home.Requests.IndexOf(origin)] = copy;
        return copy;
    }

    public RequestDef AddTo(Collection target, RequestDef copy)
    {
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

    void Add()
    {
        if (NewName.Trim() == "") return;
        Create(NewName);
        NewName = "";
    }

    void Delete()
    {
        switch (Selected)
        {
            case Collection c: Items.Remove(c); break;
            case RequestDef r: Items.First(c => c.Requests.Contains(r)).Requests.Remove(r); break;
        }
        current = null;
    }
}
