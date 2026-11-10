using System.Net;
using Ghostman.Core.Sharing;

namespace Ghostman.Tests;

/// <summary>Issue #66: the bearer token never travels over plain http, except to a loopback dev server.</summary>
public class SharingHttpsOnlyTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-https-{Guid.NewGuid():N}");

    public SharingHttpsOnlyTests() => Directory.CreateDirectory(dir);
    public void Dispose() => Directory.Delete(dir, true);

    SharingConfig? Load(string server)
    {
        var path = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, $$"""{"server":"{{server}}","tenantId":"t","clientId":"c","scope":"s"}""");
        return SharingConfig.Load(path);
    }

    [Theory]
    [InlineData("https://s.example/api")]
    [InlineData("http://localhost:5000")]
    [InlineData("http://127.0.0.1:5000")]
    [InlineData("http://[::1]:5000")]
    public void Load_HttpsOrLoopbackServer_IsAccepted(string server) =>
        Assert.NotNull(Load(server));

    [Theory]
    [InlineData("http://s.example/api")]
    [InlineData("http://localhost.evil.example")]
    [InlineData("file:///C:/server")]
    [InlineData("ftp://s.example")]
    public void Load_NonHttpsRemoteServer_IsRefused(string server) =>
        Assert.Null(Load(server));

    /// <summary>Records whether anything was sent and whether the token was asked for.</summary>
    class Recorder : HttpMessageHandler
    {
        public int Sent;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });
        }
    }

    [Fact]
    public async Task Client_PlainHttpRemoteServer_NeverSendsTheToken()
    {
        var handler = new Recorder();
        var tokens = 0;
        var client = new HttpSharingClient(new HttpClient(handler) { BaseAddress = new Uri("http://s.example/") },
            () => { tokens++; return Task.FromResult("secret"); });

        var e = await Assert.ThrowsAsync<InvalidOperationException>(client.ListAsync);

        Assert.Contains("https", e.Message);
        Assert.Equal(0, handler.Sent);
        Assert.Equal(0, tokens);
    }

    [Theory]
    [InlineData("https://s.example/")]
    [InlineData("http://localhost:5000/")]
    public async Task Client_HttpsOrLoopbackServer_Sends(string server)
    {
        var handler = new Recorder();
        var client = new HttpSharingClient(new HttpClient(handler) { BaseAddress = new Uri(server) }, () => Task.FromResult("t"));

        Assert.Empty(await client.ListAsync());
        Assert.Equal(1, handler.Sent);
    }
}
