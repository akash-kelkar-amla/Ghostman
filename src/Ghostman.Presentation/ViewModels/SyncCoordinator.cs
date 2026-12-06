using System.Net;
using System.Net.Http;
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
/// Coordinates sync execution, periodic scheduling, exponential backoff, pre-upload token scanning (ADR 0057),
/// and first-sync conflict decisions (ADR 0056).
/// </summary>
public sealed class SyncCoordinator : IDisposable
{
    int consecutiveFailures;
    bool keepLocalThisSession;
    string? declinedLeaks;
    CancellationTokenSource? periodicCts;

    public int CurrentBackoffSeconds { get; private set; }

    public bool IsSyncing { get; internal set; }

    /// <summary>
    /// Asked on the first personal sync when this device and the account both have collections (ADR 0056).
    /// </summary>
    public Func<Task<FirstSyncAction>>? AskFirstSyncAction { get; set; }

    /// <summary>
    /// Optional delegate invoked when pre-upload scanning detects literal tokens or credentials (ADR 0057, Step 4.7).
    /// Returning true proceeds with upload; returning false cancels the push, keeping local changes queued.
    /// </summary>
    public Func<IReadOnlyList<TokenScanMatch>, Task<bool>>? AskTokenLeakWarning { get; set; }

    /// <summary>Starts a periodic sync loop on a background timer; calling again replaces any previous loop.</summary>
    public void StartPeriodicSync(Func<Task> syncAction, TimeSpan? interval = null)
    {
        StopPeriodicSync();
        var cts = new CancellationTokenSource();
        periodicCts = cts;
        var period = interval ?? TimeSpan.FromSeconds(5);
        _ = RunPeriodicAsync(syncAction, period, cts.Token);
    }

    /// <summary>Stops any active periodic sync loop.</summary>
    public void StopPeriodicSync()
    {
        periodicCts?.Cancel();
        periodicCts?.Dispose();
        periodicCts = null;
    }

    static async Task RunPeriodicAsync(Func<Task> syncAction, TimeSpan period, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(period);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try { await syncAction(); }
                catch (Exception) when (!ct.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Scans dirty local items for credential leaks (ADR 0057). Returns true if sync should abort.
    /// </summary>
    public async Task<bool> ShouldAbortForTokenLeaksAsync(AppData? data, ScopeInfo? personalWs, IEnumerable<Collection> items)
    {
        if (AskTokenLeakWarning == null) return false;

        var leaks = new List<TokenScanMatch>();
        if (data != null && personalWs is { Enabled: true })
            leaks.AddRange(TokenScanner.ScanDirty(data));

        foreach (var c in items.Where(c => c.IsShared))
        {
            foreach (var r in c.Requests.Where(CollectionSync.IsDirty))
                leaks.AddRange(TokenScanner.Scan(r, c.Name));
        }

        if (leaks.Count == 0) return false;

        var key = string.Join('\n', leaks.Select(l => $"{l.ItemName}|{l.Location}|{l.MaskedValue}"));
        if (key == declinedLeaks || !await AskTokenLeakWarning(leaks))
        {
            declinedLeaks = key;
            return true;
        }

        declinedLeaks = null;
        return false;
    }

    /// <summary>
    /// Runs the personal workspace first-sync decision flow (ADR 0056) and returns any resulting conflicts,
    /// or null if the user chose to keep local only for this session.
    /// </summary>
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
        HttpRequestException or TaskCanceledException or System.Net.Sockets.SocketException => DescribeNetworkOffline(),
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
