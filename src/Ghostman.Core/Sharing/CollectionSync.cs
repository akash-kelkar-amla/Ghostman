using Ghostman.Core.Models;

namespace Ghostman.Core.Sharing;

/// <summary>A request changed here and on the server since the last sync; <see cref="Local"/> is null if only the server side exists (deleted here).</summary>
public record SyncConflict(RequestDef? Local, RemoteRequest Remote);

/// <summary>
/// Pull-then-push sync of one shared collection (ADR 0020). Granularity is the request: a pull never
/// overwrites a local edit or resurrects a local delete, and a push the server refuses comes back as a <see cref="SyncConflict"/>.
/// </summary>
public static class CollectionSync
{
    public static async Task<IReadOnlyList<SyncConflict>> SyncAsync(Collection c, ISharingClient client)
    {
        var id = c.SharedId ?? throw new InvalidOperationException("Collection is not shared.");
        var pulled = await client.PullAsync(id, c.SyncRevision);
        // A server that is behind our cursor (restored from a backup) would never send us anything: start over.
        if (pulled.Revision < c.SyncRevision) pulled = await client.PullAsync(id, 0);
        Pull(c, pulled);

        var sent = new Dictionary<string, (RequestDef Req, string Hash)>();
        var changes = new List<RequestChange>();
        foreach (var r in c.Requests.Where(IsDirty))
        {
            sent[r.Id] = (r, r.ContentHash()); // hash of what is sent, so an edit made mid-push stays dirty
            changes.Add(new(r.Id, r.Revision, r.Duplicate().WithId(r.Id))); // not Clone(): that drops the saved responses
        }
        foreach (var d in c.PendingDeletes) changes.Add(new(d.Id, d.Revision, null));
        if (changes.Count == 0) return Array.Empty<SyncConflict>();

        var result = await client.PushAsync(id, changes);
        foreach (var a in result.Accepted)
            if (sent.TryGetValue(a.Id, out var s)) { s.Req.Revision = a.Revision; s.Req.SyncedHash = s.Hash; }
        c.PendingDeletes.RemoveAll(d => result.Accepted.Any(a => a.Id == d.Id));
        // Revisions go up by one per accepted change. Anything more means a teammate pushed between our pull and our
        // push: leave the cursor at what we pulled so their change is fetched next time instead of skipped for good.
        if (result.Revision == pulled.Revision + result.Accepted.Count) c.SyncRevision = result.Revision;

        return result.Conflicts.Select(x => new SyncConflict(c.Requests.FirstOrDefault(r => r.Id == x.Id), x)).ToList();
    }

    /// <summary>Discards the local version in favour of the server's (a server-side delete removes it).</summary>
    public static void TakeTheirs(Collection c, SyncConflict conflict)
    {
        c.PendingDeletes.RemoveAll(d => d.Id == conflict.Remote.Id); // my delete is dropped
        Apply(c, conflict.Remote, conflict.Local == null ? -1 : c.Requests.IndexOf(conflict.Local));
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

    static bool IsDirty(RequestDef r) => r.Revision == 0 || r.ContentHash() != r.SyncedHash;

    static RequestDef WithId(this RequestDef r, string id) { r.Id = id; return r; }

    static void Pull(Collection c, ChangeSet changes)
    {
        foreach (var item in changes.Items)
        {
            if (item.Request == null) c.PendingDeletes.RemoveAll(d => d.Id == item.Id); // we both deleted it: nothing to resolve
            var i = IndexOf(c, item.Id);
            if (i >= 0 && IsDirty(c.Requests[i])) continue;              // local edit wins the pull; the push then reports the conflict
            if (i < 0 && c.PendingDeletes.Any(d => d.Id == item.Id)) continue; // so does a local delete: no resurrecting it
            Apply(c, item, i);
        }
        c.SyncRevision = changes.Revision;
    }

    /// <summary>Puts a server version in place of the request at <paramref name="index"/> (-1 = none yet); a null request means deleted.</summary>
    static void Apply(Collection c, RemoteRequest item, int index)
    {
        if (item.Request == null)
        {
            if (index >= 0) c.Requests.RemoveAt(index);
            return;
        }
        var r = item.Request;
        var was = "";
        if (index >= 0) { was = c.Requests[index].SyncedHash; c.Requests[index].CopyFrom(r); r = c.Requests[index]; } // in place: open tabs keep their link
        else c.Requests.Add(r);
        r.Id = item.Id;
        r.Revision = item.Revision;
        r.SyncedHash = r.ContentHash();
        if (index >= 0 && r.SyncedHash != was) r.PullCount++; // content really changed: tabs editing an older copy are now stale
    }

    static int IndexOf(Collection c, string id)
    {
        for (int i = 0; i < c.Requests.Count; i++) if (c.Requests[i].Id == id) return i;
        return -1;
    }
}
