using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;

namespace Ghostman.ViewModels;

/// <summary>A request that was changed here and by a teammate; the user picks which version stays.</summary>
public record ConflictItem(Collection Collection, SyncConflict Conflict)
{
    public string Title => (Conflict.Remote.Request?.Name ?? Conflict.Remote.Folder?.Name) is { Length: > 0 } n ? n : Conflict.Local?.Name ?? "item";
    public string Detail => Conflict.Local == null ? $"You deleted it; {Who} changed it."
        : Conflict.Remote.Request == null && Conflict.Remote.Folder == null ? $"{char.ToUpperInvariant(Who[0])}{Who[1..]} deleted it; you changed it."
        : $"Changed by {Who} and by you.";

    string Who => string.IsNullOrEmpty(Conflict.Remote.UpdatedBy) ? "a teammate" : Conflict.Remote.UpdatedBy;
}

/// <summary>
/// Sharing (ADR 0020): signs in, shares collections, manages who can edit them and keeps shared collections in sync.
/// <paramref name="client"/> and <paramref name="signIn"/> are null when sharing is not configured.
/// </summary>
public partial class SharingViewModel : ObservableObject
{
    readonly ObservableCollection<Collection> items;
    readonly ISharingClient? client;
    readonly ISignIn? signIn;
    readonly Dictionary<string, string> roles = new();
    readonly HashSet<string> lostAccess = new(); // shared collections the signed-in account cannot see right now
    readonly List<string> tooLarge = new();      // why the server refused a collection's push in the last sync (#68)
    bool syncing;
    bool moving; // a sign-in is on its way to another profile: no sync here with its token (ADR 0034, point 1)

    [ObservableProperty]
    string status = "";

    [ObservableProperty]
    string dialogMessage = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InviteCommand))]
    string newInvite = "";

    [ObservableProperty]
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
        RemoveMemberCommand = new(o => { if (o is Member m) _ = Run(() => RemoveMember(m)); }, o => o is Member);
        StopSharingCommand = new(() => Run(StopSharing), () => Target is { IsShared: true } && IsOwner);
        LeaveCommand = new(() => Run(Leave), () => CanLeave);
        DisconnectCommand = new(Disconnect, () => HasLostAccess);
        AcceptCommand = new(o => o is Invitation i ? Answer(i, accept: true) : Task.CompletedTask, o => o is Invitation);
        DeclineCommand = new(o => o is Invitation i ? Answer(i, accept: false) : Task.CompletedTask, o => o is Invitation);
        KeepMineCommand = new(o => { if (o is ConflictItem c) Resolve(c, keepMine: true); }, o => o is ConflictItem);
        TakeTheirsCommand = new(o => { if (o is ConflictItem c) Resolve(c, keepMine: false); }, o => o is ConflictItem);
    }

    public bool IsConfigured => client != null;
    public bool IsSignedIn => signIn?.Account != null;
    public string? Account => signIn?.Account;
    public ObservableCollection<ConflictItem> Conflicts { get; } = new();
    public ObservableCollection<Member> Members { get; } = new();
    /// <summary>Collections someone invited this account to; nothing of them syncs until accepted (ADR 0033, point 9).</summary>
    public ObservableCollection<Invitation> Invitations { get; } = new();

    public AsyncRelayCommand SignInCommand { get; }
    public AsyncRelayCommand ShareCommand { get; }
    public AsyncRelayCommand InviteCommand { get; }
    public RelayCommand<object?> RemoveMemberCommand { get; }
    public AsyncRelayCommand StopSharingCommand { get; }
    public AsyncRelayCommand LeaveCommand { get; }
    public RelayCommand DisconnectCommand { get; }
    public AsyncRelayCommand<object?> AcceptCommand { get; }
    public AsyncRelayCommand<object?> DeclineCommand { get; }
    public RelayCommand<object?> KeepMineCommand { get; }
    public RelayCommand<object?> TakeTheirsCommand { get; }

    /// <summary>Raised when the Share dialog should open for <see cref="Target"/>; the view shows it.</summary>
    public event Action? DialogRequested;

    /// <summary>Raised after a sync with the requests whose server revision moved, so open tabs can refresh.</summary>
    public event Action<IReadOnlyList<RequestDef>>? RequestsUpdated;

    partial void OnTargetChanged(Collection? value)
    {
        RaiseTarget();
    }

    public bool IsOwner => Target?.SharedId is { } id && roles.GetValueOrDefault(id) == "owner";
    /// <summary>A member who is not the owner (the role is only known once signed in), so Leave applies.</summary>
    public bool CanLeave => Target?.SharedId is { } id && roles.TryGetValue(id, out var role) && role != "owner";
    /// <summary>The collection is still linked to the server but this account cannot see it (removed, owner stopped sharing, or the wrong account is signed in).</summary>
    public bool HasLostAccess => Target?.SharedId is { } id && lostAccess.Contains(id);

    /// <summary>Opens the Share dialog for a collection (called from its context menu).</summary>
    public void Open(Collection collection)
    {
        Target = collection;
        DialogMessage = IsConfigured ? "" : "Sharing is not set up. Add sharing.json with an https server to %APPDATA%\\Ghostman (see the README).";
        NewInvite = "";
        Members.Clear();
        // Started before the dialog opens: it is modal, so nothing after the event runs until it closes.
        if (HasLostAccess) DialogMessage = "This account can no longer see this collection (it was removed, sharing was stopped, or you are signed in as someone else). Disconnect keeps your local copy.";
        _ = collection.IsShared && !HasLostAccess ? Run(RefreshMembers) : Task.CompletedTask;
        DialogRequested?.Invoke();
    }

    /// <summary>Pulls teammates' changes and pushes ours for every shared collection; also picks up collections shared with us. Never throws: problems show in <see cref="Status"/>.</summary>
    public async Task SyncAsync()
    {
        if (client == null || signIn == null || syncing || moving) return;
        if (!IsSignedIn) { Status = "Sign in to sync shared collections."; return; }
        syncing = true;
        try
        {
            var before = items.Where(c => c.IsShared).SelectMany(c => c.Requests).ToDictionary(r => r, r => r.Revision);
            var visible = await client.ListAsync();
            var invited = await client.InvitationsAsync();
            Invitations.Clear();
            foreach (var i in invited) Invitations.Add(i);
            foreach (var i in visible) roles[i.Id] = i.Role;
            foreach (var i in visible.Where(i => items.All(c => c.SharedId != i.Id)))
                items.Add(new Collection { Name = CollectionsViewModel.UniqueName(i.Name, items.Select(c => c.Name)), SharedId = i.Id });
            // Not visible to this account: keep the link and the data, skip syncing it, and let the user decide (Disconnect).
            // Unlinking silently here would turn "signed in with the wrong account" into a permanent loss of the share.
            lostAccess.Clear();
            foreach (var c in items.Where(c => c.IsShared && visible.All(i => i.Id != c.SharedId))) lostAccess.Add(c.SharedId!);

            tooLarge.Clear();
            foreach (var c in items.Where(c => c.IsShared && !lostAccess.Contains(c.SharedId!)).ToList())
            {
                try { SetConflicts(c, await CollectionSync.SyncAsync(c, client)); }
                // Over a size cap: its pull is applied, its push waits until the user trims it; the other collections still sync.
                catch (SharingException e) when (e.Status == HttpStatusCode.RequestEntityTooLarge) { tooLarge.Add(e.Message); }
            }

            var changed = items.Where(c => c.IsShared).SelectMany(c => c.Requests).Where(r => before.GetValueOrDefault(r) != r.Revision).ToList();
            if (changed.Count > 0) RequestsUpdated?.Invoke(changed);
            Status = SyncStatus();
        }
        catch (Exception e) { Status = Describe(e); }
        finally
        {
            syncing = false;
            OnPropertyChanged(nameof(Account));
            OnPropertyChanged(nameof(IsSignedIn));
            SignInCommand.NotifyCanExecuteChanged();
            RaiseTarget();
        }
    }

    string SyncStatus()
    {
        var notes = new List<string>(tooLarge.Select(m => $"Not synced: {m}"));
        if (Conflicts.Count > 0) notes.Add($"{Conflicts.Count} conflict(s) to resolve.");
        if (lostAccess.Count > 0)
            notes.Add($"No access to {lostAccess.Count} shared collection(s) as {Account}. Sign in with the invited account, or open Share... and Disconnect.");
        return notes.Count > 0 ? string.Join(" ", notes) : $"Synced {DateTime.Now:t}.";
    }

    // Accept adds the collection at once (the sync after it lists and pulls it); decline just drops the invite.
    async Task Answer(Invitation invite, bool accept)
    {
        try
        {
            if (accept) await client!.AcceptAsync(invite.Id);
            else await client!.DeclineAsync(invite.Id);
            Invitations.Remove(invite);
        }
        catch (Exception e) { Status = Describe(e); return; }
        if (accept) await SyncAsync();
    }

    // Local only: keeps the requests as a plain collection (used when the server no longer lets this account in).
    void Disconnect() => Detach();

    /// <summary>Starts a sync without waiting for it (after a save).</summary>
    public void SyncSoon() { _ = SyncAsync(); } // SyncAsync handles its own errors

    /// <summary>Profiles (ADR 0034): after a sign-in, true when the window is leaving for the account's profile or the user cancelled. Null without profiles (GHOSTMAN_DATA).</summary>
    public Func<bool>? SignedIn { get; set; }

    async Task SignIn()
    {
        try
        {
            if (!await SignInHere()) return;
        }
        catch (Exception e) { Status = $"Sign-in failed: {e.Message}"; return; }
        await SyncAsync();
    }

    // Signs in, then lets the profiles take it: false when the window is leaving for the account's profile or the user cancelled.
    async Task<bool> SignInHere()
    {
        await signIn!.SignInAsync();
        if (SignedIn == null) return true;
        moving = true; // the sync timer keeps ticking while the profiles ask "copy or start empty"
        try { return !SignedIn(); }
        finally { moving = false; }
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
        if (!await SignInHere()) return false;
        OnPropertyChanged(nameof(IsSignedIn));
        OnPropertyChanged(nameof(Account));
        return IsSignedIn;
    }

    // Dialog actions never throw: a refusal or an outage shows as a message in the dialog.
    async Task Run(Func<Task> action)
    {
        DialogMessage = "";
        try { await action(); }
        catch (Exception e) { DialogMessage = e is SharingException { Status: not HttpStatusCode.Unauthorized, IsKillSwitchActive: false, IsClientOutdated: false } s ? s.Message : Describe(e); }
        RaiseTarget();
    }

    void RaiseTarget()
    {
        OnPropertyChanged(nameof(IsOwner));
        OnPropertyChanged(nameof(CanLeave));
        OnPropertyChanged(nameof(HasLostAccess));
        DisconnectCommand.NotifyCanExecuteChanged();
        foreach (var c in new[] { ShareCommand, InviteCommand, StopSharingCommand, LeaveCommand }) c.NotifyCanExecuteChanged();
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
        else RequestsUpdated?.Invoke(item.Conflict.Local is RequestDef r ? [r] : []);
        Status = Conflicts.Count > 0 || lostAccess.Count > 0 || tooLarge.Count > 0 ? SyncStatus() : Status;
    }

    static string Describe(Exception e) => e switch
    {
        NotSignedInException => "Sign in to sync shared collections.",
        SharingException { Status: HttpStatusCode.Unauthorized } => "Sign in again to sync shared collections.",
        SharingException { IsKillSwitchActive: true } => "Sync temporarily paused for maintenance.",
        SharingException { IsClientOutdated: true } => "App update required to sync.",
        SharingException { IsRateLimited: true } s => s.RetryAfter is { } ra && ra.TotalSeconds > 0
            ? $"Rate limited. Retrying in {(int)Math.Ceiling(ra.TotalSeconds)}s."
            : "Rate limited. Retrying soon.",
        SharingException s => $"Server refused: {s.Message}",
        HttpRequestException or TaskCanceledException => "Offline. Will retry.",
        _ => $"Sync failed: {e.Message}",
    };
}
