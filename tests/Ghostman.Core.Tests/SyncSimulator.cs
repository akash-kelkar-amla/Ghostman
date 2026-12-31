using System.Text.Json;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Server;

namespace Ghostman.Tests;

/// <summary>
/// Deterministic multi-device simulation (plan step 0.3): several devices run the real <see cref="CollectionSync"/>
/// against one real, file-backed <see cref="SharedStore"/> while a seeded random script edits, syncs and injects
/// faults. Everything runs on one thread, so a seed always replays the same run; a failure reports the seed and the
/// steps that led to it.
///
/// Faults: device offline, push answer lost, push delivered twice, another device syncing between a pull and its
/// push, a device crashing back to its last save, and the server restarting.
///
/// Checked on every sync: a device's unsynced edits and deletes are still there afterwards. Checked after every
/// step: server revisions never go back and are never reused. Checked at the end, once faults stop and conflicts
/// are resolved: every device holds exactly what the server holds, with nothing left to send.
/// </summary>
sealed class SyncSimulator : IDisposable
{
    static readonly User Alice = new(TestAuth.Issuer, "oid-alice", "alice@x.com");
    static readonly User Bob = new(TestAuth.Issuer, "oid-bob", "bob@x.com");

    sealed class Device(string name, StoreClient net, string collectionId)
    {
        public string Name { get; } = name;
        public StoreClient Net { get; } = net;
        public Collection Data { get; set; } = new() { Name = "API", SharedId = collectionId };
        /// <summary>What is on disk: a crash throws away everything after it.</summary>
        public string Saved { get; set; } = "";
        public IEnumerable<ISyncItem> Items => Data.Requests.Cast<ISyncItem>().Concat(Data.Folders);
        public string[] State() => Items.Select(i => $"{i.Id}={i.ContentHash()}").Order(StringComparer.Ordinal).ToArray();
        public override string ToString() => Name;
    }

    readonly int seed;
    readonly Random rng;
    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-sim-{Guid.NewGuid():N}");
    readonly string? file;
    readonly bool knownGap;
    bool syncFailed;
    readonly string id;
    readonly List<Device> devices = new();
    readonly List<string> trace = new();
    readonly HashSet<long> revisionsSeen = new();
    ISharedStore store;
    long lastRevision;
    int counter;

    /// <param name="onDisk">False keeps the server in memory: no file, so nothing outside the seed can affect the run.</param>
    /// <param name="knownGap">True lets the script do the one thing known to break convergence today (see <see cref="CanDelete"/>).</param>
    public SyncSimulator(int seed, int deviceCount = 3, bool onDisk = true, bool knownGap = false)
    {
        this.seed = seed;
        rng = new Random(seed);
        this.knownGap = knownGap;
        file = onDisk ? Path.Combine(dir, "shared.json") : null;
        store = new SharedStore(file);
        id = store.Create(Alice, "API").GetAwaiter().GetResult();
        store.Invite(Alice, id, Bob.Email).GetAwaiter().GetResult();
        store.Accept(Bob, id).GetAwaiter().GetResult();
        for (var i = 0; i < deviceCount; i++)
        {
            var d = new Device($"d{i}", new StoreClient(() => store, i == deviceCount - 1 ? Bob : Alice), id);
            d.Saved = JsonSerializer.Serialize(d.Data);
            devices.Add(d);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    /// <summary>The steps taken and the final state: equal for equal seeds.</summary>
    public string Transcript => string.Join("\n", trace);

    public async Task Run(int steps)
    {
        try
        {
            for (var i = 0; i < steps; i++)
            {
                await Step();
                await CheckRevisions();
            }
            await Heal();
        }
        catch (Exception e) when (e is not SimulationFailed)
        {
            throw Fail($"{e.GetType().Name}: {e.Message}");
        }
    }

    // ---- the random script ----

    async Task Step()
    {
        var d = Pick(devices);
        var c = d.Data;
        switch (rng.Next(100))
        {
            case < 15:
                var added = new RequestDef { Id = $"r{++counter}", Name = $"req {counter}", Url = $"http://x/{counter}", FolderId = MaybeFolder(c)?.Id };
                c.Requests.Add(added);
                Log($"{d} adds {added.Id}");
                break;
            case < 35 when c.Requests.Count > 0:
                var edited = Pick(c.Requests);
                edited.Url = $"http://x/{++counter}";
                Log($"{d} edits {edited.Id}");
                break;
            case < 42 when c.Requests.Any(r => CanDelete(d, r)):
                var removed = Pick(c.Requests.Where(r => CanDelete(d, r)).ToList());
                c.RemoveRequest(removed);
                Log($"{d} deletes {removed.Id}");
                break;
            case < 48:
                var folder = c.AddFolder($"folder {++counter}", MaybeFolder(c));
                folder.Id = $"f{counter}";
                Log($"{d} adds {folder.Id}");
                break;
            case < 52 when c.Folders.Count > 0:
                var renamed = Pick(c.Folders);
                renamed.Name = $"folder {++counter}";
                Log($"{d} renames {renamed.Id}");
                break;
            case < 58 when c.Requests.Count > 0:
                var moved = Pick(c.Requests);
                var to = MaybeFolder(c);
                c.MoveRequest(moved, to);
                Log($"{d} moves {moved.Id} to {to?.Id ?? "root"}");
                break;
            case < 61 when c.Folders.Count > 1:
                var (inner, outer) = (Pick(c.Folders), MaybeFolder(c));
                Log($"{d} moves {inner.Id} into {outer?.Id ?? "root"}: {c.MoveFolder(inner, outer)}");
                break;
            case < 64 when c.Folders.Any(f => CanDeleteTree(d, f)):
                var doomed = Pick(c.Folders.Where(f => CanDeleteTree(d, f)).ToList());
                c.RemoveFolderTree(doomed);
                Log($"{d} deletes {doomed.Id} and what is in it");
                break;
            case < 90:
                var fault = rng.Next(10);
                var other = Pick(devices);
                if (fault == 0) d.Net.Offline = true;
                else if (fault == 1) d.Net.LoseNextPushReply = true;
                else if (fault == 2) d.Net.DuplicateNextPush = true;
                else if (fault == 3 && other != d) d.Net.AfterNextPull = () => Sync(other, "in between").GetAwaiter().GetResult();
                await Sync(d, fault switch { 0 => "offline", 1 => "answer lost", 2 => "sent twice", 3 when other != d => $"{other} in between", _ => "" });
                break;
            case < 95:
                d.Saved = JsonSerializer.Serialize(c);
                Log($"{d} saves");
                break;
            case < 98:
                d.Data = JsonSerializer.Deserialize<Collection>(d.Saved)!;
                Log($"{d} crashes and restarts from its last save");
                break;
            default:
                if (file != null) store = new SharedStore(file); // in memory there is nothing to restart from
                Log("server restarts");
                break;
        }
    }

    T Pick<T>(IList<T> from) => from[rng.Next(from.Count)];

    /// <summary>
    /// Known gap (invariant 4, closed by plan step 3.2): an item whose first push reached the server without the device
    /// learning of it (answer lost, sent twice, or a crash before the next save) still looks never-synced locally. Deleting
    /// it then tells the server nothing, so it stays there for everyone else and never returns to this device. Unless
    /// <c>knownGap</c> is on, the script does not delete such an item.
    /// </summary>
    bool CanDelete(Device d, ISyncItem item) => knownGap || item.Revision > 0 || !d.Net.Sent.Contains(item.Id);

    bool CanDeleteTree(Device d, Folder folder)
    {
        var tree = FolderTree.SelfAndDescendants(d.Data, folder);
        var ids = tree.Select(f => f.Id).ToHashSet();
        return tree.All(f => CanDelete(d, f)) && d.Data.Requests.Where(r => r.FolderId is { } f && ids.Contains(f)).All(r => CanDelete(d, r));
    }

    Folder? MaybeFolder(Collection c) => c.Folders.Count == 0 || rng.Next(3) == 0 ? null : Pick(c.Folders);

    // ---- one sync, with the checks that hold for every sync ----

    static bool IsDirty(ISyncItem i) => i.Revision == 0 || i.ContentHash() != i.SyncedHash;

    async Task<IReadOnlyList<SyncConflict>> Sync(Device d, string fault, bool resolveAll = false)
    {
        var inFlight = d.Data.PendingPush?.Sent.Keys.ToHashSet() ?? new();
        var unsynced = d.Items.Where(IsDirty).Where(i => !inFlight.Contains(i.Id)).ToDictionary(i => i.Id, i => i.ContentHash());
        var deleted = d.Data.PendingDeletes.Where(p => !inFlight.Contains(p.Id)).Select(p => p.Id).ToList();
        IReadOnlyList<SyncConflict> conflicts = Array.Empty<SyncConflict>();
        var outcome = "ok";
        try { conflicts = await CollectionSync.SyncAsync(d.Data, d.Net); }
        catch (HttpRequestException e) { outcome = e.Message; }
        // The store file could not be replaced (on Windows a scanner can hold it for a moment): a server error, state untouched.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { outcome = "server error"; }
        finally { d.Net.ClearFaults(); }
        syncFailed |= outcome != "ok";
        Log($"{d} syncs{(fault == "" ? "" : $" ({fault})")}: {outcome}, {conflicts.Count} conflict(s)");

        foreach (var (itemId, hash) in unsynced)
            if (d.Items.FirstOrDefault(i => i.Id == itemId)?.ContentHash() != hash)
                throw Fail($"{d} lost its unsynced edit of {itemId} in a sync");
        foreach (var itemId in deleted)
            if (d.Items.Any(i => i.Id == itemId))
                throw Fail($"{itemId}, deleted on {d}, came back in a sync");

        foreach (var conflict in conflicts)
        {
            var choice = rng.Next(resolveAll ? 2 : 3);
            if (choice == 0) CollectionSync.KeepMine(d.Data, conflict);
            else if (choice == 1) CollectionSync.TakeTheirs(d.Data, conflict);
            Log($"{d} {(choice == 0 ? "keeps its own" : choice == 1 ? "takes the server's" : "leaves")} {conflict.Remote.Id}");
        }
        return conflicts;
    }

    async Task CheckRevisions()
    {
        var all = await store.Pull(Alice, id, 0);
        if (all.Revision < lastRevision) throw Fail($"server revision went back from {lastRevision} to {all.Revision}");
        foreach (var item in all.Items)
        {
            if (item.Revision > all.Revision) throw Fail($"{item.Id} has revision {item.Revision}, above the collection's {all.Revision}");
            if (item.Revision > lastRevision && !revisionsSeen.Add(item.Revision)) throw Fail($"revision {item.Revision} was used twice");
        }
        if (all.Items.Select(i => i.Revision).Distinct().Count() != all.Items.Count) throw Fail("two items share a revision");
        lastRevision = all.Revision;
    }

    // ---- the end: faults stop, everyone syncs until nothing moves, then all must agree ----

    async Task Heal()
    {
        Log("faults stop");
        const int maxRounds = 20;
        for (var round = 1; ; round++)
        {
            var before = (await store.Pull(Alice, id, 0)).Revision;
            var conflicts = 0;
            syncFailed = false;
            foreach (var d in devices) conflicts += (await Sync(d, "", resolveAll: true)).Count;
            await CheckRevisions();
            if (conflicts == 0 && !syncFailed && (await store.Pull(Alice, id, 0)).Revision == before) break;
            if (round == maxRounds) throw Fail($"still not quiet after {maxRounds} rounds of everyone syncing");
        }

        var server = (await store.Pull(Alice, id, 0)).Items.Where(i => i.Request != null || i.Folder != null)
            .Select(i => $"{i.Id}={((ISyncItem?)i.Request ?? i.Folder!).ContentHash()}").Order(StringComparer.Ordinal).ToArray();
        foreach (var d in devices)
        {
            if (d.Items.Any(IsDirty) || d.Data.PendingDeletes.Count > 0) throw Fail($"{d} still has changes to send after settling");
            if (!d.State().SequenceEqual(server))
                throw Fail($"{d} differs from the server.\n  {d}: {string.Join(" ", d.State())}\n  server: {string.Join(" ", server)}");
        }
        Log($"settled: {string.Join(" ", server)}");
    }

    void Log(string line) => trace.Add(line);

    SimulationFailed Fail(string what) =>
        new($"Seed {seed}, step {trace.Count}: {what}\nLast steps:\n  {string.Join("\n  ", trace.TakeLast(40))}");
}

class SimulationFailed(string message) : Exception(message);

public class SyncSimulatorTests
{
    [Fact]
    public async Task Known_gap_deleting_an_item_whose_first_push_was_never_acknowledged()
    {
        using var sim = new SyncSimulator(58, knownGap: true);
        await sim.Run(steps: 150);
    }

    // In batches: one test for all 300 seeds outlasts CI's 30 s hang limit on a slow runner.
    [Theory]
    [InlineData(1)]
    [InlineData(51)]
    [InlineData(101)]
    [InlineData(151)]
    [InlineData(201)]
    [InlineData(251)]
    public async Task Every_device_ends_up_with_what_the_server_has_under_faults(int firstSeed)
    {
        for (var seed = firstSeed; seed < firstSeed + 50; seed++)
        {
            using var sim = new SyncSimulator(seed, onDisk: seed % 5 == 0); // a fifth on disk, so server restarts are real
            await sim.Run(steps: 150);
        }
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(1010)]
    [InlineData(1020)]
    [InlineData(1030)]
    [InlineData(1040)]
    public async Task Five_devices_converge_too(int firstSeed)
    {
        for (var seed = firstSeed; seed < firstSeed + 10; seed++)
        {
            using var sim = new SyncSimulator(seed, deviceCount: 5, onDisk: seed % 5 == 0);
            await sim.Run(steps: 300);
        }
    }

    [Fact]
    public async Task The_same_seed_replays_the_same_run()
    {
        using var first = new SyncSimulator(42, onDisk: false);
        using var second = new SyncSimulator(42, onDisk: false);
        await first.Run(steps: 150);
        await second.Run(steps: 150);

        Assert.Equal(first.Transcript, second.Transcript);
        Assert.Contains("answer lost", first.Transcript);   // the run really exercised faults
        Assert.Contains("crashes", first.Transcript);
    }
}
