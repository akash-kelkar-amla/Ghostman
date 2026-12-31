using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Xunit;

namespace Ghostman.Tests;

class FakeWorkspaceServer : ISharingClient
{
    readonly Dictionary<string, RemoteItem> items = new();
    long rev;
    readonly Dictionary<string, PushResult> receipts = new();

    public Task<ScopeInfo> GetPersonalWorkspaceAsync() =>
        Task.FromResult(new ScopeInfo("ws-personal", "Personal Workspace", rev));

    public Task<ChangeSet> PullScopeAsync(string scopeId, long since) =>
        Task.FromResult(new ChangeSet(rev, items.Values.Where(i => i.Revision > since).ToList()));

    public Task<PushResult?> ReceiptScopeAsync(string scopeId, string key) =>
        Task.FromResult(receipts.GetValueOrDefault(key));

    public List<ItemChange> LastPushedChanges { get; } = new();

    /// <summary>The next push is applied but its answer never arrives.</summary>
    public bool LoseNextPushReply;

    public Task<PushResult> PushScopeAsync(string scopeId, IReadOnlyList<ItemChange> changes, string key)
    {
        LastPushedChanges.Clear();
        LastPushedChanges.AddRange(changes);

        if (receipts.TryGetValue(key, out var seen)) return Task.FromResult(seen);
        var ok = new List<RemoteItem>();
        var bad = new List<RemoteItem>();

        foreach (var ch in changes)
        {
            var curRev = items.TryGetValue(ch.Id, out var cur) ? cur.Revision : 0;
            if (curRev != ch.BaseRevision)
            {
                bad.Add(items.GetValueOrDefault(ch.Id) ?? new RemoteItem(ch.Id, 0, null));
                continue;
            }

            var nextRev = ++rev;
            var item = new RemoteItem(ch.Id, nextRev, ch.Request, ch.Folder, "user@x.com", ch.Collection, ch.Environment, ch.Globals);
            items[ch.Id] = item;
            ok.Add(item with { Request = null, Folder = null, Collection = null, Environment = null, Globals = null });
        }

        var result = new PushResult(rev, ok, bad);
        receipts[key] = result;
        if (LoseNextPushReply) { LoseNextPushReply = false; throw new HttpRequestException("reply lost"); }
        return Task.FromResult(result);
    }

    // Default interface implementations satisfy other members
    public Task<string> CreateAsync(string name) => throw new NotImplementedException();
    public Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() => throw new NotImplementedException();
    public Task InviteAsync(string collectionId, string email) => throw new NotImplementedException();
    public Task<IReadOnlyList<Member>> MembersAsync(string collectionId) => throw new NotImplementedException();
    public Task RemoveMemberAsync(string collectionId, string email) => throw new NotImplementedException();
    public Task DeleteAsync(string collectionId) => throw new NotImplementedException();
    public Task<IReadOnlyList<Invitation>> InvitationsAsync() => throw new NotImplementedException();
    public Task AcceptAsync(string collectionId) => throw new NotImplementedException();
    public Task DeclineAsync(string collectionId) => throw new NotImplementedException();
    public Task<ChangeSet> PullAsync(string collectionId, long since) => PullScopeAsync(collectionId, since);
    public Task<PushResult> PushAsync(string collectionId, IReadOnlyList<ItemChange> changes, string key) => PushScopeAsync(collectionId, changes, key);
    public Task<PushResult?> ReceiptAsync(string collectionId, string key) => ReceiptScopeAsync(collectionId, key);
}

public class WorkspaceSyncTests
{
    readonly FakeWorkspaceServer server = new();

    [Fact] // QA-073
    public async Task WorkspaceSync_LeavesACollectionSharedSinceItsUploadAlone()
    {
        var col = new Collection { Name = "API", Requests = [new RequestDef { Name = "r", Url = "http://x/1" }] };
        var data = new AppData { Collections = [col] };
        await WorkspaceSync.SyncAsync(data, server);
        col.Share("shared-1");

        // Another device still has the personal copy and edits it; this one pulls the whole workspace again.
        var other = new AppData();
        await WorkspaceSync.SyncAsync(other, server);
        other.Collections[0].Requests[0].Url = "http://x/other";
        other.Collections[0].Requests.Add(new RequestDef { Name = "new" });
        await WorkspaceSync.SyncAsync(other, server);
        data.WorkspaceRevision = 0;
        await WorkspaceSync.SyncAsync(data, server);

        var r = Assert.Single(Assert.Single(data.Collections).Requests);
        Assert.Equal(("http://x/1", 0), (r.Url, r.Revision)); // still to be uploaded to the shared collection
        Assert.Equal(0, col.Revision);
    }

    [Fact]
    public async Task WorkspaceSync_UploadsAndDownloadsCollectionsFoldersAndRequests()
    {
        var deviceA = new AppData();
        var col = new Collection { Name = "Backend APIs", OrderKey = "a0" };
        var folder = new Folder { Name = "Auth" };
        var req = new RequestDef { Name = "Login", Method = "POST", Url = "https://api.test/login" };

        col.Folders.Add(folder);
        col.Requests.Add(req);
        deviceA.Collections.Add(col);

        // First sync on Device A uploads everything
        var conflictsA = await WorkspaceSync.SyncAsync(deviceA, server);
        Assert.Empty(conflictsA);
        Assert.Equal(3, deviceA.WorkspaceRevision); // 1 collection + 1 folder + 1 request
        Assert.Equal("ws-personal", deviceA.WorkspaceId);

        // Device B starts empty and syncs from server
        var deviceB = new AppData();
        var conflictsB = await WorkspaceSync.SyncAsync(deviceB, server);
        Assert.Empty(conflictsB);
        Assert.Single(deviceB.Collections);

        var syncedCol = deviceB.Collections[0];
        Assert.Equal("Backend APIs", syncedCol.Name);
        Assert.Equal("a0", syncedCol.OrderKey);
        Assert.Single(syncedCol.Folders);
        Assert.Equal("Auth", syncedCol.Folders[0].Name);
        Assert.Single(syncedCol.Requests);
        Assert.Equal("Login", syncedCol.Requests[0].Name);
    }

    [Fact]
    public async Task WorkspaceSync_SyncsOrderKeyAndVariablesWhileOmittingSecrets()
    {
        var deviceA = new AppData();
        var col = new Collection { Name = "Shop API", OrderKey = "b1" };
        col.Variables.Add(new Variable { Key = "baseUrl", Value = "https://shop.test", Initial = "https://shop.test", Enabled = true, Secret = false });
        col.Variables.Add(new Variable { Key = "apiKey", Value = "super-secret-token", Initial = "super-secret-token", Enabled = true, Secret = true });
        deviceA.Collections.Add(col);

        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B syncs
        var deviceB = new AppData();
        await WorkspaceSync.SyncAsync(deviceB, server);

        var syncedCol = Assert.Single(deviceB.Collections);
        Assert.Equal("b1", syncedCol.OrderKey);

        // Non-secret variable is present
        var publicVar = Assert.Single(syncedCol.Variables);
        Assert.Equal("baseUrl", publicVar.Key);
        Assert.Equal("https://shop.test", publicVar.Value);

        // Secret variable was NEVER synced to server
        Assert.DoesNotContain(syncedCol.Variables, v => v.Key == "apiKey");
    }

    [Fact]
    public async Task AntiWipeGuard_EmptyStoreNeverDeletesServerCollections()
    {
        // Device A has 2 collections on server
        var deviceA = new AppData();
        deviceA.Collections.Add(new Collection { Name = "Users API" });
        deviceA.Collections.Add(new Collection { Name = "Billing API" });
        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B starts completely empty (e.g. new install or corrupted local store)
        var deviceB = new AppData();
        // Even if an accidental delete was somehow queued in pending deletes
        deviceB.PendingDeletes.Add(new DeletedRequest("arbitrary-id", 1));

        // When Device B syncs, the anti-wipe guard triggers:
        // It must NOT delete server collections, but instead hydrate local state
        var conflicts = await WorkspaceSync.SyncAsync(deviceB, server);
        Assert.Empty(conflicts);

        // Device B received the 2 collections from the cloud
        Assert.Equal(2, deviceB.Collections.Count);
        Assert.Contains(deviceB.Collections, c => c.Name == "Users API");
        Assert.Contains(deviceB.Collections, c => c.Name == "Billing API");
        Assert.Empty(deviceB.PendingDeletes);

        // Device A syncs again and confirms both collections are still on the server
        await WorkspaceSync.SyncAsync(deviceA, server);
        Assert.Equal(2, deviceA.Collections.Count);
    }

    [Fact]
    public async Task AntiWipeGuard_CollectionDeletedAfterTheFirstPushLostItsReply_IsStillDeleted()
    {
        var device = new AppData();
        var col = new Collection { Name = "Only API" };
        device.Collections.Add(col);
        server.LoseNextPushReply = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => WorkspaceSync.SyncAsync(device, server));

        // Never acknowledged, so its cursor is still 0, but this device did upload: it is not a lost one.
        device.Collections.Remove(col);
        WorkspaceSync.QueueDelete(device, col);
        await WorkspaceSync.SyncAsync(device, server);

        var other = new AppData();
        await WorkspaceSync.SyncAsync(other, server);
        Assert.Empty(other.Collections);
    }

    [Fact]
    public async Task AntiWipeGuard_QuarantinedStoreSuppressesDeletes()
    {
        var deviceA = new AppData();
        var col = new Collection { Name = "Important API" };
        deviceA.Collections.Add(col);
        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B has quarantined store flag
        var deviceB = new AppData();
        deviceB.PendingDeletes.Add(new DeletedRequest(col.Id, col.Revision));

        await WorkspaceSync.SyncAsync(deviceB, server, isQuarantined: true);

        // Deletes were suppressed by the guard
        Assert.Empty(deviceB.PendingDeletes);

        // Device A confirms data is still alive on server
        var deviceA2 = new AppData();
        await WorkspaceSync.SyncAsync(deviceA2, server);
        Assert.Single(deviceA2.Collections);
        Assert.Equal("Important API", deviceA2.Collections[0].Name);
    }

    [Fact]
    public async Task WorkspaceSync_PreservesLocalSecretsWhenPullingUpdatedCollectionFromServer()
    {
        // Device A creates collection with a public variable
        var deviceA = new AppData();
        var colA = new Collection { Name = "Payments API", OrderKey = "a0" };
        colA.Variables.Add(new Variable { Key = "env", Value = "staging", Initial = "staging", Secret = false });
        deviceA.Collections.Add(colA);
        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B syncs collection and adds a local secret variable
        var deviceB = new AppData();
        await WorkspaceSync.SyncAsync(deviceB, server);
        var colB = deviceB.Collections[0];
        colB.Variables.Add(new Variable { Key = "privateKey", Value = "sec_12345", Initial = "sec_12345", Secret = true });
        // Local secret does not change ContentHash, so it is not dirty
        Assert.Equal(colB.SyncedHash, colB.ContentHash());

        // Device A renames the collection and adds another public variable
        colA.Name = "Payments & Payouts API";
        colA.Variables.Add(new Variable { Key = "timeoutMs", Value = "5000", Initial = "5000", Secret = false });
        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B pulls changes from server
        await WorkspaceSync.SyncAsync(deviceB, server);
        Assert.Equal("Payments & Payouts API", colB.Name);
        Assert.Contains(colB.Variables, v => v.Key == "env" && v.Value == "staging");
        Assert.Contains(colB.Variables, v => v.Key == "timeoutMs" && v.Value == "5000");

        // Secret variable on Device B was preserved!
        var secret = Assert.Single(colB.Variables.Where(v => v.Secret));
        Assert.Equal("privateKey", secret.Key);
        Assert.Equal("sec_12345", secret.Value);
    }

    [Fact]
    public async Task WorkspaceSync_PropagatesCollectionRenamesAndOrderKeyChanges()
    {
        var deviceA = new AppData();
        var colA = new Collection { Name = "Original Name", OrderKey = "a0" };
        deviceA.Collections.Add(colA);
        await WorkspaceSync.SyncAsync(deviceA, server);

        var deviceB = new AppData();
        await WorkspaceSync.SyncAsync(deviceB, server);
        Assert.Equal("Original Name", deviceB.Collections[0].Name);
        Assert.Equal("a0", deviceB.Collections[0].OrderKey);

        // Device A renames and changes order key
        colA.Name = "Renamed Name";
        colA.OrderKey = "b2";
        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B pulls updates
        await WorkspaceSync.SyncAsync(deviceB, server);
        Assert.Equal("Renamed Name", deviceB.Collections[0].Name);
        Assert.Equal("b2", deviceB.Collections[0].OrderKey);
    }

    [Fact]
    public async Task WorkspaceSync_SyncsCollectionDeletesWhenNonEmpty()
    {
        var deviceA = new AppData();
        var col1 = new Collection { Name = "Col 1" };
        var col2 = new Collection { Name = "Col 2" };
        deviceA.Collections.Add(col1);
        deviceA.Collections.Add(col2);
        await WorkspaceSync.SyncAsync(deviceA, server);

        var deviceB = new AppData();
        await WorkspaceSync.SyncAsync(deviceB, server);
        Assert.Equal(2, deviceB.Collections.Count);

        // Device A deletes Col 1 (leaving Col 2, so store is NOT empty)
        deviceA.Collections.Remove(col1);
        deviceA.PendingDeletes.Add(new DeletedRequest(col1.Id, col1.Revision));
        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B syncs and Col 1 is deleted
        await WorkspaceSync.SyncAsync(deviceB, server);
        Assert.Single(deviceB.Collections);
        Assert.Equal("Col 2", deviceB.Collections[0].Name);
    }

    [Fact]
    public async Task WorkspaceSync_SyncsEnvironmentsAndGlobalsAcrossDevices()
    {
        var deviceA = new AppData();
        var envA = new EnvironmentSet { Name = "Staging" };
        envA.Vars.Add(new Variable { Key = "host", Value = "staging.api.test", Initial = "staging.api.test", Enabled = true, Secret = false });
        deviceA.Envs.Add(envA);

        deviceA.Globals.Add(new Variable { Key = "globalFlag", Value = "true", Initial = "true", Enabled = true, Secret = false });

        // Device A syncs
        var conflictsA = await WorkspaceSync.SyncAsync(deviceA, server);
        Assert.Empty(conflictsA);
        Assert.True(deviceA.WorkspaceRevision > 0);
        Assert.True(envA.Revision > 0);
        Assert.True(deviceA.GlobalsRevision > 0);

        // Device B syncs from server
        var deviceB = new AppData();
        var conflictsB = await WorkspaceSync.SyncAsync(deviceB, server);
        Assert.Empty(conflictsB);

        // Environment synced to Device B
        var syncedEnv = Assert.Single(deviceB.Envs);
        Assert.Equal("Staging", syncedEnv.Name);
        Assert.Equal(envA.Id, syncedEnv.Id);
        var hostVar = Assert.Single(syncedEnv.Vars);
        Assert.Equal("host", hostVar.Key);
        Assert.Equal("staging.api.test", hostVar.Value);

        // Globals synced to Device B
        var syncedGlobal = Assert.Single(deviceB.Globals);
        Assert.Equal("globalFlag", syncedGlobal.Key);
        Assert.Equal("true", syncedGlobal.Value);
    }

    [Fact]
    public async Task WorkspaceSync_PreservesLocalSecretsWhenPullingUpdatedEnvironment()
    {
        // Device A creates environment with secret and non-secret variables
        var deviceA = new AppData();
        var envA = new EnvironmentSet { Name = "Production" };
        envA.Vars.Add(new Variable { Key = "apiUrl", Value = "https://prod.api.com", Initial = "https://prod.api.com", Secret = false });
        envA.Vars.Add(new Variable { Key = "apiKey", Value = "token-device-a", Initial = "token-device-a", Secret = true });
        deviceA.Envs.Add(envA);

        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B syncs
        var deviceB = new AppData();
        await WorkspaceSync.SyncAsync(deviceB, server);

        var envB = Assert.Single(deviceB.Envs);
        Assert.Equal("Production", envB.Name);
        // On initial pull, secret variable exists with blank value
        var secretB = Assert.Single(envB.Vars.Where(v => v.Secret));
        Assert.Equal("apiKey", secretB.Key);
        Assert.Equal("", secretB.Value);

        // User on Device B provides their local secret value
        secretB.Value = "token-device-b-local";
        // Local secret does not alter ContentHash (Invariant 15)
        Assert.Equal(envB.SyncedHash, envB.ContentHash());

        // Device A updates environment: renames and adds another public variable
        envA.Name = "Production Global";
        envA.Vars.Add(new Variable { Key = "region", Value = "us-east-1", Initial = "us-east-1", Secret = false });
        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B pulls updates from server
        await WorkspaceSync.SyncAsync(deviceB, server);

        Assert.Equal("Production Global", envB.Name);
        Assert.Contains(envB.Vars, v => v.Key == "apiUrl" && v.Value == "https://prod.api.com");
        Assert.Contains(envB.Vars, v => v.Key == "region" && v.Value == "us-east-1");

        // Local secret on Device B was preserved!
        var preservedSecret = Assert.Single(envB.Vars.Where(v => v.Secret));
        Assert.Equal("apiKey", preservedSecret.Key);
        Assert.Equal("token-device-b-local", preservedSecret.Value);
    }

    [Fact]
    public async Task WorkspaceSync_PreservesLocalSecretsWhenPullingUpdatedGlobals()
    {
        // Device A creates globals with secret and non-secret
        var deviceA = new AppData();
        deviceA.Globals.Add(new Variable { Key = "appEnv", Value = "live", Initial = "live", Secret = false });
        deviceA.Globals.Add(new Variable { Key = "masterKey", Value = "sec-dev-a", Initial = "sec-dev-a", Secret = true });

        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B syncs
        var deviceB = new AppData();
        await WorkspaceSync.SyncAsync(deviceB, server);

        var secGlobalB = Assert.Single(deviceB.Globals.Where(v => v.Secret));
        Assert.Equal("masterKey", secGlobalB.Key);
        Assert.Equal("", secGlobalB.Value);

        // Device B sets local secret
        secGlobalB.Value = "sec-dev-b-local";
        Assert.Equal(deviceB.GlobalsSyncedHash, deviceB.GlobalsContentHash());

        // Device A modifies non-secret global
        deviceA.Globals.First(v => v.Key == "appEnv").EditInitial("production");
        deviceA.Globals.Add(new Variable { Key = "telemetry", Value = "off", Initial = "off", Secret = false });
        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B pulls changes
        await WorkspaceSync.SyncAsync(deviceB, server);

        Assert.Contains(deviceB.Globals, v => v.Key == "appEnv" && v.Value == "production");
        Assert.Contains(deviceB.Globals, v => v.Key == "telemetry" && v.Value == "off");

        // Local secret in Globals was preserved
        var preserved = Assert.Single(deviceB.Globals.Where(v => v.Secret));
        Assert.Equal("masterKey", preserved.Key);
        Assert.Equal("sec-dev-b-local", preserved.Value);
    }

    [Fact]
    public async Task Invariant15_SecretCanary_SecretsAreNeverPresentInWirePayload()
    {
        var envCanary = "CANARY_ENV_SECRET_DO_NOT_LEAK_98765";
        var globalCanary = "CANARY_GLOBAL_SECRET_DO_NOT_LEAK_12345";
        var colCanary = "CANARY_COL_SECRET_DO_NOT_LEAK_54321";

        var deviceA = new AppData();

        var col = new Collection { Name = "SecretCol" };
        col.Variables.Add(new Variable { Key = "colSec", Value = colCanary, Initial = colCanary, Secret = true });
        col.Variables.Add(new Variable { Key = "colPub", Value = "pub-val", Initial = "pub-val", Secret = false });
        deviceA.Collections.Add(col);

        var env = new EnvironmentSet { Name = "SecretEnv" };
        env.Vars.Add(new Variable { Key = "envSec", Value = envCanary, Initial = envCanary, Secret = true });
        env.Vars.Add(new Variable { Key = "envPub", Value = "pub-val", Initial = "pub-val", Secret = false });
        deviceA.Envs.Add(env);

        deviceA.Globals.Add(new Variable { Key = "globSec", Value = globalCanary, Initial = globalCanary, Secret = true });
        deviceA.Globals.Add(new Variable { Key = "globPub", Value = "pub-val", Initial = "pub-val", Secret = false });

        await WorkspaceSync.SyncAsync(deviceA, server);

        // Serialize all pushed changes to raw json wire text
        var wireJson = System.Text.Json.JsonSerializer.Serialize(server.LastPushedChanges);

        // Canary check: Not a single canary value appears in the wire payload!
        Assert.DoesNotContain(envCanary, wireJson);
        Assert.DoesNotContain(globalCanary, wireJson);
        Assert.DoesNotContain(colCanary, wireJson);

        // Verify that the secret variables pushed had blanked values
        var envChange = server.LastPushedChanges.Single(c => c.Id == env.Id);
        Assert.NotNull(envChange.Environment);
        var envSecVar = Assert.Single(envChange.Environment.Variables!.Where(v => v.Secret));
        Assert.Equal("envSec", envSecVar.Key);
        Assert.Equal("", envSecVar.Value);

        var globChange = server.LastPushedChanges.Single(c => c.Id == "globals");
        Assert.NotNull(globChange.Globals);
        var globSecVar = Assert.Single(globChange.Globals.Variables!.Where(v => v.Secret));
        Assert.Equal("globSec", globSecVar.Key);
        Assert.Equal("", globSecVar.Value);

        var colChange = server.LastPushedChanges.Single(c => c.Id == col.Id);
        Assert.NotNull(colChange.Collection);
        // Note: CollectionDef variables omits secrets completely
        Assert.DoesNotContain(colChange.Collection.Variables ?? Array.Empty<Variable>(), v => v.Secret);
    }

    [Fact]
    public async Task WorkspaceSync_SyncsEnvironmentDeletes()
    {
        var deviceA = new AppData();
        var env1 = new EnvironmentSet { Name = "Env 1" };
        var env2 = new EnvironmentSet { Name = "Env 2" };
        deviceA.Envs.Add(env1);
        deviceA.Envs.Add(env2);
        // Also have a collection so store is not empty
        deviceA.Collections.Add(new Collection { Name = "Col" });

        await WorkspaceSync.SyncAsync(deviceA, server);

        var deviceB = new AppData();
        await WorkspaceSync.SyncAsync(deviceB, server);
        Assert.Equal(2, deviceB.Envs.Count);

        // Device A deletes Env 1
        deviceA.Envs.Remove(env1);
        deviceA.PendingDeletes.Add(new DeletedRequest(env1.Id, env1.Revision));
        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B syncs and Env 1 is removed
        await WorkspaceSync.SyncAsync(deviceB, server);
        Assert.Single(deviceB.Envs);
        Assert.Equal("Env 2", deviceB.Envs[0].Name);
    }

    static string Sha(string json) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json)));

    /// <summary>A different hash would mark every item already synced as edited, so the hashed text is pinned here.</summary>
    [Fact]
    public void ContentHash_of_each_shape_stays_the_same()
    {
        const string head = """{"Id":"c1","Name":"Api","OrderKey":"a0","Variables":[{"Key":"host","Value":"initial","Enabled":true,"Description":"d"}]""";
        const string auth = ""","Auth":{"Type":"Bearer","Token":"","User":"","Pass":"","KeyName":"X-API-Key","KeyValue":"","InQuery":false},"PreRequestScript":"pre","PostResponseScript":null}""";
        var c = new Collection { Id = "c1", Name = "Api", OrderKey = "a0" };
        c.Variables.Add(new Variable { Key = "host", Value = "current", Initial = "initial", Description = "d" });
        c.Variables.Add(new Variable { Key = "key", Value = "hidden", Initial = "hidden", Secret = true });

        Assert.Equal(Sha(head + "}"), c.ContentHash());
        c.Documentation = "docs";
        Assert.Equal(Sha(head + ""","Documentation":"docs"}"""), c.ContentHash());
        c.Auth = new AuthDef { Type = AuthType.Bearer, Token = "hidden" };
        c.PreRequestScript = "pre";
        Assert.Equal(Sha(head + ""","Documentation":"docs" """.TrimEnd() + auth), c.ContentHash());
        c.Documentation = null;
        Assert.Equal(Sha(head + auth), c.ContentHash());

        var env = new EnvironmentSet { Id = "e1", Name = "Dev" };
        foreach (var v in c.Variables) env.Vars.Add(v);
        Assert.Equal(Sha("""{"Id":"e1","Name":"Dev","Variables":[{"Key":"host","Value":"initial","Enabled":true,"Description":"d"}]}"""), env.ContentHash());
    }
}
