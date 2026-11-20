using System.Security.Cryptography;
using System.Text.Json;
using Ghostman.Core.Models;

namespace Ghostman.Core.Sharing;

/// <summary>
/// Synchronization engine for personal workspace scopes (ADR 0054, ADR 0055, Phase 4).
/// Syncs collections, folders, requests, environments, and globals within a user's personal cloud workspace,
/// enforcing the anti-wipe guard (Step 4.4): an empty or quarantined local store
/// never pushes deletes of server collections.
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

        // Settle pending push if unacknowledged (ADR 0049)
        if (data.PendingPush is { } pending)
        {
            var receipt = await client.ReceiptScopeAsync(workspaceId, pending.Key);
            if (receipt != null) Settle(data, receipt, pending.Sent);
            data.PendingPush = null;
        }

        var initialLocalCollectionCount = data.Collections.Count;

        // Pull phase
        var pulled = await client.PullScopeAsync(workspaceId, data.WorkspaceRevision);
        var fullResync = pulled.FullResyncRequired;

        if (fullResync || pulled.Revision < data.WorkspaceRevision)
        {
            pulled = await client.PullScopeAsync(workspaceId, 0);

            if (fullResync)
            {
                // Full resync reconciliation (ADR 0053, ADR 0054, ADR 0055, Invariant 3)
                var activeCollections = pulled.Items.Where(i => i.Collection != null).Select(i => i.Id).ToHashSet();
                var activeFolders = pulled.Items.Where(i => i.Folder != null).Select(i => i.Id).ToHashSet();
                var activeRequests = pulled.Items.Where(i => i.Request != null).Select(i => i.Id).ToHashSet();
                var activeEnvs = pulled.Items.Where(i => i.Environment != null).Select(i => i.Id).ToHashSet();

                foreach (var c in data.Collections.Where(c => c.Revision > 0 && !activeCollections.Contains(c.Id)).ToList())
                {
                    data.Collections.Remove(c);
                }

                foreach (var c in data.Collections)
                {
                    foreach (var f in c.Folders.Where(f => f.Revision > 0 && !activeFolders.Contains(f.Id)).ToList())
                        c.Folders.Remove(f);
                    foreach (var r in c.Requests.Where(r => r.Revision > 0 && !activeRequests.Contains(r.Id)).ToList())
                        c.Requests.Remove(r);
                }

                foreach (var e in data.Envs.Where(e => e.Revision > 0 && !activeEnvs.Contains(e.Id)).ToList())
                {
                    data.Envs.Remove(e);
                }

                var allActive = activeCollections.Concat(activeFolders).Concat(activeRequests).Concat(activeEnvs).ToHashSet();
                data.PendingDeletes.RemoveAll(d => !allActive.Contains(d.Id));
            }
        }

        ApplyPull(data, pulled);

        // Anti-Wipe Guard (Step 4.4):
        // An empty or quarantined local store must never push deletes of server collections.
        var wipeDetected = isQuarantined || (initialLocalCollectionCount == 0 && (pulled.Revision > 0 || pulled.Items.Count > 0));
        if (wipeDetected)
        {
            data.PendingDeletes.Clear();
        }

        // Push phase
        var sent = new Dictionary<string, (ISyncItem Item, string Hash)>();
        var changes = new List<ItemChange>();

        foreach (var c in data.Collections.Where(c => !c.IsShared && IsDirty(c)).ToList())
        {
            sent[c.Id] = (c, c.ContentHash());
            changes.Add(new ItemChange(c.Id, c.Revision, null, null, c.Snapshot()));
        }

        foreach (var c in data.Collections.Where(c => !c.IsShared))
        {
            foreach (var f in c.Folders.Where(IsDirty).ToList())
            {
                f.CollectionId = c.Id;
                sent[f.Id] = (f, f.ContentHash());
                changes.Add(new ItemChange(f.Id, f.Revision, null, f.Snapshot(), null));
            }

            foreach (var r in c.Requests.Where(IsDirty).ToList())
            {
                r.CollectionId = c.Id;
                sent[r.Id] = (r, r.ContentHash());
                changes.Add(new ItemChange(r.Id, r.Revision, r.Duplicate().WithId(r.Id), null, null));
            }
        }

        foreach (var env in data.Envs.Where(IsDirty).ToList())
        {
            sent[env.Id] = (env, env.ContentHash());
            changes.Add(new ItemChange(env.Id, env.Revision, null, null, null, env.Snapshot(), null));
        }

        if (data.Globals.Count > 0 && (data.GlobalsRevision == 0 || data.GlobalsContentHash() != data.GlobalsSyncedHash))
        {
            changes.Add(new ItemChange("globals", data.GlobalsRevision, null, null, null, null, data.GlobalsSnapshot()));
        }

        if (!wipeDetected)
        {
            foreach (var d in data.PendingDeletes)
                changes.Add(new ItemChange(d.Id, d.Revision, null, null, null));
        }

        if (changes.Count == 0) return Array.Empty<SyncConflict>();

        var key = Guid.NewGuid().ToString("N");
        data.PendingPush = new(key, sent.ToDictionary(s => s.Key, s => s.Value.Hash));
        if (!wipeDetected)
        {
            foreach (var d in data.PendingDeletes) data.PendingPush.Sent[d.Id] = "";
        }
        if (changes.Any(ch => ch.Id == "globals"))
            data.PendingPush.Sent["globals"] = data.GlobalsContentHash();

        var result = await client.PushScopeAsync(workspaceId, changes, key);
        data.PendingPush = null;
        data.PendingDeletes.RemoveAll(d => result.Accepted.Any(a => a.Id == d.Id));

        foreach (var a in result.Accepted)
        {
            if (a.Id == "globals")
            {
                data.GlobalsRevision = a.Revision;
                data.GlobalsSyncedHash = data.GlobalsContentHash();
                continue;
            }

            if (!sent.TryGetValue(a.Id, out var s)) continue;
            s.Item.Revision = a.Revision;
            s.Item.SyncedHash = s.Hash;

            if (FindItem(data, a.Id) == null)
                data.PendingDeletes.Add(new DeletedRequest(a.Id, a.Revision));
        }

        if (result.Revision == pulled.Revision + result.Accepted.Count)
            data.WorkspaceRevision = result.Revision;

        return result.Conflicts.Where(x => !SameAsHere(data, x)).Select(x => new SyncConflict(FindItem(data, x.Id), x)).ToList();
    }

    static void Settle(AppData data, PushResult receipt, Dictionary<string, string> sent)
    {
        foreach (var a in receipt.Accepted)
        {
            if (a.Id == "globals")
            {
                data.GlobalsRevision = a.Revision;
                data.GlobalsSyncedHash = data.GlobalsContentHash();
                continue;
            }

            if (!sent.TryGetValue(a.Id, out var hash)) continue;
            data.PendingDeletes.RemoveAll(d => d.Id == a.Id);
            if (hash == "") continue; // delete landed
            if (FindItem(data, a.Id) is not { } item) data.PendingDeletes.Add(new DeletedRequest(a.Id, a.Revision));
            else if (item.Revision < a.Revision) (item.Revision, item.SyncedHash) = (a.Revision, hash);
        }
    }

    static void ApplyPull(AppData data, ChangeSet changes)
    {
        foreach (var item in changes.Items)
        {
            var isTombstone = item.Request == null && item.Folder == null && item.Collection == null && item.Environment == null && item.Globals == null;
            if (isTombstone)
            {
                data.PendingDeletes.RemoveAll(d => d.Id == item.Id);
                RemoveAny(data, item.Id);
                continue;
            }

            if (item.Collection is { } cDef)
            {
                var local = data.Collections.FirstOrDefault(c => c.Id == item.Id);
                if (local != null && IsDirty(local))
                {
                    if (cDef.ContentHash() == local.ContentHash())
                        (local.Revision, local.SyncedHash) = (item.Revision, local.ContentHash());
                    continue;
                }
                if (local == null)
                {
                    local = new Collection { Id = item.Id };
                    data.Collections.Add(local);
                }
                local.CopyFrom(cDef);
                local.Revision = item.Revision;
                local.SyncedHash = local.ContentHash();
            }
            else if (item.Folder is { } fDef)
            {
                var targetCol = FindCollectionForFolder(data, fDef);
                if (targetCol != null)
                {
                    var localF = targetCol.Folders.FirstOrDefault(f => f.Id == item.Id);
                    if (localF != null && IsDirty(localF))
                    {
                        if (fDef.ContentHash() == localF.ContentHash())
                            (localF.Revision, localF.SyncedHash) = (item.Revision, localF.ContentHash());
                        continue;
                    }
                    if (localF == null)
                    {
                        localF = new Folder { Id = item.Id };
                        targetCol.Folders.Add(localF);
                    }
                    localF.CopyFrom(fDef);
                    localF.Revision = item.Revision;
                    localF.SyncedHash = localF.ContentHash();
                }
            }
            else if (item.Request is { } rDef)
            {
                var targetCol = FindCollectionForRequest(data, rDef);
                if (targetCol != null)
                {
                    var localR = targetCol.Requests.FirstOrDefault(r => r.Id == item.Id);
                    if (localR != null && IsDirty(localR))
                    {
                        if (rDef.ContentHash() == localR.ContentHash())
                            (localR.Revision, localR.SyncedHash) = (item.Revision, localR.ContentHash());
                        continue;
                    }
                    if (localR == null)
                    {
                        localR = new RequestDef { Id = item.Id };
                        targetCol.Requests.Add(localR);
                    }
                    localR.CopyFrom(rDef);
                    localR.Revision = item.Revision;
                    localR.SyncedHash = localR.ContentHash();
                }
            }
            else if (item.Environment is { } eDef)
            {
                var localE = data.Envs.FirstOrDefault(e => e.Id == item.Id);
                if (localE != null && IsDirty(localE))
                {
                    if (eDef.ContentHash() == localE.ContentHash())
                        (localE.Revision, localE.SyncedHash) = (item.Revision, localE.ContentHash());
                    continue;
                }
                if (localE == null)
                {
                    localE = new EnvironmentSet { Id = item.Id };
                    data.Envs.Add(localE);
                }
                localE.CopyFrom(eDef);
                localE.Revision = item.Revision;
                localE.SyncedHash = localE.ContentHash();
            }
            else if (item.Globals is { } gDef)
            {
                if (data.GlobalsRevision == 0 || data.GlobalsContentHash() == data.GlobalsSyncedHash || gDef.ContentHash() == data.GlobalsContentHash())
                {
                    data.CopyGlobalsFrom(gDef);
                    data.GlobalsRevision = item.Revision;
                    data.GlobalsSyncedHash = data.GlobalsContentHash();
                }
            }
        }

        data.WorkspaceRevision = changes.Revision;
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

        foreach (var col in data.Collections)
        {
            var f = col.Folders.FirstOrDefault(x => x.Id == id);
            if (f != null) return f;

            var r = col.Requests.FirstOrDefault(x => x.Id == id);
            if (r != null) return r;
        }

        return null;
    }

    public static bool IsDirty(ISyncItem i) => i.Revision == 0 || i.ContentHash() != i.SyncedHash;

    static RequestDef WithId(this RequestDef r, string id) { r.Id = id; return r; }

    static bool SameAsHere(AppData data, RemoteItem server)
    {
        if (server.Id == "globals")
        {
            return server.Globals != null && server.Globals.ContentHash() == data.GlobalsContentHash();
        }

        var local = FindItem(data, server.Id);
        if (server.Request == null && server.Folder == null && server.Collection == null && server.Environment == null && server.Globals == null)
        {
            if (local != null || !data.PendingDeletes.Any(d => d.Id == server.Id)) return false;
            data.PendingDeletes.RemoveAll(d => d.Id == server.Id);
            return true;
        }
        if (local == null) return false;

        string serverHash = server.Globals != null ? server.Globals.ContentHash()
            : server.Environment != null ? server.Environment.ContentHash()
            : server.Collection != null ? server.Collection.ContentHash()
            : server.Folder != null ? server.Folder.ContentHash()
            : server.Request != null ? server.Request.ContentHash()
            : "";

        if (serverHash != local.ContentHash()) return false;

        (local.Revision, local.SyncedHash) = (server.Revision, local.ContentHash());
        return true;
    }

    public static string ContentHash(this CollectionDef c)
    {
        var vars = (c.Variables ?? Array.Empty<Variable>())
            .Where(v => !v.Secret)
            .Select(v => new { v.Key, v.Value, v.Enabled, v.Description })
            .ToList();

        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            c.Id,
            c.Name,
            c.OrderKey,
            Variables = vars
        });
        return Convert.ToHexString(SHA256.HashData(payload));
    }

    public static string ContentHash(this EnvironmentDef e)
    {
        var nonSecrets = (e.Variables ?? Array.Empty<Variable>())
            .Where(v => !v.Secret)
            .Select(v => new { v.Key, v.Value, v.Enabled, v.Description })
            .ToList();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            e.Id,
            e.Name,
            Variables = nonSecrets
        });
        return Convert.ToHexString(SHA256.HashData(payload));
    }

    public static string ContentHash(this GlobalsDef g)
    {
        var nonSecrets = (g.Variables ?? Array.Empty<Variable>())
            .Where(v => !v.Secret)
            .Select(v => new { v.Key, v.Value, v.Enabled, v.Description })
            .ToList();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Id = "globals",
            Variables = nonSecrets
        });
        return Convert.ToHexString(SHA256.HashData(payload));
    }

    public static string GlobalsContentHash(this AppData data)
    {
        var nonSecrets = data.Globals
            .Where(v => !v.Secret)
            .Select(v => new { v.Key, v.Value, v.Enabled, v.Description })
            .ToList();
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Id = "globals",
            Variables = nonSecrets
        });
        return Convert.ToHexString(SHA256.HashData(payload));
    }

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
        if (conflict.Local is Collection c)
        {
            c.Revision = conflict.Remote.Revision;
        }
        else if (conflict.Local is EnvironmentSet env)
        {
            env.Revision = conflict.Remote.Revision;
        }
        else if (conflict.Remote.Id == "globals")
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

        if (conflict.Remote.Collection is { } cDef)
        {
            var col = data.Collections.FirstOrDefault(c => c.Id == conflict.Remote.Id);
            if (col == null)
            {
                col = new Collection { Id = conflict.Remote.Id };
                data.Collections.Add(col);
            }
            col.CopyFrom(cDef);
            col.Revision = conflict.Remote.Revision;
            col.SyncedHash = col.ContentHash();
        }
        else if (conflict.Remote.Environment is { } eDef)
        {
            var env = data.Envs.FirstOrDefault(e => e.Id == conflict.Remote.Id);
            if (env == null)
            {
                env = new EnvironmentSet { Id = conflict.Remote.Id };
                data.Envs.Add(env);
            }
            env.CopyFrom(eDef);
            env.Revision = conflict.Remote.Revision;
            env.SyncedHash = env.ContentHash();
        }
        else if (conflict.Remote.Globals is { } gDef)
        {
            data.CopyGlobalsFrom(gDef);
            data.GlobalsRevision = conflict.Remote.Revision;
            data.GlobalsSyncedHash = data.GlobalsContentHash();
        }
        else if (conflict.Remote.Request is { } rDef)
        {
            var targetCol = FindCollectionForRequest(data, rDef) ?? data.Collections.FirstOrDefault();
            if (targetCol != null)
            {
                var req = targetCol.Requests.FirstOrDefault(r => r.Id == conflict.Remote.Id);
                if (req == null)
                {
                    req = new RequestDef { Id = conflict.Remote.Id };
                    targetCol.Requests.Add(req);
                }
                req.CopyFrom(rDef);
                req.Revision = conflict.Remote.Revision;
                req.SyncedHash = req.ContentHash();
            }
        }
        else if (conflict.Remote.Folder is { } fDef)
        {
            var targetCol = FindCollectionForFolder(data, fDef) ?? data.Collections.FirstOrDefault();
            if (targetCol != null)
            {
                var folder = targetCol.Folders.FirstOrDefault(f => f.Id == conflict.Remote.Id);
                if (folder == null)
                {
                    folder = new Folder { Id = conflict.Remote.Id };
                    targetCol.Folders.Add(folder);
                }
                folder.CopyFrom(fDef);
                folder.Revision = conflict.Remote.Revision;
                folder.SyncedHash = folder.ContentHash();
            }
        }
        else
        {
            RemoveAny(data, conflict.Remote.Id);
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

    public static string TitleOf(SyncConflict conflict) =>
        (conflict.Remote.Request?.Name
         ?? conflict.Remote.Folder?.Name
         ?? conflict.Remote.Collection?.Name
         ?? conflict.Remote.Environment?.Name
         ?? (conflict.Remote.Globals != null ? "Global Variables" : null)) is { Length: > 0 } n
            ? n
            : (conflict.Local?.Name ?? (conflict.Remote.Id == "globals" ? "Global Variables" : "item"));
}
