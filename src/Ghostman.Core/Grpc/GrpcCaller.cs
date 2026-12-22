using System.Diagnostics;
using System.Runtime.CompilerServices;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Google.Protobuf.Reflection;
using Grpc.Core;
using Grpc.Net.Client;

namespace Ghostman.Core.Grpc;

/// <summary>How a gRPC call ended: status, metadata, the response messages as JSON and the time it took (ADR 0080).</summary>
public sealed record GrpcResult(
    StatusCode Status,
    string Detail,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    IReadOnlyList<KeyValuePair<string, string>> Trailers,
    IReadOnlyList<string> Messages,
    long ElapsedMs);

/// <summary>
/// Calls gRPC methods known only at run time (ADR 0080). Every method kind runs as a duplex call of raw messages: the
/// wire format is the same for all four, so a unary call is a duplex call that sends one message and completes.
/// </summary>
public static class GrpcCaller
{
    static readonly Marshaller<byte[]> Raw = Marshallers.Create(b => b, b => b);

    /// <summary>
    /// Sends <paramref name="messages"/> (JSON), completes the request stream and collects every response. Never
    /// throws for a failed call: a bad message, a refused connection or a server error comes back as the status.
    /// </summary>
    public static async Task<GrpcResult> InvokeAsync(string url, MethodDescriptor method, IEnumerable<string> messages,
        IEnumerable<KeyValue> metadata, RequestSettings settings, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var encoded = new List<byte[]>();
        foreach (var json in messages)
        {
            try { encoded.Add(DynamicProtoCodec.FromJson(method.InputType, json)); }
            catch (FormatException e) { return Failed(StatusCode.InvalidArgument, $"Request message: {e.Message}"); }
        }

        GrpcCall call;
        try { call = Start(url, method, metadata, settings, timeout, ct); }
        catch (Exception e) when (IsSetupError(e)) { return Failed(StatusCode.InvalidArgument, e.Message); }

        await using (call)
        {
            var received = new List<string>();
            var reading = Task.Run(async () => { await foreach (var m in call.ReadAllAsync()) received.Add(m); }, CancellationToken.None);
            foreach (var bytes in encoded)
                if (!await call.SendBytesAsync(bytes)) break;
            await call.CompleteAsync();
            await reading;
            return await call.FinishAsync(received);
        }
    }

    /// <summary>
    /// Opens a call for messages sent over time (client and bidirectional streaming). Throws
    /// <see cref="UriFormatException"/>, <see cref="IOException"/> (a certificate) or <see cref="ArgumentException"/>
    /// (metadata) for settings that cannot be used; anything the server does ends up in <see cref="GrpcCall.FinishAsync"/>.
    /// </summary>
    public static GrpcCall Start(string url, MethodDescriptor method, IEnumerable<KeyValue> metadata, RequestSettings settings,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var headers = ToMetadata(metadata);
        var channel = CreateChannel(url, settings);
        var rpc = new Method<byte[], byte[]>(MethodType.DuplexStreaming, method.Service.FullName, method.Name, Raw, Raw);
        var options = new CallOptions(headers, timeout is { } t ? DateTime.UtcNow + t : null, ct);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            return new GrpcCall(channel, channel.CreateCallInvoker().AsyncDuplexStreamingCall(rpc, null, options), method, stopwatch);
        }
        catch
        {
            channel.Dispose();
            throw;
        }
    }

    /// <summary>
    /// A channel to <paramref name="url"/> with the app's proxy, certificates and TLS trust (ADR 0076). No scheme, or
    /// grpcs://, means TLS; http:// or grpc:// means HTTP/2 without TLS.
    /// </summary>
    internal static GrpcChannel CreateChannel(string url, RequestSettings settings)
    {
        var address = Address(url);
        var handler = new SocketsHttpHandler { EnableMultipleHttp2Connections = true };
        NetworkOptions.Apply(handler, settings);
        // ponytail: one channel per call; pool by host if calls in quick succession become slow.
        return GrpcChannel.ForAddress(address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true });
    }

    /// <summary>The URL as an http(s) address: no scheme, or grpcs://, becomes https://; grpc:// becomes http://.</summary>
    public static Uri Address(string url)
    {
        var text = url.Trim();
        if (text.StartsWith("grpcs://", StringComparison.OrdinalIgnoreCase)) text = "https://" + text[8..];
        else if (text.StartsWith("grpc://", StringComparison.OrdinalIgnoreCase)) text = "http://" + text[7..];
        else if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || uri.Host == "")
            throw new UriFormatException($"Not a gRPC server address: {url}");
        return uri;
    }

    /// <summary>Enabled rows with a key as gRPC metadata; a key ending in -bin takes base64 and is sent as bytes.</summary>
    internal static Metadata ToMetadata(IEnumerable<KeyValue> rows)
    {
        var metadata = new Metadata();
        foreach (var row in rows.Where(r => r.Enabled && r.Key.Trim() != ""))
        {
            var key = row.Key.Trim().ToLowerInvariant();
            if (key.EndsWith(Metadata.BinaryHeaderSuffix, StringComparison.Ordinal))
            {
                try { metadata.Add(key, Convert.FromBase64String(row.Value.Trim())); }
                catch (FormatException) { throw new ArgumentException($"Metadata {key} ends in -bin, so its value must be base64."); }
            }
            else metadata.Add(key, row.Value);
        }
        return metadata;
    }

    /// <summary>An exception <see cref="Start"/> throws for settings that cannot be used (address, certificate, metadata).</summary>
    public static bool IsSetupError(Exception e) => e is UriFormatException or IOException or ArgumentException or InvalidOperationException;

    static GrpcResult Failed(StatusCode status, string detail) => new(status, detail, [], [], [], 0);

    internal static List<KeyValuePair<string, string>> Pairs(Metadata? metadata) =>
        metadata?.Select(e => KeyValuePair.Create(e.Key, e.IsBinary ? Convert.ToBase64String(e.ValueBytes) : e.Value)).ToList() ?? [];
}

/// <summary>An open gRPC call: send messages, complete, read the responses, then finish for the status (ADR 0080).</summary>
public sealed class GrpcCall : IAsyncDisposable
{
    readonly GrpcChannel channel;
    readonly AsyncDuplexStreamingCall<byte[], byte[]> call;
    readonly MethodDescriptor method;
    readonly Stopwatch stopwatch;
    Status? failure;

    internal GrpcCall(GrpcChannel channel, AsyncDuplexStreamingCall<byte[], byte[]> call, MethodDescriptor method, Stopwatch stopwatch)
    {
        this.channel = channel;
        this.call = call;
        this.method = method;
        this.stopwatch = stopwatch;
    }

    /// <summary>Sends one message written as JSON. Returns null when sent, else why not (a bad message, or the call has ended).</summary>
    public async Task<string?> SendAsync(string json)
    {
        byte[] bytes;
        try { bytes = DynamicProtoCodec.FromJson(method.InputType, json); }
        catch (FormatException e) { return $"Request message: {e.Message}"; }
        return await SendBytesAsync(bytes) ? null : "The call has ended.";
    }

    internal async Task<bool> SendBytesAsync(byte[] bytes)
    {
        try
        {
            await call.RequestStream.WriteAsync(bytes);
            return true;
        }
        catch (Exception e) when (e is RpcException or InvalidOperationException or IOException or OperationCanceledException) { return false; }
    }

    /// <summary>Ends the request stream: the server sees that no more messages come.</summary>
    public async Task CompleteAsync()
    {
        try { await call.RequestStream.CompleteAsync(); }
        catch (Exception e) when (e is RpcException or InvalidOperationException or IOException or OperationCanceledException) { }
    }

    /// <summary>The response messages as JSON as they arrive; ends when the server ends the call, with or without an error.</summary>
    public async IAsyncEnumerable<string> ReadAllAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        while (true)
        {
            byte[] next;
            try
            {
                if (!await call.ResponseStream.MoveNext(ct)) yield break;
                next = call.ResponseStream.Current;
            }
            catch (RpcException e)
            {
                failure = e.Status;
                yield break;
            }
            string json;
            try { json = DynamicProtoCodec.ToJson(method.OutputType, next); }
            catch (FormatException e) { json = $"/* could not read this message: {e.Message} */"; }
            yield return json;
        }
    }

    /// <summary>The status, headers and trailers once the call has ended; <paramref name="messages"/> are those read.</summary>
    public async Task<GrpcResult> FinishAsync(IReadOnlyList<string> messages)
    {
        Metadata? headers = null;
        try { headers = await call.ResponseHeadersAsync; }
        catch (RpcException e) { failure ??= e.Status; }
        var status = failure ?? call.GetStatus();
        Metadata? trailers = null;
        try { trailers = call.GetTrailers(); }
        catch (InvalidOperationException) { }
        stopwatch.Stop();
        var detail = status.Detail == "" && status.DebugException is { } ex ? ex.Message : status.Detail;
        return new GrpcResult(status.StatusCode, detail, GrpcCaller.Pairs(headers), GrpcCaller.Pairs(trailers), messages, stopwatch.ElapsedMilliseconds);
    }

    public ValueTask DisposeAsync()
    {
        call.Dispose();
        channel.Dispose();
        return ValueTask.CompletedTask;
    }
}
