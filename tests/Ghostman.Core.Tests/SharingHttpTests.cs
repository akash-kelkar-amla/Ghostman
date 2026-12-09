using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ghostman.Tests;

/// <summary>Real Kestrel on a random local port, real HttpSharingClient, in-memory store, stub sign-in.</summary>
public class SharingHttpTests : IAsyncLifetime
{
    WebApplication app = null!;
    string url = "";

    public async Task InitializeAsync()
    {
        app = ServerApp.Build(new[] { "--urls=http://127.0.0.1:0" }, new SharedStore(), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null));
        await app.StartAsync();
        url = app.Urls.First();
    }

    public async Task DisposeAsync() => await app.DisposeAsync();

    HttpSharingClient As(string oid, string email, string? token = null) =>
        new(new HttpClient { BaseAddress = new Uri(url) }, () => Task.FromResult(token ?? $"{oid}|{email}"));

    [Fact]
    public async Task A_refused_token_is_reported_and_the_call_made_once_more()
    {
        var token = ""; // refused by the server
        var reports = 0;
        var client = new HttpSharingClient(new HttpClient { BaseAddress = new Uri(url) }, () => Task.FromResult(token), () => { reports++; token = "a|alice@x.com"; });

        Assert.Empty(await client.ListAsync());
        Assert.Equal(1, reports);
    }

    [Fact]
    public async Task A_token_refused_twice_is_a_401_and_not_a_loop()
    {
        var reports = 0;
        var client = new HttpSharingClient(new HttpClient { BaseAddress = new Uri(url) }, () => Task.FromResult(""), () => reports++);

        var e = await Assert.ThrowsAsync<SharingException>(client.ListAsync);

        Assert.Equal(HttpStatusCode.Unauthorized, e.Status);
        Assert.Equal(1, reports);
    }

    [Fact]
    public async Task Two_users_collaborate_over_http()
    {
        var alice = As("a", "alice@x.com");
        var bob = As("b", "bob@x.com");

        var mine = new Collection { Name = "API", SharedId = await alice.CreateAsync("API") };
        mine.Requests.Add(new RequestDef { Name = "login", Url = "http://x/login" });
        await CollectionSync.SyncAsync(mine, alice);
        await alice.InviteAsync(mine.SharedId, "BOB@x.com");
        Assert.Empty(await bob.ListAsync()); // nothing before accepting
        var invite = Assert.Single(await bob.InvitationsAsync());
        Assert.Equal(("API", "alice@x.com"), (invite.Name, invite.InvitedBy));
        await bob.AcceptAsync(invite.Id);

        var info = Assert.Single(await bob.ListAsync());
        var theirs = new Collection { Name = info.Name, SharedId = info.Id };
        await CollectionSync.SyncAsync(theirs, bob);
        Assert.Equal("http://x/login", Assert.Single(theirs.Requests).Url);

        theirs.Requests[0].Url = "http://x/signin";
        await CollectionSync.SyncAsync(theirs, bob);
        await CollectionSync.SyncAsync(mine, alice);

        Assert.Equal("http://x/signin", Assert.Single(mine.Requests).Url);
        Assert.Equal("bob@x.com", mine.Requests[0].ChangedBy); // alice sees who changed it
        Assert.Null(theirs.Requests[0].ChangedBy);             // her own copy of bob's push is not flagged for bob
        Assert.Equal(new[] { "alice@x.com", "bob@x.com" }, (await bob.MembersAsync(mine.SharedId)).Select(m => m.Email).OrderBy(x => x));
    }

    [Fact]
    public async Task A_declined_invite_is_gone_and_answering_someone_elses_invite_is_404()
    {
        var alice = As("a", "alice@x.com");
        var bob = As("b", "bob@x.com");
        var eve = As("e", "eve@x.com");
        var id = await alice.CreateAsync("API");
        await alice.InviteAsync(id, "bob@x.com");

        var stolen = await Assert.ThrowsAsync<SharingException>(() => eve.AcceptAsync(id));
        await bob.DeclineAsync(id);

        Assert.Equal(HttpStatusCode.NotFound, stolen.Status);
        Assert.Empty(await bob.InvitationsAsync());
        Assert.Empty(await bob.ListAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await Assert.ThrowsAsync<SharingException>(() => bob.AcceptAsync(id))).Status);
    }

    [Fact]
    public async Task Conflict_comes_back_over_http()
    {
        var alice = As("a", "alice@x.com");
        var bob = As("b", "bob@x.com");
        var mine = new Collection { SharedId = await alice.CreateAsync("API") };
        mine.Requests.Add(new RequestDef { Url = "http://x/1" });
        await CollectionSync.SyncAsync(mine, alice);
        await alice.InviteAsync(mine.SharedId, "bob@x.com");
        await bob.AcceptAsync(mine.SharedId);
        var theirs = new Collection { SharedId = mine.SharedId };
        await CollectionSync.SyncAsync(theirs, bob);

        theirs.Requests[0].Url = "http://x/bob";
        await CollectionSync.SyncAsync(theirs, bob);
        mine.Requests[0].Url = "http://x/alice";
        var conflicts = await CollectionSync.SyncAsync(mine, alice);

        Assert.Equal("http://x/bob", Assert.Single(conflicts).Remote.Request!.Url);
    }

    [Fact]
    public async Task Outsider_gets_404_and_a_missing_token_gets_401()
    {
        var alice = As("a", "alice@x.com");
        var id = await alice.CreateAsync("API");

        var e404 = await Assert.ThrowsAsync<SharingException>(() => As("e", "eve@x.com").PullAsync(id, 0));
        var e401 = await Assert.ThrowsAsync<SharingException>(() => As("x", "x", token: "").ListAsync());

        Assert.Equal(HttpStatusCode.NotFound, e404.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, e401.Status);
    }


    [Theory]
    [InlineData("oid-x", "")]   // no email / username claim
    [InlineData("", "x@x.com")] // no object id
    public async Task A_token_without_object_id_or_email_is_refused(string oid, string email)
    {
        var anon = As("unused", "unused", token: $"{oid}|{email}");

        var e = await Assert.ThrowsAsync<SharingException>(() => anon.CreateAsync("secrets"));

        Assert.Equal(HttpStatusCode.Forbidden, e.Status);
    }

    [Fact]
    public async Task When_a_scope_is_required_tokens_without_it_are_refused()
    {
        await using var scoped = ServerApp.Build(new[] { "--urls=http://127.0.0.1:0" }, new SharedStore(), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null), requiredScope: "access_as_user");
        await scoped.StartAsync();
        HttpSharingClient With(string token) => new(new HttpClient { BaseAddress = new Uri(scoped.Urls.First()) }, () => Task.FromResult(token));

        var e = await Assert.ThrowsAsync<SharingException>(() => With("o|a@x.com").ListAsync());
        var other = await Assert.ThrowsAsync<SharingException>(() => With("o|a@x.com|read_only").ListAsync());

        Assert.Equal(HttpStatusCode.Forbidden, e.Status);
        Assert.Equal(HttpStatusCode.Forbidden, other.Status);
        Assert.Empty(await With("o|a@x.com|read_only access_as_user").ListAsync());
    }
    [Fact]
    public async Task A_push_over_the_size_cap_is_413_with_a_readable_message()
    {
        await using var capped = ServerApp.Build(new[] { "--urls=http://127.0.0.1:0" },
            new SharedStore(limits: new(MaxRequestBytes: 1_000, MaxCollectionBytes: 100_000, MaxStoreBytes: 1_000_000)), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null));
        await capped.StartAsync();
        var alice = new HttpSharingClient(new HttpClient { BaseAddress = new Uri(capped.Urls.First()) }, () => Task.FromResult("a|alice@x.com"));
        var id = await alice.CreateAsync("API");
        var big = new RequestDef { Id = "big", Name = "Upload", Url = "http://x/" + new string('a', 2_000) };

        var e = await Assert.ThrowsAsync<SharingException>(() => alice.PushAsync(id, new[] { new ItemChange("big", 0, big) }, "k1"));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, e.Status);
        Assert.Contains("\"Upload\"", e.Message);
    }

    [Fact]
    public async Task A_large_body_is_413_except_on_a_push_which_takes_up_to_a_collection()
    {
        using var http = new HttpClient { BaseAddress = new Uri(url) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");

        var create = await http.PostAsJsonAsync("/v1/collections", new { name = new string('n', 100_000) });

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, create.StatusCode);
        var alice = As("a", "alice@x.com");
        var id = await alice.CreateAsync("API");
        var big = new RequestDef { Id = "big", Name = "Upload", Url = "http://x/" + new string('a', 100_000) };
        Assert.Single((await alice.PushAsync(id, new[] { new ItemChange("big", 0, big) }, "k1")).Accepted);
    }

    [Fact]
    public async Task Non_owner_invite_is_403_and_bad_input_is_400()
    {
        var alice = As("a", "alice@x.com");
        var bob = As("b", "bob@x.com");
        var id = await alice.CreateAsync("API");
        await alice.InviteAsync(id, "bob@x.com");
        await bob.AcceptAsync(id);

        var forbidden = await Assert.ThrowsAsync<SharingException>(() => bob.InviteAsync(id, "eve@x.com"));
        var bad = await Assert.ThrowsAsync<SharingException>(() => alice.InviteAsync(id, "nope"));

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.Status);
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
    }

    [Fact]
    public async Task Route_v1_and_unversioned_are_equivalent()
    {
        var http = new HttpClient { BaseAddress = new Uri(url) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");

        var createRes = await http.PostAsJsonAsync("v1/collections", new { name = "VersionTest" });
        Assert.Equal(HttpStatusCode.OK, createRes.StatusCode);

        var listV1 = await http.GetStringAsync("v1/collections");
        var listLegacy = await http.GetStringAsync("collections");
        Assert.Equal(listV1, listLegacy);

        var invV1 = await http.GetStringAsync("v1/invitations");
        var invLegacy = await http.GetStringAsync("invitations");
        Assert.Equal(invV1, invLegacy);
    }

    [Fact]
    public async Task Receipt_endpoint_returns_receipt_or_404()
    {
        var alice = As("a", "alice@x.com");
        var eve = As("e", "eve@x.com");
        var id = await alice.CreateAsync("ReceiptTest");

        var pushRes = await alice.PushAsync(id, new[] { new ItemChange("r1", 0, new RequestDef { Id = "r1", Name = "r1" }) }, "k-receipt");
        Assert.Equal(1, pushRes.Revision);

        // Member gets receipt via client (which calls /v1)
        var receipt = await alice.ReceiptAsync(id, "k-receipt");
        Assert.NotNull(receipt);
        Assert.Equal(1, receipt.Revision);

        // Member gets receipt via unversioned route
        var http = new HttpClient { BaseAddress = new Uri(url) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");
        var legacyRes = await http.GetAsync($"collections/{id}/receipts/k-receipt");
        Assert.Equal(HttpStatusCode.OK, legacyRes.StatusCode);

        // Unknown key gives 404 No such push
        var missingRes = await http.GetAsync($"v1/collections/{id}/receipts/non-existent");
        Assert.Equal(HttpStatusCode.NotFound, missingRes.StatusCode);
        Assert.Equal("No such push.", await missingRes.Content.ReadAsStringAsync());

        // Outsider gives 404 No such collection
        var outsider = new HttpClient { BaseAddress = new Uri(url) };
        outsider.DefaultRequestHeaders.Authorization = new("Bearer", "e|eve@x.com");
        var outsiderRes = await outsider.GetAsync($"v1/collections/{id}/receipts/k-receipt");
        Assert.Equal(HttpStatusCode.NotFound, outsiderRes.StatusCode);
        Assert.Equal("No such collection.", await outsiderRes.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Rate_limiting_429_is_exposed_with_RetryAfter_and_IsRateLimited()
    {
        var handler = new StubHandler(_ =>
        {
            var res = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { ReasonPhrase = "Too Many Requests" };
            res.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            res.Content = new StringContent("Too many requests.");
            return res;
        });
        var client = new HttpSharingClient(new HttpClient(handler) { BaseAddress = new Uri("https://localhost") }, () => Task.FromResult("token"));

        var ex = await Assert.ThrowsAsync<SharingException>(client.ListAsync);
        Assert.True(ex.IsRateLimited);
        Assert.Equal(HttpStatusCode.TooManyRequests, ex.Status);
        Assert.Equal(TimeSpan.FromSeconds(30), ex.RetryAfter);
        Assert.Equal("Too many requests.", ex.Message);
    }

    [Fact]
    public async Task Health_endpoint_returns_200_ok()
    {
        var http = new HttpClient { BaseAddress = new Uri(url) };
        var res = await http.GetAsync("health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("healthy", body);
    }

    [Fact]
    public async Task Server_rate_limiting_returns_429_with_retry_after()
    {
        await using var limited = ServerApp.Build(
            new[] { "--urls=http://127.0.0.1:0", "--RateLimit:PermitLimit=2", "--RateLimit:WindowSeconds=60" },
            new SharedStore(),
            TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null));
        await limited.StartAsync();

        var http = new HttpClient { BaseAddress = new Uri(limited.Urls.First()) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");

        var res1 = await http.GetAsync("v1/collections");
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);

        var res2 = await http.GetAsync("v1/collections");
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);

        var res3 = await http.GetAsync("v1/collections");
        Assert.Equal(HttpStatusCode.TooManyRequests, res3.StatusCode);
        Assert.NotNull(res3.Headers.RetryAfter);
    }

    [Fact]
    public async Task Server_rate_limiting_partitions_by_oid_user_not_shared_ip()
    {
        await using var limited = ServerApp.Build(
            new[] { "--urls=http://127.0.0.1:0", "--RateLimit:PermitLimit=2", "--RateLimit:WindowSeconds=60" },
            new SharedStore(),
            TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null));
        await limited.StartAsync();

        var httpA = new HttpClient { BaseAddress = new Uri(limited.Urls.First()) };
        httpA.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");

        var httpB = new HttpClient { BaseAddress = new Uri(limited.Urls.First()) };
        httpB.DefaultRequestHeaders.Authorization = new("Bearer", "b|bob@x.com");

        Assert.Equal(HttpStatusCode.OK, (await httpA.GetAsync("v1/collections")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await httpA.GetAsync("v1/collections")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await httpA.GetAsync("v1/collections")).StatusCode);

        // A different user with SubjectClaim="oid" from the same IP has an independent bucket.
        Assert.Equal(HttpStatusCode.OK, (await httpB.GetAsync("v1/collections")).StatusCode);
    }

    [Fact]
    public async Task Server_uses_forwarded_headers_for_rate_limit_fallback_ip()
    {
        await using var limited = ServerApp.Build(
            new[] { "--urls=http://127.0.0.1:0", "--RateLimit:PermitLimit=2", "--RateLimit:WindowSeconds=60" },
            new SharedStore(),
            TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null));
        await limited.StartAsync();

        var baseUrl = new Uri(limited.Urls.First());
        HttpRequestMessage MakeRequest(string forwardedFor)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, "v1/collections");
            // Empty oid in TestAuth falls back to RemoteIpAddress in rate limiter, then 403 in Caller.
            req.Headers.Authorization = new("Bearer", "|alice@x.com");
            req.Headers.Add("X-Forwarded-For", forwardedFor);
            req.Headers.Add("X-Forwarded-Proto", "https");
            return req;
        }

        using var http = new HttpClient { BaseAddress = baseUrl };
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(MakeRequest("203.0.113.10"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(MakeRequest("203.0.113.10"))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.SendAsync(MakeRequest("203.0.113.10"))).StatusCode);

        // Different X-Forwarded-For IP gets its own bucket instead of sharing the proxy IP.
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(MakeRequest("203.0.113.11"))).StatusCode);
    }

    [Fact]
    public async Task Kill_switch_active_returns_503_on_sync_routes_with_headers_and_message()
    {
        var sync = new SyncState { KillSwitch = true };
        await using var server = ServerApp.Build(
            new[] { "--urls=http://127.0.0.1:0" },
            new SharedStore(),
            TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            syncState: sync);
        await server.StartAsync();

        var http = new HttpClient { BaseAddress = new Uri(server.Urls.First()) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");

        var res = await http.GetAsync("v1/collections");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Equal("true", res.Headers.GetValues("X-Ghostman-KillSwitch").First());
        var body = await res.Content.ReadAsStringAsync();
        Assert.Equal("Sync is temporarily disabled for maintenance.", body);

        // Status and health endpoints still return 200
        var statusRes = await http.GetAsync("v1/status");
        Assert.Equal(HttpStatusCode.OK, statusRes.StatusCode);
        var statusBody = await statusRes.Content.ReadAsStringAsync();
        Assert.Contains("\"maintenance\":true", statusBody);
        Assert.Contains("\"killSwitch\":true", statusBody);

        var healthRes = await http.GetAsync("health");
        Assert.Equal(HttpStatusCode.OK, healthRes.StatusCode);
    }

    [Fact]
    public async Task Status_endpoint_returns_ok_when_kill_switch_is_false()
    {
        var http = new HttpClient { BaseAddress = new Uri(url) };
        var res = await http.GetAsync("v1/status");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("\"status\":\"ok\"", body);
        Assert.Contains("\"maintenance\":false", body);
        Assert.Contains("\"killSwitch\":false", body);

        var resUnversioned = await http.GetAsync("status");
        Assert.Equal(HttpStatusCode.OK, resUnversioned.StatusCode);
    }

    [Fact]
    public async Task Min_client_version_enforces_426_when_version_outdated_or_missing()
    {
        var sync = new SyncState { MinClientVersion = "2.0.0" };
        await using var server = ServerApp.Build(
            new[] { "--urls=http://127.0.0.1:0" },
            new SharedStore(),
            TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            syncState: sync);
        await server.StartAsync();

        var http = new HttpClient { BaseAddress = new Uri(server.Urls.First()) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");

        // Request with missing client version header -> 426
        var resNoHeader = await http.GetAsync("v1/collections");
        Assert.Equal((HttpStatusCode)426, resNoHeader.StatusCode);
        Assert.Equal("2.0.0", resNoHeader.Headers.GetValues("X-Ghostman-Min-Version").First());
        Assert.Equal("true", resNoHeader.Headers.GetValues("X-Ghostman-Client-Outdated").First());
        var bodyNoHeader = await resNoHeader.Content.ReadAsStringAsync();
        Assert.Contains("App update required to sync. Minimum version is 2.0.0.", bodyNoHeader);

        // Request with outdated client version header -> 426
        using var reqOld = new HttpRequestMessage(HttpMethod.Get, "v1/collections");
        reqOld.Headers.Add("X-Ghostman-Client-Version", "1.9.0");
        var resOld = await http.SendAsync(reqOld);
        Assert.Equal((HttpStatusCode)426, resOld.StatusCode);

        // Request with equal or higher client version header -> 200
        using var reqOk = new HttpRequestMessage(HttpMethod.Get, "v1/collections");
        reqOk.Headers.Add("X-Ghostman-Client-Version", "2.0.0");
        var resOk = await http.SendAsync(reqOk);
        Assert.Equal(HttpStatusCode.OK, resOk.StatusCode);

        using var reqHigher = new HttpRequestMessage(HttpMethod.Get, "v1/collections");
        reqHigher.Headers.Add("X-Ghostman-Client-Version", "2.1.0");
        var resHigher = await http.SendAsync(reqHigher);
        Assert.Equal(HttpStatusCode.OK, resHigher.StatusCode);
    }

    [Fact]
    public async Task Account_export_endpoint_returns_200_with_collections()
    {
        var alice = As("a", "alice@x.com");
        var id = await alice.CreateAsync("ExportTestCol");
        await alice.PushAsync(id, [new ItemChange("r-1", 0, new RequestDef { Id = "r-1", Name = "GetUsers", Url = "http://x/users" })], "k-1");

        var http = new HttpClient { BaseAddress = new Uri(url) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");

        var res = await http.GetAsync("v1/account/export");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var export = await res.Content.ReadFromJsonAsync<AccountExport>();
        Assert.NotNull(export);
        Assert.Equal("alice@x.com", export.Email);
        var col = Assert.Single(export.Collections);
        Assert.Equal("ExportTestCol", col.Name);
        Assert.Single(col.Requests);
        Assert.Equal("GetUsers", col.Requests[0].Name);
    }

    [Fact]
    public async Task Account_delete_endpoint_returns_204_and_deletes_account()
    {
        var alice = As("a", "alice@x.com");
        var bob = As("b", "bob@x.com");

        var sharedId = await alice.CreateAsync("SharedTeamCol");
        await alice.InviteAsync(sharedId, "bob@x.com");
        await bob.AcceptAsync(sharedId);

        var soloId = await alice.CreateAsync("SoloCol");

        var http = new HttpClient { BaseAddress = new Uri(url) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");

        var delRes = await http.DeleteAsync("v1/account");
        Assert.Equal(HttpStatusCode.NoContent, delRes.StatusCode);

        // Alice has no collections
        Assert.Empty(await alice.ListAsync());

        // Bob now owns SharedTeamCol
        var bobList = await bob.ListAsync();
        var bobCol = Assert.Single(bobList);
        Assert.Equal("SharedTeamCol", bobCol.Name);
        Assert.Equal("owner", bobCol.Role);
    }

    [Fact]
    public async Task Account_endpoints_require_authorization()
    {
        var http = new HttpClient { BaseAddress = new Uri(url) };

        var exportRes = await http.GetAsync("v1/account/export");
        Assert.Equal(HttpStatusCode.Unauthorized, exportRes.StatusCode);

        var deleteRes = await http.DeleteAsync("v1/account");
        Assert.Equal(HttpStatusCode.Unauthorized, deleteRes.StatusCode);
    }

    [Fact]
    public async Task Pull_changes_sets_header_and_flag_when_full_resync_required()
    {
        var store = new SharedStore();
        await using var server = ServerApp.Build(
            new[] { "--urls=http://127.0.0.1:0" },
            store,
            TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null));
        await server.StartAsync();

        var aliceUser = new User(TestAuth.Issuer, "a", "alice@x.com");
        var id = await store.Create(aliceUser, "ResyncTest");
        await store.Push(aliceUser, id, [new ItemChange("r-1", 0, new RequestDef { Id = "r-1", Name = "R1" })]);
        await store.Push(aliceUser, id, [new ItemChange("r-1", 1, null)]); // delete -> tombstone at rev 2

        await store.CompactTombstones(TimeSpan.Zero);

        var http = new HttpClient { BaseAddress = new Uri(server.Urls.First()) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");

        // since = 1 is less than compacted revision (2)
        var res = await http.GetAsync($"v1/collections/{id}/changes?since=1");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("true", res.Headers.GetValues("X-Ghostman-Full-Resync").First());

        var cs = await res.Content.ReadFromJsonAsync<ChangeSet>();
        Assert.NotNull(cs);
        Assert.True(cs.FullResyncRequired);
    }

    [Fact]
    public async Task Workspace_personal_is_off_by_default_and_can_be_enabled_per_user()
    {
        var defaultHttp = new HttpClient { BaseAddress = new Uri(url) };
        defaultHttp.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");
        var offRes = await defaultHttp.GetAsync("v1/workspace/personal");
        Assert.Equal(HttpStatusCode.OK, offRes.StatusCode);
        var offScope = await offRes.Content.ReadFromJsonAsync<ScopeInfo>();
        Assert.NotNull(offScope);
        Assert.False(offScope.Enabled);
        Assert.Equal("", offScope.Id);

        var state = new SyncState();
        state.PersonalSyncUsers.Add("alice@x.com");
        await using var perUser = ServerApp.Build(new[] { "--urls=http://127.0.0.1:0" }, new SharedStore(), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null), syncState: state);
        await perUser.StartAsync();

        var aliceHttp = new HttpClient { BaseAddress = new Uri(perUser.Urls.First()) };
        aliceHttp.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");
        var aliceScope = await (await aliceHttp.GetAsync("v1/workspace/personal")).Content.ReadFromJsonAsync<ScopeInfo>();
        Assert.NotNull(aliceScope);
        Assert.True(aliceScope.Enabled);
        Assert.False(string.IsNullOrEmpty(aliceScope.Id));

        var bobHttp = new HttpClient { BaseAddress = new Uri(perUser.Urls.First()) };
        bobHttp.DefaultRequestHeaders.Authorization = new("Bearer", "b|bob@x.com");
        var bobScope = await (await bobHttp.GetAsync("v1/workspace/personal")).Content.ReadFromJsonAsync<ScopeInfo>();
        Assert.NotNull(bobScope);
        Assert.False(bobScope.Enabled);
    }

    [Fact]
    public async Task Workspace_personal_returns_id_name_revision_and_uniform_scope_routes()
    {
        await using var personalApp = ServerApp.Build(new[] { "--urls=http://127.0.0.1:0" }, new SharedStore(), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            syncState: new SyncState { PersonalSyncEnabled = true });
        await personalApp.StartAsync();
        var http = new HttpClient { BaseAddress = new Uri(personalApp.Urls.First()) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");

        // 1. GET /v1/workspace/personal
        var res = await http.GetAsync("v1/workspace/personal");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var scope = await res.Content.ReadFromJsonAsync<ScopeInfo>();
        Assert.NotNull(scope);
        Assert.False(string.IsNullOrEmpty(scope.Id));
        Assert.Equal("Personal Workspace", scope.Name);
        Assert.Equal(0, scope.Revision);

        // 2. GET /workspace/personal (unversioned alias)
        var resAlias = await http.GetAsync("workspace/personal");
        Assert.Equal(HttpStatusCode.OK, resAlias.StatusCode);
        var scopeAlias = await resAlias.Content.ReadFromJsonAsync<ScopeInfo>();
        Assert.NotNull(scopeAlias);
        Assert.Equal(scope.Id, scopeAlias.Id);

        // 3. POST /v1/scopes/{id}/changes (or /push)
        var colDef = new CollectionDef("col-1", "PersonalCol", "a0", [new Variable { Key = "env", Value = "dev" }]);
        using var pushContent = JsonContent.Create(new[] { new ItemChange("col-1", 0, null, null, colDef) });
        using var pushReq = new HttpRequestMessage(HttpMethod.Post, $"v1/scopes/{scope.Id}/changes") { Content = pushContent };
        pushReq.Headers.Add("Idempotency-Key", "scope-push-key-1");
        var pushRes = await http.SendAsync(pushReq);
        Assert.Equal(HttpStatusCode.OK, pushRes.StatusCode);
        var pr = await pushRes.Content.ReadFromJsonAsync<PushResult>();
        Assert.NotNull(pr);
        Assert.Single(pr.Accepted);
        Assert.Equal(1, pr.Revision);

        // 4. GET /v1/scopes/{id}/receipts/{key}
        var receiptRes = await http.GetAsync($"v1/scopes/{scope.Id}/receipts/scope-push-key-1");
        Assert.Equal(HttpStatusCode.OK, receiptRes.StatusCode);
        var receipt = await receiptRes.Content.ReadFromJsonAsync<PushResult>();
        Assert.NotNull(receipt);
        Assert.Equal(1, receipt.Revision);

        // 5. GET /v1/scopes/{id}/changes?since=0
        var changesRes = await http.GetAsync($"v1/scopes/{scope.Id}/changes?since=0");
        Assert.Equal(HttpStatusCode.OK, changesRes.StatusCode);
        var cs = await changesRes.Content.ReadFromJsonAsync<ChangeSet>();
        Assert.NotNull(cs);
        Assert.Equal(1, cs.Revision);
        var item = Assert.Single(cs.Items);
        Assert.Equal("col-1", item.Id);
        Assert.NotNull(item.Collection);
        Assert.Equal("PersonalCol", item.Collection.Name);

        // 6. POST /v1/scopes/{id}/push endpoint alias
        using var push2Content = JsonContent.Create(new[] { new ItemChange("col-1", 1, null, null, colDef with { Name = "PersonalColRenamed" }) });
        using var push2Req = new HttpRequestMessage(HttpMethod.Post, $"v1/scopes/{scope.Id}/push") { Content = push2Content };
        push2Req.Headers.Add("Idempotency-Key", "scope-push-key-2");
        var push2Res = await http.SendAsync(push2Req);
        Assert.Equal(HttpStatusCode.OK, push2Res.StatusCode);
        var pr2 = await push2Res.Content.ReadFromJsonAsync<PushResult>();
        Assert.NotNull(pr2);
        Assert.Single(pr2.Accepted);
        Assert.Equal(2, pr2.Revision);
    }

    [Fact]
    public async Task Kill_switch_blocks_workspace_and_scopes_endpoints()
    {
        var syncState = new SyncState { KillSwitch = true };
        await using var server = ServerApp.Build(
            new[] { "--urls=http://127.0.0.1:0" },
            new SharedStore(),
            TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            syncState: syncState);
        await server.StartAsync();

        var http = new HttpClient { BaseAddress = new Uri(server.Urls.First()) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "a|alice@x.com");

        var resWorkspace = await http.GetAsync("v1/workspace/personal");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, resWorkspace.StatusCode);
        Assert.Equal("true", resWorkspace.Headers.GetValues("X-Ghostman-KillSwitch").First());

        var resScopes = await http.GetAsync("v1/scopes/some-scope-id/changes");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, resScopes.StatusCode);
        Assert.Equal("true", resScopes.Headers.GetValues("X-Ghostman-KillSwitch").First());
    }

    [Fact]
    public async Task Scopes_endpoint_syncs_environment_and_globals_to_personal_workspace_and_rejects_on_shared()
    {
        await using var personalApp = ServerApp.Build(new[] { "--urls=http://127.0.0.1:0" }, new SharedStore(), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            syncState: new SyncState { PersonalSyncEnabled = true });
        await personalApp.StartAsync();
        var alice = new HttpSharingClient(new HttpClient { BaseAddress = new Uri(personalApp.Urls.First()) }, () => Task.FromResult("a|alice@x.com"));
        var scope = await alice.GetPersonalWorkspaceAsync();

        // Push environment and globals to personal workspace -> succeeds
        var envDef = new EnvironmentDef("env-prod", "Production", [new Variable { Key = "API_KEY", Value = "prod_val" }]);
        var globDef = new GlobalsDef([new Variable { Key = "VERSION", Value = "1.0" }]);

        var res = await alice.PushScopeAsync(scope.Id, [
            new ItemChange("env-prod", 0, null, null, null, envDef),
            new ItemChange("globals", 0, null, null, null, null, globDef)
        ], "k-env-glob");

        Assert.Equal(2, res.Accepted.Count);
        Assert.Equal(2, res.Revision);

        // Pull from personal workspace
        var cs = await alice.PullScopeAsync(scope.Id, 0);
        Assert.Equal(2, cs.Revision);
        Assert.Contains(cs.Items, i => i.Environment?.Name == "Production");
        Assert.Contains(cs.Items, i => i.Globals != null);

        // Push environment to shared collection -> rejected (400)
        var sharedColId = await alice.CreateAsync("SharedForTest");
        var ex = await Assert.ThrowsAsync<SharingException>(() =>
            alice.PushAsync(sharedColId, [new ItemChange("env-prod", 0, null, null, null, envDef)], "k-shared-fail"));
        Assert.Equal(HttpStatusCode.BadRequest, ex.Status);
    }

    [Fact]
    public async Task Server_structured_logs_strictly_enforce_zero_body_and_sanitized_headers_during_sync_push()
    {
        var testLogger = new MemoryLoggerProvider();
        await using var server = ServerApp.Build(
            new[] { "--urls=http://127.0.0.1:0" },
            new SharedStore(),
            TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            configureLogging: logging =>
            {
                logging.ClearProviders();
                logging.AddProvider(testLogger);
                logging.SetMinimumLevel(LogLevel.Trace);
            });
        await server.StartAsync();

        var client = new HttpClient { BaseAddress = new Uri(server.Urls.First()) };
        var canaryToken = "CANARY_AUTH_BEARER_TOKEN_99999";
        var canaryCookie = "CANARY_COOKIE_SECRET_88888";
        var canaryQuery = "CANARY_QUERY_SECRET_77777";
        var canaryBodySecret = "CANARY_PAYLOAD_BODY_SECRET_66666";

        var req = new HttpRequestMessage(HttpMethod.Post, $"/v1/scopes/my-scope/push?token={canaryQuery}&api_key=SECRET_API_KEY");
        req.Headers.Authorization = new("Bearer", canaryToken);
        req.Headers.Add("Cookie", $"session={canaryCookie}");
        req.Headers.Add("X-Ghostman-Client-Version", "1.5.0");
        req.Headers.Add("Idempotency-Key", "push-key-123");
        req.Content = JsonContent.Create(new[]
        {
            new ItemChange("req-1", 0, new RequestDef
            {
                Id = "req-1",
                Name = "Secret Request",
                Url = "https://example.com/api",
                Body = canaryBodySecret
            })
        });

        var res = await client.SendAsync(req);

        var logs = testLogger.Logs.Select(l => l.Message).ToList();
        Assert.NotEmpty(logs);

        // Zero-body assertion: neither request nor response body ever appears in server logs
        foreach (var (cat, log) in testLogger.Logs)
        {
            if (log.Contains(canaryQuery))
            {
                throw new Exception($"Found in category [{cat}]: {log}");
            }
            Assert.DoesNotContain(canaryBodySecret, log);
            // Sanitized headers assertion: Authorization, Cookies, tokens are never logged
            Assert.DoesNotContain(canaryToken, log);
            Assert.DoesNotContain(canaryCookie, log);
            // Query string secrets assertion: raw query strings are not logged
            Assert.DoesNotContain(canaryQuery, log);
            Assert.DoesNotContain("SECRET_API_KEY", log);
        }

        // Operational observability headers are logged
        Assert.Contains(logs, l => l.Contains("Idempotency-Key") || l.Contains("push-key-123"));
        Assert.Contains(logs, l => l.Contains("X-Ghostman-Client-Version") || l.Contains("1.5.0"));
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

    class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) =>
            Task.FromResult(respond(req));
    }
}
