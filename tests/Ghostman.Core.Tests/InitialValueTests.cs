using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;
using Ghostman.Core.Scripting;
using Ghostman.Core.Security;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Ghostman.Core.Variables;
using Xunit;

namespace Ghostman.Tests;

/// <summary>Initial and current variable values (#243, ADR 0095): only the initial value leaves the device.</summary>
public class InitialValueTests
{
    const string SessionToken = "session-token-from-script";

    static Variable Var(string key, string initial, string current, bool secret = false) =>
        new() { Key = key, Initial = initial, Value = current, Secret = secret };

    /// <summary>A store with the same two variables in every scope: one overridden by a script, one a script added.</summary>
    static AppData DataAfterScript()
    {
        var env = new EnvironmentSet { Name = "Dev", Vars = { Var("token", "placeholder", "placeholder") } };
        var col = new Collection { Name = "API", Variables = { Var("token", "placeholder", "placeholder") } };
        var data = new AppData { Envs = { env }, Collections = { col }, Globals = { Var("token", "placeholder", "placeholder") } };
        new ScriptScopes(env, col.Variables, data.Globals).Apply(
            from scope in Enum.GetValues<ScriptScope>()
            from key in new[] { "token", "added" }
            select new VariableWrite(scope, key, SessionToken));
        return data;
    }

    [Fact]
    public void ScriptWrite_ChangesCurrentOnly()
    {
        var data = DataAfterScript();

        foreach (var list in new[] { data.Envs[0].Vars, data.Collections[0].Variables, data.Globals })
        {
            Assert.Equal((SessionToken, "placeholder"), (list[0].Value, list[0].Initial));
            Assert.Equal((SessionToken, ""), (list[1].Value, list[1].Initial));
        }
        Assert.Equal(SessionToken, VariableResolver.Resolve("{{token}}", data.Envs[0]));
    }

    [Fact]
    public void Export_CarriesInitialOnly()
    {
        var data = DataAfterScript();

        var files = PostmanEnvironment.Export(data.Envs[0]) + PostmanExporter.Export(data.Collections[0]);

        Assert.DoesNotContain(SessionToken, files);
        Assert.Equal(2, files.Split("placeholder").Length - 1);
    }

    [Fact]
    public void Import_SetsBothValues()
    {
        var env = PostmanEnvironment.Import("""{"name":"Dev","values":[{"key":"host","value":"a.test"}]}""");

        Assert.Equal(("a.test", "a.test"), (env.Vars[0].Initial, env.Vars[0].Value));
    }

    [Fact]
    public async Task Sync_CarriesInitialOnly()
    {
        var server = new FakeWorkspaceServer();
        var deviceA = DataAfterScript();
        await WorkspaceSync.SyncAsync(deviceA, server);

        Assert.DoesNotContain(SessionToken, JsonSerializer.Serialize(server.LastPushedChanges));

        var deviceB = new AppData();
        await WorkspaceSync.SyncAsync(deviceB, server);
        foreach (var list in new[] { deviceB.Envs[0].Vars, deviceB.Collections[0].Variables, deviceB.Globals })
            Assert.Equal(("placeholder", "placeholder"), (list[0].Initial, list[0].Value));
    }

    [Fact]
    public async Task ScriptWriteToAnExistingVariable_IsNotASyncChange()
    {
        var data = new AppData { Envs = { new EnvironmentSet { Name = "Dev", Vars = { Var("token", "x", "x") } } }, Globals = { Var("token", "x", "x") } };
        await WorkspaceSync.SyncAsync(data, new FakeWorkspaceServer());

        new ScriptScopes(data.Envs[0], null, data.Globals).Apply(
            [new(ScriptScope.Environment, "token", SessionToken), new(ScriptScope.Globals, "token", SessionToken)]);

        Assert.False(WorkspaceSync.IsDirty(data.Envs[0]));
        Assert.Equal(data.GlobalsSyncedHash, data.GlobalsContentHash());
    }

    [Theory]
    [InlineData("old", "old", "new")]               // not overridden: follows
    [InlineData("old", SessionToken, SessionToken)] // overridden here: stays
    public void Pull_TakesTheNewInitial_AndKeepsAnOverriddenCurrent(string initial, string current, string expectedCurrent)
    {
        var env = new EnvironmentSet { Vars = { Var("k", initial, current) } };

        env.CopyFrom(new EnvironmentDef(env.Id, "Dev", [new Variable { Key = "k", Value = "new" }]));

        Assert.Equal(("new", expectedCurrent), (env.Vars[0].Initial, env.Vars[0].Value));
    }

    [Fact]
    public void Pull_KeepsBothLocalValuesOfASecret()
    {
        var merged = SyncSecrets.KeepLocal([new Variable { Key = "s", Secret = true }], [Var("s", "mine", "mine", secret: true)]);

        Assert.Equal(("mine", "mine"), (merged[0].Initial, merged[0].Value));
    }

    [Fact]
    public void Pull_RowsWithTheSameName_KeepTheirOwnValues()
    {
        var merged = SyncSecrets.KeepLocal(
            [new Variable { Key = "k", Value = "1" }, new Variable { Key = "k", Value = "2" }],
            [Var("k", "1", "mine-1"), Var("k", "2", "mine-2")]);

        Assert.Equal(["mine-1", "mine-2"], merged.Select(v => v.Value));
    }

    [Theory]
    [InlineData("a", "a", "b")] // in step: current follows
    [InlineData("a", "x", "x")] // overridden: current stays
    public void EditInitial_MovesCurrentOnlyWhileInStep(string initial, string current, string expectedCurrent)
    {
        var v = Var("k", initial, current);

        v.EditInitial("b");

        Assert.Equal(("b", expectedCurrent), (v.Initial, v.Value));
    }

    [Fact]
    public void Migration_SetsInitialToTheOldValue_InEveryScope()
    {
        const string vars = """[{"Key":"k","Value":"v"}]""";
        var root = JsonNode.Parse("{\"SchemaVersion\":28,\"Envs\":[{\"Vars\":" + vars + "}],\"Collections\":[{\"Variables\":" + vars + "}],\"Globals\":" + vars + "}")!.AsObject();

        DataMigrations.Run(root, 28);

        var data = root.Deserialize<AppData>()!;
        foreach (var v in new[] { data.Envs[0].Vars[0], data.Collections[0].Variables[0], data.Globals[0] })
            Assert.Equal(("v", "v"), (v.Initial, v.Value));
    }

    [Fact]
    public void SavedSecret_HasBothValuesEncrypted()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ghostman-initial-{Guid.NewGuid():N}.json");
        try
        {
            new JsonAppDataStore(path, TestKeys.Fixed).Save(new AppData { Globals = { Var("s", "initial-secret", "current-secret", secret: true) } });

            var text = File.ReadAllText(path);
            Assert.DoesNotContain("initial-secret", text);
            Assert.DoesNotContain("current-secret", text);
            var loaded = new JsonAppDataStore(path, TestKeys.Fixed).Load().Globals[0];
            Assert.Equal(("initial-secret", "current-secret"), (loaded.Initial, loaded.Value));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TokenScan_LooksAtWhatWouldBeSent()
    {
        const string key = "sk_live_1234567890abcdef";

        Assert.Empty(TokenScanner.ScanDirty(new AppData { Globals = { Var("k", "", key) } }));
        Assert.NotEmpty(TokenScanner.ScanDirty(new AppData { Globals = { Var("k", key, "") } }));
    }
}
