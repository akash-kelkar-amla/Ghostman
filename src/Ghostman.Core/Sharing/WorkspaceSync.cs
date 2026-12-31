using System.Security.Cryptography;
using System.Text.Json;
using Ghostman.Core.Models;

namespace Ghostman.Core.Sharing;

/// <summary>
/// Synchronization scope adapter for personal workspaces (ADR 0054, ADR 0055, Phase 4).
/// Syncs collections, folders, requests, environments, and globals within a user's personal cloud workspace,
/// enforcing the anti-wipe guard (Step 4.4): a quarantined local store, or an empty one that has never synced, never pushes deletes.
/// Protocol mechanics live in <see cref="SyncEngine"/>.
/// </summary>
public static class WorkspaceSync
{
    public static async Task<IReadOnlyList<SyncConflict>> SyncAsync(AppData data, ISharingClient client, bool isQuarantined = false)
    {
        var workspaceId = data.WorkspaceId;
        if (string.IsNullOrEmpty(workspaceId))
        {
            var ws = await client.GetPersonalWorkspaceAsync();
            workspaceId = ws.Id;
            data.WorkspaceId = ws.Id;
        }

        // Read before the pull moves the cursor. A store that has synced, or tried to, is empty because the user deleted what was in it.
        var isUnhydrated = data.Collections.Count == 0 && data.WorkspaceRevision == 0 && data.PendingPush == null;
        return await SyncEngine.SyncAsync(new WorkspaceScope(data, client, workspaceId, isUnhydrated, isQuarantined));
    }

    // A shared collection is synced by CollectionSync alone: its items' revisions are the shared collection's, not the workspace's.
    static IEnumerable<Collection> Personal(AppData data) => data.Collections.Where(c => !c.IsShared);

    // Where a pulled folder or request goes: the collection it names, else the one that has it, else the one with its folder, else the first.
    static Collection? Home(AppData data, string? collectionId, string? folderId, Func<Collection, bool> holds) =>
        Personal(data).FirstOrDefault(c => c.Id == collectionId)
        ?? Personal(data).FirstOrDefault(holds)
        ?? Personal(data).FirstOrDefault(c => c.Folders.Any(f => f.Id == folderId))
        ?? Personal(data).FirstOrDefault();

    /// <summary>
    /// What the server says about the workspace, without the copies of a collection that has been shared from here since: they
    /// stay in the cloud, and applying them would mark items as synced that the shared collection has never seen.
    /// </summary>
    static List<RemoteItem> WithoutShared(AppData data, IReadOnlyList<RemoteItem> items)
    {
        var shared = data.Collections.Where(c => c.IsShared).ToList();
        var parents = shared.Select(c => c.Id).ToHashSet();
        var ids = shared.SelectMany(c => c.Requests.Select(r => r.Id).Concat(c.Folders.Select(f => f.Id))).Concat(parents).ToHashSet();
        ids.ExceptWith(Items(data).Select(i => i.Id)); // another device's share of a collection this one still holds personally
        return items.Where(i => !ids.Contains(i.Id) && !parents.Contains(i.Request?.CollectionId ?? i.Folder?.CollectionId ?? "")).ToList();
    }

    static IEnumerable<ISyncItem> Items(AppData data) =>
        Personal(data).Cast<ISyncItem>()
            .Concat(Personal(data).SelectMany(c => c.Folders))
            .Concat(Personal(data).SelectMany(c => c.Requests))
            .Concat(data.Envs)
            .Concat(data.Globals.Count > 0 || data.GlobalsRevision != 0 ? [new GlobalsSyncItem(data)] : Array.Empty<ISyncItem>());

    static ISyncItem? FindItem(AppData data, string id) => Items(data).FirstOrDefault(i => i.Id == id);

    /// <summary>
    /// Remembers that the user deleted a collection (with everything in it) or an environment, so the next sync deletes it in the
    /// cloud too. Requests and folders deleted on their own are remembered by their collection.
    /// </summary>
    public static void QueueDelete(AppData data, ISyncItem item)
    {
        IEnumerable<ISyncItem> gone = [item];
        if (item is Collection c)
        {
            if (c.IsShared) return;
            data.PendingDeletes.AddRange(c.PendingDeletes);
            gone = [.. c.Requests, .. c.Folders, c]; // the server knows no nesting: what is left out would stay there as an orphan
        }
        data.PendingDeletes.AddRange(gone.Where(i => i.Revision != 0).Select(i => new DeletedRequest(i.Id, i.Revision)));
    }

    static void RemoveAny(AppData data, string id)
    {
        switch (FindItem(data, id))
        {
            case Collection c: data.Collections.Remove(c); break;
            case EnvironmentSet e: data.Envs.Remove(e); break;
            case Folder f: data.Collections.First(c => c.Folders.Contains(f)).Folders.Remove(f); break;
            case RequestDef r: data.Collections.First(c => c.Requests.Contains(r)).Requests.Remove(r); break;
            case GlobalsSyncItem:
                data.Globals.Clear();
                data.GlobalsRevision = 0;
                data.GlobalsSyncedHash = "";
                break;
        }
    }

    static void ApplyRemoteItem(AppData data, RemoteItem item, ISyncItem? local, bool mark)
    {
        ISyncItem? stored = null;
        if (item.Collection is { } cDef)
        {
            var col = local as Collection ?? data.Collections.FirstOrDefault(c => c.Id == item.Id);
            if (col == null)
            {
                col = new Collection { Id = item.Id };
                data.Collections.Add(col);
            }
            else SyncSecrets.KeepLocal(cDef, col);
            col.CopyFrom(cDef);
            stored = col;
        }
        else if (item.Folder is { } fDef)
        {
            var targetCol = Home(data, fDef.CollectionId, fDef.ParentId, c => c.Folders.Any(f => f.Id == fDef.Id));
            if (targetCol != null)
            {
                var folder = local as Folder ?? targetCol.Folders.FirstOrDefault(f => f.Id == item.Id);
                if (folder == null)
                {
                    folder = new Folder { Id = item.Id };
                    targetCol.Folders.Add(folder);
                }
                else SyncSecrets.KeepLocal(fDef, folder);
                folder.CopyFrom(fDef);
                stored = folder;
            }
        }
        else if (item.Request is { } rDef)
        {
            var targetCol = Home(data, rDef.CollectionId, rDef.FolderId, c => c.Requests.Any(r => r.Id == rDef.Id));
            if (targetCol != null)
            {
                var req = local as RequestDef ?? targetCol.Requests.FirstOrDefault(r => r.Id == item.Id);
                if (req == null)
                {
                    req = new RequestDef { Id = item.Id };
                    targetCol.Requests.Add(req);
                }
                else SyncSecrets.KeepLocal(rDef, req);
                req.CopyFrom(rDef);
                stored = req;
            }
        }
        else if (item.Environment is { } eDef)
        {
            var env = local as EnvironmentSet ?? data.Envs.FirstOrDefault(e => e.Id == item.Id);
            if (env == null)
            {
                env = new EnvironmentSet { Id = item.Id };
                data.Envs.Add(env);
            }
            env.CopyFrom(eDef);
            stored = env;
        }
        else if (item.Globals is { } gDef)
        {
            data.CopyGlobalsFrom(gDef);
            stored = local ?? new GlobalsSyncItem(data);
        }

        if (stored != null)
            SyncEngine.ApplySyncMetadata(stored, item, local, mark);
    }

    public static bool IsDirty(ISyncItem i) => SyncEngine.IsDirty(i);

    public static string ContentHash(this CollectionDef c)
    {
        var vars = NonSecretVars(c.Variables);
        var auth = SyncSecrets.Blank(c.Auth);
        return auth == null && c.PreRequestScript == null && c.PostResponseScript == null
            ? (c.Documentation == null
                ? HashVariables(new { c.Id, c.Name, c.OrderKey, Variables = vars })
                : HashVariables(new { c.Id, c.Name, c.OrderKey, Variables = vars, c.Documentation }))
            : (c.Documentation == null
                ? HashVariables(new { c.Id, c.Name, c.OrderKey, Variables = vars, Auth = auth, c.PreRequestScript, c.PostResponseScript })
                : HashVariables(new { c.Id, c.Name, c.OrderKey, Variables = vars, c.Documentation, Auth = auth, c.PreRequestScript, c.PostResponseScript }));
    }

    public static string ContentHash(this EnvironmentDef e) =>
        HashVariables(new { e.Id, e.Name, Variables = NonSecretVars(e.Variables) });

    public static string ContentHash(this GlobalsDef g) =>
        HashVariables(new { Id = "globals", Variables = NonSecretVars(g.Variables) });

    public static string GlobalsContentHash(this AppData data) =>
        HashVariables(new { Id = "globals", Variables = NonSecretVars(data.GlobalsSnapshot().Variables) });

    static object NonSecretVars(IEnumerable<Variable>? vars) =>
        (vars ?? Array.Empty<Variable>())
            .Where(v => !v.Secret)
            .Select(v => new { v.Key, v.Value, v.Enabled, v.Description })
            .ToList();

    static string HashVariables<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    public static GlobalsDef GlobalsSnapshot(this AppData data) => new(
        data.Globals.Select(SyncSecrets.ForUpload).ToList()
    );

    public static void CopyGlobalsFrom(this AppData data, GlobalsDef def)
    {
        if (def.Variables == null) return;
        var merged = SyncSecrets.KeepLocal(def.Variables, data.Globals);
        data.Globals.Clear();
        foreach (var v in merged) data.Globals.Add(v);
    }

    /// <summary>
    /// Keeps the local version (or local delete), rebasing onto server revision, and returns a recoverable backup copy of the losing remote version (ADR 0056).
    /// </summary>
    public static RecoverableVersion KeepMine(AppData data, SyncConflict conflict)
    {
        if (conflict.Remote.Id == "globals")
        {
            SyncEngine.Rebase(new GlobalsSyncItem(data), conflict.Remote);
        }
        else if (conflict.Local != null)
        {
            SyncEngine.Rebase(conflict.Local, conflict.Remote);
        }
        else
        {
            data.PendingDeletes.RemoveAll(d => d.Id == conflict.Remote.Id);
            data.PendingDeletes.Add(new(conflict.Remote.Id, conflict.Remote.Revision));
        }

        return new RecoverableVersion(
            TitleOf(conflict),
            "Kept local; remote changes preserved as backup",
            DateTime.UtcNow,
            Local: conflict.Local,
            Remote: conflict.Remote,
            LocalWon: true
        );
    }

    /// <summary>
    /// Accepts the remote version, updating local state, and returns a recoverable backup copy of the losing local version (ADR 0056).
    /// </summary>
    public static RecoverableVersion TakeTheirs(AppData data, SyncConflict conflict)
    {
        var losingLocal = conflict.Local;
        data.PendingDeletes.RemoveAll(d => d.Id == conflict.Remote.Id);

        if (conflict.Remote.IsTombstone())
        {
            RemoveAny(data, conflict.Remote.Id);
        }
        else
        {
            ApplyRemoteItem(data, conflict.Remote, conflict.Local, mark: false);
        }

        return new RecoverableVersion(
            TitleOf(conflict),
            "Accepted remote; local version preserved as backup",
            DateTime.UtcNow,
            Local: losingLocal,
            Remote: conflict.Remote,
            LocalWon: false
        );
    }

    public static string TitleOf(SyncConflict conflict) => conflict.Remote.Title(conflict.Local);

    sealed class WorkspaceScope(
        AppData data,
        ISharingClient client,
        string workspaceId,
        bool isUnhydrated,
        bool isQuarantined) : ISyncScope
    {
        public bool IsStillValid => true;
        public long Revision { get => data.WorkspaceRevision; set => data.WorkspaceRevision = value; }
        public PendingPush? PendingPush { get => data.PendingPush; set => data.PendingPush = value; }
        public List<DeletedRequest> PendingDeletes
        {
            get
            {
                // Taken over on every read: a request can be deleted while a sync waits for the server.
                foreach (var c in Personal(data))
                {
                    data.PendingDeletes.AddRange(c.PendingDeletes);
                    c.PendingDeletes.Clear();
                }
                return data.PendingDeletes;
            }
        }
        public bool MarkRemoteChanges => false;

        public async Task<PushResult?> ReceiptAsync(string key) =>
            await client.ReceiptScopeAsync(workspaceId, key) is { } r ? WithoutShared(r) : null;

        public async Task<ChangeSet> PullAsync(long since)
        {
            var pulled = await client.PullScopeAsync(workspaceId, since);
            return pulled with { Items = WorkspaceSync.WithoutShared(data, pulled.Items) };
        }

        public async Task<PushResult> PushAsync(IReadOnlyList<ItemChange> changes, string key) =>
            WithoutShared(await client.PushScopeAsync(workspaceId, changes, key));

        PushResult WithoutShared(PushResult r) =>
            r with { Accepted = WorkspaceSync.WithoutShared(data, r.Accepted), Conflicts = WorkspaceSync.WithoutShared(data, r.Conflicts) };

        public IEnumerable<ISyncItem> AllItems() => Items(data);

        public ISyncItem? Find(string id) => FindItem(data, id);
        public void RemoveById(string id)
        {
            // Deleted elsewhere, but something in it was edited here: it stays, and the push reports the conflict.
            if (FindItem(data, id) is Collection c && (c.Requests.Any(IsDirty) || c.Folders.Any(IsDirty))) c.Revision = ISyncItem.Unacknowledged;
            else RemoveAny(data, id);
        }

        public void ApplyRemote(RemoteItem item, ISyncItem? local, bool mark) => ApplyRemoteItem(data, item, local, mark);

        // Anti-Wipe Guard (Step 4.4): a new, lost or quarantined local store must never push deletes.
        public bool IsWipeDetected(ChangeSet pulled) =>
            isQuarantined || (isUnhydrated && (pulled.Revision > 0 || pulled.Items.Count > 0));

        public void CollectDirtyChanges(Dictionary<string, (ISyncItem? Item, string Hash)> sent, List<ItemChange> changes)
        {
            void Add(ISyncItem item, ItemChange change)
            {
                sent[item.Id] = (item, item.ContentHash());
                changes.Add(change);
            }

            foreach (var c in data.Collections.Where(c => !c.IsShared && IsDirty(c)).ToList())
            {
                Add(c, new ItemChange(c.Id, c.Revision, null, null, SyncSecrets.ForUpload(c)));
            }

            foreach (var c in data.Collections.Where(c => !c.IsShared))
            {
                foreach (var f in c.Folders.Where(IsDirty).ToList())
                {
                    f.CollectionId = c.Id;
                    Add(f, new ItemChange(f.Id, f.Revision, null, SyncSecrets.ForUpload(f), null));
                }

                foreach (var r in c.Requests.Where(IsDirty).ToList())
                {
                    r.CollectionId = c.Id;
                    Add(r, new ItemChange(r.Id, r.Revision, SyncSecrets.ForUpload(r), null, null));
                }
            }

            foreach (var env in data.Envs.Where(IsDirty).ToList())
            {
                Add(env, new ItemChange(env.Id, env.Revision, null, null, null, env.Snapshot(), null));
            }

            var globals = new GlobalsSyncItem(data);
            if ((data.Globals.Count > 0 || data.GlobalsRevision != 0) && IsDirty(globals)) // cleared ones are sent as an empty list
            {
                Add(globals, new ItemChange(globals.Id, globals.Revision, null, null, null, null, data.GlobalsSnapshot()));
            }
        }
    }

    sealed class GlobalsSyncItem(AppData data) : ISyncItem
    {
        public string Id { get => "globals"; set { } }
        public string Name { get => "Global Variables"; set { } }
        public long Revision { get => data.GlobalsRevision; set => data.GlobalsRevision = value; }
        public string SyncedHash { get => data.GlobalsSyncedHash; set => data.GlobalsSyncedHash = value; }
        public string? ChangedBy { get => null; set { } }
        public string ContentHash() => data.GlobalsContentHash();
    }
}
