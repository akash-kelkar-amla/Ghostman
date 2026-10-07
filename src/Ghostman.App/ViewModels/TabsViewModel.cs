using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

public class TabsViewModel : ObservableObject
{
    readonly Func<RequestTabViewModel, Task> send;
    RequestTabViewModel selected;

    public TabsViewModel(Func<RequestTabViewModel, Task> send)
    {
        this.send = send;
        NewCommand = new(() => Open());
        selected = Add(null, null);
    }

    public ObservableCollection<RequestTabViewModel> Items { get; } = new();
    public RelayCommand NewCommand { get; }

    /// <summary>Never null: the TabControl clears its selection while a tab is being removed, which is ignored.</summary>
    public RequestTabViewModel Selected
    {
        get => selected;
        set { if (value != null) Set(ref selected, value); }
    }

    /// <summary>Opens a request in a new tab, or selects the tab that already has this saved request open.</summary>
    public RequestTabViewModel Open(RequestDef? request = null, RequestDef? origin = null)
    {
        var existing = origin == null ? null : Items.FirstOrDefault(t => t.Origin == origin);
        return Selected = existing ?? Add(request, origin);
    }

    RequestTabViewModel Add(RequestDef? request, RequestDef? origin)
    {
        var tab = new RequestTabViewModel(send, Close, request, origin);
        Items.Add(tab);
        return tab;
    }

    void Close(RequestTabViewModel tab)
    {
        var index = Items.IndexOf(tab);
        if (Items.Count == 1) Open(); // always keep one tab
        // Move the selection first: a TabControl throws if its selected tab is removed from under it.
        else if (Selected == tab) Selected = Items[index == Items.Count - 1 ? index - 1 : index + 1];
        Items.Remove(tab);
    }
}
