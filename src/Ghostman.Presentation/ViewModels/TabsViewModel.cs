using System.Collections.ObjectModel;
using Ghostman.Core.Models;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

public class TabsViewModel : ObservableObject
{
    readonly Func<RequestTabViewModel, CancellationToken, Task> send;
    RequestTabViewModel selected;

    public TabsViewModel(Func<RequestTabViewModel, CancellationToken, Task> send)
    {
        this.send = send;
        NewCommand = new(() => Open());
        SelectCommand = new(tab => Selected = tab);
        DuplicateCommand = new(tab => Selected = Add(tab.Editor.Request, null));
        ForceCloseCommand = new(tab => Close(tab, force: true));
        CloseOthersCommand = new(tab => { foreach (var t in Items.Where(t => t != tab).ToList()) Close(t); });
        CloseAllCommand = new(() => { foreach (var t in Items.ToList()) Close(t); });
        ForceCloseAllCommand = new(() => { foreach (var t in Items.ToList()) Close(t, force: true); });
        selected = Add(null, null);
    }

    public ObservableCollection<RequestTabViewModel> Items { get; } = new();
    public RelayCommand NewCommand { get; }
    /// <summary>Switches to the given open tab (the open-tabs list).</summary>
    public RelayCommand<RequestTabViewModel> SelectCommand { get; }

    // The tab context menu. Close asks about unsaved edits, Force close discards them; one fresh tab always stays.
    /// <summary>Opens an unsaved copy of the tab's current request in a new tab.</summary>
    public RelayCommand<RequestTabViewModel> DuplicateCommand { get; }
    public RelayCommand<RequestTabViewModel> ForceCloseCommand { get; }
    public RelayCommand<RequestTabViewModel> CloseOthersCommand { get; }
    public RelayCommand CloseAllCommand { get; }
    public RelayCommand ForceCloseAllCommand { get; }

    /// <summary>Set by the view: asked before closing a tab with unsaved edits; false keeps the tab open.</summary>
    public Func<RequestTabViewModel, bool>? ConfirmClose { get; set; }

    /// <summary>Never null: the TabControl clears its selection while a tab is being removed, which is ignored.</summary>
    public RequestTabViewModel Selected
    {
        get => selected;
        set { if (value != null) Set(ref selected, value); }
    }

    /// <summary>Opens a request in a new tab, or selects the tab that already has this saved request open (not one of its example tabs).</summary>
    public RequestTabViewModel Open(RequestDef? request = null, RequestDef? origin = null)
    {
        var existing = origin == null ? null : Items.FirstOrDefault(t => t.Origin == origin && t.Example == null);
        return Selected = existing ?? Add(request, origin);
    }

    /// <summary>Opens a saved response (example) of <paramref name="owner"/> in a tab of its own, or selects the one it already has.</summary>
    public RequestTabViewModel OpenExample(RequestDef owner, SavedResponse example)
    {
        if (Items.FirstOrDefault(t => t.Example == example) is { } existing) return Selected = existing;
        var tab = Add(owner, owner);
        tab.ShowExample(example);
        return Selected = tab;
    }

    /// <summary>Replaces the tabs with restored ones; each keeps its stored request as the baseline, so unsaved edits stay unsaved.</summary>
    public void Restore(IList<(RequestDef Working, RequestDef? Origin)> tabs, int selected)
    {
        if (tabs.Count == 0) return;
        Items.Clear();
        foreach (var (working, origin) in tabs)
        {
            var tab = Add(origin, origin);
            tab.Editor.Load(working);
            if (origin != null) tab.Editor.Request.FolderId = origin.FolderId;
        }
        Selected = Items[Math.Clamp(selected, 0, Items.Count - 1)];
    }

    RequestTabViewModel Add(RequestDef? request, RequestDef? origin)
    {
        var tab = new RequestTabViewModel(send, Close, request, origin);
        Items.Add(tab);
        return tab;
    }

    void Close(RequestTabViewModel tab) => Close(tab, force: false);

    void Close(RequestTabViewModel tab, bool force)
    {
        if (!force && tab.IsDirty && ConfirmClose?.Invoke(tab) == false) return;
        tab.Unhook();
        var index = Items.IndexOf(tab);
        if (Items.Count == 1) Open(); // always keep one tab
        // Move the selection first: a TabControl throws if its selected tab is removed from under it.
        else if (Selected == tab) Selected = Items[index == Items.Count - 1 ? index - 1 : index + 1];
        Items.Remove(tab);
    }
}
