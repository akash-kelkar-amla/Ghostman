using System.Text.Json;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Ghostman.Tests;

/// <summary>A request's own timeout, redirects and TLS settings over the global ones (ADR 0086, #241).</summary>
public sealed class PerRequestSettingsTests : IAsyncLifetime
{
    WebApplication app = null!;
    string url = "";

    public async Task InitializeAsync()
    {
        app = WebApplication.CreateBuilder(["--urls=http://127.0.0.1:0"]).Build();
        app.Map("/echo", () => Results.Text("ok"));
        app.MapGet("/redirect", () => Results.Redirect("/echo"));
        app.MapGet("/slow", async (CancellationToken ct) => { await Task.Delay(5000, ct); return Results.Text("late"); });
        await app.StartAsync();
        url = app.Urls.First();
    }

    public async Task DisposeAsync() => await app.DisposeAsync();

    [Fact]
    public void For_RequestWithoutOverrides_ReturnsTheGlobalInstance()
    {
        var global = new RequestSettings();
        Assert.Same(global, global.For(new RequestDef()));
    }

    [Fact]
    public void For_Overrides_WinAndTheRestStaysGlobal()
    {
        var global = new RequestSettings { TimeoutSeconds = 60, FollowRedirects = true, VerifyTls = true, BeautifyIndent = 4 };

        var s = global.For(new RequestDef { FollowRedirects = false, VerifyTls = false });

        Assert.Equal((60, false, false, 4), (s.TimeoutSeconds, s.FollowRedirects, s.VerifyTls, s.BeautifyIndent));
        Assert.Same(global.BrowserHosts, s.BrowserHosts);   // a challenged host is still remembered globally
        Assert.True(global.FollowRedirects);                // the global set is untouched
    }

    [Fact]
    public async Task ExecuteAsync_RequestFollowRedirectsOff_ShowsThe3xxWhileGlobalIsOn()
    {
        using var executor = new RequestExecutor();
        var global = new RequestSettings { FollowRedirects = true };

        var off = await executor.ExecuteAsync(new RequestDef { Url = url + "/redirect", FollowRedirects = false }, null, global);
        var inherited = await executor.ExecuteAsync(new RequestDef { Url = url + "/redirect" }, null, global);

        Assert.Equal(302, off.Status);
        Assert.Equal(200, inherited.Status);
    }

    [Fact]
    public async Task ExecuteAsync_RequestFollowRedirectsOn_FollowsWhileGlobalIsOff()
    {
        using var executor = new RequestExecutor();

        var r = await executor.ExecuteAsync(new RequestDef { Url = url + "/redirect", FollowRedirects = true }, null, new RequestSettings { FollowRedirects = false });

        Assert.Equal(200, r.Status);
    }

    [Fact]
    public async Task ExecuteAsync_RequestTimeout_WinsAndNamesTheRequestsSettingsTab()
    {
        using var executor = new RequestExecutor();

        var r = await executor.ExecuteAsync(new RequestDef { Url = url + "/slow", TimeoutSeconds = 1 }, null, new RequestSettings { TimeoutSeconds = 60 });

        Assert.Equal("No response within 1 s. Change the timeout in the request's Settings tab.", r.Error);
        Assert.InRange(r.ElapsedMs, 0, 4000);
    }

    [Fact]
    public void Storage_RequestWithoutOverrides_SavesAndHashesAsBefore()
    {
        var plain = new RequestDef { Id = "1", Url = "http://x.test" };
        var json = JsonSerializer.Serialize(plain);

        Assert.DoesNotContain("TimeoutSeconds", json);
        Assert.DoesNotContain("FollowRedirects", json);
        Assert.DoesNotContain("VerifyTls", json);

        var overridden = plain.Clone();
        overridden.VerifyTls = false;
        Assert.NotEqual(plain.ContentHash(), overridden.ContentHash());   // an override is shared content
        Assert.False(JsonSerializer.Deserialize<RequestDef>(JsonSerializer.Serialize(overridden))!.VerifyTls);
    }

    [Fact]
    public void CloneAndCopyFrom_CarryTheOverrides()
    {
        var r = new RequestDef { TimeoutSeconds = 5, FollowRedirects = false, VerifyTls = true };

        var clone = r.Clone();
        var target = new RequestDef();
        target.CopyFrom(r);

        Assert.Equal((5, false, true), (clone.TimeoutSeconds, clone.FollowRedirects, clone.VerifyTls));
        Assert.Equal((5, false, true), (target.TimeoutSeconds, target.FollowRedirects, target.VerifyTls));
    }

    [Fact]
    public void Postman_ProtocolProfileBehavior_RoundTrips_AndTimeoutStaysBehind()
    {
        var c = new Collection { Name = "C" };
        c.Requests.Add(new RequestDef { Name = "set", Url = "http://x.test", FollowRedirects = false, VerifyTls = false, TimeoutSeconds = 9 });
        c.Requests.Add(new RequestDef { Name = "plain", Url = "http://x.test" });

        var json = PostmanExporter.Export(c);
        var back = PostmanImporter.Import(json).Collection.Requests;

        Assert.Contains("\"protocolProfileBehavior\"", json);
        Assert.Equal((false, false, (int?)null), (back[0].FollowRedirects, back[0].VerifyTls, back[0].TimeoutSeconds));
        Assert.Equal(((bool?)null, (bool?)null), (back[1].FollowRedirects, back[1].VerifyTls));
    }

    [Fact]
    public void Postman_Import_ReadsStrictSslAndFollowRedirectsFromTheItem()
    {
        const string json = """
            {"info":{"name":"P","schema":"https://schema.getpostman.com/json/collection/v2.1.0/collection.json"},
             "item":[{"name":"r","request":{"method":"GET","url":"http://x.test"},
                      "protocolProfileBehavior":{"strictSSL":false,"followRedirects":true,"disableBodyPruning":true}}]}
            """;

        var r = PostmanImporter.Import(json).Collection.Requests.Single();

        Assert.Equal((true, false), (r.FollowRedirects, r.VerifyTls));
    }
}
