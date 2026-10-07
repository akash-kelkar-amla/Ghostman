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

    /// <summary>
    /// Overwrites <paramref name="origin"/> if it is still saved, otherwise adds to the current (or first) collection.
    /// Returns the stored request, or null when there is no collection to save into.
    /// </summary>
    public RequestDef? Save(RequestDef copy, RequestDef? origin)
    {
        if (copy.Name == "") copy.Name = copy.Url;
        var home = origin == null ? null : Items.FirstOrDefault(c => c.Requests.Contains(origin));
        if (home != null)
        {
            home.Requests[home.Requests.IndexOf(origin!)] = copy;
            return copy;
        }
        var target = current != null && Items.Contains(current) ? current : Items.FirstOrDefault();
        if (target == null) return null;
        target.Requests.Add(copy);
        return copy;
    }

    void Add()
    {
        if (NewName.Trim() == "") return;
        Items.Add(new Collection { Name = NewName.Trim() });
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
