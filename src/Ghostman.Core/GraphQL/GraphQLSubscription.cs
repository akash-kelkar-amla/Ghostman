using System.Diagnostics;
using System.Net.ServerSentEvents;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;

namespace Ghostman.Core.GraphQL;

/// <summary>
/// Runs a subscription (ADR 0094) over WebSocket, in the current (graphql-transport-ws) or the old (graphql-ws) protocol,
/// or over server-sent events. The timeout is for connecting; after that the stream runs until the server ends it or
/// <paramref name="stop"/> does, and what arrived is the response. Without <paramref name="progress"/> nobody is there to
/// press Stop (the Collection Runner, a script), so the timeout then ends the stream too.
/// </summary>
/// <param name="limit">Cancelled by <paramref name="stop"/> and by the timeout.</param>
sealed class GraphQLSubscription(HttpClient client, RequestDef request, EnvironmentSet? env, CancellationTokenSource limit, CancellationToken stop, Action<StreamEvent>? progress)
{
    const string Current = "graphql-transport-ws", Legacy = "graphql-ws";

    readonly GraphQLStream stream = new(progress);
    readonly Stopwatch clock = Stopwatch.StartNew();

    /// <summary>Throws when the stream cannot be opened. <paramref name="plain"/> turns an answer that is no stream into the response.</summary>
    public async Task<ResponseResult> RunAsync(Func<HttpResponseMessage, Task<ResponseResult>> plain)
    {
        if (request.Auth.Type == AuthType.Digest) throw new NotSupportedException("Digest auth cannot be used with a GraphQL subscription. Use another auth type.");
        if (request.GraphQLFiles.Any(f => f.Enabled && f.Key.Trim() != "")) throw new NotSupportedException("A subscription cannot upload files. Remove them from the Files list.");
        request = ToSend(request);
        if (request.GraphQLTransport == GraphQLTransport.ServerSentEvents) return (await EventsAsync(plain, fallback: false))!;

        var (socket, refused) = await ConnectAsync();
        if (socket != null)
            using (socket) return await MessagesAsync(socket);
        // Auto: a server that answers but does not upgrade may stream events instead.
        return (request.GraphQLTransport == GraphQLTransport.Auto ? await EventsAsync(plain, fallback: true) : null)
            ?? throw new HttpRequestException($"The server did not accept a WebSocket connection (HTTP {refused}). Check the subscription URL and transport in the Settings tab.");
    }

    /// <summary>A copy of <paramref name="request"/> aimed at the address its subscriptions use.</summary>
    internal static RequestDef ToSend(RequestDef request)
    {
        request = request.Clone();
        if (request.GraphQLSubscriptionUrl is not { } url) return request;
        request.Url = url;
        request.Params.Clear();   // those belong to the request's own URL
        return request;
    }

    // ---- WebSocket ----

    // The socket, or the HTTP status the server answered instead of upgrading.
    async Task<(ClientWebSocket? Socket, int Status)> ConnectAsync()
    {
        // The handshake is a GET without a body: built as one, so signing auth signs what is sent.
        var shake = request.Clone();
        shake.Method = "GET";
        shake.GraphQLQuery = shake.GraphQLVariables = null;
        using var message = RequestBuilder.Build(shake, env);
        var socket = new ClientWebSocket();
        try
        {
            socket.Options.CollectHttpResponseDetails = true;
            if (request.GraphQLTransport != GraphQLTransport.LegacyWebSocket) socket.Options.AddSubProtocol(Current);
            if (request.GraphQLTransport != GraphQLTransport.WebSocket) socket.Options.AddSubProtocol(Legacy);
            foreach (var h in message.Headers.NonValidated)
                if (!h.Key.StartsWith("Sec-WebSocket-", StringComparison.OrdinalIgnoreCase) && !h.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase) && !h.Key.Equals("Upgrade", StringComparison.OrdinalIgnoreCase))
                    socket.Options.SetRequestHeader(h.Key, h.Value.ToString());
            if (!message.Headers.Contains("User-Agent")) socket.Options.SetRequestHeader("User-Agent", RequestExecutor.UserAgent);
            var uri = new UriBuilder(message.RequestUri!) { Scheme = message.RequestUri!.Scheme == Uri.UriSchemeHttps ? "wss" : "ws" }.Uri;
            await socket.ConnectAsync(uri, client, limit.Token);
            return (socket, 101);
        }
        catch (WebSocketException) when (socket.HttpStatusCode != 0 && !limit.IsCancellationRequested)
        {
            var status = (int)socket.HttpStatusCode;
            socket.Dispose();
            return (null, status);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    async Task<ResponseResult> MessagesAsync(ClientWebSocket socket)
    {
        var legacy = (socket.SubProtocol ?? (request.GraphQLTransport == GraphQLTransport.LegacyWebSocket ? Legacy : Current)) == Legacy;
        var headers = string.Join('\n', (socket.HttpResponseHeaders ?? new Dictionary<string, IEnumerable<string>>()).SelectMany(h => h.Value.Select(v => $"{h.Key}: {v}")));
        // Cancelling a receive aborts the socket, and then no goodbye can be sent; so a stop is waited for beside it.
        var stopped = Task.Delay(Timeout.Infinite, limit.Token);
        Task<string?>? reading = null;
        try
        {
            await SendAsync(socket, "connection_init", null, ConnectionParams());
            for (string? type = null; type != "connection_ack";)
            {
                var text = await NextAsync() ?? throw new HttpRequestException($"The server closed the connection before accepting it{Why(socket)}.");
                using var doc = Read(text);
                type = Type(doc);
                if (type == "ping") await SendAsync(socket, "pong", null, null);
                else if (type == "connection_error") throw new HttpRequestException($"The server refused the connection: {Payload(doc) ?? "no reason given"}");
            }
            await SendAsync(socket, legacy ? "start" : "subscribe", "1", GraphQLPayload.Of(request, env, GraphQLPersistStep.QueryOnly)?.Json);
            stream.Report(StreamEventKind.Connected, $"Connected with {(legacy ? Legacy : Current)}");
            if (progress != null) limit.CancelAfter(Timeout.Infinite);

            var how = "";
            try
            {
                while (how == "")
                {
                    if (await NextAsync() is not { } text)
                    {
                        // Closed with an error before anything came: that is the answer, not an empty list.
                        if (stream.Count == 0 && socket.CloseStatus is not (WebSocketCloseStatus.NormalClosure or null)) throw new HttpRequestException($"The server closed the connection{Why(socket)}.");
                        how = $"Closed by the server{Why(socket)}";
                        break;
                    }
                    using var doc = Read(text);
                    switch (Type(doc))
                    {
                        case "ping": await SendAsync(socket, "pong", null, null); break;
                        case "next" or "data": stream.Add(StreamEventKind.Message, Payload(doc) ?? "null"); break;
                        case "error":
                            var payload = Payload(doc) ?? "null";
                            stream.Add(StreamEventKind.Error, $"{{\"errors\":{(payload.StartsWith('[') ? payload : $"[{payload}]")}}}");
                            how = "Ended by an error";
                            break;
                        case "complete": how = "Completed by the server"; break;
                    }
                    if (stream.Full != null) how = stream.Full;
                }
            }
            catch (OperationCanceledException) { how = StoppedBy(); }
            catch (Exception e) when (e is WebSocketException or IOException && stream.Count > 0) { how = $"Connection lost: {e.Message}"; }
            await GoodbyeAsync(socket, legacy);
            return stream.Finish(how, 101, "Switching Protocols", headers, clock.ElapsedMilliseconds);
        }
        finally
        {
            socket.Abort();
            // The receive that was still waiting ends with the socket; its error is nobody's concern.
            _ = reading?.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        }

        async Task<string?> NextAsync()
        {
            reading = ReceiveAsync(socket);
            if (await Task.WhenAny(reading, stopped) != reading) throw new OperationCanceledException(limit.Token);
            return await reading;
        }
    }

    string? ConnectionParams()
    {
        var text = VariableResolver.Resolve(request.GraphQLConnectionParams ?? "", env);
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { using var doc = JsonDocument.Parse(text); return doc.RootElement.GetRawText(); }
        catch (JsonException e) { throw new InvalidOperationException($"The connection params must be valid JSON: {e.Message}"); }
    }

    static JsonDocument Read(string text)
    {
        try
        {
            var doc = JsonDocument.Parse(text, new() { MaxDepth = 256 });
            if (doc.RootElement.ValueKind == JsonValueKind.Object) return doc;
            doc.Dispose();
        }
        catch (JsonException) { }
        throw new IOException("The server sent a message that is not GraphQL over WebSocket.");
    }

    static string? Type(JsonDocument doc) => doc.RootElement.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

    static string? Payload(JsonDocument doc) => doc.RootElement.TryGetProperty("payload", out var p) ? p.GetRawText() : null;

    static string Why(ClientWebSocket socket) =>
        socket.CloseStatus is { } code ? $" ({(int)code}{(string.IsNullOrEmpty(socket.CloseStatusDescription) ? "" : " " + socket.CloseStatusDescription)})" : "";

    static async Task SendAsync(ClientWebSocket socket, string type, string? id, string? payload, CancellationToken ct = default)
    {
        var text = $"{{{(id == null ? "" : $"\"id\":\"{id}\",")}\"type\":\"{type}\"{(payload == null ? "" : $",\"payload\":{payload}")}}}";
        await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);
    }

    static async Task GoodbyeAsync(ClientWebSocket socket, bool legacy)
    {
        using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            if (socket.State == WebSocketState.Open)
            {
                await SendAsync(socket, legacy ? "stop" : "complete", "1", null, soon.Token);
                if (legacy) await SendAsync(socket, "connection_terminate", null, null, soon.Token);
            }
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived) await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, soon.Token);
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException) { }   // it is over either way
    }

    static async Task<string?> ReceiveAsync(ClientWebSocket socket)
    {
        var buffer = new byte[16 * 1024];
        using var whole = new MemoryStream();
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(), CancellationToken.None);
            if (part.MessageType == WebSocketMessageType.Close) return null;
            whole.Write(buffer, 0, part.Count);
            if (whole.Length > GraphQLStream.MaxMessageBytes) throw new IOException("The server sent a message larger than 16 MB.");
            if (part.EndOfMessage) return Encoding.UTF8.GetString(whole.GetBuffer(), 0, (int)whole.Length);
        }
    }

    string StoppedBy() => stop.IsCancellationRequested ? "Stopped" : "Stopped: the time limit was reached";

    // ---- Server-sent events ----

    // Null when this was only a try (fallback) and the server does not stream events.
    async Task<ResponseResult?> EventsAsync(Func<HttpResponseMessage, Task<ResponseResult>> plain, bool fallback)
    {
        using var message = RequestBuilder.Build(request, env, GraphQLPersistStep.QueryOnly);
        if (!message.Headers.Contains("Accept")) message.Headers.TryAddWithoutValidation("Accept", "text/event-stream");
        if (!message.Headers.Contains("User-Agent")) message.Headers.TryAddWithoutValidation("User-Agent", RequestExecutor.UserAgent);
        using var res = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        if (res.Content.Headers.ContentType?.MediaType?.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase) != true)
            return fallback ? null : await plain(res);

        stream.Report(StreamEventKind.Connected, "Connected with server-sent events");
        if (progress != null) limit.CancelAfter(Timeout.Infinite);
        var how = "Closed by the server";
        try
        {
            // ponytail: one event is held in memory whole before its size is known; a counting stream if a server ever abuses it.
            await foreach (var e in SseParser.Create(await res.Content.ReadAsStreamAsync(limit.Token)).EnumerateAsync(limit.Token))
            {
                if (e.EventType == "complete") { how = "Completed by the server"; break; }
                if (string.IsNullOrWhiteSpace(e.Data)) continue;
                stream.Add(e.EventType == "error" ? StreamEventKind.Error : StreamEventKind.Message, e.Data);
                if (stream.Full != null) { how = stream.Full; break; }
            }
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested) { how = StoppedBy(); }
        catch (Exception e) when (e is IOException or HttpRequestException && stream.Count > 0) { how = $"Connection lost: {e.Message}"; }
        return stream.Finish(how, (int)res.StatusCode, res.ReasonPhrase ?? "", RequestExecutor.FormatHeaders(res.Headers, res.Content.Headers), clock.ElapsedMilliseconds);
    }
}
