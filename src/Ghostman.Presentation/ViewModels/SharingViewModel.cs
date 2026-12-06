using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Models;
using Ghostman.Core.Security;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;

namespace Ghostman.ViewModels;

/// <summary>
/// Sharing (ADR 0020): facade over <see cref="SyncCoordinator"/>, <see cref="SharingMembershipViewModel"/>,
/// and <see cref="ConflictResolutionViewModel"/>.
/// <paramref name="client"/> and <paramref name="signIn"/> are null when sharing is not configured.
/// </summary>
public partial class SharingViewModel : ObservableObject
{
    readonly ObservableCollection<Collection> items;
    readonly ISharingClient? client;
    readonly ISignIn? signIn;
    readonly AppData? data;
    readonly IAppDataStore? store;
    readonly List<string> tooLarge = new(); // why the server refused a collection's push in the last sync (#68)

    [ObservableProperty]
    string status = "";

    public SharingViewModel(ObservableCollection<Collection> items, ISharingClient? client, ISignIn? signIn)
        : this(items, client, signIn, null, null) { }

    public SharingViewModel(ObservableCollection<Collection> items, ISharingClient? client, ISignIn? signIn, AppData? data, IAppDataStore? store = null)
    {
        this.items = items;
        this.client = client;
        this.signIn = signIn;
        this.data = data;
        this.store = store;
        status = IsConfigured ? "Sign in to sync shared collections." : "";

        Sync = new SyncCoordinator();
        ConflictResolution = new ConflictResolutionViewModel(
            data,
            store,
            SyncSoon,
            changed => { if (changed.Count > 0) RequestsUpdated?.Invoke(changed); },
            UpdateStatusAfterResolve);
        Membership = new SharingMembershipViewModel(
            client,
            signIn,
            SyncAsync,
            Sync.Describe,
            target => ConflictResolution.RemoveForCollection(target),
            err => Status = err);

        Membership.PropertyChanged += OnMembershipPropertyChanged;
    }

    public SharingViewModel(AppData data, ISharingClient? client, ISignIn? signIn, IAppDataStore store)
        : this(data.Collections, client, signIn, data, store) { }

    public SyncCoordinator Sync { get; }
    public SharingMembershipViewModel Membership { get; }
    public ConflictResolutionViewModel ConflictResolution { get; }

    public AppData? Data => data;
    public IAppDataStore? Store => store;

    public Func<Task<FirstSyncAction>>? AskFirstSyncAction
    {
        get => Sync.AskFirstSyncAction;
        set => Sync.AskFirstSyncAction = value;
    }

    public Func<IReadOnlyList<TokenScanMatch>, Task<bool>>? AskTokenLeakWarning
    {
        get => Sync.AskTokenLeakWarning;
        set => Sync.AskTokenLeakWarning = value;
    }

    public int CurrentBackoffSeconds => Sync.CurrentBackoffSeconds;

    public const string FirstSyncQuestion = """
        Your account already has collections in the cloud, and this computer has collections of its own.

        Yes: merge them. Your local collections are uploaded and kept.
        No: replace this computer's collections with the account's. A backup is taken first.
        Cancel: keep local only for now. Nothing is uploaded until Ghostman starts again.
        """;

    /// <summary>Yes merges, No replaces with the cloud copy, Cancel (or closing) keeps local only, which changes nothing.</summary>
    public static FirstSyncAction FirstSyncAnswer(bool? yesNoCancel) => yesNoCancel switch
    {
        true => FirstSyncAction.MergeAndUpload,
        false => FirstSyncAction.ReplaceWithCloud,
        null => FirstSyncAction.KeepLocalOnly,
    };

    /// <summary>The token warning both front ends show with Yes / No (ADR 0057): masked values only, never the secret.</summary>
    public static string TokenLeakMessage(IReadOnlyList<TokenScanMatch> leaks)
    {
        const int shown = 8;
        var lines = leaks.Take(shown).Select(l => $"• {l.ItemName}, {l.Location}: {l.Description} ({l.MaskedValue})");
        var more = leaks.Count > shown ? $"{Environment.NewLine}... and {leaks.Count - shown} more" : "";
        return $"""
            These values look like real secrets and would be uploaded as they are:

            {string.Join(Environment.NewLine, lines)}{more}

            Put secrets in {"{{variables}}"} of an environment instead (their secret values never leave this computer).

            Upload anyway?
            """;
    }

    public string DialogMessage
    {
        get => Membership.DialogMessage;
        set => Membership.DialogMessage = value;
    }

    public string NewInvite
    {
        get => Membership.NewInvite;
        set => Membership.NewInvite = value;
    }

    public Collection? Target
    {
        get => Membership.Target;
        set => Membership.Target = value;
    }

    public bool IsConfigured => client != null;
    public bool IsSignedIn => Membership.IsSignedIn;
    public bool ShowSignIn => Membership.ShowSignIn;
    public string? Account => Membership.Account;
    public bool IsOwner => Membership.IsOwner;
    public bool CanLeave => Membership.CanLeave;
    public bool HasLostAccess => Membership.HasLostAccess;

    public ObservableCollection<ConflictItem> Conflicts => ConflictResolution.Conflicts;
    public ObservableCollection<RecoverableVersion> RecoverableVersions => ConflictResolution.RecoverableVersions;
    public ObservableCollection<Member> Members => Membership.Members;
    public ObservableCollection<Invitation> Invitations => Membership.Invitations;

    public Action<string> OpenUrl
    {
        get => Membership.OpenUrl;
        set => Membership.OpenUrl = value;
    }

    public string TermsUrl
    {
        get => Membership.TermsUrl;
        set => Membership.TermsUrl = value;
    }

    public string PrivacyUrl
    {
        get => Membership.PrivacyUrl;
        set => Membership.PrivacyUrl = value;
    }

    public Func<Task<bool>>? SignedIn
    {
        get => Membership.SignedIn;
        set => Membership.SignedIn = value;
    }

    public AsyncRelayCommand SignInCommand => Membership.SignInCommand;
    public AsyncRelayCommand ShareCommand => Membership.ShareCommand;
    public AsyncRelayCommand InviteCommand => Membership.InviteCommand;
    public RelayCommand<object?> RemoveMemberCommand => Membership.RemoveMemberCommand;
    public AsyncRelayCommand StopSharingCommand => Membership.StopSharingCommand;
    public AsyncRelayCommand LeaveCommand => Membership.LeaveCommand;
    public RelayCommand DisconnectCommand => Membership.DisconnectCommand;
    public AsyncRelayCommand<object?> AcceptCommand => Membership.AcceptCommand;
    public AsyncRelayCommand<object?> DeclineCommand => Membership.DeclineCommand;
    public RelayCommand<object?> KeepMineCommand => ConflictResolution.KeepMineCommand;
    public RelayCommand<object?> TakeTheirsCommand => ConflictResolution.TakeTheirsCommand;
    public RelayCommand OpenTermsCommand => Membership.OpenTermsCommand;
    public RelayCommand OpenPrivacyCommand => Membership.OpenPrivacyCommand;

    /// <summary>Raised when the Share dialog should open for <see cref="Target"/>; the view shows it.</summary>
    public event Action? DialogRequested;

    /// <summary>Raised after a sync with the requests whose server revision moved, so open tabs can refresh.</summary>
    public event Action<IReadOnlyList<RequestDef>>? RequestsUpdated;

    void OnMembershipPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SharingMembershipViewModel.DialogMessage)
            or nameof(SharingMembershipViewModel.NewInvite)
            or nameof(SharingMembershipViewModel.Target)
            or nameof(SharingMembershipViewModel.IsSignedIn)
            or nameof(SharingMembershipViewModel.ShowSignIn)
            or nameof(SharingMembershipViewModel.Account)
            or nameof(SharingMembershipViewModel.IsOwner)
            or nameof(SharingMembershipViewModel.CanLeave)
            or nameof(SharingMembershipViewModel.HasLostAccess))
        {
            OnPropertyChanged(e.PropertyName);
        }
    }

    /// <summary>Opens the Share dialog for a collection (called from its context menu).</summary>
    public void Open(Collection collection)
    {
        Membership.PrepareOpen(collection);
        DialogRequested?.Invoke();
    }

    /// <summary>Pulls teammates' changes and pushes ours for every shared collection; also picks up collections shared with us. Never throws: problems show in <see cref="Status"/>.</summary>
    public async Task SyncAsync()
    {
        if (client == null || signIn == null || Sync.IsSyncing || Membership.IsMoving) return;
        if (!IsSignedIn) { Status = "Sign in to sync shared collections."; return; }
        Sync.IsSyncing = true;
        Status = "Syncing...";
        try
        {
            ScopeInfo? personalWs = null;
            if (data != null)
            {
                personalWs = await client.GetPersonalWorkspaceAsync();
            }

            if (await Sync.ShouldAbortForTokenLeaksAsync(data, personalWs, items))
            {
                Status = "Sync cancelled: potential credential leak detected.";
                return;
            }

            if (data != null && personalWs is { Enabled: true })
            {
                var wsConflicts = await Sync.SyncPersonalWorkspaceAsync(data, client, store, personalWs);
                if (wsConflicts != null) ConflictResolution.SetWorkspaceConflicts(wsConflicts);
            }

            var before = items.Where(c => c.IsShared).SelectMany(c => c.Requests).ToDictionary(r => r, r => r.Revision);
            var visible = await client.ListAsync();
            var invited = await client.InvitationsAsync();
            Membership.UpdateVisibleState(visible, invited, items);

            tooLarge.Clear();
            foreach (var c in items.Where(c => c.IsShared && !Membership.IsLostAccess(c.SharedId!)).ToList())
            {
                try { ConflictResolution.SetConflicts(c, await CollectionSync.SyncAsync(c, client)); }
                // Over a size cap: its pull is applied, its push waits until the user trims it; the other collections still sync.
                catch (SharingException e) when (e.Status == HttpStatusCode.RequestEntityTooLarge) { tooLarge.Add(e.Message); }
            }

            var changed = items.Where(c => c.IsShared).SelectMany(c => c.Requests).Where(r => before.GetValueOrDefault(r) != r.Revision).ToList();
            if (changed.Count > 0) RequestsUpdated?.Invoke(changed);
            Sync.ResetBackoff();
            Status = SyncStatus();
        }
        catch (Exception e) { Status = Sync.Describe(e); }
        finally
        {
            Sync.IsSyncing = false;
            Membership.NotifyAuthAndTargetChanged();
        }
    }

    string SyncStatus()
    {
        var notes = new List<string>(tooLarge.Select(m => $"Not synced: {m}"));
        if (Conflicts.Count > 0) notes.Add($"Conflict: {Conflicts.Count} conflict(s) to resolve.");
        if (Membership.LostAccessCount > 0)
            notes.Add($"No access to {Membership.LostAccessCount} shared collection(s) as {Account}. Sign in with the invited account, or open Share... and Disconnect.");
        return notes.Count > 0 ? string.Join(" ", notes) : $"Synced {DateTime.Now:t}.";
    }

    void UpdateStatusAfterResolve()
    {
        Status = Conflicts.Count > 0 || Membership.LostAccessCount > 0 || tooLarge.Count > 0 ? SyncStatus() : Status;
    }

    /// <summary>Starts a sync without waiting for it (after a save).</summary>
    public void SyncSoon() { _ = SyncAsync(); } // SyncAsync handles its own errors

    /// <summary>Restores a losing version saved during conflict resolution back into local state (ADR 0056).</summary>
    public void RestoreVersion(RecoverableVersion version) => ConflictResolution.RestoreVersion(version);
}
