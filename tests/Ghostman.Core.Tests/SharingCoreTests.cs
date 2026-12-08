using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Server;

namespace Ghostman.Tests;

public class SharingCoreTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-sharing-{Guid.NewGuid():N}");

    public SharingCoreTests() => Directory.CreateDirectory(dir);
    public void Dispose() => Directory.Delete(dir, true);

    string Write(string json)
    {
        var path = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Config_loads_a_complete_file_case_insensitively()
    {
        var c = SharingConfig.Load(Write("""{"server":"https://s.example/api","issuer":"https://login.example/","clientId":"c","scope":"sync","audience":"https://api"}"""));
        Assert.Equal(new SharingConfig("https://s.example/api", "https://login.example/", "c", "sync", "https://api"), c);
        Assert.Equal("http://127.0.0.1:{0}/callback", c!.Redirect);
    }

    [Fact]
    public void Config_written_for_Entra_only_sign_in_still_loads_as_the_Entra_issuer()
    {
        var c = SharingConfig.Load(Write("""{"server":"https://s.example/api","tenantId":"t","clientId":"c","scope":"api://x/access"}"""));
        Assert.Equal(new SharingConfig("https://s.example/api", "https://login.microsoftonline.com/t/v2.0", "c", "api://x/access", null, "http://localhost:{0}"), c);
    }

    [Theory]
    [InlineData("http://login.example/")] // tokens would travel in clear
    [InlineData("not a url")]
    [InlineData("")]
    public void Config_is_null_when_the_issuer_is_missing_or_not_https(string issuer) =>
        Assert.Null(SharingConfig.Load(Write($$"""{"server":"https://s","issuer":"{{issuer}}","clientId":"c","scope":"s"}""")));

    [Theory]
    [InlineData("""{"server":"https://s","tenantId":"t","clientId":"c"}""")]            // scope missing
    [InlineData("""{"server":"not a url","tenantId":"t","clientId":"c","scope":"s"}""")] // bad server
    [InlineData("{ nope")]
    public void Config_is_null_when_incomplete_or_unreadable(string json) =>
        Assert.Null(SharingConfig.Load(Write(json)));

    [Fact]
    public void Config_is_null_when_the_file_is_missing() =>
        Assert.Null(SharingConfig.Load(Path.Combine(dir, "missing.json")));

    [Fact]
    public void Hosted_config_targets_the_hosted_service_over_https()
    {
        var h = SharingConfig.Hosted;
        Assert.Equal("https://ghostman-api.azurewebsites.net", h.Server);
        Assert.Equal("https://dev-odfsvxv3n6n4zi14.us.auth0.com/", h.Issuer);
        Assert.Equal("Ke3K9LeNVCzIUGqELuMrA5wTnO2GhYUG", h.ClientId);
        Assert.Equal("profile email", h.Scope);
        Assert.Equal("https://api.ghostman.dev", h.Audience);
        Assert.True(SharingConfig.IsSafe(new Uri(h.Server)));
        Assert.True(SharingConfig.IsSafe(new Uri(h.Issuer)));
    }

    [Fact]
    public void LoadOrDefault_falls_back_to_hosted_when_file_is_missing_or_invalid()
    {
        Assert.Equal(SharingConfig.Hosted, SharingConfig.LoadOrDefault(Path.Combine(dir, "missing.json")));
        Assert.Equal(SharingConfig.Hosted, SharingConfig.LoadOrDefault(Write("{ nope")));
    }

    [Fact]
    public void LoadOrDefault_uses_valid_file_as_an_override()
    {
        var path = Write("""{"server":"https://self.example/","issuer":"https://auth.self.example/","clientId":"custom","scope":"sync"}""");
        var loaded = SharingConfig.LoadOrDefault(path);
        Assert.Equal("https://self.example/", loaded.Server);
        Assert.Equal("custom", loaded.ClientId);
    }

    [Fact]
    public void Unshare_keeps_the_requests_but_forgets_every_server_link()
    {
        var c = new Collection { SharedId = "s", SyncRevision = 9 };
        c.Requests.Add(new RequestDef { Revision = 5, SyncedHash = "h" });
        c.PendingDeletes.Add(new("x", 1));

        c.Unshare();

        Assert.False(c.IsShared);
        Assert.Equal(0, c.SyncRevision);
        Assert.Empty(c.PendingDeletes);
        Assert.Equal((0L, ""), (c.Requests[0].Revision, c.Requests[0].SyncedHash));
    }

    [Fact]
    public void CopyFrom_takes_content_in_place_and_leaves_identity_alone()
    {
        var target = new RequestDef { Name = "old", Revision = 3 };
        var raised = new List<string?>();
        target.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        target.CopyFrom(new RequestDef { Name = "new", Method = "POST", Url = "http://x", Id = "other" });

        Assert.Equal(("new", "POST", "http://x", 3L), (target.Name, target.Method, target.Url, target.Revision));
        Assert.NotEqual("other", target.Id);
        Assert.Contains(string.Empty, raised);
    }

    [Fact]
    public void ResetIdentity_makes_a_request_that_was_never_synced()
    {
        var r = new RequestDef { Revision = 4, SyncedHash = "h" };
        var id = r.Id;

        r.ResetIdentity();

        Assert.NotEqual(id, r.Id);
        Assert.Equal((0L, ""), (r.Revision, r.SyncedHash));
    }

    [Fact]
    public void Collection_notifies_when_it_becomes_shared()
    {
        var c = new Collection();
        var raised = new List<string?>();
        c.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        c.SharedId = "s";

        Assert.Contains(nameof(Collection.IsShared), raised);
    }

    [Fact]
    public async Task A_member_can_remove_themselves_but_not_someone_else()
    {
        var alice = new User(TestAuth.Issuer, "oa", "alice@x.com");
        var bob = new User(TestAuth.Issuer, "ob", "bob@x.com");
        var eve = new User(TestAuth.Issuer, "oe", "eve@x.com");
        var s = new SharedStore();
        var id = await s.Create(alice, "API");
        await s.Invite(alice, id, bob.Email);
        await s.Invite(alice, id, eve.Email);
        await s.Accept(bob, id);
        await s.Accept(eve, id);

        await Assert.ThrowsAsync<AccessDeniedException>(() => s.RemoveMember(bob, id, eve.Email));
        await s.RemoveMember(bob, id, bob.Email);

        Assert.Empty(await s.List(bob));
        Assert.Single(await s.List(eve));
    }
}
