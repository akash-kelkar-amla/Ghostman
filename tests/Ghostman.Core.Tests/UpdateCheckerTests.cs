using System.Net;
using System.Text;
using Ghostman.Core.Updates;

namespace Ghostman.Core.Tests;

public class UpdateCheckerTests
{
    [Theory]
    [InlineData("1.0.0", 1, 0, 0, "")]
    [InlineData("v1.2.3", 1, 2, 3, "")]
    [InlineData("V2.0.1-beta.1+abc123", 2, 0, 1, "beta.1")]
    [InlineData("1.5", 1, 5, 0, "")]
    public void SemVer_ParsesValidStrings(string input, int major, int minor, int patch, string pre)
    {
        Assert.True(SemVer.TryParse(input, out var ver));
        Assert.Equal(major, ver.Major);
        Assert.Equal(minor, ver.Minor);
        Assert.Equal(patch, ver.Patch);
        Assert.Equal(pre, ver.PreRelease);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1.0.0-")]
    [InlineData("-1.0.0")]
    public void SemVer_RejectsInvalidStrings(string? input)
    {
        Assert.False(SemVer.TryParse(input, out _));
    }

    [Theory]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("1.0.0", "1.1.0", -1)]
    [InlineData("1.0.0", "2.0.0", -1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.2", -1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-beta.1", -1)]
    [InlineData("1.0.0-rc.1", "1.0.0", -1)]
    [InlineData("1.2.3", "1.2.3", 0)]
    [InlineData("2.0.0", "1.9.9", 1)]
    public void SemVer_ComparesPrecedence(string a, string b, int expectedSign)
    {
        Assert.True(SemVer.TryParse(a, out var va));
        Assert.True(SemVer.TryParse(b, out var vb));
        Assert.Equal(expectedSign, Math.Sign(va.CompareTo(vb)));
    }

    [Fact]
    public void AppVersion_Current_IsValidSemVer()
    {
        Assert.True(SemVer.TryParse(AppVersion.Current, out _));
    }

    [Fact]
    public async Task CheckAsync_ReturnsAvailableUpdate_WhenRemoteIsNewer()
    {
        var json = """
            {
              "tag_name": "v1.4.0",
              "html_url": "https://github.com/akash-kelkar-amla/Ghostman/releases/tag/v1.4.0",
              "body": "Bug fixes",
              "published_at": "2026-11-25T12:00:00Z",
              "draft": false,
              "prerelease": false
            }
            """;
        var checker = CreateChecker(HttpStatusCode.OK, json, currentVersion: "1.0.0");

        var result = await checker.CheckAsync();

        Assert.True(result.IsUpdateAvailable);
        Assert.Null(result.Error);
        Assert.NotNull(result.Latest);
        Assert.Equal("1.4.0", result.Latest!.Version);
        Assert.Equal("https://github.com/akash-kelkar-amla/Ghostman/releases/tag/v1.4.0", result.Latest.ReleaseUrl);
    }

    [Fact]
    public async Task CheckAsync_ReturnsUpToDate_WhenVersionsMatchOrRemoteOlder()
    {
        var json = """
            {
              "tag_name": "v1.0.0",
              "html_url": "https://github.com/akash-kelkar-amla/Ghostman/releases/tag/v1.0.0",
              "draft": false,
              "prerelease": false
            }
            """;
        var checker = CreateChecker(HttpStatusCode.OK, json, currentVersion: "1.0.0");

        var result = await checker.CheckAsync();

        Assert.False(result.IsUpdateAvailable);
        Assert.Null(result.Latest);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CheckAsync_IgnoresDraftAndPrerelease(bool draft, bool prerelease)
    {
        var json = $$"""
            {
              "tag_name": "v2.0.0",
              "html_url": "https://github.com/akash-kelkar-amla/Ghostman/releases/tag/v2.0.0",
              "draft": {{draft.ToString().ToLowerInvariant()}},
              "prerelease": {{prerelease.ToString().ToLowerInvariant()}}
            }
            """;
        var checker = CreateChecker(HttpStatusCode.OK, json, currentVersion: "1.0.0");

        var result = await checker.CheckAsync();

        Assert.False(result.IsUpdateAvailable);
        Assert.Null(result.Latest);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task CheckAsync_ReturnsError_OnHttpFailure()
    {
        var checker = CreateChecker(HttpStatusCode.NotFound, "{}", currentVersion: "1.0.0");

        var result = await checker.CheckAsync();

        Assert.False(result.IsUpdateAvailable);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task CheckAsync_ReturnsError_OnNetworkException()
    {
        using var http = new HttpClient(new ThrowingHandler());
        var checker = new UpdateChecker(http, "https://example.test/releases/latest", "1.0.0");

        var result = await checker.CheckAsync();

        Assert.False(result.IsUpdateAvailable);
        Assert.Contains("offline", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    static UpdateChecker CreateChecker(HttpStatusCode status, string body, string currentVersion)
    {
        var http = new HttpClient(new StubHandler(status, body));
        return new UpdateChecker(http, "https://example.test/releases/latest", currentVersion);
    }

    sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
    }

    sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("offline");
    }
}
