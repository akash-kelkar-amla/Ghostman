using System.Net.Http.Headers;
using System.Security.Claims;
using Ghostman.Core.Models;
using Ghostman.Core.Security;
using Ghostman.Core.Sharing;
using Ghostman.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Ghostman.Tests;

/// <summary>
/// Beta Security Release Gate (Step 4.7, ADR 0057, Invariant 15):
/// Automated Canary Security Test ensuring that secret variables, token credentials,
/// and local auth configurations NEVER appear in:
/// 1. Wire payloads (HTTP requests)
/// 2. Server storage on disk (JSON store files)
/// 3. Account export JSON payloads
/// 4. Server structured logs
/// 5. PostgreSQL database tables (items, push_receipts, audit, scopes)
/// </summary>
public class CanarySecretTests : IDisposable
{
    readonly string tempFile;
    readonly MemoryLoggerProvider loggerProvider = new();

    const string CANARY_COLLECTION_SECRET = "CANARY_SECRET_COLLECTION_VAR_999111";
    const string CANARY_ENVIRONMENT_SECRET = "CANARY_SECRET_ENVIRONMENT_VAR_888222";
    const string CANARY_GLOBALS_SECRET = "CANARY_SECRET_GLOBALS_VAR_777333";
    const string CANARY_LOCAL_AUTH_BEARER = "CANARY_LOCAL_AUTH_BEARER_TOKEN_666444";
    const string CANARY_LOCAL_AUTH_APIKEY = "CANARY_LOCAL_AUTH_APIKEY_SECRET_555555";

    static readonly string[] AllCanaries =
    [
        CANARY_COLLECTION_SECRET,
        CANARY_ENVIRONMENT_SECRET,
        CANARY_GLOBALS_SECRET,
        CANARY_LOCAL_AUTH_BEARER,
        CANARY_LOCAL_AUTH_APIKEY
    ];

    public CanarySecretTests()
    {
        tempFile = Path.Combine(Path.GetTempPath(), $"ghostman-canary-test-{Guid.NewGuid():N}.json");
    }

    public void Dispose()
    {
        if (File.Exists(tempFile))
            try { File.Delete(tempFile); } catch { }
    }

    [Fact]
    public async Task Canary_Secrets_Never_Appear_In_Wire_Logs_Export_Or_Json_Store()
    {
        var store = new SharedStore(tempFile);
        var wireCaptures = new List<string>();

        var recordingHandler = new RecordingHttpHandler(wireCaptures);

        await using var server = ServerApp.Build(
            new[] { "--urls=http://127.0.0.1:0" },
            store,
            TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            syncState: new SyncState { PersonalSyncEnabled = true },
            configureLogging: logging =>
            {
                logging.ClearProviders();
                logging.AddProvider(loggerProvider);
                logging.SetMinimumLevel(LogLevel.Trace);
            });
        await server.StartAsync();

        var http = new HttpClient(recordingHandler) { BaseAddress = new Uri(server.Urls.First()) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "a|alice@canary.test");
        var client = new HttpSharingClient(http, () => Task.FromResult("a|alice@canary.test"));

        // Setup local AppData with marker canary secrets
        var data = new AppData();

        // 1. Collection with secret variable and local auth
        var col = new Collection
        {
            Name = "Canary API Collection",
            Auth = new AuthDef { Type = AuthType.Bearer, Token = CANARY_LOCAL_AUTH_BEARER }
        };
        col.Variables.Add(new Variable { Key = "pubVar", Value = "public-api-val", Initial = "public-api-val", Secret = false });
        col.Variables.Add(new Variable { Key = "secVar", Value = CANARY_COLLECTION_SECRET, Initial = CANARY_COLLECTION_SECRET, Secret = true });

        // Request inside collection with local auth set to inherit
        var req = new RequestDef
        {
            Name = "Get Sensitive Data",
            Url = "https://api.test/data",
            Auth = new AuthDef { Type = AuthType.Inherit }
        };
        col.Requests.Add(req);
        data.Collections.Add(col);

        // 2. Environment with secret variable
        var env = new EnvironmentSet { Name = "Canary Production" };
        env.Vars.Add(new Variable { Key = "envPub", Value = "prod.api.test", Initial = "prod.api.test", Secret = false });
        env.Vars.Add(new Variable { Key = "envSec", Value = CANARY_ENVIRONMENT_SECRET, Initial = CANARY_ENVIRONMENT_SECRET, Secret = true });
        data.Envs.Add(env);

        // 3. Globals with secret variable
        data.Globals.Add(new Variable { Key = "globPub", Value = "true", Initial = "true", Secret = false });
        data.Globals.Add(new Variable { Key = "globSec", Value = CANARY_GLOBALS_SECRET, Initial = CANARY_GLOBALS_SECRET, Secret = true });

        // Pre-upload token scan on safe models should pass without detecting local variables as leaks
        var leaks = TokenScanner.Scan(data);
        Assert.Empty(leaks);

        // Perform synchronization to personal cloud workspace
        var conflicts = await WorkspaceSync.SyncAsync(data, client);
        Assert.Empty(conflicts);
        Assert.True(data.WorkspaceRevision > 0);

        // 1. Assert Wire Payloads: None of the canaries appear in any HTTP request body or URL
        Assert.NotEmpty(wireCaptures);
        foreach (var capture in wireCaptures)
        {
            foreach (var canary in AllCanaries)
            {
                Assert.DoesNotContain(canary, capture);
            }
        }

        // 2. Assert Store on Disk (JSON file): None of the canaries appear in the file
        Assert.True(File.Exists(tempFile));
        var fileContents = await File.ReadAllTextAsync(tempFile);
        foreach (var canary in AllCanaries)
        {
            Assert.DoesNotContain(canary, fileContents);
        }

        // 3. Assert Account Export: GDPR/Data export payload does NOT contain any secret canaries
        var exportJson = await client.ExportAccountAsync();
        foreach (var canary in AllCanaries)
        {
            Assert.DoesNotContain(canary, exportJson);
        }

        // 4. Assert Server Structured Logs: None of the canaries appear in any server log line
        var logs = loggerProvider.Logs.Select(l => l.Message).ToList();
        Assert.NotEmpty(logs);
        foreach (var log in logs)
        {
            foreach (var canary in AllCanaries)
            {
                Assert.DoesNotContain(canary, log);
            }
        }
    }

#if PG_TESTS
    [Fact]
    public async Task Pg_Canary_Secrets_Never_Appear_In_PostgreSQL_Database_Tables()
    {
        var connection = PgTestDb.NewSchema(out var schema);
        try
        {
            var store = new PgSharedStore(connection);
            var alice = new User(TestAuth.Issuer, "oid-alice-canary", "alice@pg-canary.test");
            var scope = await store.EnsurePersonalScope(alice);

            // 1. Create and snapshot collection
            var col = new Collection
            {
                Name = "Pg Canary Collection",
                Auth = new AuthDef { Type = AuthType.Bearer, Token = CANARY_LOCAL_AUTH_BEARER }
            };
            col.Variables.Add(new Variable { Key = "pubCol", Value = "public-col", Initial = "public-col", Secret = false });
            col.Variables.Add(new Variable { Key = "secCol", Value = CANARY_COLLECTION_SECRET, Initial = CANARY_COLLECTION_SECRET, Secret = true });
            var colSnap = SyncSecrets.ForUpload(col);   // what a client pushes (ADR 0082); Snapshot() keeps the auth token for local copies

            // 2. Create and snapshot environment
            var env = new EnvironmentSet { Name = "Pg Canary Env" };
            env.Vars.Add(new Variable { Key = "pubEnv", Value = "public-env", Initial = "public-env", Secret = false });
            env.Vars.Add(new Variable { Key = "secEnv", Value = CANARY_ENVIRONMENT_SECRET, Initial = CANARY_ENVIRONMENT_SECRET, Secret = true });
            var envSnap = env.Snapshot();

            // 3. Create and snapshot globals
            var globals = new List<Variable>
            {
                new Variable { Key = "pubGlob", Value = "public-glob", Initial = "public-glob", Secret = false },
                new Variable { Key = "secGlob", Value = CANARY_GLOBALS_SECRET, Initial = CANARY_GLOBALS_SECRET, Secret = true }
            };
            var globSnap = new GlobalsDef(globals.Select(v => new Variable
            {
                Key = v.Key,
                Value = v.Secret ? "" : v.Value,
                Enabled = v.Enabled,
                Description = v.Description,
                Secret = v.Secret
            }).ToList());

            // Push to personal workspace scope
            var pushRes = await store.Push(alice, scope.Id, [
                new ItemChange(col.Id, 0, null, null, colSnap),
                new ItemChange(env.Id, 0, null, null, null, envSnap),
                new ItemChange("globals", 0, null, null, null, null, globSnap)
            ], "pg-canary-key");

            Assert.Equal(3, pushRes.Accepted.Count);

            // Directly query all PostgreSQL tables to assert zero secrets
            using var c = new Npgsql.NpgsqlConnection(connection);
            await c.OpenAsync();

            // Check items table
            using var cmdItems = new Npgsql.NpgsqlCommand("select id, kind, body::text from items where scope_id = @id", c);
            cmdItems.Parameters.AddWithValue("id", Guid.Parse(scope.Id));
            using (var reader = await cmdItems.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var body = reader.IsDBNull(2) ? "" : reader.GetString(2);
                    foreach (var canary in AllCanaries)
                    {
                        Assert.DoesNotContain(canary, body);
                    }
                }
            }

            // Check push_receipts table
            using var cmdReceipts = new Npgsql.NpgsqlCommand("select result::text from push_receipts where scope_id = @id", c);
            cmdReceipts.Parameters.AddWithValue("id", Guid.Parse(scope.Id));
            using (var reader = await cmdReceipts.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var result = reader.GetString(0);
                    foreach (var canary in AllCanaries)
                    {
                        Assert.DoesNotContain(canary, result);
                    }
                }
            }

            // Check audit table
            using var cmdAudit = new Npgsql.NpgsqlCommand("select detail::text from audit where scope_id = @id", c);
            cmdAudit.Parameters.AddWithValue("id", Guid.Parse(scope.Id));
            using (var reader = await cmdAudit.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    var detail = reader.GetString(0);
                    foreach (var canary in AllCanaries)
                    {
                        Assert.DoesNotContain(canary, detail);
                    }
                }
            }

            // Check account export from PgSharedStore
            var exportJson = System.Text.Json.JsonSerializer.Serialize(await store.ExportAccount(alice));
            foreach (var canary in AllCanaries)
            {
                Assert.DoesNotContain(canary, exportJson);
            }
        }
        finally
        {
            PgTestDb.Drop(schema);
        }
    }
#endif

    class RecordingHttpHandler(List<string> captures) : DelegatingHandler(new SocketsHttpHandler())
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var text = request.RequestUri?.ToString() ?? "";
            if (request.Content != null)
            {
                text += "\n" + await request.Content.ReadAsStringAsync(cancellationToken);
            }
            lock (captures)
            {
                captures.Add(text);
            }
            return await base.SendAsync(request, cancellationToken);
        }
    }

    class MemoryLoggerProvider : ILoggerProvider
    {
        public List<(string Category, string Message)> Logs { get; } = new();
        public ILogger CreateLogger(string categoryName) => new MemoryLogger(this, categoryName);
        public void Dispose() { }

        class MemoryLogger(MemoryLoggerProvider provider, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var msg = formatter(state, exception);
                lock (provider.Logs) provider.Logs.Add((category, msg));
            }
        }
    }
}
