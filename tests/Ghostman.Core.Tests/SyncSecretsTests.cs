using System.Text.Json;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

/// <summary>#228, ADR 0082: sync never sends auth secrets or saved responses, and a pull keeps the local ones.</summary>
public class SyncSecretsTests
{
    const string Marker = "S3CRET-";

    // Every secret field of Secrets.AuthFields set, so whichever the type reads, none may leave.
    static AuthDef SecretAuth(AuthType type)
    {
        var auth = new AuthDef { Type = type, User = "alice", KeyName = "X-Key" };
        foreach (var name in Secrets.AuthFields) typeof(AuthDef).GetProperty(name)!.SetValue(auth, Marker + name);
        return auth;
    }

    static SavedResponse Response() => new() { Name = "ok", Status = 200, Body = "{\"token\":\"" + Marker + "body\"}" };

    static RequestDef Req(AuthType type = AuthType.Bearer)
    {
        var r = new RequestDef { Name = "Login", Url = "https://api.test/login", Auth = SecretAuth(type) };
        r.SavedResponses.Add(Response());
        return r;
    }

    static Collection Shared(params RequestDef[] rs)
    {
        var c = new Collection { Name = "shared", SharedId = "col1" };
        foreach (var r in rs) c.Requests.Add(r);
        return c;
    }

    static string Wire(IEnumerable<ItemChange> changes) => JsonSerializer.Serialize(changes);

    public static TheoryData<AuthType> AllAuthTypes()
    {
        var data = new TheoryData<AuthType>();
        foreach (var t in Enum.GetValues<AuthType>()) data.Add(t);
        return data;
    }

    [Fact]
    public void AuthFields_AllNameStringPropertiesOfAuthDef()
    {
        foreach (var name in Secrets.AuthFields)
            Assert.Equal(typeof(string), typeof(AuthDef).GetProperty(name)?.PropertyType);
    }

    [Theory]
    [MemberData(nameof(AllAuthTypes))]
    public async Task CollectionSync_RequestWithAnyAuthType_SendsNoSecretOrSavedResponse(AuthType type)
    {
        var server = new FakeWorkspaceServer();
        var c = Shared(Req(type));

        await CollectionSync.SyncAsync(c, server);

        var sent = Assert.Single(server.LastPushedChanges);
        Assert.DoesNotContain(Marker, Wire(server.LastPushedChanges));
        Assert.Empty(sent.Request!.SavedResponses);
        Assert.Equal(type, sent.Request.Auth.Type);
        Assert.Equal("alice", sent.Request.Auth.User); // non-secret fields still travel
        Assert.Equal(Marker + "Token", c.Requests[0].Auth.Token); // the local copy is untouched
        Assert.Single(c.Requests[0].SavedResponses);
    }

    [Fact]
    public async Task CollectionSync_FolderAuth_SendsNoSecret()
    {
        var server = new FakeWorkspaceServer();
        var c = Shared();
        c.Folders.Add(new Folder { Name = "Auth", Auth = SecretAuth(AuthType.OAuth2) });

        await CollectionSync.SyncAsync(c, server);

        var sent = Assert.Single(server.LastPushedChanges);
        Assert.DoesNotContain(Marker, Wire(server.LastPushedChanges));
        Assert.Equal(AuthType.OAuth2, sent.Folder!.Auth!.Type);
        Assert.Equal(Marker + "OAuth2ClientSecret", c.Folders[0].Auth!.OAuth2ClientSecret);
    }

    [Fact]
    public async Task CollectionSync_PullOfATeammatesEdit_KeepsLocalSecretsAndSavedResponses()
    {
        var server = new FakeWorkspaceServer();
        var mine = Shared(Req());
        mine.Folders.Add(new Folder { Name = "F", Auth = SecretAuth(AuthType.Basic) });
        await CollectionSync.SyncAsync(mine, server);

        var theirs = Shared();
        await CollectionSync.SyncAsync(theirs, server);
        Assert.Equal("", theirs.Requests[0].Auth.Token); // the teammate never got it
        theirs.Requests[0].Url = "https://api.test/v2/login";
        theirs.Folders[0].Name = "F2";
        await CollectionSync.SyncAsync(theirs, server);

        await CollectionSync.SyncAsync(mine, server);

        var r = mine.Requests[0];
        Assert.Equal("https://api.test/v2/login", r.Url);
        Assert.Equal(Marker + "Token", r.Auth.Token);
        Assert.Equal(Marker + "OAuth2RefreshToken", r.Auth.OAuth2RefreshToken);
        Assert.Single(r.SavedResponses);
        Assert.Equal("F2", mine.Folders[0].Name);
        Assert.Equal(Marker + "Pass", mine.Folders[0].Auth!.Pass);
        Assert.Equal(0, CollectionSync.Unsynced(mine));
    }

    [Fact]
    public async Task CollectionSync_EditingOnlyASecretOrSavedResponse_IsNotAChangeToSync()
    {
        var server = new FakeWorkspaceServer();
        var c = Shared(Req());
        await CollectionSync.SyncAsync(c, server);

        c.Requests[0].Auth.Token = "another-token";
        c.Requests[0].SavedResponses.Add(Response());

        Assert.Equal(0, CollectionSync.Unsynced(c));
    }

    [Fact]
    public void ContentHash_RequestWithoutSecretsOrResponses_IsUnchangedByTheFix()
    {
        // Same as before #228: a request with nothing secret hashes the same, so shared requests do not all look edited.
        var plain = new RequestDef { Name = "a", Url = "http://x" };
        var withSecret = plain.Clone();
        withSecret.Auth.Token = "t";
        withSecret.SavedResponses.Add(Response());

        Assert.Equal(plain.ContentHash(), withSecret.ContentHash());
        Assert.Equal(plain.ContentHash(), SyncSecrets.ForUpload(withSecret).ContentHash());
    }

    [Theory]
    [MemberData(nameof(AllAuthTypes))]
    public async Task WorkspaceSync_RequestAndFolderWithAnyAuthType_SendNoSecretOrSavedResponse(AuthType type)
    {
        var server = new FakeWorkspaceServer();
        var data = new AppData();
        var col = new Collection { Name = "Mine" };
        col.Folders.Add(new Folder { Name = "F", Auth = SecretAuth(type) });
        col.Requests.Add(Req(type));
        data.Collections.Add(col);

        await WorkspaceSync.SyncAsync(data, server);

        Assert.Equal(3, server.LastPushedChanges.Count);
        Assert.DoesNotContain(Marker, Wire(server.LastPushedChanges));
    }

    [Fact]
    public async Task WorkspaceSync_PullOnAnotherDeviceEdit_KeepsLocalSecretsAndSavedResponses()
    {
        var server = new FakeWorkspaceServer();
        var a = new AppData();
        var col = new Collection { Name = "Mine" };
        col.Folders.Add(new Folder { Name = "F", Auth = SecretAuth(AuthType.Hawk) });
        col.Requests.Add(Req(AuthType.Aws));
        a.Collections.Add(col);
        await WorkspaceSync.SyncAsync(a, server);

        var b = new AppData();
        await WorkspaceSync.SyncAsync(b, server);
        Assert.Equal("", b.Collections[0].Requests[0].Auth.AwsSecretKey);
        b.Collections[0].Requests[0].Name = "Login 2";
        b.Collections[0].Folders[0].Name = "F2";
        await WorkspaceSync.SyncAsync(b, server);

        await WorkspaceSync.SyncAsync(a, server);

        var r = a.Collections[0].Requests[0];
        Assert.Equal("Login 2", r.Name);
        Assert.Equal(Marker + "AwsSecretKey", r.Auth.AwsSecretKey);
        Assert.Single(r.SavedResponses);
        Assert.Equal("F2", a.Collections[0].Folders[0].Name);
        Assert.Equal(Marker + "HawkKey", a.Collections[0].Folders[0].Auth!.HawkKey);
    }

    [Fact]
    public async Task CollectionSync_CollectionAuthAndScripts_SyncWithoutSecretsAndKeepLocal()
    {
        var server = new FakeWorkspaceServer();
        var mine = Shared();
        mine.Auth = SecretAuth(AuthType.OAuth2);
        mine.PreRequestScript = "console.log('pre');";
        mine.PostResponseScript = "console.log('post');";

        await CollectionSync.SyncAsync(mine, server);

        var sent = Assert.Single(server.LastPushedChanges);
        Assert.DoesNotContain(Marker, Wire(server.LastPushedChanges));
        Assert.Equal(AuthType.OAuth2, sent.Collection!.Auth!.Type);
        Assert.Equal("console.log('pre');", sent.Collection.PreRequestScript);
        Assert.Equal("console.log('post');", sent.Collection.PostResponseScript);
        Assert.Equal(Marker + "OAuth2ClientSecret", mine.Auth.OAuth2ClientSecret);

        // Editing only a secret on the collection auth is not a sync change.
        mine.Auth.OAuth2ClientSecret = "another-secret";
        Assert.Equal(0, CollectionSync.Unsynced(mine));

        // Teammate pulls, never sees the secret, edits scripts, and pushes.
        var theirs = Shared();
        await CollectionSync.SyncAsync(theirs, server);
        Assert.Equal("", theirs.Auth!.OAuth2ClientSecret);
        Assert.Equal("console.log('pre');", theirs.PreRequestScript);
        theirs.PreRequestScript = "console.log('pre-v2');";
        await CollectionSync.SyncAsync(theirs, server);

        // Pulling teammate's edit updates the script while keeping our local secret.
        await CollectionSync.SyncAsync(mine, server);
        Assert.Equal("console.log('pre-v2');", mine.PreRequestScript);
        Assert.Equal("console.log('post');", mine.PostResponseScript);
        Assert.Equal("another-secret", mine.Auth.OAuth2ClientSecret);
        Assert.Equal(0, CollectionSync.Unsynced(mine));
    }

    [Fact]
    public async Task WorkspaceSync_CollectionAuthAndScripts_SyncWithoutSecretsAndKeepLocal()
    {
        var server = new FakeWorkspaceServer();
        var a = new AppData();
        var col = new Collection
        {
            Name = "Mine",
            Auth = SecretAuth(AuthType.Basic),
            PreRequestScript = "pre()",
            PostResponseScript = "post()",
            Documentation = "# Mine",
        };
        a.Collections.Add(col);
        await WorkspaceSync.SyncAsync(a, server);

        Assert.DoesNotContain(Marker, Wire(server.LastPushedChanges));
        var pushed = Assert.Single(server.LastPushedChanges).Collection!;
        Assert.Equal(AuthType.Basic, pushed.Auth!.Type);
        Assert.Equal("alice", pushed.Auth.User);
        Assert.Equal("pre()", pushed.PreRequestScript);
        Assert.Equal("post()", pushed.PostResponseScript);
        Assert.Equal(col.ContentHash(), pushed.ContentHash());

        var b = new AppData();
        await WorkspaceSync.SyncAsync(b, server);
        Assert.Equal("", b.Collections[0].Auth!.Pass);
        Assert.Equal("pre()", b.Collections[0].PreRequestScript);
        b.Collections[0].PostResponseScript = "post2()";
        await WorkspaceSync.SyncAsync(b, server);

        await WorkspaceSync.SyncAsync(a, server);
        Assert.Equal("post2()", a.Collections[0].PostResponseScript);
        Assert.Equal(Marker + "Pass", a.Collections[0].Auth!.Pass);
        Assert.Equal("# Mine", a.Collections[0].Documentation);
    }

    [Fact]
    public void ContentHash_CollectionWithoutAuthOrScripts_MatchesSnapshotHash()
    {
        var plain = new Collection { Name = "Plain" };
        Assert.Equal(plain.ContentHash(), plain.Snapshot().ContentHash());

        var withDoc = new Collection { Name = "Docs", Documentation = "# Overview" };
        Assert.Equal(withDoc.ContentHash(), withDoc.Snapshot().ContentHash());

        var withAuth = new Collection { Name = "Auth", Auth = SecretAuth(AuthType.Bearer), PreRequestScript = "x()" };
        Assert.Equal(withAuth.ContentHash(), SyncSecrets.ForUpload(withAuth).ContentHash());
        Assert.Equal(withAuth.ContentHash(), withAuth.Snapshot().ContentHash());
    }
}
