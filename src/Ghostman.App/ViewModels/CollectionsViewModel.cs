using System.Collections.ObjectModel;
using Ghostman.Mvvm;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

public class CollectionsViewModel : ObservableObject
{
    RequestDef? origin;          // saved request currently open in the editor, if any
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
                origin = r;
                current = Items.First(c => c.Requests.Contains(r));
                RequestOpened?.Invoke(r);
                break;
        }
    }

    /// <summary>Request was opened from somewhere else (history); the next save creates a new entry.</summary>
    public void Detach() => origin = null;

    /// <summary>Overwrites the open saved request, or adds to the current collection. False when there is no collection.</summary>
    public bool Save(RequestDef copy)
    {
        if (copy.Name == "") copy.Name = copy.Url;
        if (origin != null && current != null && current.Requests.Contains(origin))
            current.Requests[current.Requests.IndexOf(origin)] = copy;
        else
        {
            current ??= Items.FirstOrDefault();
            if (current == null) return false;
            current.Requests.Add(copy);
        }
        origin = copy;
        return true;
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
        origin = null; current = null;
    }
}
