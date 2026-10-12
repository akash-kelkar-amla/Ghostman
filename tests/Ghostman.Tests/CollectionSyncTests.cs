using Ghostman.Core.Models;
using Ghostman.Core.Sharing;

namespace Ghostman.Tests;

/// <summary>In-memory stand-in for the sync server: one revision counter, per-request revision, optimistic push.</summary>
class FakeServer : ISharingClient
{
    readonly Dictionary<string, (long Rev, RequestDef? Req)> items = new();
    long rev;

    public Task<string> CreateAsync(string name) => throw new NotSupportedException();
    public Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() => throw new NotSupportedException();
    public Task InviteAsync(string collectionId, string email) => throw new NotSupportedException();
    public Task<IReadOnlyList<Member>> MembersAsync(string collectionId) => throw new NotSupportedException();
    public Task RemoveMemberAsync(string collectionId, string email) => throw new NotSupportedException();
    public Task DeleteAsync(string collectionId) => throw new NotSupportedException();

    public Task<ChangeSet> PullAsync(string collectionId, long since) =>
        Task.FromResult(new ChangeSet(rev, items.Where(i => i.Value.Rev > since)
            .Select(i => new RemoteRequest(i.Key, i.Value.Rev, i.Value.Req?.Duplicate().WithId(i.Key))).ToList()));

    public Task<PushResult> PushAsync(string collectionId, IReadOnlyList<RequestChange> changes)
    {
        var ok = new List<RemoteRequest>();
        var bad = new List<RemoteRequest>();
        foreach (var ch in changes)
        {
            var cur = items.TryGetValue(ch.Id, out var e) ? e.Rev : 0;
            if (cur != ch.BaseRevision) { bad.Add(new(ch.Id, cur, items[ch.Id].Req)); continue; }
            items[ch.Id] = (++rev, ch.Request);
            ok.Add(new(ch.Id, rev, null));
        }
        return Task.FromResult(new PushResult(rev, ok, bad));
    }
}

static class SyncTestExtensions
{
    public static RequestDef WithId(this RequestDef r, string id) { r.Id = id; return r; }
}

public class CollectionSyncTests
{
    static Collection Shared(params RequestDef[] rs)
    {
        var c = new Collection { Name = "shared", SharedId = "col1" };
        foreach (var r in rs) c.Requests.Add(r);
        return c;
    }

    static RequestDef Req(string name, string url = "http://x") => new() { Name = name, Url = url };

    [Fact]
    public async Task Saved_request_reaches_the_other_user()
    {
        var server = new FakeServer();
        var mine = Shared(Req("a"));
        var theirs = Shared();

        await CollectionSync.SyncAsync(mine, server);
        await CollectionSync.SyncAsync(theirs, server);

        Assert.Equal("a", Assert.Single(theirs.Requests).Name);
        Assert.Equal(mine.Requests[0].Id, theirs.Requests[0].Id);
    }

    [Fact]
    public async Task Edit_by_one_user_updates_the_other_in_place()
    {
        var server = new FakeServer();
        var mine = Shared(Req("a"));
        var theirs = Shared();
        await CollectionSync.SyncAsync(mine, server);
        await CollectionSync.SyncAsync(theirs, server);

        theirs.Requests[0].Url = "http://changed";
        await CollectionSync.SyncAsync(theirs, server);
        var conflicts = await CollectionSync.SyncAsync(mine, server);

        Assert.Empty(conflicts);
        Assert.Equal("http://changed", Assert.Single(mine.Requests).Url);
    }

    [Fact]
    public async Task Unchanged_requests_are_not_pushed_again()
    {
        var server = new FakeServer();
        var mine = Shared(Req("a"));
        await CollectionSync.SyncAsync(mine, server);
        var rev = mine.Requests[0].Revision;

        await CollectionSync.SyncAsync(mine, server);

        Assert.Equal(rev, mine.Requests[0].Revision);
    }

    [Fact]
    public async Task Both_edit_same_request_gives_a_conflict_and_keeps_the_local_edit()
    {
        var server = new FakeServer();
        var mine = Shared(Req("a"));
        var theirs = Shared();
        await CollectionSync.SyncAsync(mine, server);
        await CollectionSync.SyncAsync(theirs, server);

        theirs.Requests[0].Url = "http://theirs";
        await CollectionSync.SyncAsync(theirs, server);
        mine.Requests[0].Url = "http://mine";
        var conflicts = await CollectionSync.SyncAsync(mine, server);

        var x = Assert.Single(conflicts);
        Assert.Equal("http://mine", x.Local!.Url);
        Assert.Equal("http://theirs", x.Remote.Request!.Url);
    }

    [Fact]
    public async Task Take_theirs_replaces_the_local_edit()
    {
        var (server, mine, conflict) = await Conflicting();

        CollectionSync.TakeTheirs(mine, conflict);

        Assert.Equal("http://theirs", Assert.Single(mine.Requests).Url);
        Assert.Empty(await CollectionSync.SyncAsync(mine, server));
    }

    [Fact]
    public async Task Keep_mine_wins_at_the_next_sync()
    {
        var (server, mine, conflict) = await Conflicting();

        CollectionSync.KeepMine(mine, conflict);
        Assert.Empty(await CollectionSync.SyncAsync(mine, server));

        var fresh = Shared();
        await CollectionSync.SyncAsync(fresh, server);
        Assert.Equal("http://mine", Assert.Single(fresh.Requests).Url);
    }

    [Fact]
    public async Task Delete_propagates_to_the_other_user()
    {
        var server = new FakeServer();
        var mine = Shared(Req("a"));
        var theirs = Shared();
        await CollectionSync.SyncAsync(mine, server);
        await CollectionSync.SyncAsync(theirs, server);

        mine.RemoveRequest(mine.Requests[0]);
        await CollectionSync.SyncAsync(mine, server);
        await CollectionSync.SyncAsync(theirs, server);

        Assert.Empty(theirs.Requests);
        Assert.Empty(mine.PendingDeletes);
    }

    [Fact]
    public async Task Local_edit_of_a_request_deleted_remotely_is_a_conflict_not_a_loss()
    {
        var server = new FakeServer();
        var mine = Shared(Req("a"));
        var theirs = Shared();
        await CollectionSync.SyncAsync(mine, server);
        await CollectionSync.SyncAsync(theirs, server);

        theirs.RemoveRequest(theirs.Requests[0]);
        await CollectionSync.SyncAsync(theirs, server);
        mine.Requests[0].Url = "http://mine";
        var conflicts = await CollectionSync.SyncAsync(mine, server);

        Assert.Null(Assert.Single(conflicts).Remote.Request);
        Assert.Single(mine.Requests);
    }

    [Fact]
    public async Task Edit_made_while_pushing_is_still_pending()
    {
        var server = new FakeServer();
        var mine = Shared(Req("a"));
        await CollectionSync.SyncAsync(mine, server);
        mine.Requests[0].Url = "http://one";
        await CollectionSync.SyncAsync(mine, server);
        mine.Requests[0].Url = "http://two";

        Assert.NotEqual(mine.Requests[0].SyncedHash, mine.Requests[0].ContentHash());
    }

    [Fact]
    public async Task Unshared_collection_cannot_sync()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CollectionSync.SyncAsync(new Collection(), new FakeServer()));
    }

    [Fact]
    public void Duplicate_gets_new_identities_and_is_not_shared()
    {
        var c = Shared(Req("a"));
        c.Requests[0].Revision = 5;

        var copy = c.Duplicate();

        Assert.Null(copy.SharedId);
        Assert.NotEqual(c.Requests[0].Id, copy.Requests[0].Id);
        Assert.Equal(0, copy.Requests[0].Revision);
    }

    [Fact]
    public void Sync_fields_survive_a_json_round_trip()
    {
        var c = Shared(Req("a"));
        c.SyncRevision = 7;
        c.Requests[0].Revision = 3;
        c.PendingDeletes.Add(new("gone", 2));

        var back = System.Text.Json.JsonSerializer.Deserialize<Collection>(System.Text.Json.JsonSerializer.Serialize(c))!;

        Assert.Equal("col1", back.SharedId);
        Assert.Equal(7, back.SyncRevision);
        Assert.Equal(c.Requests[0].Id, back.Requests[0].Id);
        Assert.Equal(3, back.Requests[0].Revision);
        Assert.Equal(new DeletedRequest("gone", 2), Assert.Single(back.PendingDeletes));
    }

    static async Task<(FakeServer, Collection, SyncConflict)> Conflicting()
    {
        var server = new FakeServer();
        var mine = Shared(Req("a"));
        var theirs = Shared();
        await CollectionSync.SyncAsync(mine, server);
        await CollectionSync.SyncAsync(theirs, server);
        theirs.Requests[0].Url = "http://theirs";
        await CollectionSync.SyncAsync(theirs, server);
        mine.Requests[0].Url = "http://mine";
        var conflict = Assert.Single(await CollectionSync.SyncAsync(mine, server));
        return (server, mine, conflict);
    }
}
