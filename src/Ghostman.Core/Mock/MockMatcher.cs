using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.GraphQL;
using Ghostman.Core.Models;

namespace Ghostman.Core.Mock;

/// <summary>A compiled route built from a <see cref="RequestDef"/> that has at least one saved response (ADR 0081).</summary>
public sealed record MockRoute(
    string Method,
    string Path,
    string[] Segments,
    Dictionary<string, string> Query,
    RequestDef Request)
{
    /// <summary>What a GraphQL request asks for; null for any other (ADR 0094).</summary>
    public MockGraphQL? GraphQL { get; } = Request.IsGraphQL ? MockGraphQL.Of(Request.GraphQLQuery, Request.GraphQLOperation, Request.GraphQLVariables) : null;
}

/// <summary>The part of a GraphQL request that tells it from the others sent to the same address.</summary>
public sealed record MockGraphQL(string? Operation, string Query, JsonNode? Variables)
{
    // The fields the operation starts with; null when that cannot be told (no text, or a fragment).
    HashSet<string>? Roots { get; init; }

    public static MockGraphQL Of(string? query, string? operation, string? variables)
    {
        JsonNode? values = null;
        try { values = string.IsNullOrWhiteSpace(variables) ? null : JsonNode.Parse(variables, null, GraphQLValidator.NoRepeats); }
        catch (JsonException) { }   // {{variables}} outside quotes: not compared
        query ??= "";
        var name = GraphQLDocuments.Chosen(query, operation)?.Name;
        if (string.IsNullOrEmpty(name)) name = operation;   // a persisted query comes without its text
        return new(string.IsNullOrEmpty(name) ? null : name, GraphQLDocuments.Prettify(query, 2).Text.Trim(), values) { Roots = GraphQLQueryEdits.RootFields(query, operation) };
    }

    /// <summary>From a JSON or multipart (upload) body, or from the query string of a GET; null when it is not GraphQL.</summary>
    internal static MockGraphQL? Read(string? body, Dictionary<string, string> query)
    {
        if (string.IsNullOrEmpty(body))
            return query.ContainsKey("query") || query.ContainsKey("operationName")
                ? Of(query.GetValueOrDefault("query"), query.GetValueOrDefault("operationName"), query.GetValueOrDefault("variables")) : null;
        var start = body.IndexOf('{');   // in an upload the JSON is the first part, after its headers
        if (start < 0) return null;
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(body[start..]));
            using var doc = JsonDocument.ParseValue(ref reader);
            string? Text(string name) => doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : null;
            return Text("query") == null && Text("operationName") == null ? null : Of(Text("query"), Text("operationName"), Text("variables"));
        }
        catch (JsonException) { return null; }
    }

    /// <summary>How well a request fits this route: -1 when it runs another operation, which the names tell, or else the fields it starts with.</summary>
    internal int Score(MockGraphQL? asked)
    {
        if (asked == null) return 0;
        if (Operation != null && asked.Operation != null && Operation != asked.Operation) return -1;
        var named = Operation != null && Operation == asked.Operation;
        var roots = Roots != null && asked.Roots != null && Roots.Overlaps(asked.Roots);
        if (!named && !roots && Roots != null && asked.Roots != null) return -1;
        var score = (named ? 8 : 0) + (Query != "" && Query == asked.Query ? 4 : 0) + (roots ? 2 : 0);
        return score > 0 && JsonNode.DeepEquals(Variables, asked.Variables) ? score + 1 : score;
    }
}

/// <summary>Result of matching an incoming request against a collection's mock routes.</summary>
public sealed record MockMatchResult(MockRoute Route, SavedResponse Response);

/// <summary>Matches incoming HTTP requests against a collection's saved responses (ADR 0081).</summary>
public static class MockMatcher
{
    public const string ResponseNameHeader = "x-mock-response-name";
    public const string ResponseCodeHeader = "x-mock-response-code";

    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Builds mock routes for every request in <paramref name="collection"/> with at least one saved response.</summary>
    public static IReadOnlyList<MockRoute> BuildRoutes(Collection collection)
    {
        var routes = new List<MockRoute>();
        foreach (var req in collection.Requests)
        {
            if (req.SavedResponses.Count == 0) continue;
            var (path, query) = ParseRequestUrl(req);
            var segments = SplitSegments(path);
            var method = string.IsNullOrWhiteSpace(req.Method) ? "GET" : req.Method.Trim().ToUpperInvariant();
            routes.Add(new MockRoute(method, path, segments, query, req));
        }
        return routes;
    }

    /// <summary>
    /// Matches method + path (+ query tie-breaking) against <paramref name="routes"/>.
    /// Ordering (ADR 0081): method + exact path, then method + wildcard path (fewest wildcards), then the GraphQL operation
    /// in <paramref name="body"/> (ADR 0094: they all share one path), then best query match.
    /// </summary>
    public static MockMatchResult? Match(
        IReadOnlyList<MockRoute> routes,
        string method,
        string rawPath,
        IReadOnlyDictionary<string, string>? queryParams = null,
        IReadOnlyDictionary<string, string>? headers = null,
        string? body = null)
    {
        var normMethod = method.Trim().ToUpperInvariant();
        var (path, parsedQuery) = SplitPathAndQuery(rawPath);
        var incomingSegments = SplitSegments(path);
        var query = MergeQuery(parsedQuery, queryParams);

        MockRoute? best = null;
        int bestWildcards = int.MaxValue;
        int bestQueryScore = -1;
        var asked = routes.Any(r => r.GraphQL != null) ? MockGraphQL.Read(body, query) : null;

        foreach (var route in routes)
        {
            if (!string.Equals(route.Method, normMethod, StringComparison.OrdinalIgnoreCase)) continue;
            if (route.Segments.Length != incomingSegments.Length) continue;

            var wildcards = 0;
            var matched = true;
            for (var i = 0; i < route.Segments.Length; i++)
            {
                var pattern = route.Segments[i];
                if (IsWildcardSegment(pattern))
                {
                    wildcards++;
                }
                else if (!string.Equals(pattern, incomingSegments[i], StringComparison.OrdinalIgnoreCase))
                {
                    matched = false;
                    break;
                }
            }
            if (!matched) continue;

            var operationScore = route.GraphQL?.Score(asked) ?? 0;
            if (operationScore < 0) continue;
            var queryScore = operationScore * 1000 + ScoreQuery(route.Query, query);   // the operation comes first
            if (wildcards < bestWildcards || (wildcards == bestWildcards && queryScore > bestQueryScore))
            {
                best = route;
                bestWildcards = wildcards;
                bestQueryScore = queryScore;
            }
        }

        if (best == null) return null;
        var response = SelectResponse(best.Request.SavedResponses, headers);
        return response == null ? null : new MockMatchResult(best, response);
    }

    /// <summary>
    /// Selects which saved response to return (ADR 0081):
    /// x-mock-response-name header, else x-mock-response-code header, else first 2xx, else first.
    /// </summary>
    public static SavedResponse? SelectResponse(
        IReadOnlyList<SavedResponse> responses,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        if (responses.Count == 0) return null;

        if (headers != null)
        {
            var wantedName = GetHeader(headers, ResponseNameHeader);
            if (!string.IsNullOrWhiteSpace(wantedName))
            {
                var byName = responses.FirstOrDefault(r => string.Equals(r.Name, wantedName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (byName != null) return byName;
            }

            var wantedCode = GetHeader(headers, ResponseCodeHeader);
            if (!string.IsNullOrWhiteSpace(wantedCode) && int.TryParse(wantedCode.Trim(), out var code))
            {
                var byCode = responses.FirstOrDefault(r => r.Status == code);
                if (byCode != null) return byCode;
            }
        }

        return responses.FirstOrDefault(r => r.Status >= 200 && r.Status < 300) ?? responses[0];
    }

    /// <summary>Builds the JSON 404 body listing all routes known to the mock server (ADR 0081).</summary>
    public static string NotFoundJson(IReadOnlyList<MockRoute> routes)
    {
        var payload = new
        {
            error = "No matching mock route.",
            routes = routes.Select(r => new
            {
                method = r.Method,
                path = r.Path,
                name = r.Request.Name,
                responses = r.Request.SavedResponses.Select(s => new { name = s.Name, status = s.Status }).ToList()
            }).ToList()
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    /// <summary>Parses a request URL into a normalized path (leading `/` and no host/`{{var}}` base) and query dictionary.</summary>
    public static (string Path, Dictionary<string, string> Query) ParseRequestUrl(RequestDef req)
    {
        var url = (req.Url ?? "").Trim();
        var hash = url.IndexOf('#');
        if (hash >= 0) url = url[..hash];

        var (pathPart, query) = SplitPathAndQuery(url);

        // Merge enabled Params rows so routes defined via the Params table participate in tie-breaking.
        foreach (var p in req.Params)
        {
            if (p.Enabled && !string.IsNullOrEmpty(p.Key))
                query[p.Key] = p.Value ?? "";
        }

        // Strip scheme + authority (http://host:port/...)
        var schemeIdx = pathPart.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx >= 0)
        {
            var afterScheme = pathPart[(schemeIdx + 3)..];
            var slash = afterScheme.IndexOf('/');
            pathPart = slash >= 0 ? afterScheme[slash..] : "/";
        }
        // Strip leading {{baseUrl}} (or {{host}}:port) prefix
        else if (pathPart.StartsWith("{{", StringComparison.Ordinal))
        {
            var slash = pathPart.IndexOf('/');
            if (slash >= 0) pathPart = pathPart[slash..];
            else pathPart = "/";
        }

        if (!pathPart.StartsWith('/')) pathPart = "/" + pathPart;
        return (pathPart, query);
    }

    static (string Path, Dictionary<string, string> Query) SplitPathAndQuery(string raw)
    {
        var hash = raw.IndexOf('#');
        if (hash >= 0) raw = raw[..hash];

        var q = raw.IndexOf('?');
        var path = q < 0 ? raw : raw[..q];
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (q >= 0 && q + 1 < raw.Length)
        {
            foreach (var pair in raw[(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                if (eq < 0)
                    query[Uri.UnescapeDataString(pair)] = "";
                else
                    query[Uri.UnescapeDataString(pair[..eq])] = Uri.UnescapeDataString(pair[(eq + 1)..]);
            }
        }
        return (path, query);
    }

    static string[] SplitSegments(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    static bool IsWildcardSegment(string segment) =>
        segment.StartsWith(':') ||
        (segment.StartsWith("{{", StringComparison.Ordinal) && segment.EndsWith("}}", StringComparison.Ordinal));

    static Dictionary<string, string> MergeQuery(Dictionary<string, string> parsed, IReadOnlyDictionary<string, string>? extra)
    {
        if (extra == null || extra.Count == 0) return parsed;
        foreach (var (k, v) in extra)
            parsed[k] = v;
        return parsed;
    }

    static int ScoreQuery(Dictionary<string, string> routeQuery, Dictionary<string, string> incomingQuery)
    {
        if (routeQuery.Count == 0 || incomingQuery.Count == 0) return 0;
        var score = 0;
        foreach (var (k, v) in routeQuery)
        {
            if (!incomingQuery.TryGetValue(k, out var incomingVal)) continue;
            score += string.Equals(v, incomingVal, StringComparison.Ordinal) ? 2 : 1;
        }
        return score;
    }

    static string? GetHeader(IReadOnlyDictionary<string, string> headers, string name)
    {
        if (headers.TryGetValue(name, out var direct)) return direct;
        foreach (var (k, v) in headers)
            if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) return v;
        return null;
    }
}
