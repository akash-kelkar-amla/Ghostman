using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using CommunityToolkit.Mvvm.ComponentModel;
using Ghostman.Core.Models;
using Ghostman.Core.Security;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;

namespace Ghostman.ViewModels;

/// <summary>Action to take on first sign-in when both local and remote collections exist (ADR 0056).</summary>
public enum FirstSyncAction
{
    MergeAndUpload,
    ReplaceWithCloud,
    KeepLocalOnly
}

/// <summary>
/// Sharing (ADR 0020): owns periodic sync, exponential backoff, pre-upload token scanning (ADR 0057),
/// first-sync decisions (ADR 0056), <see cref="Membership"/>, and <see cref="ConflictResolution"/>.
/// <paramref name="client"/> and <paramref name="signIn"/> are null when sharing is not configured.
/// </summary>
public partial class SharingViewModel : ObservableObject, IDisposable
{
    readonly ObservableCollection<Collection> items;
    readonly ISharingClient? client;
    readonly ISignIn? signIn;
    readonly AppData? data;
    readonly IAppDataStore? store;
    readonly List<string> tooLarge = new(); // why the server refused a collection's push in the last sync (#68)

    int consecutiveFailures;
    bool keepLocalThisSession;
    string? declinedLeaks;
    CancellationTokenSource? periodicCts;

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
            Describe,
            target => ConflictResolution.RemoveForCollection(target),
            err => Status = err);
        Teams = new TeamsViewModel(client, signIn, SyncAsync, Describe);
        Teams.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TeamsViewModel.TeamsEnabled))
                Membership.TeamsEnabled = Teams.TeamsEnabled;
        };
    }

    public SharingViewModel(AppData data, ISharingClient? client, ISignIn? signIn, IAppDataStore store)
        : this(data.Collections, client, signIn, data, store) { }

    public SharingMembershipViewModel Membership { get; }
    public ConflictResolutionViewModel ConflictResolution { get; }
    public TeamsViewModel Teams { get; }

    public int CurrentBackoffSeconds { get; private set; }
    public bool IsSyncing { get; private set; }

    /// <summary>Asked on the first personal sync when this device and the account both have collections (ADR 0056).</summary>
    public Func<Task<FirstSyncAction>>? AskFirstSyncAction { get; set; }

    /// <summary>
    /// Optional delegate invoked when pre-upload scanning detects literal tokens or credentials (ADR 0057, Step 4.7).
    /// Returning true proceeds with upload; returning false cancels the push, keeping local changes queued.
    /// </summary>
    public Func<IReadOnlyList<TokenScanMatch>, Task<bool>>? AskTokenLeakWarning { get; set; }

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
        if (client == null || signIn == null || IsSyncing || Membership.IsMoving || Teams.IsMoving) return;
        if (!Membership.IsSignedIn) { Status = "Sign in to sync shared collections."; return; }
        IsSyncing = true;
        Status = "Syncing...";
        try
        {
            ScopeInfo? personalWs = null;
            if (data != null)
            {
                personalWs = await client.GetPersonalWorkspaceAsync();
            }

            if (await ShouldAbortForTokenLeaksAsync(personalWs))
            {
                Status = "Sync cancelled: potential credential leak detected.";
                return;
            }

            if (data != null && personalWs is { Enabled: true })
            {
                var wsConflicts = await SyncPersonalWorkspaceAsync(data, client, store, personalWs);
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
            await Teams.RefreshStatusAndTeamsAsync();
            ResetBackoff();
            Status = SyncStatus();
        }
        catch (Exception e) { Status = Describe(e); }
        finally
        {
            IsSyncing = false;
            Membership.NotifyAuthAndTargetChanged();
            Teams.NotifyAuthChanged();
        }
    }

    string SyncStatus()
    {
        var notes = new List<string>(tooLarge.Select(m => $"Not synced: {m}"));
        if (ConflictResolution.Conflicts.Count > 0) notes.Add($"Conflict: {ConflictResolution.Conflicts.Count} conflict(s) to resolve.");
        if (Membership.LostAccessCount > 0)
            notes.Add($"No access to {Membership.LostAccessCount} shared collection(s) as {Membership.Account}. Sign in with the invited account, or open Share and Disconnect.");
        return notes.Count > 0 ? string.Join(" ", notes) : $"Synced {DateTime.Now:t}.";
    }

    void UpdateStatusAfterResolve()
    {
        Status = ConflictResolution.Conflicts.Count > 0 || Membership.LostAccessCount > 0 || tooLarge.Count > 0 ? SyncStatus() : Status;
    }

    /// <summary>Starts a sync without waiting for it (after a save).</summary>
    public void SyncSoon() { _ = SyncAsync(); } // SyncAsync handles its own errors

    /// <summary>Starts a periodic sync loop that respects <see cref="CurrentBackoffSeconds"/>; calling again replaces any previous loop.</summary>
    public void StartPeriodicSync(TimeSpan? interval = null)
    {
        StopPeriodicSync();
        var cts = new CancellationTokenSource();
        periodicCts = cts;
        var baseInterval = interval ?? TimeSpan.FromSeconds(5);
        _ = RunPeriodicAsync(baseInterval, cts.Token);
    }

    /// <summary>Stops any active periodic sync loop.</summary>
    public void StopPeriodicSync()
    {
        periodicCts?.Cancel();
        periodicCts?.Dispose();
        periodicCts = null;
    }

    async Task RunPeriodicAsync(TimeSpan baseInterval, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var delay = CurrentBackoffSeconds > 0
                    ? TimeSpan.FromSeconds(Math.Max(baseInterval.TotalSeconds, CurrentBackoffSeconds))
                    : baseInterval;
                await Task.Delay(delay, ct);
                try { await SyncAsync(); }
                catch (Exception) when (!ct.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) { }
    }

    public async Task<bool> ShouldAbortForTokenLeaksAsync(ScopeInfo? personalWs)
    {
        var leaks = new List<TokenScanMatch>();
        if (data != null && personalWs is { Enabled: true })
            leaks.AddRange(TokenScanner.ScanDirty(data));

        foreach (var c in items.Where(c => c.IsShared))
        {
            foreach (var r in c.Requests.Where(CollectionSync.IsDirty))
                leaks.AddRange(TokenScanner.Scan(SyncSecrets.ForUpload(r), c.Name)); // what is sent: auth secrets stay here
        }

        if (leaks.Count == 0) return false;
        if (AskTokenLeakWarning == null) return true; // nobody to ask: fail closed (#228)

        var key = string.Join('\n', leaks.Select(l => $"{l.ItemName}|{l.Location}|{l.MaskedValue}"));
        if (key == declinedLeaks || !await AskTokenLeakWarning(leaks))
        {
            declinedLeaks = key;
            return true;
        }

        declinedLeaks = null;
        return false;
    }

    public async Task<IReadOnlyList<SyncConflict>?> SyncPersonalWorkspaceAsync(
        AppData data, ISharingClient client, IAppDataStore? store, ScopeInfo ws)
    {
        if (string.IsNullOrEmpty(data.WorkspaceId))
        {
            if (keepLocalThisSession) return null;
            var scopeId = ws.Id;

            var preview = await client.PullScopeAsync(scopeId, 0);
            var hasRemoteCollections = preview.Items.Any(i => i.Collection != null);
            var hasLocalCollections = data.Collections.Any(c => !c.IsShared);

            if (hasLocalCollections && hasRemoteCollections)
            {
                var action = AskFirstSyncAction != null
                    ? await AskFirstSyncAction()
                    : FirstSyncAction.MergeAndUpload;

                switch (action)
                {
                    case FirstSyncAction.KeepLocalOnly:
                        keepLocalThisSession = true;
                        return null;

                    case FirstSyncAction.ReplaceWithCloud:
                        store?.Backup("first-sync-replace");
                        foreach (var c in data.Collections.Where(c => !c.IsShared).ToList())
                            data.Collections.Remove(c);
                        data.PendingDeletes.Clear();
                        data.WorkspaceId = scopeId;
                        data.WorkspaceRevision = 0;
                        break;

                    case FirstSyncAction.MergeAndUpload:
                    default:
                        store?.Backup("first-sync");
                        data.WorkspaceId = scopeId;
                        break;
                }
            }
            else
            {
                if (hasLocalCollections) store?.Backup("first-sync");
                data.WorkspaceId = scopeId;
            }
        }

        return await WorkspaceSync.SyncAsync(data, client);
    }

    public int NextBackoff()
    {
        var seconds = consecutiveFailures switch
        {
            0 => 5,
            1 => 10,
            2 => 20,
            3 => 40,
            _ => 60
        };
        consecutiveFailures++;
        CurrentBackoffSeconds = seconds;
        return seconds;
    }

    public void ResetBackoff()
    {
        consecutiveFailures = 0;
        CurrentBackoffSeconds = 0;
    }

    public string Describe(Exception e) => e switch
    {
        NotSignedInException => "Sign in to sync shared collections.",
        SharingException { Status: HttpStatusCode.Unauthorized } => "Sign in again to sync shared collections.",
        SharingException { IsKillSwitchActive: true } => "Sync temporarily paused for maintenance.",
        SharingException { IsClientOutdated: true } => "App update required to sync.",
        SharingException { IsRateLimited: true } s => DescribeRateLimited(s),
        HttpRequestException or TaskCanceledException or SocketException => DescribeNetworkOffline(),
        SharingException s => $"Server refused: {s.Message}",
        _ => $"Sync failed: {e.Message}",
    };

    string DescribeRateLimited(SharingException s)
    {
        var delay = s.RetryAfter is { } ra && ra.TotalSeconds > 0
            ? (int)Math.Ceiling(ra.TotalSeconds)
            : NextBackoff();
        CurrentBackoffSeconds = delay;
        return $"Offline (retrying in {delay}s)";
    }

    string DescribeNetworkOffline()
    {
        var delay = NextBackoff();
        return $"Offline (retrying in {delay}s)";
    }

    public void Dispose() => StopPeriodicSync();
}
