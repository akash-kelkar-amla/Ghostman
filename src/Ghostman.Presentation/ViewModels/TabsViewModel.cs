using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

public partial class TabsViewModel : ObservableObject
{
    readonly Func<RequestTabViewModel, CancellationToken, Task> send;
    readonly TabHost? host;
    RequestTabViewModel selected;

    public TabsViewModel(Func<RequestTabViewModel, CancellationToken, Task> send, TabHost? host = null)
    {
        this.send = send;
        this.host = host;
        NewCommand = new(() => Open());
        NewGrpcCommand = new(() => Open(new RequestDef { Kind = RequestKind.Grpc }));
        NewGraphQLCommand = new(() => Open(new RequestDef { Method = "POST", BodyType = BodyType.GraphQL }));
        SelectCommand = new(o => { if (o is RequestTabViewModel tab) Selected = tab; }, o => o is RequestTabViewModel);
        DuplicateCommand = new(o => { if (o is RequestTabViewModel tab) Selected = Add(tab.Editor.Request, null); }, o => o is RequestTabViewModel);
        ForceCloseCommand = new(o => { if (o is RequestTabViewModel tab) CloseImmediate(tab); }, o => o is RequestTabViewModel);
        CloseOthersCommand = new(async o => { if (o is RequestTabViewModel tab) await CloseManyAsync(Items.Where(t => t != tab)); }, o => o is RequestTabViewModel);
        CloseAllCommand = new(() => CloseManyAsync(Items));
        ForceCloseAllCommand = new(() => CloseManyImmediate(Items));
        selected = Add(null, null);
    }

    public ObservableCollection<RequestTabViewModel> Items { get; } = new();
    public RelayCommand NewCommand { get; }
    /// <summary>Opens a new, unsaved gRPC request (ADR 0080).</summary>
    public RelayCommand NewGrpcCommand { get; }
    /// <summary>Opens a new, unsaved GraphQL request (ADR 0094).</summary>
    public RelayCommand NewGraphQLCommand { get; }
    /// <summary>Switches to the given open tab (the open-tabs list).</summary>
    public RelayCommand<object?> SelectCommand { get; }

    // The tab context menu. Close asks about unsaved edits, Force close discards them; one fresh tab always stays.
    /// <summary>Opens an unsaved copy of the tab's current request in a new tab.</summary>
    public RelayCommand<object?> DuplicateCommand { get; }
    public RelayCommand<object?> ForceCloseCommand { get; }
    public AsyncRelayCommand<object?> CloseOthersCommand { get; }
    public AsyncRelayCommand CloseAllCommand { get; }
    public RelayCommand ForceCloseAllCommand { get; }

    /// <summary>Set by the view: asked before closing a tab with unsaved edits; false keeps the tab open.</summary>
    public Func<RequestTabViewModel, Task<bool>>? ConfirmClose { get; set; }

    /// <summary>Never null: the TabControl clears its selection while a tab is being removed, which is ignored.</summary>
    public RequestTabViewModel Selected
    {
        get => selected;
        set { if (value != null) SetProperty(ref selected, value); }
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

    /// <summary>Opens the single Environments tab, or selects it if already open.</summary>
    public RequestTabViewModel OpenEnvironments()
    {
        var existing = Items.FirstOrDefault(t => t.Kind == TabKind.Environments);
        return Selected = existing ?? AddSpecial(TabKind.Environments);
    }

    /// <summary>Opens the single Settings tab, or selects it if already open.</summary>
    public RequestTabViewModel OpenSettings()
    {
        var existing = Items.FirstOrDefault(t => t.Kind == TabKind.Settings);
        return Selected = existing ?? AddSpecial(TabKind.Settings);
    }

    /// <summary>Opens the single Teams tab, or selects it if already open.</summary>
    public RequestTabViewModel OpenTeams()
    {
        var existing = Items.FirstOrDefault(t => t.Kind == TabKind.Teams);
        return Selected = existing ?? AddSpecial(TabKind.Teams);
    }

    /// <summary>Opens a tab for a collection or folder's auth, scripts and variables, or selects it if already open.</summary>
    public RequestTabViewModel OpenParentSettings(IRequestParent target, Func<ParentSettingsViewModel> create)
    {
        var existing = Items.FirstOrDefault(t => t.Kind == TabKind.ParentSettings && t.ParentSettings?.Target == target);
        if (existing != null) return Selected = existing;
        var tab = new RequestTabViewModel(send, CloseAsync, kind: TabKind.ParentSettings, parentSettings: create());
        Items.Add(tab);
        return Selected = tab;
    }

    /// <summary>Closes any open ParentSettings tab for <paramref name="target"/> (e.g. when deleted).</summary>
    public void CloseParentSettings(IRequestParent target)
    {
        foreach (var tab in Items.Where(t => t.Kind == TabKind.ParentSettings && t.ParentSettings?.Target == target).ToList())
            CloseImmediate(tab);
    }

    /// <summary>Opens a Collection Runner tab for <paramref name="target"/>, or selects it if already open.</summary>
    public RequestTabViewModel OpenRunner(IRequestParent target, Func<CollectionRunnerViewModel> create)
    {
        var existing = Items.FirstOrDefault(t => t.Kind == TabKind.Runner && t.Runner?.Target == target);
        if (existing != null)
        {
            existing.Runner?.RefreshRequests();
            return Selected = existing;
        }
        var tab = new RequestTabViewModel(send, CloseAsync, kind: TabKind.Runner, runner: create());
        Items.Add(tab);
        return Selected = tab;
    }

    /// <summary>Opens a Documentation tab for <paramref name="target"/>, or selects and refreshes it if already open.</summary>
    public RequestTabViewModel OpenDocumentation(IRequestParent target, Func<DocumentationViewModel> create)
    {
        var existing = Items.FirstOrDefault(t => t.Kind == TabKind.Documentation && t.Documentation?.Target == target);
        if (existing != null)
        {
            existing.Documentation?.Refresh();
            return Selected = existing;
        }
        var tab = new RequestTabViewModel(send, CloseAsync, kind: TabKind.Documentation, documentation: create());
        Items.Add(tab);
        return Selected = tab;
    }

    /// <summary>Closes any open Documentation tab for <paramref name="target"/> (e.g. when deleted).</summary>
    public void CloseDocumentation(IRequestParent target)
    {
        foreach (var tab in Items.Where(t => t.Kind == TabKind.Documentation && t.Documentation?.Target == target).ToList())
            CloseImmediate(tab);
    }

    /// <summary>Opens an AI Test Generator &amp; Runner tab for <paramref name="target"/>, or selects and refreshes it if already open.</summary>
    public RequestTabViewModel OpenAiTestRunner(IRequestParent target, Func<AiTestRunnerViewModel> create)
    {
        var existing = Items.FirstOrDefault(t => t.Kind == TabKind.AiTestRunner && t.AiTestRunner?.Target == target);
        if (existing != null)
        {
            existing.AiTestRunner?.RefreshRequests();
            return Selected = existing;
        }
        var tab = new RequestTabViewModel(send, CloseAsync, kind: TabKind.AiTestRunner, aiTestRunner: create());
        Items.Add(tab);
        return Selected = tab;
    }

    /// <summary>Closes any open AI Test Generator &amp; Runner tab for <paramref name="target"/> (e.g. when deleted).</summary>
    public void CloseAiTestRunner(IRequestParent target)
    {
        foreach (var tab in Items.Where(t => t.Kind == TabKind.AiTestRunner && t.AiTestRunner?.Target == target).ToList())
            CloseImmediate(tab);
    }

    /// <summary>Opens a Mock Server tab for <paramref name="collection"/>, or selects and refreshes it if already open (ADR 0081).</summary>
    public RequestTabViewModel OpenMockServer(Collection collection, Func<MockServerViewModel> create)
    {
        var existing = Items.FirstOrDefault(t => t.Kind == TabKind.MockServer && t.MockServer?.Collection == collection);
        if (existing != null)
        {
            existing.MockServer?.Reload();
            return Selected = existing;
        }
        var tab = new RequestTabViewModel(send, CloseAsync, kind: TabKind.MockServer, mockServer: create());
        Items.Add(tab);
        return Selected = tab;
    }

    /// <summary>Closes any open Mock Server tab for <paramref name="collection"/> (e.g. when deleted).</summary>
    public void CloseMockServer(Collection collection)
    {
        foreach (var tab in Items.Where(t => t.Kind == TabKind.MockServer && t.MockServer?.Collection == collection).ToList())
            CloseImmediate(tab);
    }

    RequestTabViewModel AddSpecial(TabKind kind)
    {
        var tab = new RequestTabViewModel(send, CloseAsync, kind: kind);
        Items.Add(tab);
        return tab;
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
        }
        Selected = Items[Math.Clamp(selected, 0, Items.Count - 1)];
    }

    RequestTabViewModel Add(RequestDef? request, RequestDef? origin)
    {
        var tab = new RequestTabViewModel(send, CloseAsync, request, origin, host: host);
        Items.Add(tab);
        return tab;
    }

    /// <summary>Closes the given tabs immediately without asking about unsaved edits; one fresh tab always stays.</summary>
    public void CloseManyImmediate(IEnumerable<RequestTabViewModel> targets)
    {
        foreach (var t in targets.ToList()) CloseImmediate(t);
    }

    async Task CloseManyAsync(IEnumerable<RequestTabViewModel> targets)
    {
        var list = targets.ToList();
        foreach (var t in list.Where(t => !t.IsDirty)) CloseImmediate(t);
        foreach (var t in list.Where(t => t.IsDirty)) await CloseAsync(t);
    }

    async Task CloseAsync(RequestTabViewModel tab)
    {
        if (tab.IsDirty && ConfirmClose != null && !await ConfirmClose(tab)) return;
        CloseImmediate(tab);
    }

    void CloseImmediate(RequestTabViewModel tab)
    {
        tab.Unhook();
        var index = Items.IndexOf(tab);
        if (Items.Count == 1) Open(); // always keep one tab
        // Move the selection first: a TabControl throws if its selected tab is removed from under it.
        else if (Selected == tab) Selected = Items[index == Items.Count - 1 ? index - 1 : index + 1];
        Items.Remove(tab);
    }
}
