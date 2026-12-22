using Ghostman.Core.Models;

namespace Ghostman.Core.Sharing;

/// <summary>
/// Pull-then-push sync of one shared collection (ADR 0020, 0021). Granularity is the item (a request or a folder): a
/// pull never overwrites a local edit or resurrects a local delete, and a push the server refuses comes back as a
/// <see cref="SyncConflict"/>. Protocol mechanics live in <see cref="SyncEngine"/>.
/// </summary>
public static class CollectionSync
{
    public static Task<IReadOnlyList<SyncConflict>> SyncAsync(Collection c, ISharingClient client)
    {
        var id = c.SharedId ?? throw new InvalidOperationException("Collection is not shared.");
        return SyncEngine.SyncAsync(new CollectionScope(c, client, id));
    }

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

    public static bool IsDirty(ISyncItem i) => SyncEngine.IsDirty(i);

    static IEnumerable<ISyncItem> Items(Collection c)
    {
        IEnumerable<ISyncItem> items = c.Requests.Cast<ISyncItem>().Concat(c.Folders);
        if (c.Variables.Count > 0 || c.Auth != null || c.PreRequestScript != null || c.PostResponseScript != null || c.Documentation != null || c.Revision > 0)
            items = items.Append(c);
        return items;
    }

    static ISyncItem? Find(Collection c, string id) => Items(c).FirstOrDefault(i => i.Id == id);

    // What goes on the wire: a frozen copy of the item without secrets or saved responses (ADR 0082).
    static ItemChange Change(ISyncItem item) => item switch
    {
        RequestDef r => new(r.Id, r.Revision, SyncSecrets.ForUpload(r)),
        Folder f => new(f.Id, f.Revision, null, SyncSecrets.ForUpload(f)),
        Collection col => new(col.Id, col.Revision, null, null, SyncSecrets.ForUpload(col)),
        _ => throw new NotSupportedException(item.GetType().Name),
    };

    /// <summary>
    /// Puts a server version in place of <paramref name="local"/> (null = none yet); an item with neither request nor folder
    /// means deleted. With <paramref name="mark"/>, a change to what was here is flagged with who made it (#65).
    /// </summary>
    static void Apply(Collection c, RemoteItem item, ISyncItem? local, bool mark = false)
    {
        if (item.Request == null && item.Folder == null && item.Collection == null)
        {
            Remove(c, local);
            return;
        }

        ISyncItem stored;
        if (item.Request is { } request)
        {
            if (local is RequestDef r) { SyncSecrets.KeepLocal(request, r); r.CopyFrom(request); stored = r; } // in place: open tabs keep their link
            else { Remove(c, local); c.Requests.Add(request); stored = request; }
        }
        else if (item.Folder is { } folder)
        {
            if (local is Folder f) { SyncSecrets.KeepLocal(folder, f); f.CopyFrom(folder); stored = f; }
            else { Remove(c, local); c.Folders.Add(folder); stored = folder; }
        }
        else
        {
            SyncSecrets.KeepLocal(item.Collection!, c);
            c.CopyFrom(item.Collection!);
            stored = c;
        }
        SyncEngine.ApplySyncMetadata(stored, item, local, mark);
    }

    static void Remove(Collection c, ISyncItem? item)
    {
        if (item is RequestDef r) c.Requests.Remove(r);
        else if (item is Folder f) c.Folders.Remove(f);
    }

    sealed class CollectionScope(Collection c, ISharingClient client, string id) : ISyncScope
    {
        public bool IsStillValid => c.SharedId == id;
        public long Revision { get => c.SyncRevision; set => c.SyncRevision = value; }
        public PendingPush? PendingPush { get => c.PendingPush; set => c.PendingPush = value; }
        public List<DeletedRequest> PendingDeletes => c.PendingDeletes;
        public bool MarkRemoteChanges => c.SyncRevision > 0; // the first pull of a collection just joined is its content, not a teammate's change

        public Task<PushResult?> ReceiptAsync(string key) => client.ReceiptAsync(id, key);
        public Task<ChangeSet> PullAsync(long since) => client.PullAsync(id, since);
        public Task<PushResult> PushAsync(IReadOnlyList<ItemChange> changes, string key) => client.PushAsync(id, changes, key);

        public IEnumerable<ISyncItem> AllItems() => Items(c);
        public ISyncItem? Find(string itemId) => CollectionSync.Find(c, itemId);
        public void RemoveById(string itemId) => Remove(c, CollectionSync.Find(c, itemId));
        public void ApplyRemote(RemoteItem item, ISyncItem? local, bool mark) => Apply(c, item, local, mark);
        public bool IsWipeDetected(ChangeSet pulled) => false;

        public void CollectDirtyChanges(Dictionary<string, (ISyncItem? Item, string Hash)> sent, List<ItemChange> changes)
        {
            foreach (var item in Items(c).Where(IsDirty).ToList())
            {
                sent[item.Id] = (item, item.ContentHash()); // hash of what is sent, so an edit made mid-push stays dirty
                changes.Add(Change(item));
            }
        }
    }
}
