using System.Collections.Concurrent;
using System.Diagnostics;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Server;
using Npgsql;

namespace Ghostman.Tests;

#if PG_TESTS
/// <summary>
/// PostgreSQL Multi-Client Soak & High-Concurrency Test (ADR 0046, ADR 0054).
/// Simulates 50 to 100 concurrent clients performing pushes, idempotency retries,
/// personal scope provisioning, and optimistic concurrency conflict resolution.
/// </summary>
[Collection("PostgreSQL")]
public class PgSoakTests : IDisposable
{
    readonly string schema;
    readonly string connection;
    readonly List<PgSharedStore> opened = new();

    static readonly User Admin = new(TestAuth.Issuer, "oid-admin", "admin@soak.test");

    public PgSoakTests()
    {
        var rawConnection = PgTestDb.NewSchema(out schema);
        // Enable connection pooling with a realistic pool size (mirrors production ASP.NET Core)
        connection = new NpgsqlConnectionStringBuilder(rawConnection)
        {
            Pooling = true,
            MinPoolSize = 2,
            MaxPoolSize = 25,
            Timeout = 15
        }.ConnectionString;
    }

    public void Dispose()
    {
        foreach (var store in opened) store.Dispose();
        PgTestDb.Drop(schema);
    }

    // Soak tests seat more people in one collection than the default per-collection cap (#230).
    ISharedStore Open()
    {
        var store = new PgSharedStore(connection, StoreLimits.Default with { MaxSeatsPerCollection = 1_000 });
        opened.Add(store);
        return store;
    }

    static RequestDef Req(string id, string url = "http://soak.test") => new() { Id = id, Name = $"Req-{id}", Url = url };
    static ItemChange Put(string id, long baseRev, string url = "http://soak.test") => new(id, baseRev, Req(id, url));

    [Fact]
    public async Task Heavy_Concurrent_Pushes_100_Clients_To_Shared_Scope()
    {
        var store = Open();
        var scopeId = await store.Create(Admin, "High Concurrency Scope");

        const int memberCount = 10;
        const int clientCount = 100;

        var members = Enumerable.Range(0, memberCount)
            .Select(i => new User(TestAuth.Issuer, $"oid-client-{i}", $"client{i}@soak.test"))
            .ToArray();

        // Invite and accept team members
        foreach (var user in members)
        {
            await store.Invite(Admin, scopeId, user.Email);
            await store.Accept(user, scopeId);
        }

        var sw = Stopwatch.StartNew();
        var receipts = new ConcurrentBag<(int ClientIndex, PushResult Result)>();

        // 100 concurrent client devices pushing concurrently across the team
        await Parallel.ForEachAsync(Enumerable.Range(0, clientCount), new ParallelOptions { MaxDegreeOfParallelism = 12 }, async (i, ct) =>
        {
            await Task.Yield();
            var user = members[i % memberCount];
            var key = $"idemp-client-{i}";
            var change = Put($"item-{i}", 0, $"https://api.test/item/{i}");

            var result = await store.Push(user, scopeId, [change], key, ct);
            receipts.Add((i, result));
        });

        sw.Stop();

        // Verification
        Assert.Equal(clientCount, receipts.Count);

        // Every push must have been accepted
        var acceptedRevisions = receipts
            .SelectMany(r => r.Result.Accepted)
            .Select(a => a.Revision)
            .OrderBy(r => r)
            .ToList();

        Assert.Equal(clientCount, acceptedRevisions.Count);

        // Revisions must be strictly contiguous 1..100 with zero duplicates or gaps
        var expectedRevisions = Enumerable.Range(1, clientCount).Select(i => (long)i).ToList();
        Assert.Equal(expectedRevisions, acceptedRevisions);

        // Verify pull gets all 100 items
        var snapshot = await store.Pull(Admin, scopeId, 0);
        Assert.Equal(clientCount, snapshot.Revision);
        Assert.Equal(clientCount, snapshot.Items.Count);
        for (var i = 0; i < clientCount; i++)
        {
            Assert.Contains(snapshot.Items, item => item.Id == $"item-{i}");
        }
    }

    [Fact]
    public async Task Concurrent_Idempotent_Retries_Under_Heavy_Load()
    {
        var store = Open();
        var scopeId = await store.Create(Admin, "Idempotency Soak Scope");

        const int uniqueClients = 50;
        const int duplicateAttempts = 4; // Total 200 concurrent pushes

        var users = Enumerable.Range(0, uniqueClients)
            .Select(i => new User(TestAuth.Issuer, $"oid-idem-{i}", $"idem{i}@soak.test"))
            .ToArray();

        foreach (var user in users)
        {
            await store.Invite(Admin, scopeId, user.Email);
            await store.Accept(user, scopeId);
        }

        var results = new ConcurrentBag<(int ClientId, PushResult Result)>();

        // Flood the store with concurrent identical pushes sharing the same Idempotency-Key
        var tasks = Enumerable.Range(0, uniqueClients * duplicateAttempts)
            .Select(attempt =>
            {
                var clientId = attempt % uniqueClients;
                return Task.Run(async () =>
                {
                    var user = users[clientId];
                    var key = $"idem-key-stable-{clientId}";
                    var change = Put($"idem-item-{clientId}", 0, $"https://api.test/idem/{clientId}");

                    var res = await store.Push(user, scopeId, [change], key);
                    results.Add((clientId, res));
                });
            });

        await Task.WhenAll(tasks);

        Assert.Equal(uniqueClients * duplicateAttempts, results.Count);

        // For each client, all 4 pushes must return the EXACT same revision and receipt
        for (var i = 0; i < uniqueClients; i++)
        {
            var clientReceipts = results.Where(r => r.ClientId == i).Select(r => r.Result).ToList();
            Assert.Equal(duplicateAttempts, clientReceipts.Count);

            var firstRev = clientReceipts[0].Accepted[0].Revision;
            Assert.All(clientReceipts, r => Assert.Equal(firstRev, r.Accepted[0].Revision));
        }

        // Final pull must have exactly uniqueClients items (no duplicates)
        var snapshot = await store.Pull(Admin, scopeId, 0);
        Assert.Equal(uniqueClients, snapshot.Revision);
        Assert.Equal(uniqueClients, snapshot.Items.Count);
    }

    [Fact]
    public async Task Multi_User_Personal_Workspace_Concurrent_Sync_Soak()
    {
        var store = Open();
        const int userCount = 50;
        var users = Enumerable.Range(0, userCount)
            .Select(i => new User(TestAuth.Issuer, $"oid-puser-{i}", $"puser{i}@soak.test"))
            .ToArray();

        // 50 users simultaneously ensure their personal scope and sync items
        await Parallel.ForEachAsync(users, new ParallelOptions { MaxDegreeOfParallelism = 12 }, async (user, ct) =>
        {
            await Task.Yield();

            // 1. Ensure personal scope concurrently
            var scope = await store.EnsurePersonalScope(user, ct);
            Assert.Equal("Personal Workspace", scope.Name);

            // 2. Push collection and environment to personal scope
            var colId = $"col-{user.Email}";
            var envId = $"env-{user.Email}";

            var colChange = new ItemChange(colId, 0, null, Collection: new CollectionDef(colId, "My API", "a0"));
            var envChange = new ItemChange(envId, 0, null, Environment: new EnvironmentDef(envId, "Production", [new Variable { Key = "URL", Value = "https://prod.api" }]));

            var pushRes = await store.Push(user, scope.Id, [colChange, envChange], $"init-{user.Email}", ct);
            Assert.Equal(2, pushRes.Accepted.Count);

            // 3. Pull personal workspace and verify items
            var pull = await store.Pull(user, scope.Id, 0, ct);
            Assert.Equal(2, pull.Items.Count);
            Assert.Contains(pull.Items, item => item.Id == colId);
            Assert.Contains(pull.Items, item => item.Id == envId);

            // 4. EnsurePersonalScope on subsequent calls returns the exact same scope
            var sameScope = await store.EnsurePersonalScope(user, ct);
            Assert.Equal(scope.Id, sameScope.Id);
        });
    }

    [Fact]
    public async Task Concurrent_Competing_Edits_On_Same_Item_Serializes_Strictly()
    {
        var store = Open();
        var scopeId = await store.Create(Admin, "Competing Edits Scope");

        // Initial item creation
        var initRes = await store.Push(Admin, scopeId, [Put("contested-item", 0, "http://v0")], "k-init");
        var baseRev = initRes.Accepted[0].Revision;
        Assert.Equal(1, baseRev);

        const int competitorCount = 20;
        var competitors = Enumerable.Range(0, competitorCount)
            .Select(i => new User(TestAuth.Issuer, $"oid-comp-{i}", $"comp{i}@soak.test"))
            .ToArray();

        foreach (var user in competitors)
        {
            await store.Invite(Admin, scopeId, user.Email);
            await store.Accept(user, scopeId);
        }

        // All 20 competitors simultaneously try to edit "contested-item" from baseRev 1
        var attempts = new ConcurrentBag<(int CompetitorId, PushResult Result)>();

        await Parallel.ForEachAsync(Enumerable.Range(0, competitorCount), new ParallelOptions { MaxDegreeOfParallelism = 10 }, async (i, ct) =>
        {
            await Task.Yield();
            var user = competitors[i];
            var change = Put("contested-item", baseRev, $"http://v-comp-{i}");

            var res = await store.Push(user, scopeId, [change], $"k-comp-{i}", ct);
            attempts.Add((i, res));
        });

        // Exactly one must win (Accepted), and all others must receive Conflicts
        var acceptedWins = attempts.Where(a => a.Result.Accepted.Count > 0).ToList();
        var conflictLosses = attempts.Where(a => a.Result.Conflicts.Count > 0).ToList();

        Assert.Single(acceptedWins);
        Assert.Equal(competitorCount - 1, conflictLosses.Count);

        // The single winner moved revision to 2
        Assert.Equal(2, acceptedWins[0].Result.Accepted[0].Revision);

        // Store revision must now be 2
        var snapshot = await store.Pull(Admin, scopeId, 0);
        Assert.Equal(2, snapshot.Revision);
    }
}
#else
public class PgSoakTests
{
    [Fact(Skip = "No PostgreSQL test database: set GHOSTMAN_TEST_PG or put a connection string in %LOCALAPPDATA%\\Ghostman\\test-pg.txt, then rebuild.")]
    public void PostgreSQL_soak_tests_require_configured_test_database() { }
}
#endif
