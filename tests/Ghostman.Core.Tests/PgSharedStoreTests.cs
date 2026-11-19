using Ghostman.Server;

namespace Ghostman.Tests;

#if PG_TESTS
/// <summary>The PostgreSQL store runs the same contract as the JSON store, each test in a schema of its own (ADR 0046, point 10).</summary>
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
}

/// <summary>The sync invariants against the PostgreSQL store.</summary>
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
