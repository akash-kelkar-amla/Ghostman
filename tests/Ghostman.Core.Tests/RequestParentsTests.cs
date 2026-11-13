using System.Net;
using System.Text.Json.Nodes;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;
using Ghostman.Core.Scripting;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

/// <summary>ADR 0036: what a request inherits from its collection and folders - auth, and the scripts run around it.</summary>
public class RequestParentsTests
{
    class StubHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Sent { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
    }

    readonly StubHandler handler = new();
    readonly Collection collection = new() { Name = "Shop" };
    readonly Folder outer, inner;
    readonly RequestDef request;

    public RequestParentsTests()
    {
        outer = collection.AddFolder("Outer");
        inner = collection.AddFolder("Inner", outer);
        request = new RequestDef { Name = "get", Url = "http://x.test", FolderId = inner.Id };
        collection.Requests.Add(request);
    }

    static AuthDef Bearer(string token) => new() { Type = AuthType.Bearer, Token = token };

    Task<ScriptedResult> Send() =>
        ScriptedRequest.SendAsync(new RequestExecutor(new HttpClient(handler)), request, new(null, collection.Variables, new List<Variable>()), owner: collection);

    [Fact]
    public void NewRequest_Auth_IsInherit() => Assert.Equal(AuthType.Inherit, new RequestDef().Auth.Type);

    [Fact]
    public void EffectiveAuth_NearestFolderWithAnAuth_Wins()
    {
        collection.Auth = Bearer("collection");
        outer.Auth = Bearer("outer");

        Assert.Equal("outer", RequestParents.EffectiveAuth(collection, request).Token);   // inner has none, so it inherits too
    }

    [Fact]
    public void EffectiveAuth_NoFolderAuth_IsTheCollections()
    {
        collection.Auth = Bearer("collection");
        inner.Auth = new AuthDef { Type = AuthType.Inherit };

        Assert.Equal("collection", RequestParents.EffectiveAuth(collection, request).Token);
    }

    [Fact]
    public void EffectiveAuth_FolderSetToNoAuth_StopsTheInheritance()
    {
        collection.Auth = Bearer("collection");
        inner.Auth = new AuthDef();

        Assert.Equal(AuthType.None, RequestParents.EffectiveAuth(collection, request).Type);
    }

    [Fact]
    public void EffectiveAuth_RequestWithItsOwnAuth_KeepsIt()
    {
        collection.Auth = Bearer("collection");
        request.Auth = Bearer("mine");

        Assert.Equal("mine", RequestParents.EffectiveAuth(collection, request).Token);
        Assert.Same(request, RequestParents.Resolve(collection, request));
    }

    [Fact]
    public void EffectiveAuth_RequestNotStored_IsNone() =>
        Assert.Equal(AuthType.None, RequestParents.EffectiveAuth(null, new RequestDef()).Type);

    [Fact]
    public void Resolve_Inherit_ReturnsACopyAndLeavesTheRequestAlone()
    {
        collection.Auth = Bearer("collection");

        var resolved = RequestParents.Resolve(collection, request);

        Assert.Equal("collection", resolved.Auth.Token);
        Assert.NotSame(collection.Auth, resolved.Auth);
        Assert.Equal(AuthType.Inherit, request.Auth.Type);
    }

    [Fact]
    public void Build_UnresolvedInherit_SendsNoAuth() =>
        Assert.Null(RequestBuilder.Build(new RequestDef { Url = "http://x.test" }, null).Headers.Authorization);

    [Fact]
    public async Task SendAsync_InheritedAuth_IsSent()
    {
        collection.Auth = Bearer("{{token}}");
        collection.Variables.Add(new Variable { Key = "token", Value = "abc" });

        var result = await Send();

        Assert.Null(result.Response.Error);
        Assert.Equal("Bearer abc", handler.Sent[0].Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task SendAsync_Scripts_RunCollectionThenFoldersThenRequest()
    {
        collection.PreRequestScript = "console.log('pre collection'); gm.collectionVariables.set('who', 'collection');";
        outer.PreRequestScript = "console.log('pre outer ' + gm.collectionVariables.get('who'));";
        inner.PreRequestScript = "console.log('pre inner');";
        request.PreRequestScript = "console.log('pre request');";
        collection.PostResponseScript = "gm.test('collection', function () {});";
        inner.PostResponseScript = "gm.test('inner', function () {});";
        request.PostResponseScript = "gm.test('request', function () {});";

        var result = await Send();

        Assert.Equal(["pre collection", "pre outer collection", "pre inner", "pre request"], result.PreRequest!.Console.Select(l => l.Text));
        Assert.Equal(["collection", "inner", "request"], result.PostResponse!.Tests.Select(t => t.Name));
    }

    [Fact]
    public async Task SendAsync_ParentScriptChangesTheRequest_OnlyTheCopySent()
    {
        collection.PreRequestScript = "gm.request.headers.add({ key: 'X-From', value: 'collection' });";

        await Send();

        Assert.Equal("collection", handler.Sent[0].Headers.GetValues("X-From").Single());
        Assert.Empty(request.Headers);
    }

    [Fact]
    public async Task SendAsync_FolderPreRequestScriptFails_NothingIsSentAndTheErrorNamesTheFolder()
    {
        outer.PreRequestScript = "throw new Error('boom');";
        request.PreRequestScript = "console.log('never');";

        var result = await Send();

        Assert.Empty(handler.Sent);
        Assert.StartsWith("Folder \"Outer\": ", result.PreRequest!.Error);
        Assert.Empty(result.PreRequest.Console);
    }

    [Fact]
    public async Task SendAsync_NoOwner_RunsOnlyTheRequestsScript()
    {
        collection.PreRequestScript = "console.log('collection');";
        request.PreRequestScript = "console.log('request');";

        var result = await ScriptedRequest.SendAsync(new RequestExecutor(new HttpClient(handler)), request, new(null, null, new List<Variable>()));

        Assert.Equal(["request"], result.PreRequest!.Console.Select(l => l.Text));
    }

    [Fact]
    public void ContentHash_FolderWithoutAuthOrScripts_IsWhatItWasBefore()
    {
        var folder = new Folder { Id = "0123456789abcdef0123456789abcdef", Name = "F" };

        // {"Id":...,"Name":"F","ParentId":null} hashed, as the build before ADR 0036 did: a shared folder must not look edited.
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            "{\"Id\":\"0123456789abcdef0123456789abcdef\",\"Name\":\"F\",\"ParentId\":null}"u8)), folder.ContentHash());
    }

    [Theory]
    [InlineData("auth")]
    [InlineData("pre")]
    [InlineData("post")]
    public void ContentHash_FolderAuthOrScriptChanges_IsSeenAndTravelsWithTheFolder(string what)
    {
        var folder = new Folder { Name = "F" };
        var before = folder.ContentHash();

        if (what == "auth") folder.Auth = Bearer("t");
        else if (what == "pre") folder.PreRequestScript = "1";
        else folder.PostResponseScript = "1";

        Assert.NotEqual(before, folder.ContentHash());
        var pulled = new Folder();
        pulled.CopyFrom(folder.Snapshot());
        Assert.Equal((folder.Auth?.Token, folder.PreRequestScript, folder.PostResponseScript), (pulled.Auth?.Token, pulled.PreRequestScript, pulled.PostResponseScript));
    }

    [Fact]
    public void DuplicateFolder_CopiesAuthAndScripts()
    {
        outer.Auth = Bearer("t");
        outer.PreRequestScript = "1";

        var copy = collection.DuplicateFolder(outer, "Copy");

        Assert.Equal(("t", "1"), (copy.Auth!.Token, copy.PreRequestScript));
        Assert.NotSame(outer.Auth, copy.Auth);
        Assert.NotEqual(outer.Id, copy.Id);
    }

    [Fact]
    public void Save_CollectionAndFolderAuth_SecretsAreEncryptedAndComeBack()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ghostman-parents-{Guid.NewGuid():N}.json");
        try
        {
            collection.Auth = Bearer("collection-secret");
            outer.Auth = new AuthDef { Type = AuthType.Basic, User = "u", Pass = "folder-secret" };
            collection.PostResponseScript = "gm.test('x', function () {});";
            var data = new AppData();
            data.Collections.Add(collection);

            new JsonAppDataStore(path, TestKeys.Fixed).Save(data);

            var text = File.ReadAllText(path);
            Assert.DoesNotContain("collection-secret", text);
            Assert.DoesNotContain("folder-secret", text);
            var loaded = new JsonAppDataStore(path, TestKeys.Fixed).Load().Collections[0];
            Assert.Equal("collection-secret", loaded.Auth!.Token);
            Assert.Equal("folder-secret", loaded.Folders[0].Auth!.Pass);
            Assert.Equal(collection.PostResponseScript, loaded.PostResponseScript);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Save_CollectionWithoutAuthOrScripts_WritesNoneOfTheNewProperties()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ghostman-parents-{Guid.NewGuid():N}.json");
        try
        {
            var data = new AppData();
            data.Collections.Add(collection);

            new JsonAppDataStore(path, TestKeys.Fixed).Save(data);

            var saved = JsonNode.Parse(File.ReadAllText(path))!["Collections"]![0]!.AsObject();
            Assert.False(saved.ContainsKey("Auth") || saved.ContainsKey("PreRequestScript") || saved.ContainsKey("PostResponseScript"));
            Assert.False(saved["Folders"]![0]!.AsObject().ContainsKey("Auth"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Export_ThenImport_KeepsAuthOnEachLevel()
    {
        collection.Auth = Bearer("c");
        outer.Auth = new AuthDef { Type = AuthType.Basic, User = "u", Pass = "p" };
        var none = new RequestDef { Name = "none", Url = "http://x.test", Auth = new AuthDef() };
        collection.Requests.Add(none);

        var back = PostmanImporter.Import(PostmanExporter.Export(collection)).Collection;

        Assert.Equal((AuthType.Bearer, "c"), (back.Auth!.Type, back.Auth.Token));
        Assert.Equal((AuthType.Basic, "u"), (back.Folders[0].Auth!.Type, back.Folders[0].Auth!.User));
        Assert.Null(back.Folders[1].Auth);
        Assert.Equal(AuthType.Inherit, back.Requests.Single(r => r.Name == "get").Auth.Type);
        Assert.Equal(AuthType.None, back.Requests.Single(r => r.Name == "none").Auth.Type);
    }
}
