using Npgsql;

namespace Ghostman.Tests;

[CollectionDefinition("PostgreSQL", DisableParallelization = true)]
public class PostgreSqlCollection;

/// <summary>
/// The PostgreSQL test database (ADR 0046, point 10): the GHOSTMAN_TEST_PG connection string, or the one in
/// %LOCALAPPDATA%\Ghostman\test-pg.txt where environment variables cannot be set. Each test class gets a schema of its
/// own, dropped when it is done, so runs never see each other's data.
/// </summary>
static class PgTestDb
{
    public static readonly string? Connection = Find();

    static string? Find()
    {
        if (Environment.GetEnvironmentVariable("GHOSTMAN_TEST_PG") is { Length: > 0 } env) return env;
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ghostman", "test-pg.txt");
        return File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } text ? text : null;
    }

    /// <summary>A new empty schema; returns the connection string that works in it.</summary>
    public static string NewSchema(out string schema)
    {
        schema = "t_" + Guid.NewGuid().ToString("N");
        Exec($"create schema {schema}");
        // No pooling: every schema has its own connection string, and pools of finished tests would hold connections open.
        return new NpgsqlConnectionStringBuilder(Connection) { SearchPath = schema, Pooling = false }.ConnectionString;
    }

    public static void Drop(string schema) => Exec($"drop schema if exists {schema} cascade");

    static void Exec(string sql) => Exec(new NpgsqlConnectionStringBuilder(Connection) { Pooling = false }.ConnectionString, sql);

    public static void Exec(string connection, string sql)
    {
        using var c = new NpgsqlConnection(connection);
        c.Open();
        using var cmd = new NpgsqlCommand(sql, c);
        cmd.ExecuteNonQuery();
    }
}
