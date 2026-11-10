using System.Text.Json;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Server;

namespace Ghostman.Tests;

/// <summary>
/// The real server store behind the client boundary, with everything copied through JSON as HTTP would, so devices
/// never share objects. Faults are switched on by the test.
/// </summary>
class StoreClient(SharedStore store, User user) : ISharingClient
{
    static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    static T Wire<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Web), Web)!;

    public bool Offline;
    /// <summary>The server applies the next push but the answer never arrives.</summary>
    public bool LoseNextPushReply;

    public Task<ChangeSet> PullAsync(string id, long since)
    {
        if (Offline) throw new HttpRequestException("offline");
        return Task.FromResult(Wire(store.Pull(user, id, since)));
    }

    public Task<PushResult> PushAsync(string id, IReadOnlyList<ItemChange> changes)
    {
        if (Offline) throw new HttpRequestException("offline");
        var result = store.Push(user, id, Wire(changes));
        if (LoseNextPushReply) { LoseNextPushReply = false; throw new HttpRequestException("reply lost"); }
        return Task.FromResult(Wire(result));
    }

    public Task<string> CreateAsync(string name) => throw new NotSupportedException();
    public Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() => throw new NotSupportedException();
    public Task InviteAsync(string collectionId, string email) => throw new NotSupportedException();
    public Task<IReadOnlyList<Member>> MembersAsync(string collectionId) => throw new NotSupportedException();
    public Task RemoveMemberAsync(string collectionId, string email) => throw new NotSupportedException();
    public Task DeleteAsync(string collectionId) => throw new NotSupportedException();
}

/// <summary>
/// The sync invariants of docs/plans/cloud-sync-accounts.md section 9, checked against today's engine
/// (<see cref="CollectionSync"/>) and the real <see cref="SharedStore"/>. The number in each test name is the
/// invariant's. A skipped test is a known gap, with the plan step that closes it. Invariants 10, 11 and 15 have no
/// test here: see the table in the plan.
/// </summary>
public class SyncInvariantsTests
{
    static readonly User Alice = new("oid-alice", "alice@x.com");
    static readonly User Bob = new("oid-bob", "bob@x.com");
    static readonly User Eve = new("oid-eve", "eve@x.com");

    readonly SharedStore store = new();
    readonly string id;

    public SyncInvariantsTests() => id = store.Create(Alice, "API");

    /// <summary>One device: its own copy of the collection and its own connection.</summary>
    class Device(SharedStore store, string id, User user)
    {
        public Collection Data { get; } = new() { Name = "API", SharedId = id };
        public StoreClient Net { get; } = new(store, user);
        public Task<IReadOnlyList<SyncConflict>> Sync() => CollectionSync.SyncAsync(Data, Net);
        public RequestDef Add(string name, string url = "http://x")
        {
            var r = new RequestDef { Id = name, Name = name, Url = url };
            Data.Requests.Add(r);
            return r;
        }
        public RequestDef Get(string name) => Data.Requests.Single(r => r.Name == name);
        /// <summary>Everything synced that this device holds, in a comparable form.</summary>
        public string[] State() => Data.Requests.Cast<ISyncItem>().Concat(Data.Folders)
            .Select(i => $"{i.Id}={i.ContentHash()}").Order().ToArray();
    }

    Device New(User? user = null) => new(store, id, user ?? Alice);

    string[] ServerState() => store.Pull(Alice, id, 0).Items.Where(i => i.Request != null || i.Folder != null)
        .Select(i => $"{i.Id}={((ISyncItem?)i.Request ?? i.Folder!).ContentHash()}").Order().ToArray();

    static async Task Settle(params Device[] devices)
    {
        for (var round = 0; round < 2; round++)
            foreach (var d in devices) Assert.Empty(await d.Sync());
    }

    [Fact]
    public async Task I01_after_quiescence_every_device_holds_the_same_state_as_the_server()
    {
        var (a, b, c) = (New(), New(), New());
        a.Add("one"); a.Add("two"); a.Data.AddFolder("Auth");
        await Settle(a, b, c);

        b.Get("one").Url = "http://edited";       // an edit, a delete, an add and a move, each on a different device
        c.Data.RemoveRequest(c.Get("two"));
        a.Add("three").FolderId = a.Data.Folders[0].Id;
        await Settle(a, b, c);

        Assert.Equal(new[] { "one", "three" }, a.Data.Requests.Select(r => r.Name).Order());
        Assert.Equal(a.State(), b.State());
        Assert.Equal(a.State(), c.State());
        Assert.Equal(a.State(), ServerState());
    }

    [Fact]
    public async Task I02_I09_an_acknowledged_write_is_never_overwritten_and_the_loser_sees_a_conflict()
    {
        var (a, b) = (New(), New());
        a.Add("one");
        await Settle(a, b);

        a.Get("one").Url = "http://from-a";
        b.Get("one").Url = "http://from-b";
        Assert.Empty(await a.Sync());                           // a's write is acknowledged
        var conflict = Assert.Single(await b.Sync());           // b is told, not silently merged or dropped

        Assert.Equal("http://from-a", conflict.Remote.Request!.Url);
        Assert.Equal("http://from-b", b.Get("one").Url);        // b's edit is still there to resolve
        Assert.Empty(await a.Sync());
        Assert.Equal("http://from-a", a.Get("one").Url);        // and a's acknowledged write survived
        Assert.Equal(a.State(), ServerState());
    }

    [Fact]
    public async Task I03_a_deleted_item_does_not_come_back_from_a_device_that_still_had_it()
    {
        var (a, b, c) = (New(), New(), New());
        a.Add("one");
        await Settle(a, b, c);

        a.Data.RemoveRequest(a.Get("one"));
        c.Get("one").Url = "http://edited-offline";             // c edits the copy it still has
        await Settle(a, b);
        var conflict = Assert.Single(await c.Sync());           // c's push is refused: no resurrection without a decision

        Assert.Null(conflict.Remote.Request);                   // the server side is the delete
        Assert.Empty(ServerState());
        await Settle(a, b);
        Assert.Empty(a.Data.Requests);
        Assert.Empty(b.Data.Requests);
    }

    [Fact(Skip = "Known gap: a push whose answer is lost comes back as a conflict with itself. Closed by plan step 3.2 / ADR 0038 (idempotent push).")]
    public async Task I04_a_push_sent_again_after_a_lost_answer_equals_sending_it_once()
    {
        var a = New();
        a.Add("one");
        a.Net.LoseNextPushReply = true;
        await Assert.ThrowsAsync<HttpRequestException>(a.Sync);

        Assert.Empty(await a.Sync());                           // the retry is not a conflict
        Assert.Equal(a.State(), ServerState());
        Assert.Single(store.Pull(Alice, id, 0).Items);
    }

    [Theory]
    [InlineData("a,b,a,b")]
    [InlineData("b,a,b,a")]
    [InlineData("a,a,b,b,a")]
    [InlineData("b,b,b,a,a,b,a")]
    public async Task I05_the_order_and_number_of_syncs_do_not_change_the_final_state(string order)
    {
        var (a, b) = (New(), New());
        a.Add("one"); a.Add("two");
        await Settle(a, b);
        a.Get("one").Url = "http://from-a";
        b.Get("two").Url = "http://from-b";
        b.Add("three");

        foreach (var who in order.Split(',')) Assert.Empty(await (who == "a" ? a : b).Sync());
        var revision = store.Pull(Alice, id, 0).Revision;
        await Settle(a, b);                                      // further syncs are no-ops

        Assert.Equal(new[] { "one=http://from-a", "three=http://x", "two=http://from-b" },
            a.Data.Requests.Select(r => $"{r.Name}={r.Url}").Order());
        Assert.Equal(a.State(), b.State());
        Assert.Equal(a.State(), ServerState());
        Assert.Equal(revision, store.Pull(Alice, id, 0).Revision);
    }

    [Fact]
    public async Task I06_someone_who_is_not_a_member_gets_nothing_from_any_call()
    {
        var a = New();
        a.Add("secret-plans");
        await a.Sync();
        store.Invite(Alice, id, Bob.Email);
        Assert.Single(store.Pull(Bob, id, 0).Items);            // bob is in...
        store.RemoveMember(Alice, id, Bob.Email);               // ...and out again

        foreach (var outsider in new[] { Eve, Bob, new User("oid-other", Alice.Email) }) // never invited; removed; right email, wrong account
        {
            Assert.Empty(store.List(outsider));
            Assert.Throws<AccessDeniedException>(() => store.Pull(outsider, id, 0));
            Assert.Throws<AccessDeniedException>(() => store.Push(outsider, id, new[] { new ItemChange("x", 0, new RequestDef { Id = "x" }) }));
            Assert.Throws<AccessDeniedException>(() => store.Members(outsider, id));
            Assert.Throws<AccessDeniedException>(() => store.Invite(outsider, id, "eve@x.com"));
            Assert.Throws<AccessDeniedException>(() => store.RemoveMember(outsider, id, Alice.Email));
            Assert.Throws<AccessDeniedException>(() => store.Delete(outsider, id));
            await Assert.ThrowsAsync<AccessDeniedException>(() => new Device(store, id, outsider).Sync());
        }
        Assert.Single(store.Pull(Alice, id, 0).Items);          // and nothing they tried changed anything
    }

    [Fact]
    public void I07_revisions_only_go_up_and_are_never_reused_even_across_a_restart()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ghostman-inv7-{Guid.NewGuid():N}");
        var file = Path.Combine(dir, "shared.json");
        try
        {
            var s = new SharedStore(file);
            var col = s.Create(Alice, "API");
            var seen = new List<long>();
            long last = 0;
            void Push(SharedStore to, params ItemChange[] changes)
            {
                var result = to.Push(Alice, col, changes);
                seen.AddRange(result.Accepted.Select(x => x.Revision));
                Assert.True(result.Revision >= last, "the collection revision went backwards");
                last = result.Revision;
            }
            ItemChange Put(string name, long baseRevision) => new(name, baseRevision, new RequestDef { Id = name, Name = name });

            Push(s, Put("a", 0), Put("b", 0));
            Push(s, Put("a", 99));                              // refused: uses no revision
            Push(s, new ItemChange("a", 1, null));              // delete
            Push(s, Put("a", 3));                               // recreated on top of the tombstone
            s = new SharedStore(file);                          // restart
            Push(s, Put("c", 0), Put("b", 2));

            Assert.Equal(new long[] { 1, 2, 3, 4, 5, 6 }, seen);
            Assert.Equal(6, s.Pull(Alice, col, 0).Revision);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void I08_a_server_killed_in_the_middle_of_a_write_starts_again_with_the_last_complete_state()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ghostman-inv8-{Guid.NewGuid():N}");
        var file = Path.Combine(dir, "shared.json");
        try
        {
            var s = new SharedStore(file);
            var col = s.Create(Alice, "API");
            s.Push(Alice, col, new[] { new ItemChange("a", 0, new RequestDef { Id = "a", Name = "a" }) });
            File.WriteAllText(file + ".tmp", "{\"half\":{\"Id\":\"ha");   // what a kill during the next write leaves behind

            var restarted = new SharedStore(file);

            Assert.Equal("a", Assert.Single(restarted.Pull(Alice, col, 0).Items).Id);
            restarted.Push(Alice, col, new[] { new ItemChange("b", 0, new RequestDef { Id = "b", Name = "b" }) });
            Assert.Equal(2, new SharedStore(file).Pull(Alice, col, 0).Items.Count);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task I12_work_done_offline_is_kept_and_arrives_after_reconnecting()
    {
        var (a, b) = (New(), New());
        a.Add("one"); a.Add("two");
        await Settle(a, b);

        a.Net.Offline = true;
        a.Get("one").Url = "http://edited-offline";
        a.Data.RemoveRequest(a.Get("two"));
        a.Add("three");
        var before = a.State();
        await Assert.ThrowsAsync<HttpRequestException>(a.Sync);
        await Assert.ThrowsAsync<HttpRequestException>(a.Sync);
        Assert.Equal(before, a.State());                        // failed syncs cost nothing

        a.Net.Offline = false;
        await Settle(a, b);

        Assert.Equal(new[] { "one=http://edited-offline", "three=http://x" }, b.Data.Requests.Select(r => $"{r.Name}={r.Url}").Order());
        Assert.Equal(a.State(), b.State());
    }

    [Fact]
    public async Task I13_a_push_the_server_refuses_leaves_local_data_intact_and_still_queued()
    {
        var small = new SharedStore(limits: new(MaxRequestBytes: 2_000, MaxCollectionBytes: 100_000, MaxStoreBytes: 1_000_000));
        var col = small.Create(Alice, "API");
        var (a, b) = (new Device(small, col, Alice), new Device(small, col, Alice));
        a.Add("fine");
        a.Add("huge").Body = new string('x', 5_000);
        var before = a.State();

        await Assert.ThrowsAsync<TooLargeException>(a.Sync);

        Assert.Equal(before, a.State());                        // nothing lost or altered locally
        Assert.Empty(small.Pull(Alice, col, 0).Items);          // refused whole
        a.Get("huge").Body = "now small";                       // the user fixes it; no other step is needed
        Assert.Empty(await a.Sync());
        Assert.Empty(await b.Sync());
        Assert.Equal(a.State(), b.State());
        Assert.Equal(2, b.Data.Requests.Count);
    }

    [Fact(Skip = "Known gap: fields this version does not know are dropped when an item is read and pushed again. Closed by plan step 3.2 / ADR 0038 (protocol versioning).")]
    public void I14_a_field_written_by_a_newer_client_survives_a_round_trip_through_this_one()
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var fromNewer = """{"id":"a","revision":1,"request":{"id":"a","name":"a","futureField":"keep me"}}""";

        var item = JsonSerializer.Deserialize<RemoteItem>(fromNewer, web)!;
        var pushedBack = JsonSerializer.Serialize(new ItemChange(item.Id, item.Revision, item.Request), web);

        Assert.Contains("keep me", pushedBack);
    }
}
