using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Ghostman.Tests;

/// <summary>
/// OidcSignIn (ADR 0033, ADR 0034) against a real HTTP issuer in this process and the real loopback listener.
/// The "browser" is a delegate that does what a browser would: asks the issuer, then calls the redirect address.
/// </summary>
public class OidcSignInTests : IAsyncLifetime
{
    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-oidc-{Guid.NewGuid():N}");
    readonly FakeIssuer issuer = new();
    DateTime clock = new(2026, 11, 12, 9, 0, 0, DateTimeKind.Utc);

    string SessionPath => Path.Combine(dir, "session.json");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(dir);
        await issuer.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await issuer.DisposeAsync();
        Directory.Delete(dir, true);
    }

    SharingConfig Config(string? audience = null) => new("https://sync.example", issuer.Url, "desktop", "sync", audience);

    OidcSignIn SignIn(Action<string>? browser = null, IDeviceKeyStore? keys = null, int[]? ports = null, TimeSpan? wait = null, SharingConfig? config = null) =>
        new(config ?? Config(), new HttpClient(), browser ?? issuer.Approve, SessionPath, keys ?? TestKeys.Fixed, () => clock, ports ?? [0], wait ?? TimeSpan.FromSeconds(20));

    // ---- signing in ----

    [Fact]
    public async Task SignInAsync_UserApproves_YieldsTokenAndAccount()
    {
        var signIn = SignIn();

        await signIn.SignInAsync();

        Assert.Equal("ann@example.com", signIn.Account);
        Assert.Equal("at-1", await signIn.TokenAsync());
    }

    [Fact]
    public async Task SignInAsync_AsksForCodeWithPkceScopesAndAudience()
    {
        var signIn = SignIn(config: Config(audience: "https://api.example"));

        await signIn.SignInAsync();

        var asked = issuer.LastAuthorize;
        Assert.Equal("code", asked["response_type"]);
        Assert.Equal("desktop", asked["client_id"]);
        Assert.Equal("openid offline_access sync", asked["scope"]);
        Assert.Equal("S256", asked["code_challenge_method"]);
        Assert.Equal("login", asked["prompt"]);
        Assert.Equal("https://api.example", asked["audience"]);
        Assert.Matches(@"^http://127\.0\.0\.1:\d+/callback$", asked["redirect_uri"]);
        Assert.True(issuer.VerifierMatchedChallenge); // the issuer only hands out tokens when it did
    }

    [Fact]
    public async Task SignInAsync_AnswerWithAnotherState_IsTurnedAwayAndTheRealOneStillSignsIn()
    {
        HttpStatusCode? stranger = null;
        var signIn = SignIn(browser: url =>
        {
            var redirect = FakeIssuer.Query(url)["redirect_uri"];
            Task.Run(async () =>
            {
                stranger = (await new HttpClient().GetAsync($"{redirect}?code=stolen&state=not-this-one")).StatusCode;
                issuer.Approve(url);
            });
        });

        await signIn.SignInAsync();

        Assert.Equal(HttpStatusCode.NotFound, stranger);
        Assert.Equal("at-1", await signIn.TokenAsync());
    }

    [Fact]
    public async Task SignInAsync_UserCancels_FailsWithTheIssuersReason()
    {
        var signIn = SignIn(browser: issuer.Deny);

        var e = await Assert.ThrowsAsync<SignInFailedException>(signIn.SignInAsync);

        Assert.Equal("User cancelled", e.Message);
        Assert.Null(signIn.Account);
        Assert.False(File.Exists(SessionPath));
    }

    [Fact]
    public async Task SignInAsync_BrowserNeverComesBack_FailsAfterTheWait()
    {
        var signIn = SignIn(browser: _ => { }, wait: TimeSpan.FromMilliseconds(200));

        var e = await Assert.ThrowsAsync<SignInFailedException>(signIn.SignInAsync);

        Assert.Contains("did not come back", e.Message);
    }

    [Fact]
    public async Task SignInAsync_IssuerRefusesTheCode_Fails()
    {
        issuer.Refuse = true;
        var signIn = SignIn();

        var e = await Assert.ThrowsAsync<SignInFailedException>(signIn.SignInAsync);

        Assert.Equal("Refused by the test", e.Message);
        Assert.Null(signIn.Account);
    }

    [Fact]
    public async Task SignInAsync_EveryPortTaken_FailsNamingThePorts()
    {
        using var taken = Occupy(out var port);
        var signIn = SignIn(ports: [port]);

        var e = await Assert.ThrowsAsync<SignInFailedException>(signIn.SignInAsync);

        Assert.Contains(port.ToString(), e.Message);
    }

    [Fact]
    public async Task SignInAsync_FirstPortTaken_UsesTheNext()
    {
        using var taken = Occupy(out var port);
        var signIn = SignIn(ports: [port, 0]);

        await signIn.SignInAsync();

        Assert.DoesNotContain($":{port}/", issuer.LastAuthorize["redirect_uri"]);
    }

    [Fact]
    public async Task SignInAsync_ASecondTime_Works()
    {
        var signIn = SignIn();
        await signIn.SignInAsync();

        await signIn.SignInAsync();

        Assert.Equal("at-2", await signIn.TokenAsync());
    }

    [Fact]
    public async Task SignInAsync_ConfigWithLocalhostRedirect_UsesIt()
    {
        var signIn = SignIn(config: Config() with { Redirect = "http://localhost:{0}" });

        await signIn.SignInAsync();

        Assert.Matches(@"^http://localhost:\d+$", issuer.LastAuthorize["redirect_uri"]);
    }

    // ---- the remembered session ----

    [Fact]
    public async Task Session_IsRememberedWithoutTheRefreshTokenInPlainText()
    {
        await SignIn().SignInAsync();

        var saved = File.ReadAllText(SessionPath);
        Assert.DoesNotContain("rt-1", saved);

        var restarted = SignIn(browser: _ => throw new InvalidOperationException("no browser on restart"));
        Assert.Equal("ann@example.com", restarted.Account);
        Assert.Equal("at-2", await restarted.TokenAsync());
    }

    [Fact]
    public async Task Session_WrittenWithAnotherKey_ReadsAsSignedOut()
    {
        await SignIn().SignInAsync();

        var copied = SignIn(keys: TestKeys.Other);

        Assert.Null(copied.Account);
        await Assert.ThrowsAsync<NotSignedInException>(copied.TokenAsync);
    }

    [Fact]
    public async Task Session_OfAnotherIssuer_ReadsAsSignedOut()
    {
        await SignIn().SignInAsync();

        var other = SignIn(config: Config() with { Issuer = "https://other.example/" });

        Assert.Null(other.Account);
    }

    [Fact]
    public async Task Session_WithoutAKeyStore_IsNotWrittenButLastsForTheRun()
    {
        var signIn = SignIn(keys: DeviceKeys.None);

        await signIn.SignInAsync();

        Assert.False(File.Exists(SessionPath));
        Assert.Equal("at-1", await signIn.TokenAsync());
    }

    [Fact]
    public async Task Session_NoPath_IsRememberedNowhere()
    {
        // The local profile is never signed in (ADR 0034, point 1): a sign-in there lives in memory until it moves.
        var signIn = new OidcSignIn(Config(), new HttpClient(), issuer.Approve, null, TestKeys.Fixed, () => clock, [0], TimeSpan.FromSeconds(20));

        await signIn.SignInAsync();

        Assert.Empty(Directory.GetFiles(dir));
        Assert.Equal("auth0|1", signIn.Subject);
    }

    [Fact]
    public async Task Remember_WritesTheSessionForAnotherProfileWithItsKey()
    {
        var signIn = new OidcSignIn(Config(), new HttpClient(), issuer.Approve, null, TestKeys.Fixed, () => clock, [0], TimeSpan.FromSeconds(20));
        await signIn.SignInAsync();

        signIn.Remember(SessionPath, TestKeys.Other);

        var there = SignIn(keys: TestKeys.Other, browser: _ => throw new InvalidOperationException("no browser on restart"));
        Assert.Equal("ann@example.com", there.Account);
        Assert.Equal("at-2", await there.TokenAsync());
    }

    [Fact]
    public async Task SignOut_ForgetsInMemoryAndOnDisk()
    {
        var signIn = SignIn();
        await signIn.SignInAsync();

        signIn.SignOut();

        Assert.Null(signIn.Account);
        Assert.Null(signIn.Subject);
        Assert.False(File.Exists(SessionPath));
        await Assert.ThrowsAsync<NotSignedInException>(signIn.TokenAsync);
    }

    [Fact]
    public async Task SignOutAsync_IssuerRevokes_RevokesTheRefreshTokenAndForgets()
    {
        issuer.Revokes = true;
        var signIn = SignIn();
        await signIn.SignInAsync();

        await signIn.SignOutAsync();

        Assert.Equal(["rt-1"], issuer.Revoked);
        Assert.Null(signIn.Account);
        Assert.False(File.Exists(SessionPath));
    }

    [Fact]
    public async Task SignOutAsync_NoRevocationEndpoint_StillSignsOut()
    {
        var signIn = SignIn();
        await signIn.SignInAsync();

        await signIn.SignOutAsync();

        Assert.Empty(issuer.Revoked);
        Assert.False(File.Exists(SessionPath));
    }

    [Fact]
    public async Task SignOutAsync_IssuerUnreachable_StillSignsOut()
    {
        issuer.Revokes = true;
        await SignIn().SignInAsync();
        var restarted = SignIn(); // remembered session, endpoints not yet known
        issuer.DiscoveryDown = true;

        await restarted.SignOutAsync();

        Assert.Null(restarted.Account);
        Assert.False(File.Exists(SessionPath));
    }

    [Fact]
    public void Session_DamagedFile_ReadsAsSignedOut()
    {
        File.WriteAllText(SessionPath, "{ nope");

        Assert.Null(SignIn().Account);
    }

    // ---- renewing ----

    [Fact]
    public async Task TokenAsync_WhileTheTokenIsFresh_DoesNotAskTheIssuer()
    {
        var signIn = SignIn();
        await signIn.SignInAsync();
        clock = clock.AddMinutes(50); // of 60

        Assert.Equal("at-1", await signIn.TokenAsync());
        Assert.Equal(1, issuer.TokenCalls);
    }

    [Fact]
    public async Task TokenAsync_ShortlyBeforeExpiry_RenewsAndSavesTheRotatedRefreshToken()
    {
        var signIn = SignIn();
        await signIn.SignInAsync();
        var before = File.ReadAllText(SessionPath);
        clock = clock.AddMinutes(59).AddSeconds(30);

        Assert.Equal("at-2", await signIn.TokenAsync());

        Assert.NotEqual(before, File.ReadAllText(SessionPath));
        Assert.Equal("at-3", await SignIn().TokenAsync()); // a restart continues with the rotated token; the old one would be refused
    }

    [Fact]
    public async Task TokenAsync_AfterRejected_RenewsEvenThoughTheTokenLooksFresh()
    {
        var signIn = SignIn();
        await signIn.SignInAsync();

        signIn.Rejected();

        Assert.Equal("at-2", await signIn.TokenAsync());
    }

    [Fact]
    public async Task TokenAsync_RefreshTokenRefused_EndsTheSession()
    {
        var signIn = SignIn();
        await signIn.SignInAsync();
        clock = clock.AddHours(2);
        issuer.Refuse = true;

        await Assert.ThrowsAsync<NotSignedInException>(signIn.TokenAsync);

        Assert.Null(signIn.Account);
        Assert.False(File.Exists(SessionPath));
    }

    [Fact]
    public async Task TokenAsync_IssuerInTrouble_KeepsTheSession()
    {
        var signIn = SignIn();
        await signIn.SignInAsync();
        clock = clock.AddHours(2);
        issuer.Down = true;

        await Assert.ThrowsAsync<HttpRequestException>(signIn.TokenAsync);

        issuer.Down = false;
        Assert.Equal("ann@example.com", signIn.Account);
        Assert.Equal("at-2", await signIn.TokenAsync());
    }

    [Fact]
    public async Task TokenAsync_CalledByManyAtOnce_RenewsOnce()
    {
        var signIn = SignIn();
        await signIn.SignInAsync();
        clock = clock.AddHours(2);

        var tokens = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => signIn.TokenAsync()));

        Assert.All(tokens, t => Assert.Equal("at-2", t));
        Assert.Equal(2, issuer.TokenCalls); // the sign-in and one renewal
    }

    [Fact]
    public async Task TokenAsync_NeverSignedIn_Throws() =>
        await Assert.ThrowsAsync<NotSignedInException>(SignIn().TokenAsync);

    static TcpListener Occupy(out int port)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return listener;
    }
}

/// <summary>A small OpenID Connect issuer: discovery and a token endpoint that checks PKCE and rotates refresh tokens.</summary>
sealed class FakeIssuer : IAsyncDisposable
{
    WebApplication app = null!;
    readonly Dictionary<string, (string Challenge, string Redirect)> codes = new();
    string? validRefresh;
    int issued;

    public string Url { get; private set; } = "";
    public bool Refuse, Down;
    public int TokenCalls;
    public bool VerifierMatchedChallenge;
    /// <summary>Advertises a revocation endpoint (RFC 7009); the refresh tokens it was asked to revoke.</summary>
    public bool Revokes, DiscoveryDown;
    public List<string> Revoked { get; } = new();
    public Dictionary<string, string> LastAuthorize { get; private set; } = new();

    public async Task StartAsync()
    {
        app = WebApplication.CreateBuilder(new[] { "--urls=http://127.0.0.1:0" }).Build();
        app.MapGet("/.well-known/openid-configuration", () => DiscoveryDown ? Results.StatusCode(503) : Results.Json(new Dictionary<string, string>
        {
            ["issuer"] = Url,
            ["authorization_endpoint"] = Url + "/authorize",
            ["token_endpoint"] = Url + "/token",
        }.Concat(Revokes ? [new("revocation_endpoint", Url + "/revoke")] : Array.Empty<KeyValuePair<string, string>>()).ToDictionary()));
        app.MapPost("/revoke", async (HttpRequest req) =>
        {
            var form = await req.ReadFormAsync();
            lock (codes)
            {
                Revoked.Add(form["token"].ToString());
                if (form["token"] == validRefresh) validRefresh = null;
            }
            return Results.Ok();
        });
        app.MapPost("/token", async (HttpRequest req) =>
        {
            Interlocked.Increment(ref TokenCalls);
            var form = await req.ReadFormAsync();
            if (Down) return Results.StatusCode(503);
            if (Refuse) return Error("Refused by the test");
            lock (codes)
            {
                if (form["grant_type"] == "authorization_code")
                {
                    if (!codes.Remove(form["code"].ToString(), out var asked) || asked.Redirect != form["redirect_uri"]) return Error("Unknown code");
                    VerifierMatchedChallenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()))) == asked.Challenge;
                    if (!VerifierMatchedChallenge) return Error("PKCE mismatch");
                }
                else if (form["grant_type"] != "refresh_token" || form["refresh_token"] != validRefresh) return Error("Unknown or reused refresh token");

                var n = ++issued;
                validRefresh = $"rt-{n}";
                var claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { sub = "auth0|1", email = "ann@example.com" }));
                return Results.Json(new { access_token = $"at-{n}", refresh_token = validRefresh, expires_in = 3600, id_token = $"e30.{claims}.sig" });
            }
        });
        await app.StartAsync();
        Url = app.Urls.First();
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();

    /// <summary>What the browser does when the user signs in and agrees.</summary>
    public void Approve(string authorizeUrl)
    {
        var asked = LastAuthorize = Query(authorizeUrl);
        var code = Guid.NewGuid().ToString("N");
        lock (codes) codes[code] = (asked["code_challenge"], asked["redirect_uri"]);
        _ = new HttpClient().GetAsync($"{asked["redirect_uri"]}?code={code}&state={Uri.EscapeDataString(asked["state"])}");
    }

    /// <summary>What the browser does when the user closes the sign-in page's consent.</summary>
    public void Deny(string authorizeUrl)
    {
        var asked = Query(authorizeUrl);
        _ = new HttpClient().GetAsync($"{asked["redirect_uri"]}?error=access_denied&error_description=User+cancelled&state={Uri.EscapeDataString(asked["state"])}");
    }

    public static Dictionary<string, string> Query(string url) =>
        new Uri(url).Query.TrimStart('?').Split('&')
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1]));

    static IResult Error(string description) => Results.Json(new { error = "invalid_grant", error_description = description }, statusCode: 400);

    static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
