using System.Collections.ObjectModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using Ghostman.Core.Models;
using Ghostman.Core.Security;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;

namespace Ghostman.ViewModels;

/// <summary>
/// Sharing (ADR 0020): coordinates sync across <see cref="Sync"/>, <see cref="Membership"/>,
/// and <see cref="ConflictResolution"/>.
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
    }

    public SharingViewModel(AppData data, ISharingClient? client, ISignIn? signIn, IAppDataStore store)
        : this(data.Collections, client, signIn, data, store) { }

    public SyncCoordinator Sync { get; }
    public SharingMembershipViewModel Membership { get; }
    public ConflictResolutionViewModel ConflictResolution { get; }

    public AppData? Data => data;
    public IAppDataStore? Store => store;
    public bool IsConfigured => client != null;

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

    /// <summary>Raised when the Share dialog should open for <see cref="SharingMembershipViewModel.Target"/>; the view shows it.</summary>
    public event Action? DialogRequested;

    /// <summary>Raised after a sync with the requests whose server revision moved, so open tabs can refresh.</summary>
    public event Action<IReadOnlyList<RequestDef>>? RequestsUpdated;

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
        if (!Membership.IsSignedIn) { Status = "Sign in to sync shared collections."; return; }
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
        if (ConflictResolution.Conflicts.Count > 0) notes.Add($"Conflict: {ConflictResolution.Conflicts.Count} conflict(s) to resolve.");
        if (Membership.LostAccessCount > 0)
            notes.Add($"No access to {Membership.LostAccessCount} shared collection(s) as {Membership.Account}. Sign in with the invited account, or open Share... and Disconnect.");
        return notes.Count > 0 ? string.Join(" ", notes) : $"Synced {DateTime.Now:t}.";
    }

    void UpdateStatusAfterResolve()
    {
        Status = ConflictResolution.Conflicts.Count > 0 || Membership.LostAccessCount > 0 || tooLarge.Count > 0 ? SyncStatus() : Status;
    }

    /// <summary>Starts a sync without waiting for it (after a save).</summary>
    public void SyncSoon() { _ = SyncAsync(); } // SyncAsync handles its own errors
}
