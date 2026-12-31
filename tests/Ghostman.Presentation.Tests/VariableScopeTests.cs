using System.Text.Json;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;
using Ghostman.Core.Storage;
using Ghostman.Core.Variables;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>Globals, collection variables and secrets (ADR 0024).</summary>
public class VariableScopeTests
{
    static Variable V(string key, string value, bool enabled = true, bool secret = false) => new() { Key = key, Value = value, Initial = value, Enabled = enabled, Secret = secret };

    [Fact]
    public void Merge_EnvironmentWinsOverCollectionWhichWinsOverGlobals()
    {
        var env = new EnvironmentSet { Name = "dev", Vars = [V("a", "env"), V("off", "env", enabled: false)] };
        Variable[] collection = [V("a", "col"), V("b", "col"), V("off", "col")];
        Variable[] globals = [V("a", "glob"), V("b", "glob"), V("c", "glob")];

        var scope = VariableScope.Merge(env, collection, globals);

        Assert.Equal("env col col glob {{d}}", VariableResolver.Resolve("{{a}} {{b}} {{off}} {{c}} {{d}}", scope));
        Assert.Equal(["a", "b", "c", "off"], VariableScope.Names(scope, ""));
    }

    [Fact]
    public void Merge_WithoutAnyVariables_LeavesTextAsTyped()
    {
        Assert.Null(VariableScope.Merge(null, [], []));
        Assert.Equal("{{x}}", VariableResolver.Resolve("{{x}}", VariableScope.Merge(null, null, null)));
    }

    static (MainViewModel Vm, StubHandler Http, RequestDef Stored) Setup()
    {
        var stored = new RequestDef { Name = "users", Url = "{{base}}/users" };
        stored.Headers.Add(new() { Key = "X-Token", Value = "{{token}}" });
        var data = new AppData();
        data.Collections.Add(new Collection { Name = "Shop", Requests = [stored], Variables = [V("base", "http://shop.test")] });
        data.Globals.Add(V("token", "g-1", secret: true));
        data.Globals.Add(V("base", "http://global.test"));
        var http = new StubHandler();
        return (new MainViewModel(new MemStore(data), new RequestExecutor(new HttpClient(http))), http, stored);
    }

    [Theory] // QA-072
    [InlineData(false)]
    [InlineData(true)]   // from the collection's own settings tab
    public async Task GetNewAccessToken_ResolvesTheTabsVariables(bool fromCollectionSettings)
    {
        var stored = new RequestDef { Name = "users" };
        var shop = new Collection { Name = "Shop", Requests = [stored], Variables = [V("host", "shop.test"), V("id", "col")] };
        var env = new EnvironmentSet { Name = "dev", Vars = [V("id", "env")] };
        var data = new AppData { Envs = [env], ActiveEnvId = env.Id };
        data.Collections.Add(shop);
        data.Globals.Add(V("scope", "read"));
        var http = new StubHandler("""{"access_token":"t"}""");
        var vm = new MainViewModel(new MemStore(data), new RequestExecutor(new HttpClient()), oauth2TokenClient: new OAuth2TokenClientService(new HttpClient(http)));
        if (fromCollectionSettings) vm.Collections.OnSelectionChanged(shop);
        else vm.Tabs.Open(stored, stored);

        var result = await vm.RequestOAuth2TokenAsync(new AuthDef
        {
            Type = AuthType.OAuth2,
            OAuth2GrantType = "client_credentials",
            OAuth2TokenUrl = "https://{{host}}/token",
            OAuth2ClientId = "cid-{{id}}",
            OAuth2Scope = "{{scope}}",
        });

        Assert.True(result.Success, result.Error);
        Assert.Equal("https://shop.test/token", http.Sent.Single().RequestUri!.AbsoluteUri);
        Assert.Contains("client_id=cid-env", http.Bodies.Single());
        Assert.Contains("scope=read", http.Bodies.Single());
    }

    static async Task SendSelected(MainViewModel vm)
    {
        await vm.Tabs.Selected.SendCommand.ExecuteAsync(null); // the whole send: no time budget to run out under load
    }

    [Fact]
    public async Task Send_UsesTheTabsCollectionVariablesThenGlobals()
    {
        var (vm, http, stored) = Setup();
        vm.Tabs.Open(stored, stored);

        await SendSelected(vm);

        var sent = http.Sent.Single();
        Assert.Equal("http://shop.test/users", sent.RequestUri!.ToString());
        Assert.Equal("g-1", sent.Headers.GetValues("X-Token").Single());
    }

    [Fact]
    public async Task Send_FromAnUnsavedTab_SkipsCollectionVariables()
    {
        var (vm, http, _) = Setup();
        vm.Tabs.Selected.Editor.Url = "{{base}}/x";

        await SendSelected(vm);

        Assert.Equal("http://global.test/x", http.Sent.Single().RequestUri!.ToString());
    }

    [Fact]
    public void Suggestions_FollowTheSelectedTabsCollection()
    {
        var (vm, _, stored) = Setup();
        vm.Collections.Items[0].Variables.Add(V("shopOnly", "1"));
        var changes = 0;
        vm.Variables.VariablesChanged += () => changes++;

        Assert.False(vm.Variables.IsKnown("shopOnly"));     // blank tab: globals only
        Assert.Contains("the globals", vm.Variables.MissingMessage("shopOnly"));

        vm.Tabs.Open(stored, stored);
        Assert.True(vm.Variables.IsKnown("shopOnly"));
        Assert.Equal(["base", "shopOnly", "token"], vm.Variables.Names(""));

        vm.Collections.Items[0].Variables.Add(V("more", "2"));   // edits to the collection's list are seen
        Assert.True(changes >= 2);
        Assert.True(vm.Variables.IsKnown("more"));
    }

    [Fact]
    public void CodeDialog_UsesTheSameScopeAsSend()
    {
        var (vm, _, stored) = Setup();
        vm.Tabs.Open(stored, stored);
        CodeViewModel? shown = null;
        vm.CodeRequested += c => shown = c;

        vm.CodeCommand.Execute(null);

        Assert.StartsWith("curl --location 'http://shop.test/users'", shown!.Code);
    }

    [Fact]
    public void GlobalsCommand_OpensTheGlobals()   // a collection's variables are in its settings dialog now (ADR 0036)
    {
        var (vm, _, _) = Setup();
        (string Title, object List)? opened = null;
        vm.Variables.EditRequested += (title, list) => opened = (title, list);

        vm.Environments.GlobalsCommand.Execute(null);

        Assert.Equal(("Global variables", (object)vm.Variables.Globals), opened);
    }

    [Fact]
    public void Export_LeavesSecretValuesOut_AndImportKeepsTheType()
    {
        var c = new Collection { Name = "C", Variables = [V("base", "http://x.test"), V("key", "s3cret", secret: true), V("off", "1", enabled: false)] };

        var json = PostmanExporter.Export(c);
        var back = PostmanImporter.Import(json).Collection.Variables;

        Assert.DoesNotContain("s3cret", json);
        Assert.Equal([("base", "http://x.test", true, false), ("key", "", true, true), ("off", "1", false, false)],
            back.Select(v => (v.Key, v.Value, v.Enabled, v.Secret)));

        var env = new EnvironmentSet { Name = "e", Vars = [V("pw", "hunter2", secret: true)] };
        var envJson = PostmanEnvironment.Export(env);
        Assert.DoesNotContain("hunter2", envJson);
        Assert.True(PostmanEnvironment.Import(envJson).Vars.Single().Secret);
    }

    [Fact]
    public void OldDataFile_LoadsWithEmptyGlobalsAndNoSecrets()
    {
        var data = JsonSerializer.Deserialize<AppData>("""{"Envs":[{"Name":"dev","Vars":[{"Key":"a","Value":"1","Enabled":true}]}],"Collections":[{"Name":"C"}]}""")!;

        Assert.Empty(data.Globals);
        Assert.Empty(data.Collections[0].Variables);
        Assert.False(data.Envs[0].Vars[0].Secret);
    }

    [Fact]
    public void Duplicate_CopiesCollectionVariables()
    {
        var c = new Collection { Name = "C", Variables = [V("a", "1")] };

        var copy = c.Duplicate();

        Assert.Equal("1", copy.Variables.Single().Value);
        Assert.NotSame(c.Variables[0], copy.Variables[0]);
    }
}
