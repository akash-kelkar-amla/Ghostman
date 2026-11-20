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

    public Task<PushResult> PushScopeAsync(string scopeId, IReadOnlyList<ItemChange> changes, string key)
    {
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
            var item = new RemoteItem(ch.Id, nextRev, ch.Request, ch.Folder, "user@x.com", ch.Collection);
            items[ch.Id] = item;
            ok.Add(item with { Request = null, Folder = null, Collection = null });
        }

        var result = new PushResult(rev, ok, bad);
        receipts[key] = result;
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
    [Fact]
    public async Task WorkspaceSync_UploadsAndDownloadsCollectionsFoldersAndRequests()
    {
        var server = new FakeWorkspaceServer();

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
        var server = new FakeWorkspaceServer();

        var deviceA = new AppData();
        var col = new Collection { Name = "Shop API", OrderKey = "b1" };
        col.Variables.Add(new Variable { Key = "baseUrl", Value = "https://shop.test", Enabled = true, Secret = false });
        col.Variables.Add(new Variable { Key = "apiKey", Value = "super-secret-token", Enabled = true, Secret = true });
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
        var server = new FakeWorkspaceServer();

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
    public async Task AntiWipeGuard_QuarantinedStoreSuppressesDeletes()
    {
        var server = new FakeWorkspaceServer();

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
        var server = new FakeWorkspaceServer();

        // Device A creates collection with a public variable
        var deviceA = new AppData();
        var colA = new Collection { Name = "Payments API", OrderKey = "a0" };
        colA.Variables.Add(new Variable { Key = "env", Value = "staging", Secret = false });
        deviceA.Collections.Add(colA);
        await WorkspaceSync.SyncAsync(deviceA, server);

        // Device B syncs collection and adds a local secret variable
        var deviceB = new AppData();
        await WorkspaceSync.SyncAsync(deviceB, server);
        var colB = deviceB.Collections[0];
        colB.Variables.Add(new Variable { Key = "privateKey", Value = "sec_12345", Secret = true });
        // Local secret does not change ContentHash, so it is not dirty
        Assert.Equal(colB.SyncedHash, colB.ContentHash());

        // Device A renames the collection and adds another public variable
        colA.Name = "Payments & Payouts API";
        colA.Variables.Add(new Variable { Key = "timeoutMs", Value = "5000", Secret = false });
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
        var server = new FakeWorkspaceServer();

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
        var server = new FakeWorkspaceServer();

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
}
