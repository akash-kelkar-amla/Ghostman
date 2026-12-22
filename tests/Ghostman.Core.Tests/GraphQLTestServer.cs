using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ghostman.Core.Tests;

/// <summary>A server on a loopback port that speaks the GraphQL transports with scripted answers (ADR 0094 tests).</summary>
public sealed class GraphQLTestServer : IAsyncLifetime
{
    WebApplication? app;

    public string Url { get; private set; } = "";

    /// <summary>Every WebSocket message received, as "path: text".</summary>
    public ConcurrentQueue<string> Received { get; } = new();
    readonly ConcurrentDictionary<string, bool> known = new();

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        app = builder.Build();
        app.UseWebSockets();
        app.Map("/echo", Echo);
        app.Map("/persisted", Persisted);
        app.Map("/unsupported", Unsupported);
        app.Map("/old-introspection", OldIntrospection);
        app.Map("/no-introspection", (HttpContext c) => Json(c, 200, """{"errors":[{"message":"introspection is off"}]}"""));
        app.Map("/defer", (HttpContext c) => Defer(c, byId: false));
        app.Map("/defer-id", (HttpContext c) => Defer(c, byId: true));
        app.Map("/defer-stuck", (HttpContext c) => DeferUnfinished(c, drop: false));
        app.Map("/defer-drop", (HttpContext c) => DeferUnfinished(c, drop: true));
        app.Map("/sse", Sse);
        app.Map("/ws/{mode}", Socket);
        app.MapGet("/schema.graphql", (HttpContext c) => c.Response.WriteAsync(c.Request.Headers.Authorization.Count > 0 ? "leaked" : "type Query { fromUrl: Int }"));
        await app.StartAsync();
        Url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    }

    public async Task DisposeAsync()
    {
        if (app != null) await app.DisposeAsync();
    }

    static async Task<string> Body(HttpContext c)
    {
        using var reader = new StreamReader(c.Request.Body);
        return await reader.ReadToEndAsync();
    }

    static Task Json(HttpContext c, int status, string text)
    {
        c.Response.StatusCode = status;
        c.Response.ContentType = "application/json";
        return c.Response.WriteAsync(text);
    }

    static async Task Echo(HttpContext c) => await Json(c, 200, JsonSerializer.Serialize(new
    {
        method = c.Request.Method, type = c.Request.ContentType, accept = c.Request.Headers.Accept.ToString(),
        preflight = c.Request.Headers["Apollo-Require-Preflight"].ToString(),
        query = c.Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString()), body = await Body(c),
    }));

    async Task Persisted(HttpContext c)
    {
        using var doc = JsonDocument.Parse(await Body(c));
        var hash = doc.RootElement.GetProperty("extensions").GetProperty("persistedQuery").GetProperty("sha256Hash").GetString()!;
        if (doc.RootElement.TryGetProperty("query", out _)) known[hash] = true;
        await Json(c, 200, known.ContainsKey(hash) ? "{\"data\":{\"full\":" + (doc.RootElement.TryGetProperty("query", out _) ? "true" : "false") + "}}" : """{"errors":[{"message":"PersistedQueryNotFound"}]}""");
    }

    static async Task Unsupported(HttpContext c)
    {
        var body = await Body(c);
        await Json(c, 200, body.Contains("persistedQuery") ? """{"errors":[{"message":"PersistedQueryNotSupported"}]}""" : """{"data":{"plain":true}}""");
    }

    static async Task OldIntrospection(HttpContext c)
    {
        var body = await Body(c);
        if (c.Request.Headers.Authorization != "Bearer key") await Json(c, 401, """{"errors":[{"message":"who are you?"}]}""");
        else if (body.Contains("isOneOf")) await Json(c, 400, """{"errors":[{"message":"Cannot query field isOneOf"}]}""");
        else await Json(c, 200, """{"data":{"__schema":{"queryType":{"name":"Query"},"types":[{"kind":"OBJECT","name":"Query","fields":[{"name":"old","args":[],"type":{"kind":"SCALAR","name":"Int"}}]},{"kind":"SCALAR","name":"Int"}],"directives":[]}}}""");
    }

    static async Task Defer(HttpContext c, bool byId)
    {
        c.Response.ContentType = "multipart/mixed; boundary=\"-\"";
        string[] parts = byId
            ? ["""{"data":{"user":{"id":"1","posts":[{"t":"a"}]}},"pending":[{"id":"0","path":["user"]},{"id":"1","path":["user","posts"]}],"hasNext":true}""",
               """{"incremental":[{"id":"0","data":{"name":"Ann"}},{"id":"1","items":[{"t":"b"},{"t":"c"}]}],"completed":[{"id":"0"}],"hasNext":true}""",
               """{"completed":[{"id":"1","errors":[{"message":"late"}]}],"hasNext":false}"""]
            : ["""{"data":{"user":{"id":"1","posts":[{"t":"a"}]}},"hasNext":true}""",
               """{"incremental":[{"path":["user"],"data":{"name":"Ann"}},{"path":["user","posts",1],"items":[{"t":"b"},{"t":"c"}]}],"hasNext":true}""",
               """{"incremental":[{"path":["user"],"data":null,"errors":[{"message":"late"}]}],"hasNext":false}"""];
        await c.Response.WriteAsync("\r\n---");
        foreach (var p in parts)
        {
            // Split in the middle, so the reader meets a part in pieces.
            var text = $"\r\nContent-Type: application/json; charset=utf-8\r\n\r\n{p}\r\n---";
            await c.Response.WriteAsync(text[..50]);
            await c.Response.Body.FlushAsync();
            await Task.Delay(10);
            await c.Response.WriteAsync(text[50..]);
            await c.Response.Body.FlushAsync();
        }
        await c.Response.WriteAsync("--\r\n");
    }

    static async Task DeferUnfinished(HttpContext c, bool drop)
    {
        c.Response.ContentType = "multipart/mixed; boundary=\"-\"";
        await c.Response.WriteAsync("\r\n---\r\nContent-Type: application/json\r\n\r\n{\"data\":{\"user\":{\"id\":\"1\"}},\"hasNext\":true}\r\n---");
        await c.Response.Body.FlushAsync();
        await Task.Delay(drop ? 300 : Timeout.Infinite, c.RequestAborted).ContinueWith(_ => { });
        c.Abort();
    }

    static async Task Sse(HttpContext c)
    {
        if (!c.Request.Headers.Accept.ToString().Contains("event-stream")) { await Json(c, 406, "{}"); return; }
        var body = await Body(c);
        c.Response.ContentType = "text/event-stream";
        for (var i = 1; i <= 2; i++) await c.Response.WriteAsync($": ping\n\nevent: next\ndata: {{\"data\":{{\"n\":{i}}}}}\n\n");
        await c.Response.Body.FlushAsync();
        if (body.Contains("Forever")) await Task.Delay(Timeout.Infinite, c.RequestAborted).ContinueWith(_ => { });
        else await c.Response.WriteAsync("event: complete\ndata:\n\n");
    }

    async Task Socket(HttpContext c, string mode)
    {
        if (!c.WebSockets.IsWebSocketRequest) { await Json(c, 400, "{}"); return; }
        if (mode == "refuse") { await Json(c, 403, "{}"); return; }
        var legacy = mode == "legacy";
        using var ws = await c.WebSockets.AcceptWebSocketAsync(legacy ? "graphql-ws" : "graphql-transport-ws");
        Received.Enqueue($"{mode}: auth={c.Request.Headers.Authorization} cookie={c.Request.Headers.Cookie} agent={c.Request.Headers.UserAgent.Count}");
        if (mode == "silent") { await Next(); await Next(); return; }
        await Next();
        if (mode == "forbidden") { await ws.CloseAsync((WebSocketCloseStatus)4403, "Forbidden", default); return; }
        await Send(legacy ? """{"type":"ka"}""" : """{"type":"ping"}""");
        if (!legacy) await Next();   // the pong
        await Send("""{"type":"connection_ack"}""");
        await Next();
        if (mode == "bad") { await ws.CloseAsync((WebSocketCloseStatus)4400, "Bad request", default); return; }
        if (mode == "error") { await Send("""{"id":"1","type":"error","payload":[{"message":"no such field"}]}"""); await Next(); return; }
        for (var i = 1; i <= (mode == "flood" ? 9_000 : 2); i++) await Send("{\"id\":\"1\",\"type\":\"" + (legacy ? "data" : "next") + "\",\"payload\":{\"data\":{\"n\":" + i + "}}}");
        if (mode == "garbage") { await Send("hello"); await Next(); return; }
        if (mode == "drop") { await Task.Delay(300); c.Abort(); return; }   // a reset throws away what the client has not read yet
        if (mode != "forever") await Send("""{"id":"1","type":"complete"}""");
        while (await Next()) { }
        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, default);

        Task Send(string text) => ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default);
        async Task<bool> Next()
        {
            var buffer = new byte[64 * 1024];
            try
            {
                var r = await ws.ReceiveAsync(buffer, default);
                Received.Enqueue($"{mode}: {(r.MessageType == WebSocketMessageType.Close ? $"close {(int?)ws.CloseStatus}" : Encoding.UTF8.GetString(buffer, 0, r.Count))}");
                return r.MessageType != WebSocketMessageType.Close;
            }
            catch (WebSocketException) { Received.Enqueue($"{mode}: aborted"); return false; }
        }
    }
}
