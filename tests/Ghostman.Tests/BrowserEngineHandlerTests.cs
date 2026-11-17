using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Http;

namespace Ghostman.Tests;

/// <summary>
/// ADR 0043: the real Edge engine (WebView2 Runtime) sending through a local server. The server plays a host behind a
/// bot check whose check clears by itself, so no user is needed.
/// </summary>
public sealed class BrowserEngineHandlerTests : IDisposable
{
    readonly HttpListener server = new();
    readonly string root;
    readonly string profile = Path.Combine(Path.GetTempPath(), "ghostman-webview2-" + Guid.NewGuid().ToString("N"));
    int pagesServed;

    public BrowserEngineHandlerTests()
    {
        var port = FreePort();
        root = $"http://localhost:{port}";
        server.Prefixes.Add(root + "/");
        server.Start();
        _ = Task.Run(ServeAsync);
    }

    public void Dispose()
    {
        server.Close();
        try { Directory.Delete(profile, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }   // the engine may still hold its files
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    async Task ServeAsync()
    {
        while (server.IsListening)
        {
            HttpListenerContext c;
            try { c = await server.GetContextAsync(); } catch (Exception) { return; }
            var path = c.Request.Url!.AbsolutePath;
            byte[] reply;
            if (path == "/" && c.Request.HttpMethod == "GET")
            {
                // The first page is a "check" that clears itself after a moment, like Cloudflare's non-interactive challenge.
                var check = Interlocked.Increment(ref pagesServed) == 1;
                c.Response.ContentType = "text/html";
                reply = Encoding.UTF8.GetBytes(check
                    ? "<html><head><title>Just a moment...</title></head><body><script>window._cf_chl_opt={};setTimeout(()=>location.replace('/?cleared=1'),800)</script></body></html>"
                    : "<html><head><title>home</title></head><body>ok</body></html>");
            }
            else if (path == "/echo")
            {
                using var ms = new MemoryStream();
                await c.Request.InputStream.CopyToAsync(ms);
                c.Response.StatusCode = 201;
                c.Response.StatusDescription = "Created";
                c.Response.ContentType = "application/json";
                c.Response.AddHeader("X-Reply", "yes");
                reply = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    method = c.Request.HttpMethod,
                    test = c.Request.Headers["X-Test"],
                    body = Convert.ToBase64String(ms.ToArray()),
                });
            }
            else if (path == "/moved")
            {
                c.Response.StatusCode = 302;
                c.Response.AddHeader("Location", "/echo");
                reply = [];
            }
            else
            {
                c.Response.StatusCode = 404;
                reply = [];
            }
            await c.Response.OutputStream.WriteAsync(reply);
            c.Response.Close();
        }
    }

    // Runs on an STA thread with a running dispatcher, as the engine needs one.
    static T OnDispatcher<T>(Func<Dispatcher, Task<T>> body)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            var d = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(d));
            d.InvokeAsync(async () =>
            {
                try { result = await body(d); }
                catch (Exception e) { error = e; }
                finally { d.InvokeShutdown(); }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(90)), "the engine did not finish");
        if (error != null) throw new Xunit.Sdk.XunitException("Failed on the dispatcher: " + error);
        return result;
    }

    [Fact]
    public void Listed_host_is_sent_through_the_engine_after_its_check_clears_with_method_headers_and_exact_body()
    {
        const string body = "{\"name\":\"héllo ✓ 😀\"}";   // multi-byte UTF-8 must arrive byte for byte
        var r = OnDispatcher(async d =>
        {
            using var engine = new BrowserEngineHandler(profile, d);
            var executor = new RequestExecutor { Browser = engine };
            var request = new RequestDef { Url = root + "/echo", Method = "PUT", Body = body };
            request.Headers.Add(new() { Key = "X-Test", Value = "hello" });
            return await executor.ExecuteAsync(request, null, new RequestSettings { BrowserHosts = ["localhost"] });
        });

        Assert.Null(r.Error);
        Assert.True(r.ViaBrowser);
        Assert.Equal(201, r.Status);
        Assert.Equal("Created", r.Reason);
        Assert.Contains("x-reply: yes", r.Headers, StringComparison.OrdinalIgnoreCase);
        using var echo = JsonDocument.Parse(r.Body);
        Assert.Equal("PUT", echo.RootElement.GetProperty("method").GetString());
        Assert.Equal("hello", echo.RootElement.GetProperty("test").GetString());
        Assert.Equal(Encoding.UTF8.GetBytes(body), Convert.FromBase64String(echo.RootElement.GetProperty("body").GetString()!));
        Assert.True(pagesServed >= 2, "the engine should have waited for the check page to clear");
    }

    [Fact]
    public void Redirect_with_follow_off_is_an_error_not_a_made_up_status()
    {
        var r = OnDispatcher(async d =>
        {
            using var engine = new BrowserEngineHandler(profile, d);
            var executor = new RequestExecutor { Browser = engine };
            return await executor.ExecuteAsync(new RequestDef { Url = root + "/moved" }, null,
                new RequestSettings { BrowserHosts = ["localhost"], FollowRedirects = false });
        });

        Assert.Equal(0, r.Status);
        Assert.Contains("Follow redirects", r.Error);
    }
}
