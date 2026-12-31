using Ghostman.Core.Models;

namespace Ghostman.Core.Sharing;

/// <summary>A request, folder, collection, environment, or globals changed here and on the server since the last sync; <see cref="Local"/> is null if only the server side exists (deleted here).</summary>
public record SyncConflict(ISyncItem? Local, RemoteItem Remote);

/// <summary>
/// Scope adapter for <see cref="SyncEngine"/>: abstracts a shared collection (<see cref="CollectionSync"/>)
/// or a personal workspace (<see cref="WorkspaceSync"/>) while keeping all protocol logic in one place.
/// </summary>
internal interface ISyncScope
{
    bool IsStillValid { get; }
    long Revision { get; set; }
    PendingPush? PendingPush { get; set; }
    List<DeletedRequest> PendingDeletes { get; }
    bool MarkRemoteChanges { get; }

    Task<PushResult?> ReceiptAsync(string key);
    Task<ChangeSet> PullAsync(long since);
    Task<PushResult> PushAsync(IReadOnlyList<ItemChange> changes, string key);

    IEnumerable<ISyncItem> AllItems();
    ISyncItem? Find(string id);
    void RemoveById(string id);
    void ApplyRemote(RemoteItem item, ISyncItem? local, bool mark);
    bool IsWipeDetected(ChangeSet pulled);

    void CollectDirtyChanges(Dictionary<string, (ISyncItem? Item, string Hash)> sent, List<ItemChange> changes);
}

/// <summary>
/// Unified pull-then-push sync engine (ADR 0020, 0021, 0049, 0053, 0054, 0055).
/// Owns receipt settlement, cursor-behind and full-resync tombstone reconciliation, pull application,
/// anti-wipe enforcement, idempotent push tracking, and <c>SameAsHere</c> conflict deduplication.
/// </summary>
internal static class SyncEngine
{
    public static bool IsDirty(ISyncItem i) => i.Revision <= 0 || i.ContentHash() != i.SyncedHash;

    public static async Task<IReadOnlyList<SyncConflict>> SyncAsync(ISyncScope scope)
    {
        // A push whose answer never came is settled first: the server's receipt says what it took (ADR 0049, point 3).
        if (scope.PendingPush is { } pending)
        {
            var receipt = await scope.ReceiptAsync(pending.Key);
            if (!scope.IsStillValid) return Array.Empty<SyncConflict>();
            if (receipt != null) Settle(scope, receipt, pending.Sent);
            scope.PendingPush = null;
        }

        var pulled = await scope.PullAsync(scope.Revision);
        if (!scope.IsStillValid) return Array.Empty<SyncConflict>();

        var fullResync = pulled.FullResyncRequired;
        // A server that is behind our cursor (restored from a backup) would never send us anything: start over.
        // A full resync is also required when the server has compacted tombstones past our cursor (ADR 0053).
        if (fullResync || (pulled.Revision < scope.Revision && scope.IsStillValid))
        {
            pulled = await scope.PullAsync(0);
            if (!scope.IsStillValid) return Array.Empty<SyncConflict>();

            if (fullResync)
            {
                // Full resync reconciliation (ADR 0053, Invariant 3):
                // Any local item previously synced (Revision > 0) that is absent from the full pull was deleted
                // and compacted on the server; remove it locally so it does NOT resurrect.
                var serverActiveIds = pulled.Items
                    .Where(i => !i.IsTombstone())
                    .Select(i => i.Id)
                    .ToHashSet();

                foreach (var item in scope.AllItems().Where(i => i.Revision > 0 && !serverActiveIds.Contains(i.Id)).ToList())
                {
                    scope.RemoveById(item.Id);
                }
                scope.PendingDeletes.RemoveAll(d => !serverActiveIds.Contains(d.Id));
            }
        }

        Pull(scope, pulled);

        if (scope.IsWipeDetected(pulled))
            scope.PendingDeletes.Clear();

        var sent = new Dictionary<string, (ISyncItem? Item, string Hash)>();
        var changes = new List<ItemChange>();
        scope.CollectDirtyChanges(sent, changes);

        foreach (var d in scope.PendingDeletes)
            changes.Add(new ItemChange(d.Id, d.Revision, null));
        if (changes.Count == 0) return Array.Empty<SyncConflict>();

        // Remembered until the answer arrives, so a lost answer is settled from the receipt instead of pushed again.
        var key = Guid.NewGuid().ToString("N");
        scope.PendingPush = new PendingPush(key, sent.ToDictionary(s => s.Key, s => s.Value.Hash));
        foreach (var d in scope.PendingDeletes) scope.PendingPush.Sent[d.Id] = "";

        var result = await scope.PushAsync(changes, key);
        if (!scope.IsStillValid) return Array.Empty<SyncConflict>();
        scope.PendingPush = null;
        scope.PendingDeletes.RemoveAll(d => result.Accepted.Any(a => a.Id == d.Id));

        foreach (var a in result.Accepted)
        {
            if (!sent.TryGetValue(a.Id, out var s) || s.Item == null) continue;
            s.Item.Revision = a.Revision;
            s.Item.SyncedHash = s.Hash;
            // Deleted here while its push was on the way: delete it on the server too, on top of what was just accepted.
            if (scope.Find(a.Id) == null) scope.PendingDeletes.Add(new DeletedRequest(a.Id, a.Revision));
        }

        // Revisions go up by one per accepted change. Anything more means a teammate pushed between our pull and our
        // push: leave the cursor at what we pulled so their change is fetched next time instead of skipped for good.
        if (result.Revision == pulled.Revision + result.Accepted.Count)
            scope.Revision = result.Revision;

        foreach (var x in result.Conflicts) NoteOnServer(scope.Find(x.Id), x);
        return result.Conflicts
            .Where(x => !SameAsHere(scope, x))
            .Select(x => new SyncConflict(scope.Find(x.Id), x))
            .ToList();
    }

    /// <summary>
    /// Applies the answer to a push that arrived without this device learning of it. An accepted item takes its revision; if it
    /// was edited again since, it stays dirty on top of it. One deleted here since gets its delete queued against that revision.
    /// </summary>
    static void Settle(ISyncScope scope, PushResult receipt, Dictionary<string, string> sent)
    {
        foreach (var a in receipt.Accepted)
        {
            if (!sent.TryGetValue(a.Id, out var hash)) continue;
            scope.PendingDeletes.RemoveAll(d => d.Id == a.Id);
            if (hash == "") continue; // our delete landed
            if (scope.Find(a.Id) is not { } item) scope.PendingDeletes.Add(new DeletedRequest(a.Id, a.Revision));
            else if (item.Revision < a.Revision) (item.Revision, item.SyncedHash) = (a.Revision, hash);
        }
    }

    /// <summary>
    /// Keeps the local version on top of the server's. The hash moves with the revision: against the older one, editing the item
    /// back to what was last synced would look clean and never be sent.
    /// </summary>
    public static void Rebase(ISyncItem local, RemoteItem server) => (local.Revision, local.SyncedHash) = (server.Revision, server.ContentHash());

    static void NoteOnServer(ISyncItem? local, RemoteItem server)
    {
        if (local is { Revision: 0 } && !server.IsTombstone()) local.Revision = ISyncItem.Unacknowledged;
    }

    static void Pull(ISyncScope scope, ChangeSet changes)
    {
        var mark = scope.MarkRemoteChanges;
        foreach (var item in changes.Items)
        {
            var tombstone = item.IsTombstone();
            if (tombstone) scope.PendingDeletes.RemoveAll(d => d.Id == item.Id); // we both deleted it: nothing to resolve

            var local = scope.Find(item.Id);
            if (local != null && IsDirty(local))
            {
                // The same content here and there is no conflict: a push of ours that landed unacknowledged (ADR 0049, point 4).
                if (!tombstone && item.ContentHash() == local.ContentHash())
                    (local.Revision, local.SyncedHash) = (item.Revision, local.ContentHash());
                else NoteOnServer(local, item);
                continue; // otherwise local edit wins the pull; the push then reports the conflict
            }
            if (local == null && scope.PendingDeletes.Any(d => d.Id == item.Id)) continue; // so does a local delete: no resurrecting it

            if (tombstone)
            {
                scope.RemoveById(item.Id);
                continue;
            }

            scope.ApplyRemote(item, local, mark);
        }
        scope.Revision = changes.Revision;
    }

    /// <summary>
    /// A refused change whose server side already says what this device has (ADR 0049, point 4): the same content, or a delete
    /// on both sides. Nothing to decide, so the local side simply takes the server's revision.
    /// </summary>
    static bool SameAsHere(ISyncScope scope, RemoteItem server)
    {
        var local = scope.Find(server.Id);
        if (server.IsTombstone())
        {
            if (local != null || !scope.PendingDeletes.Any(d => d.Id == server.Id)) return false;
            scope.PendingDeletes.RemoveAll(d => d.Id == server.Id);
            return true;
        }
        if (local == null || server.ContentHash() != local.ContentHash()) return false;
        (local.Revision, local.SyncedHash) = (server.Revision, local.ContentHash());
        return true;
    }

    public static void ApplySyncMetadata(ISyncItem stored, RemoteItem item, ISyncItem? previousLocal, bool mark)
    {
        var was = previousLocal?.SyncedHash ?? "";
        stored.Id = item.Id;
        stored.Revision = item.Revision;
        stored.SyncedHash = stored.ContentHash();
        if (mark && stored.SyncedHash != was)
            stored.ChangedBy = string.IsNullOrEmpty(item.UpdatedBy) ? "a teammate" : item.UpdatedBy;
        if (mark && stored is RequestDef changed && previousLocal is RequestDef && stored.SyncedHash != was)
            changed.PullCount++; // tabs editing an older copy are now stale
    }
}

/// <summary>Shared helpers for inspecting <see cref="RemoteItem"/> instances across sync engines and UI view models.</summary>
public static class RemoteItemExtensions
{
    public static bool IsTombstone(this RemoteItem item) =>
        item.Request == null &&
        item.Folder == null &&
        item.Collection == null &&
        item.Environment == null &&
        item.Globals == null;

    public static string ContentHash(this RemoteItem item) =>
        item.Request?.ContentHash()
        ?? item.Folder?.ContentHash()
        ?? item.Collection?.ContentHash()
        ?? item.Environment?.ContentHash()
        ?? item.Globals?.ContentHash()
        ?? "";

    public static string Title(this RemoteItem item, ISyncItem? local = null) =>
        (item.Request?.Name
         ?? item.Folder?.Name
         ?? item.Collection?.Name
         ?? item.Environment?.Name
         ?? (item.Globals != null ? "Global Variables" : null)) is { Length: > 0 } n
            ? n
            : (local?.Name ?? (item.Id == "globals" ? "Global Variables" : "item"));
}
