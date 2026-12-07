using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Ghostman.Tests;

/// <summary>What goes over the wire, against a local server: bodies on GET/HEAD (#48), multipart shape (#53), redirects (#54).</summary>
public sealed class HttpSendTests : IAsyncLifetime
{
    WebApplication app = null!;
    string url = "";
    string lastRaw = "", lastContentType = "";

    public async Task InitializeAsync()
    {
        app = WebApplication.CreateBuilder(["--urls=http://127.0.0.1:0"]).Build();
        app.Map("/echo", async (HttpRequest req) =>
        {
            lastContentType = req.ContentType ?? "";
            lastRaw = await new StreamReader(req.Body).ReadToEndAsync();
            return Results.Text(lastRaw);
        });
        app.MapGet("/redirect/{n:int}", (int n) => Results.Redirect(n <= 1 ? "/echo" : $"/redirect/{n - 1}"));
        await app.StartAsync();
        url = app.Urls.First();
    }

    public async Task DisposeAsync() => await app.DisposeAsync();

    [Theory]   // #48: Postman sends a body (and its Content-Type) with GET; HttpClient sends it with HEAD too
    [InlineData("GET")]
    [InlineData("HEAD")]
    public async Task Get_and_head_send_the_body_and_its_content_type(string method)
    {
        var r = await new RequestExecutor().ExecuteAsync(new RequestDef { Url = url + "/echo", Method = method, Body = "{\"a\":1}" }, null);

        Assert.Null(r.Error);
        Assert.Equal("{\"a\":1}", lastRaw);
        Assert.Equal("application/json", lastContentType);
    }

    [Fact]   // #53: like Postman, text parts carry no Content-Type and the boundary is not quoted
    public async Task Multipart_text_parts_have_no_content_type_and_the_boundary_is_unquoted()
    {
        var req = new RequestDef { Url = url + "/echo", Method = "POST", BodyType = BodyType.FormData };
        req.FormDataFields.Add(new() { Key = "t", Value = "é日本" });

        var r = await new RequestExecutor().ExecuteAsync(req, null);

        Assert.Null(r.Error);
        Assert.Matches("^multipart/form-data; boundary=[^\"]+$", lastContentType);
        Assert.DoesNotContain("Content-Type", lastRaw);
        Assert.Contains("\r\n\r\né日本\r\n", lastRaw);
        Assert.StartsWith("--" + lastContentType.Split("boundary=")[1] + "\r\n", lastRaw);
    }

    [Fact]   // #54: the URL the response finally came from is reported
    public async Task Followed_redirects_report_the_final_url()
    {
        var r = await new RequestExecutor().ExecuteAsync(new RequestDef { Url = url + "/redirect/3" }, null);
        var direct = await new RequestExecutor().ExecuteAsync(new RequestDef { Url = url + "/echo" }, null);

        Assert.Equal(200, r.Status);
        Assert.Equal(url + "/echo", r.RedirectedTo);
        Assert.Null(direct.RedirectedTo);
    }

    [Fact]   // #54: like Postman, 10 redirects are followed and the 11th is an error
    public async Task More_than_ten_redirects_is_an_error()
    {
        var ten = await new RequestExecutor().ExecuteAsync(new RequestDef { Url = url + "/redirect/10" }, null);
        var twelve = await new RequestExecutor().ExecuteAsync(new RequestDef { Url = url + "/redirect/12" }, null);

        Assert.Equal(200, ten.Status);
        Assert.Contains("Exceeded 10 redirects", twelve.Error);
        Assert.EndsWith("/redirect/1", twelve.Error);
    }

    [Fact]   // with Follow redirects off the 3xx itself is shown, never the redirect error
    public async Task Redirect_with_follow_off_shows_the_3xx()
    {
        using var executor = new RequestExecutor();
        var r = await executor.ExecuteAsync(new RequestDef { Url = url + "/redirect/12" }, null, new RequestSettings { FollowRedirects = false });

        Assert.Equal(302, r.Status);
        Assert.Null(r.RedirectedTo);
    }

    [Fact]
    public async Task Dispose_is_idempotent_and_subsequent_execute_returns_error_result()
    {
        var executor = new RequestExecutor();
        var ok = await executor.ExecuteAsync(new RequestDef { Url = url + "/echo", Method = "GET" }, null);
        Assert.Equal(200, ok.Status);

        executor.Dispose();
        executor.Dispose();

        var afterDispose = await executor.ExecuteAsync(new RequestDef { Url = url + "/echo", Method = "GET" }, null);
        Assert.Equal(0, afterDispose.Status);
        Assert.False(string.IsNullOrWhiteSpace(afterDispose.Error));
    }
}
