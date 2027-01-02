using System.Collections.ObjectModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;

namespace Ghostman.ViewModels;

/// <summary>
/// Manages sharing sign-in state, collection members, invitations, and Share/Invite/Remove/StopSharing/Leave commands (ADR 0020).
/// </summary>
public partial class SharingMembershipViewModel : ObservableObject
{
    readonly ISharingClient? client;
    readonly ISignIn? signIn;
    readonly Func<Task> syncAsync;
    readonly Func<Exception, string> describeError;
    readonly Action<Collection?> onDetach;
    readonly Dictionary<string, string> roles = new();
    readonly Dictionary<string, IReadOnlyList<string>> sharedViaTeams = new();
    readonly Dictionary<string, IReadOnlyList<string>> sharedViaTeamIds = new();
    readonly Dictionary<string, IReadOnlyList<string>> permissions = new();
    readonly HashSet<string> lostAccess = new();
    bool accessLoaded;

    [ObservableProperty]
    string dialogMessage = "";

    [ObservableProperty]
    string newInvite = "";

    [ObservableProperty]
    Collection? target;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShareWithTeamCommand))]
    TeamInfo? selectedTeamToShare;

    [ObservableProperty]
    string selectedTeamShareRole = "editor";

    [ObservableProperty]
    bool teamsEnabled;

    public SharingMembershipViewModel(
        ISharingClient? client,
        ISignIn? signIn,
        Func<Task> syncAsync,
        Func<Exception, string> describeError,
        Action<Collection?> onDetach,
        Action<string>? onStatusError = null)
    {
        this.client = client;
        this.signIn = signIn;
        this.syncAsync = syncAsync;
        this.describeError = describeError;
        this.onDetach = onDetach;
        this.onStatusError = onStatusError;
        teamsEnabled = client != null;

        SignInCommand = new(SignInAsync, () => IsConfigured && !IsSignedIn);
        ShareCommand = new(() => RunAsync(ShareTargetAsync), () => IsConfigured && Target is { IsShared: false });
        InviteCommand = new(() => RunAsync(InviteAsync), () => Target is { IsShared: true } && IsOwner);
        RemoveMemberCommand = new(o => { if (o is Member m) _ = RunAsync(() => RemoveMemberAsync(m)); }, o => o is Member);
        StopSharingCommand = new(() => RunAsync(StopSharingAsync), () => Target is { IsShared: true } && IsOwner);
        LeaveCommand = new(() => RunAsync(LeaveAsync), () => CanLeave);
        DisconnectCommand = new(Detach, () => HasLostAccess);
        AcceptCommand = new(o => o is Invitation i ? AnswerAsync(i, accept: true) : Task.CompletedTask, o => o is Invitation);
        DeclineCommand = new(o => o is Invitation i ? AnswerAsync(i, accept: false) : Task.CompletedTask, o => o is Invitation);
        ShareWithTeamCommand = new(() => RunAsync(ShareWithTeamAsync), () => Target is { IsShared: true } && CanShareWithTeam && SelectedTeamToShare != null);
        UnshareTeamCommand = new(o => { if (o is CollectionTeamShare s) _ = RunAsync(() => UnshareTeamAsync(s)); }, o => o is CollectionTeamShare && CanShareWithTeam);
        OpenTermsCommand = new(() => OpenUrl(TermsUrl), () => IsConfigured);
        OpenPrivacyCommand = new(() => OpenUrl(PrivacyUrl), () => IsConfigured);
    }

    readonly Action<string>? onStatusError;

    public bool IsConfigured => client != null;
    public bool IsSignedIn => signIn?.Account != null;
    public bool ShowSignIn => IsConfigured && !IsSignedIn;
    public string? Account => signIn?.Account;
    public bool IsMoving { get; private set; }

    public ObservableCollection<Member> Members { get; } = new();
    /// <summary>Collections someone invited this account to; nothing of them syncs until accepted (ADR 0033, point 9).</summary>
    public ObservableCollection<Invitation> Invitations { get; } = new();
    public ObservableCollection<CollectionTeamShare> CollectionTeams { get; } = new();
    public ObservableCollection<TeamInfo> AvailableTeams { get; } = new();
    public IReadOnlyList<string> TeamShareRoles { get; } = ["editor", "viewer"];

    /// <summary>Opens a URL in the system browser (for Terms of Service / Privacy Policy, RQ-L5). Set by the front end.</summary>
    public Action<string> OpenUrl { get; set; } = _ => { };
    public string TermsUrl { get; set; } = SharingConfig.Hosted.TermsUrl;
    public string PrivacyUrl { get; set; } = SharingConfig.Hosted.PrivacyUrl;

    /// <summary>Profiles (ADR 0034): after a sign-in, true when the window is leaving for the account's profile or the user cancelled. Null without profiles (GHOSTMAN_DATA).</summary>
    public Func<Task<bool>>? SignedIn { get; set; }

    public AsyncRelayCommand SignInCommand { get; }
    public AsyncRelayCommand ShareCommand { get; }
    public AsyncRelayCommand InviteCommand { get; }
    public RelayCommand<object?> RemoveMemberCommand { get; }
    public AsyncRelayCommand StopSharingCommand { get; }
    public AsyncRelayCommand LeaveCommand { get; }
    public RelayCommand DisconnectCommand { get; }
    public AsyncRelayCommand<object?> AcceptCommand { get; }
    public AsyncRelayCommand<object?> DeclineCommand { get; }
    public AsyncRelayCommand ShareWithTeamCommand { get; }
    public RelayCommand<object?> UnshareTeamCommand { get; }
    public RelayCommand OpenTermsCommand { get; }
    public RelayCommand OpenPrivacyCommand { get; }

    public bool IsOwner => Target?.SharedId is { } id && roles.GetValueOrDefault(id) == "owner";
    /// <summary>The owner's collection has someone else on it (an open invite counts) or a team, so Stop sharing applies.</summary>
    public bool IsSharedWithOthers => IsOwner && (Members.Any(m => m.Role != "owner") || CollectionTeams.Count > 0);
    /// <summary>On the server but nobody else has access, so there is no sharing to stop, only the server copy to remove. False until the people and teams are known.</summary>
    public bool CanMakeLocal => IsOwner && accessLoaded && !IsSharedWithOthers;
    public bool CanShareWithTeam => Target?.SharedId is { } id && (roles.GetValueOrDefault(id) == "owner" || (permissions.TryGetValue(id, out var p) && p.Contains("collection:share", StringComparer.OrdinalIgnoreCase)));
    /// <summary>A member who is not the owner (the role is only known once signed in), so Leave applies.</summary>
    public bool CanLeave => Target?.SharedId is { } id && roles.TryGetValue(id, out var role) && role != "owner";
    /// <summary>The collection is still linked to the server but this account cannot see it (removed, owner stopped sharing, or the wrong account is signed in).</summary>
    public bool HasLostAccess => Target?.SharedId is { } id && lostAccess.Contains(id);
    public int LostAccessCount => lostAccess.Count;
    public bool IsLostAccess(string sharedId) => lostAccess.Contains(sharedId);

    partial void OnTargetChanged(Collection? value) => RaiseTarget();

    public void PrepareOpen(Collection collection)
    {
        Target = collection;
        DialogMessage = IsConfigured ? "" : "Sharing is not set up. Add sharing.json with an https server to %APPDATA%\\Ghostman (see the README).";
        NewInvite = "";
        ClearAccess();
        if (HasLostAccess)
            DialogMessage = "This account can no longer see this collection (it was removed, sharing was stopped, or you are signed in as someone else). Disconnect keeps your local copy.";
        _ = collection.IsShared && !HasLostAccess ? RunAsync(RefreshMembersAsync) : Task.CompletedTask;
    }

    public bool IsSharedWithAnyTeam(Collection collection) =>
        collection.SharedId is { } id &&
        ((sharedViaTeamIds.TryGetValue(id, out var ids) && ids.Count > 0) ||
         (sharedViaTeams.TryGetValue(id, out var names) && names.Count > 0));

    public bool SharesWithTeam(Collection collection, string teamId, string? teamName = null)
    {
        if (collection.SharedId is not { } id) return false;
        if (sharedViaTeamIds.TryGetValue(id, out var ids))
            return ids.Contains(teamId, StringComparer.Ordinal);
        return !string.IsNullOrEmpty(teamName) &&
               sharedViaTeams.TryGetValue(id, out var names) &&
               names.Contains(teamName, StringComparer.Ordinal);
    }

    public async Task<bool> ShareNewCollectionWithTeamAsync(Collection collection, string teamId, string role = "editor")
    {
        if (client == null || signIn?.Account == null) return false;
        try
        {
            var id = await client.CreateAsync(collection.Name);
            collection.Share(id);
            roles[id] = "owner";
            await client.ShareCollectionWithTeamAsync(id, teamId, role);
            sharedViaTeamIds[id] = [teamId];
            await syncAsync();
            return true;
        }
        catch (Exception e)
        {
            onStatusError?.Invoke(describeError(e));
            return false;
        }
    }

    public event Action? VisibleStateUpdated;

    public void UpdateVisibleState(IReadOnlyList<SharedCollectionInfo> visible, IReadOnlyList<Invitation> invited, ObservableCollection<Collection> items)
    {
        Invitations.Clear();
        foreach (var i in invited) Invitations.Add(i);
        sharedViaTeams.Clear();
        sharedViaTeamIds.Clear();
        permissions.Clear();
        foreach (var i in visible)
        {
            roles[i.Id] = i.Role;
            if (i.SharedViaTeams is { Count: > 0 } via) sharedViaTeams[i.Id] = via;
            if (i.SharedViaTeamIds is { Count: > 0 } viaIds) sharedViaTeamIds[i.Id] = viaIds;
            if (i.Permissions != null) permissions[i.Id] = i.Permissions;
        }
        foreach (var i in visible.Where(i => items.All(c => c.SharedId != i.Id)))
            items.Add(new Collection { Name = CollectionsViewModel.UniqueName(i.Name, items.Select(c => c.Name)), SharedId = i.Id });

        lostAccess.Clear();
        foreach (var c in items.Where(c => c.IsShared && visible.All(i => i.Id != c.SharedId)))
            lostAccess.Add(c.SharedId!);
        VisibleStateUpdated?.Invoke();
    }

    public void NotifyAuthAndTargetChanged()
    {
        OnPropertyChanged(nameof(Account));
        OnPropertyChanged(nameof(IsSignedIn));
        OnPropertyChanged(nameof(ShowSignIn));
        SignInCommand.NotifyCanExecuteChanged();
        RaiseTarget();
    }

    public void RaiseTarget()
    {
        OnPropertyChanged(nameof(IsOwner));
        OnPropertyChanged(nameof(IsSharedWithOthers));
        OnPropertyChanged(nameof(CanMakeLocal));
        OnPropertyChanged(nameof(CanShareWithTeam));
        OnPropertyChanged(nameof(CanLeave));
        OnPropertyChanged(nameof(HasLostAccess));
        DisconnectCommand.NotifyCanExecuteChanged();
        foreach (var c in new[] { ShareCommand, InviteCommand, StopSharingCommand, LeaveCommand, ShareWithTeamCommand }) c.NotifyCanExecuteChanged();
        UnshareTeamCommand.NotifyCanExecuteChanged();
    }

    async Task AnswerAsync(Invitation invite, bool accept)
    {
        try
        {
            if (accept) await client!.AcceptAsync(invite.Id);
            else await client!.DeclineAsync(invite.Id);
            Invitations.Remove(invite);
        }
        catch (Exception e) { onStatusError?.Invoke(describeError(e)); return; }
        if (accept) await syncAsync();
    }

    async Task SignInAsync()
    {
        try
        {
            if (!await SignInHereAsync()) return;
        }
        catch (Exception e) { onStatusError?.Invoke($"Sign-in failed: {e.Message}"); return; }
        await syncAsync();
    }

    internal async Task<bool> SignInHereAsync()
    {
        await signIn!.SignInAsync();
        if (SignedIn == null) return true;
        IsMoving = true; // the sync timer keeps ticking while the profiles ask "copy or start empty"
        try { return !await SignedIn(); }
        finally { IsMoving = false; }
    }

    async Task ShareTargetAsync()
    {
        if (!await EnsureSignedInAsync()) return;
        var c = Target!;
        var id = await client!.CreateAsync(c.Name);
        c.Share(id);
        roles[id] = "owner";
        RaiseTarget();
        await syncAsync(); // uploads the requests
        await RefreshMembersAsync();
    }

    async Task InviteAsync()
    {
        var email = NewInvite.Trim();
        if (!TeamsViewModel.IsValidEmail(email))
        {
            DialogMessage = email == "" ? "Email address is required." : "Enter a valid email address.";
            return;
        }
        await client!.InviteAsync(Target!.SharedId!, email);
        NewInvite = "";
        await RefreshMembersAsync();
    }

    async Task RemoveMemberAsync(Member? m)
    {
        if (m == null || Target?.SharedId is not { } id) return;
        await client!.RemoveMemberAsync(id, m.Email);
        await RefreshMembersAsync();
    }

    async Task StopSharingAsync()
    {
        await client!.DeleteAsync(Target!.SharedId!);
        Detach();
    }

    async Task LeaveAsync()
    {
        await client!.RemoveMemberAsync(Target!.SharedId!, "me");
        Detach();
    }

    void Detach()
    {
        onDetach(Target);
        Target!.Unshare();
        ClearAccess();
        RaiseTarget();
    }

    void ClearAccess()
    {
        accessLoaded = false;
        Members.Clear();
        CollectionTeams.Clear();
    }

    async Task RefreshMembersAsync()
    {
        var list = await client!.MembersAsync(Target!.SharedId!);
        ClearAccess();
        foreach (var m in list) Members.Add(m);

        AvailableTeams.Clear();
        if (TeamsEnabled)
        {
            try
            {
                foreach (var ct in await client.CollectionTeamsAsync(Target.SharedId!))
                    CollectionTeams.Add(ct);
                foreach (var t in await client.ListTeamsAsync())
                    AvailableTeams.Add(t);
                SelectedTeamToShare = AvailableTeams.FirstOrDefault();
            }
            catch (NotSupportedException) { }
        }
        accessLoaded = true;
    }

    async Task ShareWithTeamAsync()
    {
        if (Target?.SharedId is not { } id || SelectedTeamToShare == null) return;
        await client!.ShareCollectionWithTeamAsync(id, SelectedTeamToShare.Id, SelectedTeamShareRole);
        await RefreshMembersAsync();
    }

    async Task UnshareTeamAsync(CollectionTeamShare share)
    {
        if (Target?.SharedId is not { } id) return;
        await client!.UnshareCollectionWithTeamAsync(id, share.TeamId);
        await RefreshMembersAsync();
    }

    async Task<bool> EnsureSignedInAsync()
    {
        if (IsSignedIn) return true;
        if (!await SignInHereAsync()) return false;
        OnPropertyChanged(nameof(IsSignedIn));
        OnPropertyChanged(nameof(ShowSignIn));
        OnPropertyChanged(nameof(Account));
        return IsSignedIn;
    }

    async Task RunAsync(Func<Task> action)
    {
        DialogMessage = "";
        try { await action(); }
        catch (Exception e) { DialogMessage = e is SharingException { Status: not HttpStatusCode.Unauthorized, IsKillSwitchActive: false, IsClientOutdated: false } s ? s.Message : describeError(e); }
        RaiseTarget();
    }
}
