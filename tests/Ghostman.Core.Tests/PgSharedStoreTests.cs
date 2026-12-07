using Ghostman.Core.Sharing;
using Ghostman.Server;
using Npgsql;

namespace Ghostman.Tests;

#if PG_TESTS
/// <summary>The PostgreSQL store runs the same contract as the JSON store, each test in a schema of its own (ADR 0046, point 10).</summary>
[Collection("PostgreSQL")]
public class PgSharedStoreTests : SharedStoreContract
{
    readonly string schema;
    readonly string connection;

    public PgSharedStoreTests() => connection = PgTestDb.NewSchema(out schema);

    protected override ISharedStore Open(StoreLimits? limits = null) => new PgSharedStore(connection, limits);

    public override void Dispose() => PgTestDb.Drop(schema);

    [Fact]
    public void A_database_with_a_newer_schema_is_refused()
    {
        Open();
        PgTestDb.Exec(connection, "insert into schema_version (version) values (999)");

        var e = Assert.Throws<InvalidOperationException>(() => Open());

        Assert.Contains("999", e.Message);
    }

    [Fact]
    public void CheckHealth_returns_true_for_live_connection()
    {
        var store = (PgSharedStore)Open();
        Assert.True(store.CheckHealth());
    }

    List<string> AuditActions()
    {
        using var c = new NpgsqlConnection(connection);
        c.Open();
        using var cmd = new NpgsqlCommand("select action from audit order by id", c);
        using var reader = cmd.ExecuteReader();
        var actions = new List<string>();
        while (reader.Read()) actions.Add(reader.GetString(0));
        return actions;
    }

    [Fact]
    public void Audit_trail_records_lifecycle_actions()
    {
        var store = Open();
        var alice = new User(TestAuth.Issuer, "oid-alice", "alice@x.com");
        var bob = new User(TestAuth.Issuer, "oid-bob", "bob@x.com");

        var id = store.Create(alice, "AuditTest");
        store.Invite(alice, id, bob.Email);
        store.Accept(bob, id);
        store.Push(alice, id, new[] { new ItemChange("req-1", 0, new Ghostman.Core.Models.RequestDef { Id = "req-1", Name = "req-1" }) }, "k-audit-push");
        store.RemoveMember(alice, id, bob.Email);
        store.Delete(alice, id);

        var actions = AuditActions();
        Assert.Contains("create", actions);
        Assert.Contains("invite", actions);
        Assert.Contains("accept", actions);
        Assert.Contains("push", actions);
        Assert.Contains("remove_member", actions);
        Assert.Contains("delete", actions);
    }

    [Fact]
    public void Audit_trail_records_decline_action()
    {
        var store = Open();
        var alice = new User(TestAuth.Issuer, "oid-alice", "alice@x.com");
        var bob = new User(TestAuth.Issuer, "oid-bob", "bob@x.com");

        var id = store.Create(alice, "DeclineTest");
        store.Invite(alice, id, bob.Email);
        store.Decline(bob, id);

        var actions = AuditActions();
        Assert.Contains("decline", actions);
    }

    [Fact]
    public void Audit_trail_records_account_delete_action()
    {
        var store = Open();
        var alice = new User(TestAuth.Issuer, "oid-alice", "alice@x.com");
        var id = store.Create(alice, "AccountDeleteTest");

        store.DeleteAccount(alice);

        var actions = AuditActions();
        Assert.Contains("account_delete", actions);
    }

    [Fact]
    public void Audit_trail_records_create_personal_scope_action()
    {
        var store = Open();
        var alice = new User(TestAuth.Issuer, "oid-alice", "alice@x.com");
        store.EnsurePersonalScope(alice);

        var actions = AuditActions();
        Assert.Contains("create_personal_scope", actions);
    }

    [Fact]
    public void Invariant15_PgDatabase_SecretsAreNeverStoredInItemsTable()
    {
        var store = Open();
        var alice = new User(TestAuth.Issuer, "oid-alice", "alice@x.com");
        var scope = store.EnsurePersonalScope(alice);

        var canarySecret = "LEAK_SECRET_CANARY_VALUE_999";
        var env = new Ghostman.Core.Models.EnvironmentSet { Name = "PgSecretEnv" };
        env.Vars.Add(new Ghostman.Core.Models.Variable { Key = "secretToken", Value = canarySecret, Secret = true });
        env.Vars.Add(new Ghostman.Core.Models.Variable { Key = "publicHost", Value = "pg.test.local", Secret = false });

        var snap = env.Snapshot();
        store.Push(alice, scope.Id, [new ItemChange(env.Id, 0, null, null, null, snap)]);

        using var c = new NpgsqlConnection(connection);
        c.Open();
        using var cmd = new NpgsqlCommand("select body::text from items where id = @id", c);
        cmd.Parameters.AddWithValue("id", env.Id);
        var body = (string?)cmd.ExecuteScalar();

        Assert.NotNull(body);
        Assert.DoesNotContain(canarySecret, body);
        Assert.Contains("\"publicHost\"", body);
        Assert.Contains("\"secretToken\"", body);
    }

    [Fact]
    public void Audit_and_push_receipts_strictly_enforce_zero_body_during_sync_push()
    {
        var store = Open();
        var alice = new User(TestAuth.Issuer, "oid-alice", "alice@x.com");
        var scope = store.EnsurePersonalScope(alice);

        var canarySecret = "PG_CANARY_SECRET_LEAK_TEST_99999";
        store.Push(alice, scope.Id, [
            new ItemChange("req-sec", 0, new Ghostman.Core.Models.RequestDef
            {
                Id = "req-sec",
                Name = "SecretReq",
                Body = canarySecret
            })
        ], "k-canary-push");

        using var c = new NpgsqlConnection(connection);
        c.Open();

        // Check push_receipts table
        using var cmdReceipt = new NpgsqlCommand("select result::text from push_receipts where scope_id = @id and key = @k", c);
        cmdReceipt.Parameters.AddWithValue("id", Guid.Parse(scope.Id));
        cmdReceipt.Parameters.AddWithValue("k", "k-canary-push");
        var receiptText = (string?)cmdReceipt.ExecuteScalar();
        Assert.NotNull(receiptText);
        Assert.DoesNotContain(canarySecret, receiptText);

        // Check audit table
        using var cmdAudit = new NpgsqlCommand("select detail::text from audit where scope_id = @id and action = 'push'", c);
        cmdAudit.Parameters.AddWithValue("id", Guid.Parse(scope.Id));
        using var reader = cmdAudit.ExecuteReader();
        while (reader.Read())
        {
            var detail = reader.GetString(0);
            Assert.DoesNotContain(canarySecret, detail);
        }
    }

    // ADR 0046, point 9: the one-off move from the JSON store.
    static SharedStore JsonStoreWithData(string file, out string id, out User alice, out User bob)
    {
        alice = new User(TestAuth.Issuer, "oid-alice", "alice@x.com");
        bob = new User(TestAuth.Issuer, "oid-bob", "bob@x.com");
        var json = new SharedStore(file);
        id = json.Create(alice, "Imported");
        json.Invite(alice, id, bob.Email);
        json.Accept(bob, id);
        json.Invite(alice, id, "carol@x.com"); // stays an open invite
        json.Push(alice, id, [new ItemChange("r1", 0, new Ghostman.Core.Models.RequestDef { Id = "r1", Name = "One" }),
                              new ItemChange("r2", 0, new Ghostman.Core.Models.RequestDef { Id = "r2", Name = "Two" })]);
        json.Push(bob, id, [new ItemChange("r2", 2, null)]); // tombstone
        return json;
    }

    [Fact]
    public void Import_JsonStore_KeepsIdsRevisionsMembersAndItems()
    {
        var file = Path.Combine(Path.GetTempPath(), $"ghostman-import-{Guid.NewGuid():N}.json");
        try
        {
            var json = JsonStoreWithData(file, out var id, out var alice, out var bob);
            var fileBefore = File.ReadAllBytes(file);
            var pg = (PgSharedStore)Open();

            pg.Import(new SharedStore(file).Snapshot());

            Assert.Equal(fileBefore, File.ReadAllBytes(file));
            Assert.Equal(json.Members(alice, id), pg.Members(alice, id));
            Assert.Equal(json.List(bob), pg.List(bob));
            var want = json.Pull(alice, id, 0);
            var got = pg.Pull(alice, id, 0);
            Assert.Equal(want.Revision, got.Revision);
            Assert.Equal(want.Items.OrderBy(i => i.Id).Select(i => (i.Id, i.Revision, i.Request?.Name, i.UpdatedBy)),
                         got.Items.OrderBy(i => i.Id).Select(i => (i.Id, i.Revision, i.Request?.Name, i.UpdatedBy)));
            var next = pg.Push(alice, id, [new ItemChange("r3", 0, new Ghostman.Core.Models.RequestDef { Id = "r3", Name = "Three" })]);
            Assert.Equal(want.Revision + 1, next.Revision); // revisions carry on, never reused
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Import_DatabaseWithData_IsRefusedAndChangesNothing()
    {
        var file = Path.Combine(Path.GetTempPath(), $"ghostman-import-{Guid.NewGuid():N}.json");
        try
        {
            JsonStoreWithData(file, out var id, out var alice, out _);
            var pg = (PgSharedStore)Open();
            pg.Import(new SharedStore(file).Snapshot());
            var before = pg.Pull(alice, id, 0);

            var e = Assert.Throws<InvalidOperationException>(() => pg.Import(new SharedStore(file).Snapshot()));

            Assert.Contains("nothing was imported", e.Message);
            Assert.Equal(before.Revision, pg.Pull(alice, id, 0).Revision);
            Assert.Single(pg.List(alice));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Import_CollectionIdNotAGuid_IsRefusedAndWritesNothing()
    {
        var file = Path.Combine(Path.GetTempPath(), $"ghostman-import-{Guid.NewGuid():N}.json");
        try
        {
            JsonStoreWithData(file, out _, out var alice, out _);
            var data = new SharedStore(file).Snapshot();
            data.Scopes[0].StringId = "hand-made-id"; // what Snapshot sets for an id it cannot parse
            var pg = (PgSharedStore)Open();

            var e = Assert.Throws<InvalidOperationException>(() => pg.Import(data));

            Assert.Contains("hand-made-id", e.Message);
            Assert.Empty(pg.List(alice));
        }
        finally { File.Delete(file); }
    }
}

/// <summary>The sync invariants against the PostgreSQL store.</summary>
[Collection("PostgreSQL")]
public class PgSyncInvariantsTests : SyncInvariants
{
    readonly string schema;
    readonly string connection;

    public PgSyncInvariantsTests() : this(PgTestDb.NewSchema(out var schema), schema) { }
    PgSyncInvariantsTests(string connection, string schema) : base(limits => new PgSharedStore(connection, limits))
    {
        this.connection = connection;
        this.schema = schema;
    }

    public override void Dispose() => PgTestDb.Drop(schema);
}
#else
public class PgSharedStoreTests
{
    [Fact(Skip = "No PostgreSQL test database: set GHOSTMAN_TEST_PG or put a connection string in %LOCALAPPDATA%\\Ghostman\\test-pg.txt, then rebuild.")]
    public void The_PostgreSQL_store_runs_the_store_contract_and_the_sync_invariants() { }
}
#endif
