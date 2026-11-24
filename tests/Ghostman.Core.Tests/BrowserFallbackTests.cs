using System.Net;
using System.Text;
using System.Text.Json;
using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>ADR 0043: a request a bot check challenges is resent through the browser engine, and its host is remembered.</summary>
public class BrowserFallbackTests
{
    class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Seen { get; } = [];
        public List<string?> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(request);
            Bodies.Add(request.Content == null ? null : await request.Content.ReadAsStringAsync(ct));
            return respond(request);
        }
    }

    static HttpResponseMessage Challenge()
    {
        var res = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("<title>Just a moment...</title>") };
        res.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
        return res;
    }

    static HttpResponseMessage Ok(string body = "{\"token\":\"t\"}") => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    static (RequestExecutor Executor, StubHandler Direct, StubHandler Browser) Make(Func<HttpRequestMessage, HttpResponseMessage> direct)
    {
        var d = new StubHandler(direct);
        var b = new StubHandler(_ => Ok());
        return (new RequestExecutor(new HttpClient(d)) { Browser = b }, d, b);
    }

    static RequestDef Post() => new() { Url = "https://api.test/token", Method = "POST", Body = "{\"ClientKey\":\"k\"}" };

    [Fact]
    public async Task Challenged_request_is_resent_through_the_browser_and_its_host_is_listed()
    {
        var (ex, _, browser) = Make(_ => Challenge());
        var settings = new RequestSettings();

        var r = await ex.ExecuteAsync(Post(), null, settings);

        Assert.Equal(200, r.Status);
        Assert.True(r.ViaBrowser);
        Assert.False(r.BotCheckBlocked);
        Assert.Single(browser.Seen);
        Assert.Equal(["api.test"], settings.BrowserHosts);
    }

    [Fact]
    public async Task Resent_post_carries_the_same_method_and_body_and_the_settings()
    {
        var (ex, _, browser) = Make(_ => Challenge());
        var settings = new RequestSettings { FollowRedirects = false };

        await ex.ExecuteAsync(Post(), null, settings);

        Assert.Equal(HttpMethod.Post, browser.Seen[0].Method);
        Assert.Equal("{\"ClientKey\":\"k\"}", browser.Bodies[0]);
        Assert.True(browser.Seen[0].Options.TryGetValue(RequestExecutor.SettingsOption, out var sent));
        Assert.Same(settings, sent);
    }

    [Fact]
    public async Task Cloudflare_challenge_page_without_the_header_is_recognised_by_its_marker()
    {
        var (ex, _, browser) = Make(_ =>
        {
            var res = new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("<script>window._cf_chl_opt = {};</script>") };
            res.Headers.TryAddWithoutValidation("Server", "cloudflare");
            return res;
        });

        var r = await ex.ExecuteAsync(Post(), null, new RequestSettings());

        Assert.True(r.ViaBrowser);
        Assert.Single(browser.Seen);
    }

    [Theory]
    [InlineData(403, "cloudflare", "Access denied")]        // a Cloudflare block, not a challenge a browser can pass
    [InlineData(403, "nginx", "window._cf_chl_opt")]        // not Cloudflare
    [InlineData(200, "cloudflare", "window._cf_chl_opt")]   // an API answer that merely mentions the marker
    public async Task Other_responses_are_returned_as_they_are(int status, string server, string body)
    {
        var (ex, _, browser) = Make(_ =>
        {
            var res = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
            res.Headers.TryAddWithoutValidation("Server", server);
            return res;
        });
        var settings = new RequestSettings();

        var r = await ex.ExecuteAsync(Post(), null, settings);

        Assert.Equal(status, r.Status);
        Assert.False(r.ViaBrowser);
        Assert.Empty(browser.Seen);
        Assert.Empty(settings.BrowserHosts);
    }

    [Fact]
    public async Task Listed_host_goes_straight_to_the_browser_without_a_direct_attempt()
    {
        var (ex, direct, browser) = Make(_ => throw new InvalidOperationException("must not be sent directly"));
        var settings = new RequestSettings { BrowserHosts = ["API.test"] };   // host names match case-insensitively

        var r = await ex.ExecuteAsync(Post(), null, settings);

        Assert.Null(r.Error);
        Assert.True(r.ViaBrowser);
        Assert.Empty(direct.Seen);
        Assert.Single(browser.Seen);
    }

    [Fact]
    public async Task Switched_off_returns_the_challenge_and_sends_listed_hosts_directly()
    {
        var (ex, direct, browser) = Make(_ => Challenge());
        var settings = new RequestSettings { BrowserFallback = false, BrowserHosts = ["api.test"] };

        var r = await ex.ExecuteAsync(Post(), null, settings);

        Assert.Equal(403, r.Status);
        Assert.False(r.ViaBrowser);
        Assert.True(r.BotCheckBlocked); // the view says why it is a check page (ADR 0064)
        Assert.Single(direct.Seen);
        Assert.Empty(browser.Seen);
    }

    [Fact]
    public async Task Without_a_browser_engine_the_challenge_is_returned()
    {
        var ex = new RequestExecutor(new HttpClient(new StubHandler(_ => Challenge())));
        var settings = new RequestSettings();

        var r = await ex.ExecuteAsync(Post(), null, settings);

        Assert.Equal(403, r.Status);
        Assert.True(r.BotCheckBlocked);
        Assert.Empty(settings.BrowserHosts);
    }

    [Fact]
    public async Task Browser_failure_becomes_an_error_result()
    {
        var direct = new StubHandler(_ => Challenge());
        var ex = new RequestExecutor(new HttpClient(direct)) { Browser = new StubHandler(_ => throw new HttpRequestException("WebView2 Runtime missing")) };

        var r = await ex.ExecuteAsync(Post(), null, new RequestSettings());

        Assert.Equal("WebView2 Runtime missing", r.Error);
    }

    [Fact]
    public void Settings_saved_before_the_browser_engine_load_with_it_on_and_no_hosts()
    {
        var s = JsonSerializer.Deserialize<RequestSettings>("{\"TimeoutSeconds\":30,\"FollowRedirects\":false}")!;

        Assert.True(s.BrowserFallback);
        Assert.Empty(s.BrowserHosts);
    }
}
