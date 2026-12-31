using Ghostman.Core.Models;
using Ghostman.Core.Sharing;

namespace Ghostman.Tests;

/// <summary>In-memory stand-in for the sync server: one revision counter, per-request revision, optimistic push.</summary>
class FakeServer : ISharingClient
{
    readonly Dictionary<string, (long Rev, RequestDef? Req, Folder? Folder)> items = new();
    long rev;

    public Task<string> CreateAsync(string name) => throw new NotSupportedException();
    public Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() => throw new NotSupportedException();
    public Task InviteAsync(string collectionId, string email) => throw new NotSupportedException();
    public Task<IReadOnlyList<Member>> MembersAsync(string collectionId) => throw new NotSupportedException();
    public Task RemoveMemberAsync(string collectionId, string email) => throw new NotSupportedException();
    public Task DeleteAsync(string collectionId) => throw new NotSupportedException();
    public Task<IReadOnlyList<Invitation>> InvitationsAsync() => throw new NotSupportedException();
    public Task AcceptAsync(string collectionId) => throw new NotSupportedException();
    public Task DeclineAsync(string collectionId) => throw new NotSupportedException();

    public long CompactedRevision { get; set; }

    public void CompactTombstones(long upToRev)
    {
        CompactedRevision = upToRev;
        var toRemove = items.Where(i => i.Value.Rev <= upToRev && i.Value.Req == null && i.Value.Folder == null).Select(i => i.Key).ToList();
        foreach (var k in toRemove) items.Remove(k);
    }

    public Task<ChangeSet> PullAsync(string collectionId, long since)
    {
        if (since > 0 && since < CompactedRevision)
            return Task.FromResult(new ChangeSet(rev, Array.Empty<RemoteItem>(), FullResyncRequired: true));

        return Task.FromResult(new ChangeSet(rev, items.Where(i => i.Value.Rev > since)
            .Select(i => new RemoteItem(i.Key, i.Value.Rev, i.Value.Req?.Duplicate().WithId(i.Key), i.Value.Folder?.Snapshot())).ToList()));
    }

    readonly Dictionary<string, PushResult> receipts = new();

    public Task<PushResult?> ReceiptAsync(string collectionId, string key) => Task.FromResult(receipts.GetValueOrDefault(key));

    public Task<PushResult> PushAsync(string collectionId, IReadOnlyList<ItemChange> changes, string key)
    {
        if (receipts.TryGetValue(key, out var seen)) return Task.FromResult(seen);
        var ok = new List<RemoteItem>();
        var bad = new List<RemoteItem>();
        foreach (var ch in changes)
        {
            var cur = items.TryGetValue(ch.Id, out var e) ? e.Rev : 0;
            if (cur != ch.BaseRevision) { bad.Add(new(ch.Id, cur, items[ch.Id].Req, items[ch.Id].Folder?.Snapshot())); continue; }
            items[ch.Id] = (++rev, ch.Request, ch.Folder);
            ok.Add(new(ch.Id, rev, null));
        }
        if (ok.Count > 0) receipts[key] = new PushResult(rev, ok, []);
        return Task.FromResult(new PushResult(rev, ok, bad));
    }
}

static class SyncTestExtensions
{
    public static RequestDef WithId(this RequestDef r, string id) { r.Id = id; return r; }
}

public class CollectionSyncTests
{
    readonly FakeServer server = new();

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
        var mine = Shared(Req("a"));
        await CollectionSync.SyncAsync(mine, server);
        var rev = mine.Requests[0].Revision;

        await CollectionSync.SyncAsync(mine, server);

        Assert.Equal(rev, mine.Requests[0].Revision);
    }

    [Fact]
    public async Task Both_edit_same_request_gives_a_conflict_and_keeps_the_local_edit()
    {
        var mine = Shared(Req("a"));
        var theirs = Shared();
        await CollectionSync.SyncAsync(mine, server);
        await CollectionSync.SyncAsync(theirs, server);

        theirs.Requests[0].Url = "http://theirs";
        await CollectionSync.SyncAsync(theirs, server);
        mine.Requests[0].Url = "http://mine";
        var conflicts = await CollectionSync.SyncAsync(mine, server);

        var x = Assert.Single(conflicts);
        Assert.Equal("http://mine", ((RequestDef)x.Local!).Url);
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
        c.PendingPush = new("push-k", new() { ["a"] = "hash1" });

        var back = System.Text.Json.JsonSerializer.Deserialize<Collection>(System.Text.Json.JsonSerializer.Serialize(c))!;

        Assert.Equal("col1", back.SharedId);
        Assert.Equal(7, back.SyncRevision);
        Assert.Equal(c.Requests[0].Id, back.Requests[0].Id);
        Assert.Equal(3, back.Requests[0].Revision);
        Assert.Equal(new DeletedRequest("gone", 2), Assert.Single(back.PendingDeletes));
        Assert.NotNull(back.PendingPush);
        Assert.Equal("push-k", back.PendingPush.Key);
        Assert.Equal("hash1", back.PendingPush.Sent["a"]);
    }

    [Fact]
    public async Task PendingPush_is_settled_via_receipt_on_next_sync()
    {
        var mine = Shared(Req("a"));
        await CollectionSync.SyncAsync(mine, server);

        mine.Requests[0].Url = "http://edited";
        var pushKey = "pending-key-1";
        var hash = mine.Requests[0].ContentHash();
        mine.PendingPush = new(pushKey, new() { [mine.Requests[0].Id] = hash });

        var changes = new List<ItemChange> { new(mine.Requests[0].Id, mine.Requests[0].Revision, mine.Requests[0].Duplicate().WithId(mine.Requests[0].Id)) };
        await server.PushAsync(mine.SharedId!, changes, pushKey);

        var conflicts = await CollectionSync.SyncAsync(mine, server);
        Assert.Empty(conflicts);
        Assert.Null(mine.PendingPush);
        Assert.Equal(hash, mine.Requests[0].SyncedHash);
    }

    [Fact]
    public async Task PendingPush_not_found_on_server_clears_pending_and_pushes_normally()
    {
        var mine = Shared(Req("a"));
        mine.PendingPush = new("never-sent-key", new() { [mine.Requests[0].Id] = mine.Requests[0].ContentHash() });

        var conflicts = await CollectionSync.SyncAsync(mine, server);
        Assert.Empty(conflicts);
        Assert.Null(mine.PendingPush);
        Assert.Equal(1, mine.Requests[0].Revision);
        Assert.Equal(mine.Requests[0].ContentHash(), mine.Requests[0].SyncedHash);
    }

    [Fact]
    public async Task Item_deleted_locally_while_pending_push_was_in_flight_queues_delete_against_accepted_revision()
    {
        var mine = Shared(Req("a"));
        var req = mine.Requests[0];
        var hash = req.ContentHash();
        var pushKey = "in-flight-key";

        await server.PushAsync(mine.SharedId!, new[] { new ItemChange(req.Id, 0, req.Duplicate().WithId(req.Id)) }, pushKey);

        mine.PendingPush = new(pushKey, new() { [req.Id] = hash });
        mine.Requests.Remove(req);

        await CollectionSync.SyncAsync(mine, server);

        Assert.Null(mine.PendingPush);
        Assert.Empty(mine.PendingDeletes);
        var serverItems = (await server.PullAsync(mine.SharedId!, 0)).Items;
        var tombstone = Assert.Single(serverItems);
        Assert.Null(tombstone.Request);
        Assert.Null(tombstone.Folder);
    }

    // ---- review fixes ----

    // Runs `afterPull` between the pull and the push of one sync, like a teammate pushing at that very moment, and
    // `afterPush` after the server took the push but before its answer arrives, like the user acting meanwhile.
    class Racy(FakeServer inner, Func<Task> afterPull, Action? afterPush = null) : ISharingClient
    {
        public Task<string> CreateAsync(string name) => inner.CreateAsync(name);
        public Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() => inner.ListAsync();
        public Task InviteAsync(string c, string e) => inner.InviteAsync(c, e);
        public Task<IReadOnlyList<Member>> MembersAsync(string c) => inner.MembersAsync(c);
        public Task RemoveMemberAsync(string c, string e) => inner.RemoveMemberAsync(c, e);
        public Task DeleteAsync(string c) => inner.DeleteAsync(c);
        public Task<IReadOnlyList<Invitation>> InvitationsAsync() => inner.InvitationsAsync();
        public Task AcceptAsync(string c) => inner.AcceptAsync(c);
        public Task DeclineAsync(string c) => inner.DeclineAsync(c);
        public async Task<ChangeSet> PullAsync(string c, long since) { var r = await inner.PullAsync(c, since); await afterPull(); return r; }
        public async Task<PushResult> PushAsync(string c, IReadOnlyList<ItemChange> ch, string key) { var r = await inner.PushAsync(c, ch, key); afterPush?.Invoke(); return r; }
        public Task<PushResult?> ReceiptAsync(string c, string key) => inner.ReceiptAsync(c, key);
    }

    static Racy During(FakeServer server, Action pull = null!, Action push = null!) =>
        new(server, () => { pull?.Invoke(); return Task.CompletedTask; }, push);

    [Fact]
    public async Task Stopping_sharing_while_a_push_is_in_flight_leaves_no_server_links_behind()
    {
        var c = Shared(Req("a"));

        await CollectionSync.SyncAsync(c, During(server, push: c.Unshare));

        Assert.Equal(0, c.SyncRevision);
        Assert.Equal(0, c.Requests[0].Revision);
        Assert.Equal("", c.Requests[0].SyncedHash);
    }

    [Fact]
    public async Task Stopping_sharing_while_a_pull_is_in_flight_pushes_nothing_and_leaves_no_server_links_behind()
    {
        var c = Shared(Req("a"));

        var conflicts = await CollectionSync.SyncAsync(c, During(server, pull: c.Unshare));

        Assert.Empty(conflicts);
        Assert.Equal(0, c.SyncRevision);
        Assert.Equal(0, c.Requests[0].Revision);
        var teammate = Shared();
        await CollectionSync.SyncAsync(teammate, server);
        Assert.Empty(teammate.Requests);
    }

    [Fact]
    public async Task Sharing_again_after_stopping_mid_push_uploads_every_request()
    {
        var c = Shared(Req("a"), Req("b"));
        await CollectionSync.SyncAsync(c, During(new FakeServer(), push: c.Unshare));

        c.SharedId = "col2";
        var again = new FakeServer();
        var conflicts = await CollectionSync.SyncAsync(c, again);

        Assert.Empty(conflicts);
        var teammate = Shared();
        await CollectionSync.SyncAsync(teammate, again);
        Assert.Equal(2, teammate.Requests.Count);
    }

    [Fact]
    public async Task A_request_deleted_while_its_first_push_is_in_flight_is_deleted_on_the_server_too()
    {
        var c = Shared();
        var r = Req("a");
        c.Requests.Add(r);

        await CollectionSync.SyncAsync(c, During(server, push: () => c.RemoveRequest(r)));
        var conflicts = await CollectionSync.SyncAsync(c, server);

        Assert.Empty(conflicts);
        var teammate = Shared();
        await CollectionSync.SyncAsync(teammate, server);
        Assert.Empty(teammate.Requests);
    }

    [Fact]
    public async Task A_synced_request_deleted_while_its_edit_is_in_flight_is_deleted_without_a_conflict()
    {
        var r = Req("a");
        var c = Shared(r);
        await CollectionSync.SyncAsync(c, server);
        r.Url = "http://x/edited";

        await CollectionSync.SyncAsync(c, During(server, push: () => c.RemoveRequest(r)));
        var conflicts = await CollectionSync.SyncAsync(c, server);

        Assert.Empty(conflicts);
        Assert.Empty(c.PendingDeletes);
        var teammate = Shared();
        await CollectionSync.SyncAsync(teammate, server);
        Assert.Empty(teammate.Requests);
    }

    [Fact]
    public async Task A_teammates_change_pushed_between_my_pull_and_my_push_is_still_delivered()
    {
        var alice = Shared(Req("b", "http://x/b0"));
        var bob = Shared();
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);

        bob.Requests[0].Url = "http://x/b1";
        alice.Requests.Add(Req("a2")); // alice has something to push
        await CollectionSync.SyncAsync(alice, new Racy(server, () => CollectionSync.SyncAsync(bob, server)));
        await CollectionSync.SyncAsync(alice, server);

        Assert.Equal("http://x/b1", alice.Requests.First(r => r.Name == "b").Url);
        await CollectionSync.SyncAsync(bob, server);
        Assert.Contains(bob.Requests, r => r.Name == "a2"); // and what alice pushed reaches bob
    }

    [Fact]
    public async Task A_server_restored_to_an_older_revision_is_pulled_from_scratch()
    {
        var old = new FakeServer();
        var bob = Shared(Req("a", "http://x/a"));
        await CollectionSync.SyncAsync(bob, old);                  // the server at revision 1
        var alice = Shared();
        alice.SyncRevision = 50;                                   // alice last saw a server far ahead of this one

        await CollectionSync.SyncAsync(alice, old);

        Assert.Equal("http://x/a", Assert.Single(alice.Requests).Url);
    }

    [Fact]
    public async Task My_delete_is_not_undone_by_a_teammates_edit_and_the_conflict_says_I_deleted_it()
    {
        var alice = Shared(Req("r", "http://x/0"));
        var bob = Shared();
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);

        alice.RemoveRequest(alice.Requests[0]);
        bob.Requests[0].Url = "http://x/bob";
        await CollectionSync.SyncAsync(bob, server);
        var conflicts = await CollectionSync.SyncAsync(alice, server);

        var x = Assert.Single(conflicts);
        Assert.Null(x.Local);                       // "you deleted it; a teammate changed it"
        Assert.Empty(alice.Requests);               // not resurrected
        Assert.Single(alice.PendingDeletes);        // my delete is still waiting for a decision
        Assert.Single(await CollectionSync.SyncAsync(alice, server)); // and the conflict stays until resolved
    }

    [Fact] // QA-074
    public async Task Keeping_mine_and_then_editing_back_to_the_last_synced_content_is_still_sent()
    {
        var alice = Shared(Req("r", "http://x/0"));
        var bob = Shared();
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);
        bob.Requests[0].Url = "http://x/bob";
        await CollectionSync.SyncAsync(bob, server);
        alice.Requests[0].Url = "http://x/alice";
        CollectionSync.KeepMine(alice, Assert.Single(await CollectionSync.SyncAsync(alice, server)));

        alice.Requests[0].Url = "http://x/0";
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);

        Assert.Equal("http://x/0", bob.Requests[0].Url);
    }

    [Fact] // QA-074
    public async Task Deleting_a_request_the_server_got_without_my_knowing_asks_instead_of_forgetting_it()
    {
        var alice = Shared(Req("r", "http://x/0"));
        await CollectionSync.SyncAsync(alice, server);
        var restored = Shared();                    // alice's save from before that push was answered
        restored.Requests.Add(new RequestDef { Id = alice.Requests[0].Id, Name = "r", Url = "http://x/edited" });
        Assert.Single(await CollectionSync.SyncAsync(restored, server)); // left open

        restored.RemoveRequest(restored.Requests[0]);
        var conflict = Assert.Single(await CollectionSync.SyncAsync(restored, server));
        Assert.Null(conflict.Local);
        CollectionSync.KeepMine(restored, conflict);
        Assert.Empty(await CollectionSync.SyncAsync(restored, server));

        await CollectionSync.SyncAsync(alice, server);
        Assert.Empty(alice.Requests);
        Assert.Empty(restored.PendingDeletes);
    }

    [Fact]
    public async Task Keeping_my_delete_removes_the_request_for_everyone()
    {
        var alice = Shared(Req("r"));
        var bob = Shared();
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);
        alice.RemoveRequest(alice.Requests[0]);
        bob.Requests[0].Url = "http://x/bob";
        await CollectionSync.SyncAsync(bob, server);
        var conflict = Assert.Single(await CollectionSync.SyncAsync(alice, server));

        CollectionSync.KeepMine(alice, conflict);
        Assert.Empty(await CollectionSync.SyncAsync(alice, server));
        await CollectionSync.SyncAsync(bob, server);

        Assert.Empty(bob.Requests);
        Assert.Empty(alice.PendingDeletes);
    }

    [Fact]
    public async Task Taking_theirs_over_my_delete_brings_the_request_back()
    {
        var alice = Shared(Req("r"));
        var bob = Shared();
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);
        alice.RemoveRequest(alice.Requests[0]);
        bob.Requests[0].Url = "http://x/bob";
        await CollectionSync.SyncAsync(bob, server);
        var conflict = Assert.Single(await CollectionSync.SyncAsync(alice, server));

        CollectionSync.TakeTheirs(alice, conflict);

        Assert.Equal("http://x/bob", Assert.Single(alice.Requests).Url);
        Assert.Empty(alice.PendingDeletes);
        Assert.Empty(await CollectionSync.SyncAsync(alice, server));
    }

    [Fact]
    public async Task Both_deleting_the_same_request_is_not_a_conflict()
    {
        var alice = Shared(Req("r"));
        var bob = Shared();
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);

        bob.RemoveRequest(bob.Requests[0]);
        await CollectionSync.SyncAsync(bob, server);
        alice.RemoveRequest(alice.Requests[0]);
        var conflicts = await CollectionSync.SyncAsync(alice, server);

        Assert.Empty(conflicts);
        Assert.Empty(alice.PendingDeletes);
    }

    [Fact]
    public async Task A_pull_that_changes_a_stored_request_marks_it_so_open_tabs_can_tell()
    {
        var alice = Shared(Req("r"));
        var bob = Shared();
        await CollectionSync.SyncAsync(alice, server);
        await CollectionSync.SyncAsync(bob, server);
        var stored = alice.Requests[0];

        bob.Requests[0].Url = "http://x/bob";
        await CollectionSync.SyncAsync(bob, server);
        await CollectionSync.SyncAsync(alice, server);
        Assert.Equal(1, stored.PullCount);

        await CollectionSync.SyncAsync(alice, server);   // nothing new: no bump
        Assert.Equal(1, stored.PullCount);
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

    // What "remove this account's data" warns about (ADR 0034, point 9).
    [Fact]
    public async Task Unsynced_CountsEditsNewItemsAndDeletesNotYetOnTheServer()
    {
        var mine = Shared(Req("a"), Req("b"), Req("c"));
        await CollectionSync.SyncAsync(mine, server);
        Assert.Equal(0, CollectionSync.Unsynced(mine));

        mine.Requests[0].Url = "http://edited";
        mine.RemoveRequest(mine.Requests[1]);
        mine.Requests.Add(Req("new"));

        Assert.Equal(3, CollectionSync.Unsynced(mine));
    }

    [Fact]
    public void Unsynced_CollectionNotShared_IsZero()
    {
        var local = new Collection { Name = "local" };
        local.Requests.Add(Req("a"));

        Assert.Equal(0, CollectionSync.Unsynced(local));
    }

    [Fact]
    public async Task Full_resync_prunes_local_synced_item_absent_on_server_and_advances_cursor()
    {
        var r1 = Req("r1");
        var alice = Shared(r1);
        await CollectionSync.SyncAsync(alice, server);

        var bob = new Collection { Name = "bob", SharedId = "col1" };
        await CollectionSync.SyncAsync(bob, server);
        Assert.Single(bob.Requests);
        Assert.Equal("r1", bob.Requests[0].Name);
        Assert.Equal(1, bob.SyncRevision);

        // Alice deletes r1 -> tombstone at rev 2
        alice.RemoveRequest(alice.Requests[0]);
        await CollectionSync.SyncAsync(alice, server);

        // Alice adds r2 -> rev 3
        var r2 = Req("r2");
        alice.Requests.Add(r2);
        await CollectionSync.SyncAsync(alice, server);

        // Server compacts tombstones up to rev 2
        server.CompactTombstones(2);

        // Bob syncs: Bob's since (1) is < CompactedRevision (2), triggering full resync
        var conflicts = await CollectionSync.SyncAsync(bob, server);
        Assert.Empty(conflicts);

        // Invariant 3: r1 was deleted and compacted on server, so it is removed locally
        Assert.Single(bob.Requests);
        Assert.Equal("r2", bob.Requests[0].Name);
        Assert.Equal(3, bob.SyncRevision);

        // Subsequent sync changes nothing and r1 does not resurrect
        var c2 = await CollectionSync.SyncAsync(bob, server);
        Assert.Empty(c2);
        Assert.Single(bob.Requests);
    }

    [Fact]
    public async Task Full_resync_preserves_local_unpushed_items_with_revision_zero()
    {
        var r1 = Req("r1");
        var alice = Shared(r1);
        await CollectionSync.SyncAsync(alice, server);

        var bob = new Collection { Name = "bob", SharedId = "col1" };
        await CollectionSync.SyncAsync(bob, server);

        // Bob adds a local draft request (Revision 0)
        var draft = Req("draft");
        bob.Requests.Add(draft);

        // Alice deletes r1 (rev 2) and adds r2 (rev 3)
        alice.RemoveRequest(alice.Requests[0]);
        alice.Requests.Add(Req("r2"));
        await CollectionSync.SyncAsync(alice, server);

        // Server compacts up to rev 2
        server.CompactTombstones(2);

        // Bob syncs with full resync
        await CollectionSync.SyncAsync(bob, server);

        // r1 pruned, r2 received, draft preserved and pushed
        Assert.Equal(2, bob.Requests.Count);
        Assert.Contains(bob.Requests, r => r.Name == "r2");
        Assert.Contains(bob.Requests, r => r.Name == "draft");
    }

    [Fact]
    public async Task Full_resync_prunes_pending_deletes_for_already_compacted_items()
    {
        var r1 = Req("r1");
        var alice = Shared(r1);
        await CollectionSync.SyncAsync(alice, server);

        var bob = new Collection { Name = "bob", SharedId = "col1" };
        await CollectionSync.SyncAsync(bob, server);

        // Bob deletes r1 locally while offline
        bob.RemoveRequest(bob.Requests[0]);
        Assert.Single(bob.PendingDeletes);

        // Alice already deleted r1 on server
        alice.RemoveRequest(alice.Requests[0]);
        await CollectionSync.SyncAsync(alice, server);

        // Server compacts tombstones
        server.CompactTombstones(2);

        // Bob syncs with full resync
        await CollectionSync.SyncAsync(bob, server);

        // Bob's pending delete is pruned without conflict
        Assert.Empty(bob.PendingDeletes);
        Assert.Empty(bob.Requests);
    }
}
