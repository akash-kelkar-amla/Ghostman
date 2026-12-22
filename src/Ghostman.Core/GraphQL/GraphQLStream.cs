using System.Text;
using System.Text.Json;
using Ghostman.Core.Http;

namespace Ghostman.Core.GraphQL;

public enum StreamEventKind { Connected, Message, Error, Closed }

/// <summary>Something that happened on an open stream, reported while the send is still running (ADR 0094).</summary>
public sealed record StreamEvent(StreamEventKind Kind, string Text, DateTime At);

/// <summary>Collects the messages of a subscription: reports each one and builds the response body, a JSON array of them.</summary>
sealed class GraphQLStream(Action<StreamEvent>? progress)
{
    public const int MaxMessages = 10_000;
    public const int MaxMessageBytes = 16 * 1024 * 1024;
    const long MaxTotal = 64L * 1024 * 1024;   // characters kept in all

    readonly StringBuilder body = new("[");

    public int Count { get; private set; }

    /// <summary>Why nothing more is taken in; null while there is room.</summary>
    public string? Full { get; private set; }

    public void Report(StreamEventKind kind, string text) => progress?.Invoke(new(kind, text, DateTime.Now));

    public void Add(StreamEventKind kind, string json)
    {
        try { using var _ = JsonDocument.Parse(json, new() { MaxDepth = 256 }); }
        catch (JsonException) { json = ReadableJson.Serialize(json); }   // not JSON: kept as a string, so the body stays valid
        body.Append(Count++ == 0 ? "\n" : ",\n").Append(json);
        Report(kind, json);
        if (Count >= MaxMessages) Full = $"Stopped: {MaxMessages:N0} messages were received, which is as many as Ghostman keeps.";
        else if (body.Length >= MaxTotal) Full = "Stopped: 64 MB of messages were received, which is as much as Ghostman keeps.";
    }

    public ResponseResult Finish(string how, int status, string reason, string headers, long elapsedMs)
    {
        Report(StreamEventKind.Closed, how);
        var text = body.Append(Count == 0 ? "]" : "\n]").ToString();
        return new(status, reason, elapsedMs, Encoding.UTF8.GetByteCount(text), headers, text, null, Streamed: true);
    }
}
