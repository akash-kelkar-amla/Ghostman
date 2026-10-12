using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

/// <summary>A request that was changed here and by a teammate; the user picks which version stays.</summary>
public record ConflictItem(Collection Collection, SyncConflict Conflict)
{
    public string Title => Conflict.Remote.Request?.Name is { Length: > 0 } n ? n : Conflict.Local?.Name ?? "request";
    public string Detail => Conflict.Local == null ? "You deleted it; a teammate changed it."
        : Conflict.Remote.Request == null ? "A teammate deleted it; you changed it."
        : "Changed by a teammate and by you.";
}

/// <summary>
/// Sharing (ADR 0020): signs in, shares collections, manages who can edit them and keeps shared collections in sync.
/// <paramref name="client"/> and <paramref name="signIn"/> are null when sharing is not configured.
/// </summary>
public class SharingViewModel : ObservableObject
{
    readonly ObservableCollection<Collection> items;
    readonly ISharingClient? client;
    readonly ISignIn? signIn;
    readonly Dictionary<string, string> roles = new();
    bool syncing;
    string status = "", dialogMessage = "", newInvite = "";
    Collection? target;

    public SharingViewModel(ObservableCollection<Collection> items, ISharingClient? client, ISignIn? signIn)
    {
        this.items = items;
        this.client = client;
        this.signIn = signIn;
        status = IsConfigured ? "Sign in to sync shared collections." : "";
        SignInCommand = new(SignIn, () => IsConfigured && !IsSignedIn);
        ShareCommand = new(() => Run(ShareTarget), () => IsConfigured && Target is { IsShared: false });
        InviteCommand = new(() => Run(Invite), () => Target is { IsShared: true } && IsOwner && NewInvite.Trim() != "");
        RemoveMemberCommand = new(m => _ = Run(() => RemoveMember(m)));
        StopSharingCommand = new(() => Run(StopSharing), () => Target is { IsShared: true } && IsOwner);
        LeaveCommand = new(() => Run(Leave), () => CanLeave);
        KeepMineCommand = new(c => Resolve(c, keepMine: true));
        TakeTheirsCommand = new(c => Resolve(c, keepMine: false));
    }

    public bool IsConfigured => client != null;
    public bool IsSignedIn => signIn?.Account != null;
    public string? Account => signIn?.Account;
    public string Status { get => status; private set => Set(ref status, value); }
    public ObservableCollection<ConflictItem> Conflicts { get; } = new();
    public ObservableCollection<Member> Members { get; } = new();

    public AsyncRelayCommand SignInCommand { get; }
    public AsyncRelayCommand ShareCommand { get; }
    public AsyncRelayCommand InviteCommand { get; }
    public RelayCommand<Member> RemoveMemberCommand { get; }
    public AsyncRelayCommand StopSharingCommand { get; }
    public AsyncRelayCommand LeaveCommand { get; }
    public RelayCommand<ConflictItem> KeepMineCommand { get; }
    public RelayCommand<ConflictItem> TakeTheirsCommand { get; }

    /// <summary>Raised when the Share dialog should open for <see cref="Target"/>; the view shows it.</summary>
    public event Action? DialogRequested;

    /// <summary>Raised after a sync with the requests whose server revision moved, so open tabs can refresh.</summary>
    public event Action<IReadOnlyList<RequestDef>>? RequestsUpdated;

    /// <summary>The collection the Share dialog is about.</summary>
    public Collection? Target { get => target; private set { if (Set(ref target, value)) RaiseTarget(); } }
    public bool IsOwner => Target?.SharedId is { } id && roles.GetValueOrDefault(id) == "owner";
    /// <summary>A member who is not the owner (the role is only known once signed in), so Leave applies.</summary>
    public bool CanLeave => Target?.SharedId is { } id && roles.TryGetValue(id, out var role) && role != "owner";
    public string DialogMessage { get => dialogMessage; private set => Set(ref dialogMessage, value); }
    public string NewInvite { get => newInvite; set { if (Set(ref newInvite, value)) InviteCommand.RaiseCanExecuteChanged(); } }

    /// <summary>Opens the Share dialog for a collection (called from its context menu).</summary>
    public void Open(Collection collection)
    {
        Target = collection;
        DialogMessage = IsConfigured ? "" : "Sharing is not set up. Add sharing.json to %APPDATA%\\Ghostman (see the README).";
        NewInvite = "";
        Members.Clear();
        // Started before the dialog opens: it is modal, so nothing after the event runs until it closes.
        _ = collection.IsShared ? Run(RefreshMembers) : Task.CompletedTask;
        DialogRequested?.Invoke();
    }

    /// <summary>Pulls teammates' changes and pushes ours for every shared collection; also picks up collections shared with us. Never throws: problems show in <see cref="Status"/>.</summary>
    public async Task SyncAsync()
    {
        if (client == null || signIn == null || syncing) return;
        if (!IsSignedIn) { Status = "Sign in to sync shared collections."; return; }
        syncing = true;
        try
        {
            var before = items.Where(c => c.IsShared).SelectMany(c => c.Requests).ToDictionary(r => r, r => r.Revision);
            var visible = await client.ListAsync();
            foreach (var i in visible) roles[i.Id] = i.Role;
            foreach (var i in visible.Where(i => items.All(c => c.SharedId != i.Id)))
                items.Add(new Collection { Name = CollectionsViewModel.UniqueName(i.Name, items.Select(c => c.Name)), SharedId = i.Id });
            foreach (var gone in items.Where(c => c.IsShared && visible.All(i => i.Id != c.SharedId)).ToList())
                gone.Unshare(); // removed from it, or the owner stopped sharing: keep a local copy

            foreach (var c in items.Where(c => c.IsShared).ToList())
                SetConflicts(c, await CollectionSync.SyncAsync(c, client));

            var changed = items.Where(c => c.IsShared).SelectMany(c => c.Requests).Where(r => before.GetValueOrDefault(r) != r.Revision).ToList();
            if (changed.Count > 0) RequestsUpdated?.Invoke(changed);
            Status = Conflicts.Count > 0 ? $"{Conflicts.Count} conflict(s) to resolve." : $"Synced {DateTime.Now:t}.";
        }
        catch (Exception e) { Status = Describe(e); }
        finally { syncing = false; Raise(nameof(Account)); Raise(nameof(IsSignedIn)); SignInCommand.RaiseCanExecuteChanged(); RaiseTarget(); }
    }

    /// <summary>Starts a sync without waiting for it (after a save).</summary>
    public void SyncSoon() { _ = SyncAsync(); } // SyncAsync handles its own errors

    async Task SignIn()
    {
        try { await signIn!.SignInAsync(); }
        catch (Exception e) { Status = $"Sign-in failed: {e.Message}"; return; }
        await SyncAsync();
    }

    async Task ShareTarget()
    {
        if (!await EnsureSignedIn()) return;
        var c = Target!;
        c.SharedId = await client!.CreateAsync(c.Name);
        roles[c.SharedId] = "owner";
        RaiseTarget();
        await SyncAsync(); // uploads the requests
        await RefreshMembers();
    }

    async Task Invite()
    {
        await client!.InviteAsync(Target!.SharedId!, NewInvite.Trim());
        NewInvite = "";
        await RefreshMembers();
    }

    async Task RemoveMember(Member? m)
    {
        if (m == null || Target?.SharedId is not { } id) return;
        await client!.RemoveMemberAsync(id, m.Email);
        await RefreshMembers();
    }

    async Task StopSharing()
    {
        await client!.DeleteAsync(Target!.SharedId!);
        Detach();
    }

    async Task Leave()
    {
        await client!.RemoveMemberAsync(Target!.SharedId!, "me");
        Detach();
    }

    // Keeps the local copy, drops every link to the server.
    void Detach()
    {
        foreach (var c in Conflicts.Where(c => c.Collection == Target).ToList()) Conflicts.Remove(c);
        Target!.Unshare();
        Members.Clear();
        RaiseTarget();
    }

    async Task RefreshMembers()
    {
        var list = await client!.MembersAsync(Target!.SharedId!);
        Members.Clear();
        foreach (var m in list) Members.Add(m);
    }

    async Task<bool> EnsureSignedIn()
    {
        if (IsSignedIn) return true;
        await signIn!.SignInAsync();
        Raise(nameof(IsSignedIn));
        Raise(nameof(Account));
        return IsSignedIn;
    }

    // Dialog actions never throw: a refusal or an outage shows as a message in the dialog.
    async Task Run(Func<Task> action)
    {
        DialogMessage = "";
        try { await action(); }
        catch (Exception e) { DialogMessage = e is SharingException { Status: not HttpStatusCode.Unauthorized } s ? s.Message : Describe(e); }
        RaiseTarget();
    }

    void RaiseTarget()
    {
        Raise(nameof(IsOwner));
        Raise(nameof(CanLeave));
        foreach (var c in new[] { ShareCommand, InviteCommand, StopSharingCommand, LeaveCommand }) c.RaiseCanExecuteChanged();
    }

    void SetConflicts(Collection c, IReadOnlyList<SyncConflict> found)
    {
        foreach (var old in Conflicts.Where(x => x.Collection == c).ToList()) Conflicts.Remove(old);
        foreach (var x in found) Conflicts.Add(new(c, x));
    }

    void Resolve(ConflictItem? item, bool keepMine)
    {
        if (item == null) return;
        if (keepMine) CollectionSync.KeepMine(item.Collection, item.Conflict);
        else CollectionSync.TakeTheirs(item.Collection, item.Conflict);
        Conflicts.Remove(item);
        if (keepMine) SyncSoon(); // re-push on top of the server's version
        else RequestsUpdated?.Invoke(item.Conflict.Local == null ? [] : [item.Conflict.Local]);
        Status = Conflicts.Count > 0 ? $"{Conflicts.Count} conflict(s) to resolve." : Status;
    }

    static string Describe(Exception e) => e switch
    {
        NotSignedInException => "Sign in to sync shared collections.",
        SharingException { Status: HttpStatusCode.Unauthorized } => "Sign in again to sync shared collections.",
        SharingException s => $"Server refused: {s.Message}",
        HttpRequestException or TaskCanceledException => "Offline. Will retry.",
        _ => $"Sync failed: {e.Message}",
    };
}
