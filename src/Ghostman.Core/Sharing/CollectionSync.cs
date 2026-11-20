using Ghostman.Core.Models;

namespace Ghostman.Core.Sharing;

/// <summary>A request or folder changed here and on the server since the last sync; <see cref="Local"/> is null if only the server side exists (deleted here).</summary>
public record SyncConflict(ISyncItem? Local, RemoteItem Remote);

/// <summary>
/// Pull-then-push sync of one shared collection (ADR 0020, 0021). Granularity is the item (a request or a folder): a
/// pull never overwrites a local edit or resurrects a local delete, and a push the server refuses comes back as a
/// <see cref="SyncConflict"/>.
/// </summary>
public static class CollectionSync
{
    public static async Task<IReadOnlyList<SyncConflict>> SyncAsync(Collection c, ISharingClient client)
    {
        var id = c.SharedId ?? throw new InvalidOperationException("Collection is not shared.");
        // A push whose answer never came is settled first: the server's receipt says what it took (ADR 0049, point 3).
        if (c.PendingPush is { } pending)
        {
            var receipt = await client.ReceiptAsync(id, pending.Key);
            if (c.SharedId != id) return Array.Empty<SyncConflict>();
            if (receipt != null) Settle(c, receipt, pending.Sent);
            c.PendingPush = null;
        }
        var pulled = await client.PullAsync(id, c.SyncRevision);
        if (c.SharedId != id) return Array.Empty<SyncConflict>();

        var fullResync = pulled.FullResyncRequired;
        // A server that is behind our cursor (restored from a backup) would never send us anything: start over.
        // A full resync is also required when the server has compacted tombstones past our cursor (ADR 0053).
        if (fullResync || (pulled.Revision < c.SyncRevision && c.SharedId == id))
        {
            pulled = await client.PullAsync(id, 0);
            if (c.SharedId != id) return Array.Empty<SyncConflict>();

            if (fullResync)
            {
                // Full resync reconciliation (ADR 0053, Invariant 3):
                // Any local item previously synced (Revision > 0) that is absent from the full pull was deleted
                // and compacted on the server; remove it locally so it does NOT resurrect.
                var serverActiveIds = pulled.Items
                    .Where(i => i.Request != null || i.Folder != null)
                    .Select(i => i.Id)
                    .ToHashSet();

                foreach (var item in Items(c).Where(i => i.Revision > 0 && !serverActiveIds.Contains(i.Id)).ToList())
                {
                    Remove(c, item);
                }
                c.PendingDeletes.RemoveAll(d => !serverActiveIds.Contains(d.Id));
            }
        }
        Pull(c, pulled);

        var sent = new Dictionary<string, (ISyncItem Item, string Hash)>();
        var changes = new List<ItemChange>();
        foreach (var item in Items(c).Where(IsDirty).ToList())
        {
            sent[item.Id] = (item, item.ContentHash()); // hash of what is sent, so an edit made mid-push stays dirty
            changes.Add(Change(item));
        }
        foreach (var d in c.PendingDeletes) changes.Add(new(d.Id, d.Revision, null));
        if (changes.Count == 0) return Array.Empty<SyncConflict>();

        // Remembered until the answer arrives, so a lost answer is settled from the receipt instead of pushed again.
        var key = Guid.NewGuid().ToString("N");
        c.PendingPush = new(key, sent.ToDictionary(s => s.Key, s => s.Value.Hash));
        foreach (var d in c.PendingDeletes) c.PendingPush.Sent[d.Id] = "";
        var result = await client.PushAsync(id, changes, key);
        if (c.SharedId != id) return Array.Empty<SyncConflict>();
        c.PendingPush = null;
        c.PendingDeletes.RemoveAll(d => result.Accepted.Any(a => a.Id == d.Id));
        foreach (var a in result.Accepted)
        {
            if (!sent.TryGetValue(a.Id, out var s)) continue;
            s.Item.Revision = a.Revision;
            s.Item.SyncedHash = s.Hash;
            // Deleted here while its push was on the way: delete it on the server too, on top of what was just accepted.
            if (Find(c, a.Id) == null) c.PendingDeletes.Add(new(a.Id, a.Revision));
        }
        // Revisions go up by one per accepted change. Anything more means a teammate pushed between our pull and our
        // push: leave the cursor at what we pulled so their change is fetched next time instead of skipped for good.
        if (result.Revision == pulled.Revision + result.Accepted.Count) c.SyncRevision = result.Revision;

        return result.Conflicts.Where(x => !SameAsHere(c, x)).Select(x => new SyncConflict(Find(c, x.Id), x)).ToList();
    }

    /// <summary>
    /// Applies the answer to a push that arrived without this device learning of it. An accepted item takes its revision; if it
    /// was edited again since, it stays dirty on top of it. One deleted here since gets its delete queued against that revision.
    /// </summary>
    static void Settle(Collection c, PushResult receipt, Dictionary<string, string> sent)
    {
        foreach (var a in receipt.Accepted)
        {
            if (!sent.TryGetValue(a.Id, out var hash)) continue;
            c.PendingDeletes.RemoveAll(d => d.Id == a.Id);
            if (hash == "") continue; // our delete landed
            if (Find(c, a.Id) is not { } item) c.PendingDeletes.Add(new(a.Id, a.Revision));
            else if (item.Revision < a.Revision) (item.Revision, item.SyncedHash) = (a.Revision, hash);
        }
    }

    /// <summary>
    /// A refused change whose server side already says what this device has (ADR 0049, point 4): the same content, or a delete
    /// on both sides. Nothing to decide, so the local side simply takes the server's revision.
    /// </summary>
    static bool SameAsHere(Collection c, RemoteItem server)
    {
        var local = Find(c, server.Id);
        if (server.Request == null && server.Folder == null)
        {
            if (local != null || !c.PendingDeletes.Any(d => d.Id == server.Id)) return false;
            c.PendingDeletes.RemoveAll(d => d.Id == server.Id);
            return true;
        }
        if (local == null || Hash(server) != local.ContentHash()) return false;
        (local.Revision, local.SyncedHash) = (server.Revision, local.ContentHash());
        return true;
    }

    static string Hash(RemoteItem item) => item.Request?.ContentHash() ?? item.Folder!.ContentHash();

    /// <summary>Discards the local version in favour of the server's (a server-side delete removes it).</summary>
    public static void TakeTheirs(Collection c, SyncConflict conflict)
    {
        c.PendingDeletes.RemoveAll(d => d.Id == conflict.Remote.Id); // my delete is dropped
        Apply(c, conflict.Remote, conflict.Local);
    }

    /// <summary>Keeps the local version (or my delete): it is rebased onto the server's revision and pushed at the next sync.</summary>
    public static void KeepMine(Collection c, SyncConflict conflict)
    {
        if (conflict.Local != null) conflict.Local.Revision = conflict.Remote.Revision;
        else
        {
            c.PendingDeletes.RemoveAll(d => d.Id == conflict.Remote.Id);
            c.PendingDeletes.Add(new(conflict.Remote.Id, conflict.Remote.Revision));
        }
    }

    /// <summary>Changes made here that the server does not have yet: edited or never-pushed items and local deletes. Zero for a collection that is not shared.</summary>
    public static int Unsynced(Collection c) => c.SharedId == null ? 0 : Items(c).Count(IsDirty) + c.PendingDeletes.Count;

    static IEnumerable<ISyncItem> Items(Collection c) => c.Requests.Cast<ISyncItem>().Concat(c.Folders);

    static ISyncItem? Find(Collection c, string id) => Items(c).FirstOrDefault(i => i.Id == id);

    public static bool IsDirty(ISyncItem i) => i.Revision == 0 || i.ContentHash() != i.SyncedHash;

    // What goes on the wire: a frozen copy of the item (not Clone(): that drops a request's saved responses).
    static ItemChange Change(ISyncItem item) => item switch
    {
        RequestDef r => new(r.Id, r.Revision, r.Duplicate().WithId(r.Id)),
        Folder f => new(f.Id, f.Revision, null, f.Snapshot()),
        _ => throw new NotSupportedException(item.GetType().Name),
    };

    static RequestDef WithId(this RequestDef r, string id) { r.Id = id; return r; }

    static void Pull(Collection c, ChangeSet changes)
    {
        var mark = c.SyncRevision > 0; // the first pull of a collection just joined is its content, not a teammate's change
        foreach (var item in changes.Items)
        {
            var tombstone = item.Request == null && item.Folder == null;
            if (tombstone) c.PendingDeletes.RemoveAll(d => d.Id == item.Id); // we both deleted it: nothing to resolve
            var local = Find(c, item.Id);
            if (local != null && IsDirty(local))
            {
                // The same content here and there is no conflict: a push of ours that landed unacknowledged (ADR 0049, point 4).
                if (!tombstone && Hash(item) == local.ContentHash()) (local.Revision, local.SyncedHash) = (item.Revision, local.ContentHash());
                continue;                                                            // otherwise local edit wins the pull; the push then reports the conflict
            }
            if (local == null && c.PendingDeletes.Any(d => d.Id == item.Id)) continue; // so does a local delete: no resurrecting it
            Apply(c, item, local, mark);
        }
        c.SyncRevision = changes.Revision;
    }

    /// <summary>
    /// Puts a server version in place of <paramref name="local"/> (null = none yet); an item with neither request nor folder
    /// means deleted. With <paramref name="mark"/>, a change to what was here is flagged with who made it (#65).
    /// </summary>
    static void Apply(Collection c, RemoteItem item, ISyncItem? local, bool mark = false)
    {
        if (item.Request == null && item.Folder == null)
        {
            Remove(c, local);
            return;
        }

        var was = local?.SyncedHash ?? "";
        ISyncItem stored;
        if (item.Request is { } request)
        {
            if (local is RequestDef r) { r.CopyFrom(request); stored = r; } // in place: open tabs keep their link
            else { Remove(c, local); c.Requests.Add(request); stored = request; }
        }
        else
        {
            var folder = item.Folder!;
            if (local is Folder f) { f.CopyFrom(folder); stored = f; }
            else { Remove(c, local); c.Folders.Add(folder); stored = folder; }
        }
        stored.Id = item.Id;
        stored.Revision = item.Revision;
        stored.SyncedHash = stored.ContentHash();
        if (mark && stored.SyncedHash != was) stored.ChangedBy = string.IsNullOrEmpty(item.UpdatedBy) ? "a teammate" : item.UpdatedBy;
        if (stored is RequestDef changed && local is RequestDef && stored.SyncedHash != was) changed.PullCount++; // tabs editing an older copy are now stale
    }

    static void Remove(Collection c, ISyncItem? item)
    {
        if (item is RequestDef r) c.Requests.Remove(r);
        else if (item is Folder f) c.Folders.Remove(f);
    }
}
