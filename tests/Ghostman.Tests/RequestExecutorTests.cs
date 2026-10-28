using System.Net;
using System.Text;
using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

public class RequestExecutorTests
{
    class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(request));
    }

    static RequestExecutor Executor(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new HttpClient(new StubHandler(respond)));

    [Fact]
    public async Task Returns_status_the_body_exactly_as_received_and_size()
    {
        var ex = Executor(_ => new(HttpStatusCode.OK) { Content = new StringContent("{\"a\":1}", Encoding.UTF8, "application/json") });

        var r = await ex.ExecuteAsync(new RequestDef { Url = "http://x.test" }, null);

        Assert.Null(r.Error);
        Assert.Equal(200, r.Status);
        Assert.Equal(7, r.SizeBytes);
        Assert.Equal("{\"a\":1}", r.Body);   // not indented: views format it
        Assert.Contains("Content-Type", r.Headers);
    }

    [Fact]
    public async Task Network_failure_becomes_error_result_not_exception()
    {
        var ex = Executor(_ => throw new HttpRequestException("boom"));

        var r = await ex.ExecuteAsync(new RequestDef { Url = "http://x.test" }, null);

        Assert.Equal("boom", r.Error);
        Assert.Equal(0, r.Status);
    }

    [Fact]
    public async Task Invalid_content_type_is_sent_not_crashed()   // #31
    {
        string? sent = null;
        var ex = Executor(m => { sent = string.Join(",", m.Content!.Headers.NonValidated["Content-Type"]); return new(HttpStatusCode.OK); });
        var req = new RequestDef { Url = "http://x.test", Method = "POST", Body = "plain text" };
        req.Headers.Add(new() { Key = "Content-Type", Value = "not a media type" });

        var r = await ex.ExecuteAsync(req, null);

        Assert.Null(r.Error);
        Assert.Equal("not a media type", sent);
    }

    [Fact]
    public async Task Format_error_while_building_becomes_error_result()
    {
        var r = await Executor(_ => new(HttpStatusCode.OK)).ExecuteAsync(new RequestDef { Url = "http://x.test", Method = "BAD METHOD" }, null);

        Assert.NotNull(r.Error);
    }

    [Fact]
    public async Task Invalid_url_becomes_error_result()
    {
        var r = await Executor(_ => new(HttpStatusCode.OK)).ExecuteAsync(new RequestDef { Url = "not a url" }, null);

        Assert.NotNull(r.Error);
    }

    [Fact]
    public void Pretty_leaves_non_json_unchanged() => Assert.Equal("plain text", BodyFormatter.Pretty("plain text"));
}
