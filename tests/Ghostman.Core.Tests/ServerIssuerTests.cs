using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Ghostman.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Ghostman.Tests;

/// <summary>
/// The issuer allow-list (ADR 0033, points 6 and 7) through real JWT Bearer validation: real Kestrel, signed tokens, a test
/// signing key in place of each issuer's discovery document.
/// </summary>
public class ServerIssuerTests : IAsyncLifetime
{
    const string Broker = "https://tenant.auth0.test/";
    const string Entra = "https://login.entra.test/tenant/v2.0";
    static readonly SymmetricSecurityKey Key = new(new byte[32].Select((_, i) => (byte)(i + 1)).ToArray());
    static readonly IReadOnlyList<IssuerSettings> Issuers = [new(Broker, "ghostman-api"), IssuerSettings.Entra(Entra, "entra-api")];

    WebApplication app = null!;
    string url = "";

    public async Task InitializeAsync()
    {
        app = ServerApp.Build(new[] { "--urls=http://127.0.0.1:0" }, new SharedStore(), Issuers,
            auth => ServerApp.AddIssuers(auth, Issuers, o => { o.Authority = null; o.TokenValidationParameters.IssuerSigningKey = Key; }));
        await app.StartAsync();
        url = app.Urls.First();
    }

    public async Task DisposeAsync() => await app.DisposeAsync();

    static string Token(string issuer, string audience, Dictionary<string, object> claims, int expiresInMinutes = 10) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            NotBefore = DateTime.UtcNow.AddMinutes(Math.Min(expiresInMinutes, 0) - 10),
            IssuedAt = DateTime.UtcNow.AddMinutes(Math.Min(expiresInMinutes, 0) - 10),
            Expires = DateTime.UtcNow.AddMinutes(expiresInMinutes),
            SigningCredentials = new(Key, SecurityAlgorithms.HmacSha256),
        });

    static string BrokerToken(string sub = "auth0|alice") =>
        Token(Broker, "ghostman-api", new() { ["sub"] = sub, ["email"] = "alice@x.com", ["email_verified"] = true });

    static string EntraToken(string oid = "auth0|alice") =>
        Token(Entra, "entra-api", new() { ["oid"] = oid, ["preferred_username"] = "alice@x.com" });

    HttpClient As(string token)
    {
        var http = new HttpClient { BaseAddress = new Uri(url) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    [Fact]
    public async Task A_token_from_each_listed_issuer_is_accepted()
    {
        Assert.Equal(HttpStatusCode.OK, (await As(BrokerToken()).GetAsync("/v1/collections")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await As(EntraToken()).GetAsync("/v1/collections")).StatusCode);
    }

    [Fact]
    public async Task The_same_subject_and_address_from_two_issuers_are_two_users()
    {
        var created = await As(BrokerToken()).PostAsJsonAsync("/v1/collections", new { name = "API" });
        created.EnsureSuccessStatusCode();

        var seenByBroker = await As(BrokerToken()).GetFromJsonAsync<List<object>>("/v1/collections");
        var seenByEntra = await As(EntraToken()).GetFromJsonAsync<List<object>>("/v1/collections"); // same "auth0|alice", same address

        Assert.Single(seenByBroker!);
        Assert.Empty(seenByEntra!);
    }

    public static TheoryData<string, string, HttpStatusCode> Refused => new()
    {
        { "unlisted issuer", Token("https://evil.test/", "ghostman-api", new() { ["sub"] = "x", ["email"] = "alice@x.com" }), HttpStatusCode.Unauthorized },
        { "another issuer's audience", Token(Broker, "entra-api", new() { ["sub"] = "x", ["email"] = "alice@x.com" }), HttpStatusCode.Unauthorized },
        { "expired", Token(Broker, "ghostman-api", new() { ["sub"] = "x", ["email"] = "alice@x.com" }, expiresInMinutes: -10), HttpStatusCode.Unauthorized },
        { "no subject", Token(Broker, "ghostman-api", new() { ["email"] = "alice@x.com" }), HttpStatusCode.Forbidden },
        { "Entra token without oid", Token(Entra, "entra-api", new() { ["sub"] = "x", ["email"] = "alice@x.com" }), HttpStatusCode.Forbidden },
        // #216: shaped like a JWT (three or five parts) but not Base64url JSON: a 401, never an unhandled 500.
        { "malformed three-part token", "not.a.jwt", HttpStatusCode.Unauthorized },
        { "malformed five-part token", "x.y.z.w.v", HttpStatusCode.Unauthorized },
        { "not a token", "abc", HttpStatusCode.Unauthorized },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_token_is_refused(string why, string token, HttpStatusCode expected)
    {
        var response = await As(token).GetAsync("/v1/collections");
        Assert.True(expected == response.StatusCode, $"{why}: got {response.StatusCode}");
    }

    [Fact]
    public async Task Rate_limiter_partitions_by_issuer_plus_subject_claim()
    {
        await using var limited = ServerApp.Build(
            new[] { "--urls=http://127.0.0.1:0", "--RateLimit:PermitLimit=2", "--RateLimit:WindowSeconds=60" },
            new SharedStore(),
            Issuers,
            auth => ServerApp.AddIssuers(auth, Issuers, o => { o.Authority = null; o.TokenValidationParameters.IssuerSigningKey = Key; }));
        await limited.StartAsync();

        var limitedUrl = limited.Urls.First();
        HttpClient ClientFor(string token)
        {
            var http = new HttpClient { BaseAddress = new Uri(limitedUrl) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return http;
        }

        using var brokerClient = ClientFor(BrokerToken("shared-id"));
        using var entraClient = ClientFor(EntraToken("shared-id"));

        Assert.Equal(HttpStatusCode.OK, (await brokerClient.GetAsync("/v1/collections")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await brokerClient.GetAsync("/v1/collections")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await brokerClient.GetAsync("/v1/collections")).StatusCode);

        // Same subject value from a different issuer (with SubjectClaim="oid") has its own rate-limit bucket.
        Assert.Equal(HttpStatusCode.OK, (await entraClient.GetAsync("/v1/collections")).StatusCode);
    }
}
