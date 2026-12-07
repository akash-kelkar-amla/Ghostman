using System.Text.Json;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Server;

namespace Ghostman.Tests;

/// <summary>
/// The sync invariants of docs/plans/cloud-sync-accounts.md section 9, checked against today's engine
/// (<see cref="CollectionSync"/>) and a real store: <see cref="SyncInvariantsTests"/> runs them on the JSON store,
/// <see cref="PgSyncInvariantsTests"/> on PostgreSQL when a test database is configured (ADR 0046, point 10). The number
/// in each test name is the invariant's. A skipped test is a known gap, with the plan step that closes it. Invariants
/// 10, 11 and 15 have no test here: see the table in the plan.
/// </summary>
public abstract class SyncInvariants : IDisposable
{
    protected static readonly User Alice = new(TestAuth.Issuer, "oid-alice", "alice@x.com");
    static readonly User Bob = new(TestAuth.Issuer, "oid-bob", "bob@x.com");
    static readonly User Eve = new(TestAuth.Issuer, "oid-eve", "eve@x.com");

    readonly Func<StoreLimits?, ISharedStore> open;
    readonly ISharedStore store;
    readonly string id;

    /// <param name="open">Opens this test's storage: empty the first time, the same data on every later call (a restart).</param>
    protected SyncInvariants(Func<StoreLimits?, ISharedStore> open)
    {
        this.open = open;
        store = open(null);
        id = store.Create(Alice, "API").GetAwaiter().GetResult();
    }

    public abstract void Dispose();

    ISharedStore Open(StoreLimits? limits = null) => open(limits);

    /// <summary>One device: its own copy of the collection and its own connection.</summary>
    class Device(ISharedStore store, string id, User user)
    {
        public Collection Data { get; } = new() { Name = "API", SharedId = id };
        public StoreClient Net { get; } = new(() => store, user);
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

    async Task<string[]> ServerState() => (await store.Pull(Alice, id, 0)).Items.Where(i => i.Request != null || i.Folder != null)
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
        Assert.Equal(a.State(), await ServerState());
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
        Assert.Equal(a.State(), await ServerState());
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
        Assert.Empty(await ServerState());
        await Settle(a, b);
        Assert.Empty(a.Data.Requests);
        Assert.Empty(b.Data.Requests);
    }

    [Fact]
    public async Task I03_a_deleted_item_does_not_come_back_after_tombstone_compaction_and_full_resync()
    {
        var (a, b) = (New(), New());
        a.Add("one");
        a.Add("two");
        await Settle(a, b);

        a.Data.RemoveRequest(a.Get("one"));
        Assert.Empty(await a.Sync());

        await store.CompactTombstones(TimeSpan.Zero);

        Assert.Empty(await b.Sync());

        Assert.Single(b.Data.Requests);
        Assert.Equal("two", b.Data.Requests[0].Name);
        Assert.Equal(a.State(), b.State());
        Assert.Equal(a.State(), await ServerState());

        await Settle(a, b);
        Assert.Single(b.Data.Requests);
    }

    [Fact]
    public async Task I04_a_push_sent_again_after_a_lost_answer_equals_sending_it_once()
    {
        var a = New();
        a.Add("one");
        a.Net.LoseNextPushReply = true;
        await Assert.ThrowsAsync<HttpRequestException>(a.Sync);

        Assert.Empty(await a.Sync());                           // the retry is not a conflict
        Assert.Equal(a.State(), await ServerState());
        Assert.Single((await store.Pull(Alice, id, 0)).Items);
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
        var revision = (await store.Pull(Alice, id, 0)).Revision;
        await Settle(a, b);                                      // further syncs are no-ops

        Assert.Equal(new[] { "one=http://from-a", "three=http://x", "two=http://from-b" },
            a.Data.Requests.Select(r => $"{r.Name}={r.Url}").Order());
        Assert.Equal(a.State(), b.State());
        Assert.Equal(a.State(), await ServerState());
        Assert.Equal(revision, (await store.Pull(Alice, id, 0)).Revision);
    }

    [Fact]
    public async Task I06_someone_who_is_not_a_member_gets_nothing_from_any_call()
    {
        var a = New();
        a.Add("secret-plans");
        await a.Sync();
        await store.Invite(Alice, id, Bob.Email);
        await store.Accept(Bob, id);
        Assert.Single((await store.Pull(Bob, id, 0)).Items);            // bob is in...
        await store.RemoveMember(Alice, id, Bob.Email);               // ...and out again
        await store.Invite(Alice, id, Eve.Email);                     // eve is invited but has not accepted

        var never = new User(TestAuth.Issuer, "oid-carol", "carol@x.com");
        foreach (var outsider in new[] { never, Eve, Bob, new User(TestAuth.Issuer, "oid-other", Alice.Email) }) // never invited; invited, not accepted; removed; right email, wrong account
        {
            Assert.Empty(await store.List(outsider));
            await Assert.ThrowsAsync<AccessDeniedException>(() => store.Pull(outsider, id, 0));
            await Assert.ThrowsAsync<AccessDeniedException>(() => store.Push(outsider, id, new[] { new ItemChange("x", 0, new RequestDef { Id = "x" }) }));
            await Assert.ThrowsAsync<AccessDeniedException>(() => store.Members(outsider, id));
            await Assert.ThrowsAsync<AccessDeniedException>(() => store.Invite(outsider, id, "eve@x.com"));
            await Assert.ThrowsAsync<AccessDeniedException>(() => store.RemoveMember(outsider, id, Alice.Email));
            await Assert.ThrowsAsync<AccessDeniedException>(() => store.Delete(outsider, id));
            await Assert.ThrowsAsync<AccessDeniedException>(() => new Device(store, id, outsider).Sync());
        }
        Assert.Single((await store.Pull(Alice, id, 0)).Items);          // and nothing they tried changed anything
    }

    [Fact]
    public async Task I07_revisions_only_go_up_and_are_never_reused_even_across_a_restart()
    {
        var s = Open();
        var col = await s.Create(Alice, "API");
        var seen = new List<long>();
        long last = 0;
        async Task Push(ISharedStore to, params ItemChange[] changes)
        {
            var result = await to.Push(Alice, col, changes);
            seen.AddRange(result.Accepted.Select(x => x.Revision));
            Assert.True(result.Revision >= last, "the collection revision went backwards");
            last = result.Revision;
        }
        ItemChange Put(string name, long baseRevision) => new(name, baseRevision, new RequestDef { Id = name, Name = name });

        await Push(s, Put("a", 0), Put("b", 0));
        await Push(s, Put("a", 99));                              // refused: uses no revision
        await Push(s, new ItemChange("a", 1, null));              // delete
        await Push(s, Put("a", 3));                               // recreated on top of the tombstone
        s = Open();                                         // restart
        await Push(s, Put("c", 0), Put("b", 2));

        Assert.Equal(new long[] { 1, 2, 3, 4, 5, 6 }, seen);
        Assert.Equal(6, (await s.Pull(Alice, col, 0)).Revision);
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
        var small = Open(new(MaxRequestBytes: 2_000, MaxCollectionBytes: 100_000, MaxStoreBytes: 1_000_000));
        var col = await small.Create(Alice, "API");
        var (a, b) = (new Device(small, col, Alice), new Device(small, col, Alice));
        a.Add("fine");
        a.Add("huge").Body = new string('x', 5_000);
        var before = a.State();

        await Assert.ThrowsAsync<TooLargeException>(a.Sync);

        Assert.Equal(before, a.State());                        // nothing lost or altered locally
        Assert.Empty((await small.Pull(Alice, col, 0)).Items);          // refused whole
        a.Get("huge").Body = "now small";                       // the user fixes it; no other step is needed
        Assert.Empty(await a.Sync());
        Assert.Empty(await b.Sync());
        Assert.Equal(a.State(), b.State());
        Assert.Equal(2, b.Data.Requests.Count);
    }

    [Fact]
    public void I14_a_field_written_by_a_newer_client_survives_a_round_trip_through_this_one()
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var fromNewer = """{"id":"a","revision":1,"request":{"id":"a","name":"a","futureField":"keep me"}}""";

        var item = JsonSerializer.Deserialize<RemoteItem>(fromNewer, web)!;
        var pushedBack = JsonSerializer.Serialize(new ItemChange(item.Id, item.Revision, item.Request), web);

        Assert.Contains("keep me", pushedBack);
    }

    [Fact]
    public void I14_a_folder_field_written_by_a_newer_client_survives_a_round_trip_through_this_one()
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var fromNewer = """{"id":"f1","revision":1,"folder":{"id":"f1","name":"Auth","futureFolderField":"keep folder too"}}""";

        var item = JsonSerializer.Deserialize<RemoteItem>(fromNewer, web)!;
        var pushedBack = JsonSerializer.Serialize(new ItemChange(item.Id, item.Revision, null, item.Folder?.Snapshot()), web);

        Assert.Contains("keep folder too", pushedBack);
    }
}

/// <summary>The sync invariants against the JSON store, plus what is about its file.</summary>
public class SyncInvariantsTests : SyncInvariants
{
    readonly string dir;

    public SyncInvariantsTests() : this(Path.Combine(Path.GetTempPath(), $"ghostman-inv-{Guid.NewGuid():N}")) { }
    SyncInvariantsTests(string dir) : base(limits => new SharedStore(Path.Combine(dir, "shared.json"), limits)) => this.dir = dir;

    public override void Dispose()
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    [Fact]
    public async Task I08_a_server_killed_in_the_middle_of_a_write_starts_again_with_the_last_complete_state()
    {
        var file = Path.Combine(dir, "shared.json");
        var s = new SharedStore(file);
        var col = await s.Create(Alice, "API");
        await s.Push(Alice, col, new[] { new ItemChange("a", 0, new RequestDef { Id = "a", Name = "a" }) });
        File.WriteAllText(file + ".tmp", "{\"half\":{\"Id\":\"ha");   // what a kill during the next write leaves behind

        var restarted = new SharedStore(file);

        Assert.Equal("a", Assert.Single((await restarted.Pull(Alice, col, 0)).Items).Id);
        await restarted.Push(Alice, col, new[] { new ItemChange("b", 0, new RequestDef { Id = "b", Name = "b" }) });
        Assert.Equal(2, (await new SharedStore(file).Pull(Alice, col, 0)).Items.Count);
    }
}
