using System.Net;
using Ghostman.Core.Sharing;
using Ghostman.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;

namespace Ghostman.Tests;

public class LegalPagesTests
{
    [Fact]
    public async Task Legal_endpoints_serve_terms_and_privacy_without_auth_even_during_kill_switch()
    {
        var syncState = new SyncState { KillSwitch = true, MinClientVersion = "99.0.0" };
        await using var app = ServerApp.Build(
            ["--urls=http://127.0.0.1:0"],
            new SharedStore(),
            TestAuth.Issuers,
            auth => auth.AddScheme<AuthenticationSchemeOptions, TestAuth>("Bearer", null),
            syncState: syncState);
        await app.StartAsync();

        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        var terms = await http.GetAsync("/legal/terms");
        Assert.Equal(HttpStatusCode.OK, terms.StatusCode);
        Assert.Equal("text/html", terms.Content.Headers.ContentType?.MediaType);
        var termsHtml = await terms.Content.ReadAsStringAsync();
        Assert.Contains("Ghostman Hosted Service Terms of Service", termsHtml);
        Assert.Contains("/legal/privacy", termsHtml);

        var privacy = await http.GetAsync("/legal/privacy");
        Assert.Equal(HttpStatusCode.OK, privacy.StatusCode);
        Assert.Equal("text/html", privacy.Content.Headers.ContentType?.MediaType);
        var privacyHtml = await privacy.Content.ReadAsStringAsync();
        Assert.Contains("Ghostman Hosted Service Privacy Policy", privacyHtml);
        Assert.Contains("/legal/terms", privacyHtml);
    }

    [Fact]
    public void SharingConfig_builds_legal_urls_from_server_address()
    {
        Assert.Equal("https://ghostman-api.azurewebsites.net/legal/terms", SharingConfig.Hosted.TermsUrl);
        Assert.Equal("https://ghostman-api.azurewebsites.net/legal/privacy", SharingConfig.Hosted.PrivacyUrl);

        var custom = new SharingConfig("https://sync.example.com/", "https://login.example.com/", "cid", "scope");
        Assert.Equal("https://sync.example.com/legal/terms", custom.TermsUrl);
        Assert.Equal("https://sync.example.com/legal/privacy", custom.PrivacyUrl);
    }
}
