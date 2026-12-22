using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ghostman.Core.GraphQL;

/// <summary>
/// Reads the <c>multipart/mixed</c> answer to a query with <c>@defer</c> or <c>@stream</c> and merges the parts into the
/// one result they stand for (ADR 0094). Knows both shapes in use: parts that carry their <c>path</c> (deferSpec=20220824)
/// and parts that point at a <c>pending</c> entry by <c>id</c>.
/// </summary>
public static class GraphQLIncremental
{
    static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static readonly JsonDocumentOptions Deep = new() { MaxDepth = 256 };

    /// <summary>The boundary when this is a multipart/mixed response; null otherwise.</summary>
    public static string? Boundary(MediaTypeHeaderValue? type) =>
        type?.MediaType?.Equals("multipart/mixed", StringComparison.OrdinalIgnoreCase) == true
            ? type.Parameters.FirstOrDefault(p => p.Name.Equals("boundary", StringComparison.OrdinalIgnoreCase))?.Value?.Trim('"') ?? "-"
            : null;

    /// <summary>The merged result as UTF-8 JSON. Each part is reported as it arrives. When someone is watching, a stop or a
    /// lost connection after the first part keeps what is there and is reported as the end; otherwise it is an error.</summary>
    public static async Task<byte[]> ReadAsync(Stream stream, string boundary, Action<StreamEvent>? progress, CancellationToken ct)
    {
        JsonObject? result = null;
        var pending = new Dictionary<string, List<JsonNode?>>();
        try
        {
            await foreach (var part in Parts(stream, boundary, ct))
            {
                if (string.IsNullOrWhiteSpace(part)) continue;
                JsonObject json;
                try { json = JsonNode.Parse(part, null, Deep) as JsonObject ?? throw new JsonException(); }
                catch (JsonException) { throw new IOException("A part of the multipart answer is not a JSON object."); }
                progress?.Invoke(new(StreamEventKind.Message, part, DateTime.Now));
                Merge(ref result, json, pending);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException && result != null && progress != null)
        {
            progress(new(StreamEventKind.Closed, e is IOException ? e.Message : "Stopped before the last part.", DateTime.Now));
        }
        return Encoding.UTF8.GetBytes((result ?? []).ToJsonString(Plain));
    }

    static void Merge(ref JsonObject? result, JsonObject part, Dictionary<string, List<JsonNode?>> pending)
    {
        foreach (var p in part["pending"] as JsonArray ?? [])
            if (p is JsonObject o && o["id"] is { } id) pending[id.ToString()] = [.. o["path"] as JsonArray ?? []];

        if (result == null)
        {
            result = [];
            foreach (var (key, value) in part)
                if (key is not ("hasNext" or "pending" or "incremental" or "completed")) result[key] = value?.DeepClone();
        }
        else
        {
            AddErrors(result, part["errors"]);
            Extend(result, part["extensions"]);
        }

        foreach (var item in part["incremental"] as JsonArray ?? [])
        {
            if (item is not JsonObject change) continue;
            var byId = change["id"] is { } id && pending.TryGetValue(id.ToString(), out var known) ? known : null;
            List<JsonNode?> path = [.. byId ?? [], .. (byId == null ? change["path"] : change["subPath"]) as JsonArray ?? []];
            if (change["items"] is JsonArray items)
            {
                // By path, the last step is the position of the first item; by id, the items go at the end.
                int? from = byId == null && path.Count > 0 && path[^1] is JsonValue v && v.TryGetValue(out int i) ? i : null;
                if (from != null) path.RemoveAt(path.Count - 1);
                if (Find(result["data"], path) is JsonArray list)
                    foreach (var x in items)
                        if (from is { } n && n < list.Count) { list[n] = x?.DeepClone(); from++; }
                        else { list.Add(x?.DeepClone()); if (from != null) from++; }
            }
            else if (change["data"] is JsonObject data && Find(result["data"], path) is JsonObject target) DeepMerge(target, data);
            AddErrors(result, change["errors"]);
            Extend(result, change["extensions"]);
        }
        foreach (var done in part["completed"] as JsonArray ?? []) AddErrors(result, (done as JsonObject)?["errors"]);
    }

    static JsonNode? Find(JsonNode? at, IEnumerable<JsonNode?> path)
    {
        foreach (var step in path)
            at = at switch
            {
                JsonArray list when step is JsonValue v && v.TryGetValue(out int i) && i >= 0 && i < list.Count => list[i],
                JsonObject o when step != null => o[step.ToString()],
                _ => null,
            };
        return at;
    }

    static void DeepMerge(JsonObject target, JsonObject from)
    {
        foreach (var (key, value) in from)
            if (value is JsonObject inner && target[key] is JsonObject existing) DeepMerge(existing, inner);
            else if (value is JsonArray items && target[key] is JsonArray list && items.Count == list.Count)
                for (var i = 0; i < items.Count; i++)
                    if (items[i] is JsonObject x && list[i] is JsonObject y) DeepMerge(y, x); else list[i] = items[i]?.DeepClone();
            else target[key] = value?.DeepClone();
    }

    static void AddErrors(JsonObject result, JsonNode? errors)
    {
        if (errors is not JsonArray { Count: > 0 } list) return;
        if (result["errors"] is not JsonArray all) result["errors"] = all = [];
        foreach (var e in list) all.Add(e?.DeepClone());
    }

    static void Extend(JsonObject result, JsonNode? extensions)
    {
        if (extensions is not JsonObject more) return;
        if (result["extensions"] is JsonObject all) DeepMerge(all, more); else result["extensions"] = more.DeepClone();
    }

    /// <summary>The text of each part, as soon as the boundary after it is in: servers send that at once, so a part is not held back by the next.</summary>
    static async IAsyncEnumerable<string> Parts(Stream stream, string boundary, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var delimiter = Encoding.ASCII.GetBytes("\r\n--" + boundary);
        var data = new byte[32 * 1024];
        data[0] = (byte)'\r';   // the first boundary has no line break before it
        data[1] = (byte)'\n';
        int length = 2, searched = 0;
        var first = true;
        while (true)
        {
            var at = data.AsSpan(searched, length - searched).IndexOf(delimiter);
            if (at >= 0)
            {
                at += searched;
                if (!first) yield return Content(data.AsSpan(0, at));
                first = false;
                data.AsSpan(at + delimiter.Length, length - at - delimiter.Length).CopyTo(data);
                length -= at + delimiter.Length;
                searched = 0;
                continue;
            }
            if (!first && length >= 2 && data[0] == '-' && data[1] == '-') yield break;   // --boundary-- : the end
            searched = Math.Max(0, length - delimiter.Length);
            if (length > GraphQLStream.MaxMessageBytes) throw new IOException("A part of the multipart answer is larger than 16 MB.");
            if (length == data.Length) Array.Resize(ref data, data.Length * 2);
            var read = await stream.ReadAsync(data.AsMemory(length), ct);
            if (read == 0)
            {
                if (first) throw new IOException("The multipart answer has no parts.");
                if (Content(data.AsSpan(0, length)) is { Length: > 0 } rest) yield return rest;   // the closing boundary never came
                yield break;
            }
            length += read;
        }

        static string Content(ReadOnlySpan<byte> part)
        {
            var headers = part.IndexOf("\r\n\r\n"u8);
            return headers < 0 ? "" : Encoding.UTF8.GetString(part[(headers + 4)..]).Trim();
        }
    }
}
