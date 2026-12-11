using System.Net;
using System.Net.Http.Headers;
using Ghostman.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.IdentityModel.Tokens;

namespace Ghostman.Tests;

/// <summary>
/// Issue #233: the limiter sees refused and anonymous requests, /health does not hit the store per request, forwarded
/// headers come only from trusted senders, and HTTPS enforcement is opt-in. Real Kestrel on a random local port.
/// </summary>
public class ServerHardeningTests
{
    static async Task<WebApplication> Start(ISharedStore? store = null, params string[] settings)
    {
        var app = ServerApp.Build(["--urls=http://127.0.0.1:0", .. settings], store ?? new SharedStore(), TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null));
        await app.StartAsync();
        return app;
    }

    static HttpClient Client(WebApplication app) => new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.First()) };

    static HttpRequestMessage Anonymous(string path, string? forwardedFor = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, path);
        if (forwardedFor != null) req.Headers.Add("X-Forwarded-For", forwardedFor);
        return req;
    }

    [Fact]
    public async Task A_flood_of_invalid_tokens_is_throttled_with_429()
    {
        // Real JWT validation, so a garbage token is refused by the Bearer scheme exactly as in production.
        var key = new SymmetricSecurityKey(new byte[32].Select((_, i) => (byte)(i + 7)).ToArray());
        IReadOnlyList<IssuerSettings> issuers = [new("https://tenant.auth0.test/", "ghostman-api")];
        await using var app = ServerApp.Build(["--urls=http://127.0.0.1:0", "--RateLimit:PermitLimit=3"], new SharedStore(), issuers,
            auth => ServerApp.AddIssuers(auth, issuers, o => { o.Authority = null; o.TokenValidationParameters.IssuerSigningKey = key; }));
        await app.StartAsync();
        using var http = Client(app);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "not.a.jwt");

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("v1/collections")).StatusCode);
        var throttled = await http.GetAsync("v1/collections");

        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.NotNull(throttled.Headers.RetryAfter);
    }

    [Fact]
    public async Task A_flood_of_health_checks_asks_the_store_once()
    {
        var store = new CountingStore();
        await using var app = await Start(store);
        using var http = Client(app);

        var answers = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => http.GetAsync("health")));

        Assert.All(answers, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, store.Checks);
    }

    [Fact]
    public async Task Unauthenticated_routes_count_against_the_client_ip()
    {
        await using var app = await Start(null, "--RateLimit:IpPermitLimit=2");
        using var http = Client(app);

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("v1/status")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.GetAsync("health")).StatusCode);
    }

    [Fact]
    public async Task Forwarded_for_from_an_untrusted_sender_is_ignored()
    {
        // The test client (loopback) is not the configured front end, so its X-Forwarded-For must not pick the bucket.
        await using var app = await Start(null, "--RateLimit:PermitLimit=2", "--ForwardedHeaders:KnownProxies=10.0.0.1");
        using var http = Client(app);

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Anonymous("v1/collections", "203.0.113.1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Anonymous("v1/collections", "203.0.113.2"))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.SendAsync(Anonymous("v1/collections", "203.0.113.3"))).StatusCode);
    }

    [Fact]
    public async Task Behind_a_trusted_front_end_only_the_entry_it_added_counts()
    {
        // App Service mode: the client may prepend anything, the front end appends the real address last.
        await using var app = await Start(null, "--RateLimit:PermitLimit=2", "--ForwardedHeaders:TrustAllProxies=true");
        using var http = Client(app);

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Anonymous("v1/collections", "1.1.1.1, 203.0.113.10"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Anonymous("v1/collections", "2.2.2.2, 203.0.113.10"))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await http.SendAsync(Anonymous("v1/collections", "3.3.3.3, 203.0.113.10"))).StatusCode);
        // Another real client behind the same front end has its own bucket.
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Anonymous("v1/collections", "1.1.1.1, 203.0.113.11"))).StatusCode);
    }

    [Fact]
    public async Task Https_is_not_enforced_by_default()
    {
        await using var app = await Start();
        using var http = Client(app);

        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("health")).StatusCode);
    }

    [Fact]
    public async Task Https_enforcement_redirects_plain_http_when_turned_on()
    {
        await using var app = await Start(null, "--Https:Enforce=true", "--https_port=8443");
        using var http = Client(app);

        var res = await http.GetAsync("health");

        Assert.Equal(HttpStatusCode.TemporaryRedirect, res.StatusCode);
        Assert.Equal("https", res.Headers.Location!.Scheme);
        Assert.Equal(8443, res.Headers.Location.Port);
    }

    /// <summary>Re-implements <see cref="ISharedStore.CheckHealth"/> to count the calls that would open a connection.</summary>
    class CountingStore : SharedStore, ISharedStore
    {
        public int Checks;
        public async Task<bool> CheckHealth(CancellationToken ct = default)
        {
            Interlocked.Increment(ref Checks);
            await Task.Delay(50, ct);
            return true;
        }
    }
}
