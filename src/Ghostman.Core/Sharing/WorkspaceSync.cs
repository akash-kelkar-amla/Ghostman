using System.Security.Cryptography;
using System.Text.Json;
using Ghostman.Core.Models;

namespace Ghostman.Core.Sharing;

/// <summary>
/// Synchronization scope adapter for personal workspaces (ADR 0054, ADR 0055, Phase 4).
/// Syncs collections, folders, requests, environments, and globals within a user's personal cloud workspace,
/// enforcing the anti-wipe guard (Step 4.4): an empty or quarantined local store never pushes deletes of server collections.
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

        var initialLocalCollectionCount = data.Collections.Count;
        return await SyncEngine.SyncAsync(new WorkspaceScope(data, client, workspaceId, initialLocalCollectionCount, isQuarantined));
    }

    static Collection? FindCollectionForFolder(AppData data, Folder f)
    {
        if (f.CollectionId is { } cid && data.Collections.FirstOrDefault(c => c.Id == cid) is { } col)
            return col;
        if (data.Collections.FirstOrDefault(c => c.Folders.Any(x => x.Id == f.Id)) is { } colWithFolder)
            return colWithFolder;
        if (f.ParentId is { } pid && data.Collections.FirstOrDefault(c => c.Folders.Any(x => x.Id == pid)) is { } colWithParent)
            return colWithParent;
        return data.Collections.FirstOrDefault();
    }

    static Collection? FindCollectionForRequest(AppData data, RequestDef r)
    {
        if (r.CollectionId is { } cid && data.Collections.FirstOrDefault(c => c.Id == cid) is { } col)
            return col;
        if (data.Collections.FirstOrDefault(c => c.Requests.Any(x => x.Id == r.Id)) is { } colWithReq)
            return colWithReq;
        if (r.FolderId is { } fid && data.Collections.FirstOrDefault(c => c.Folders.Any(f => f.Id == fid)) is { } colWithFolder)
            return colWithFolder;
        return data.Collections.FirstOrDefault();
    }

    static void RemoveAny(AppData data, string id)
    {
        var c = data.Collections.FirstOrDefault(x => x.Id == id);
        if (c != null) { data.Collections.Remove(c); return; }

        var env = data.Envs.FirstOrDefault(x => x.Id == id);
        if (env != null) { data.Envs.Remove(env); return; }

        if (id == "globals")
        {
            data.Globals.Clear();
            data.GlobalsRevision = 0;
            data.GlobalsSyncedHash = "";
            return;
        }

        foreach (var col in data.Collections)
        {
            var f = col.Folders.FirstOrDefault(x => x.Id == id);
            if (f != null) { col.Folders.Remove(f); return; }

            var r = col.Requests.FirstOrDefault(x => x.Id == id);
            if (r != null) { col.Requests.Remove(r); return; }
        }
    }

    static ISyncItem? FindItem(AppData data, string id)
    {
        var c = data.Collections.FirstOrDefault(x => x.Id == id);
        if (c != null) return c;

        var env = data.Envs.FirstOrDefault(x => x.Id == id);
        if (env != null) return env;

        if (id == "globals" && (data.Globals.Count > 0 || data.GlobalsRevision > 0))
            return new GlobalsSyncItem(data);

        foreach (var col in data.Collections)
        {
            var f = col.Folders.FirstOrDefault(x => x.Id == id);
            if (f != null) return f;

            var r = col.Requests.FirstOrDefault(x => x.Id == id);
            if (r != null) return r;
        }

        return null;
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
            var targetCol = FindCollectionForFolder(data, fDef);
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
            var targetCol = FindCollectionForRequest(data, rDef);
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
        HashVariables(new { Id = "globals", Variables = NonSecretVars(data.Globals) });

    static object NonSecretVars(IEnumerable<Variable>? vars) =>
        (vars ?? Array.Empty<Variable>())
            .Where(v => !v.Secret)
            .Select(v => new { v.Key, v.Value, v.Enabled, v.Description })
            .ToList();

    static string HashVariables<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    public static GlobalsDef GlobalsSnapshot(this AppData data) => new(
        data.Globals.Select(v => new Variable
        {
            Key = v.Key,
            Value = v.Secret ? "" : v.Value,
            Enabled = v.Enabled,
            Description = v.Description,
            Secret = v.Secret
        }).ToList()
    );

    public static void CopyGlobalsFrom(this AppData data, GlobalsDef def)
    {
        if (def.Variables == null) return;
        var existingSecrets = data.Globals.Where(v => v.Secret && !string.IsNullOrEmpty(v.Value)).ToDictionary(v => v.Key, v => v.Value);
        data.Globals.Clear();
        foreach (var v in def.Variables)
        {
            var val = v.Value;
            if (v.Secret && existingSecrets.TryGetValue(v.Key, out var localVal))
                val = localVal;
            data.Globals.Add(new Variable
            {
                Key = v.Key,
                Value = val,
                Enabled = v.Enabled,
                Description = v.Description,
                Secret = v.Secret
            });
        }
    }

    /// <summary>
    /// Keeps the local version (or local delete), rebasing onto server revision, and returns a recoverable backup copy of the losing remote version (ADR 0056).
    /// </summary>
    public static RecoverableVersion KeepMine(AppData data, SyncConflict conflict)
    {
        if (conflict.Remote.Id == "globals")
        {
            data.GlobalsRevision = conflict.Remote.Revision;
        }
        else if (conflict.Local != null)
        {
            conflict.Local.Revision = conflict.Remote.Revision;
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

        if (conflict.Remote.Globals is { } gDef)
        {
            data.CopyGlobalsFrom(gDef);
            data.GlobalsRevision = conflict.Remote.Revision;
            data.GlobalsSyncedHash = data.GlobalsContentHash();
        }
        else if (conflict.Remote.IsTombstone())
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
        int initialLocalCollectionCount,
        bool isQuarantined) : ISyncScope
    {
        public bool IsStillValid => true;
        public long Revision { get => data.WorkspaceRevision; set => data.WorkspaceRevision = value; }
        public PendingPush? PendingPush { get => data.PendingPush; set => data.PendingPush = value; }
        public List<DeletedRequest> PendingDeletes => data.PendingDeletes;
        public bool MarkRemoteChanges => false;

        public Task<PushResult?> ReceiptAsync(string key) => client.ReceiptScopeAsync(workspaceId, key);
        public Task<ChangeSet> PullAsync(long since) => client.PullScopeAsync(workspaceId, since);
        public Task<PushResult> PushAsync(IReadOnlyList<ItemChange> changes, string key) => client.PushScopeAsync(workspaceId, changes, key);

        public IEnumerable<ISyncItem> AllItems() =>
            data.Collections.Cast<ISyncItem>()
                .Concat(data.Collections.SelectMany(c => c.Folders))
                .Concat(data.Collections.SelectMany(c => c.Requests))
                .Concat(data.Envs)
                .Concat(data.Globals.Count > 0 || data.GlobalsRevision > 0 ? [new GlobalsSyncItem(data)] : Array.Empty<ISyncItem>());

        public ISyncItem? Find(string id) => FindItem(data, id);
        public void RemoveById(string id) => RemoveAny(data, id);
        public void ApplyRemote(RemoteItem item, ISyncItem? local, bool mark) => ApplyRemoteItem(data, item, local, mark);

        // Anti-Wipe Guard (Step 4.4): an empty or quarantined local store must never push deletes of server collections.
        public bool IsWipeDetected(ChangeSet pulled) =>
            isQuarantined || (initialLocalCollectionCount == 0 && (pulled.Revision > 0 || pulled.Items.Count > 0));

        public void CollectDirtyChanges(Dictionary<string, (ISyncItem? Item, string Hash)> sent, List<ItemChange> changes)
        {
            foreach (var c in data.Collections.Where(c => !c.IsShared && IsDirty(c)).ToList())
            {
                sent[c.Id] = (c, c.ContentHash());
                changes.Add(new ItemChange(c.Id, c.Revision, null, null, SyncSecrets.ForUpload(c)));
            }

            foreach (var c in data.Collections.Where(c => !c.IsShared))
            {
                foreach (var f in c.Folders.Where(IsDirty).ToList())
                {
                    f.CollectionId = c.Id;
                    sent[f.Id] = (f, f.ContentHash());
                    changes.Add(new ItemChange(f.Id, f.Revision, null, SyncSecrets.ForUpload(f), null));
                }

                foreach (var r in c.Requests.Where(IsDirty).ToList())
                {
                    r.CollectionId = c.Id;
                    sent[r.Id] = (r, r.ContentHash());
                    changes.Add(new ItemChange(r.Id, r.Revision, SyncSecrets.ForUpload(r), null, null));
                }
            }

            foreach (var env in data.Envs.Where(IsDirty).ToList())
            {
                sent[env.Id] = (env, env.ContentHash());
                changes.Add(new ItemChange(env.Id, env.Revision, null, null, null, env.Snapshot(), null));
            }

            var globals = new GlobalsSyncItem(data);
            if (data.Globals.Count > 0 && IsDirty(globals))
            {
                sent[globals.Id] = (globals, globals.ContentHash());
                changes.Add(new ItemChange(globals.Id, globals.Revision, null, null, null, null, data.GlobalsSnapshot()));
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
