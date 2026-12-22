using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;

namespace Ghostman.Core.GraphQL;

/// <summary>How a persisted query is sent (ADR 0094): its hash alone, the hash with the query, or the query alone for a server without persisted queries.</summary>
public enum GraphQLPersistStep { HashOnly, HashAndQuery, QueryOnly }

/// <summary>What a GraphQL request sends to the server, its {{variables}} filled in: the parts of the JSON body, a GET URL or a subscribe message.</summary>
public sealed class GraphQLPayload
{
    // As typed: no \u0022 for a quote inside the query.
    static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    readonly JsonObject json;

    /// <summary>The files as (path in the variables, file), in row order.</summary>
    public IReadOnlyList<(string Path, string File)> Files { get; }

    GraphQLPayload(JsonObject json, List<(string, string)> files) => (this.json, Files) = (json, files);

    public string Json => json.ToJsonString(Plain);

    /// <summary>Null when neither a query nor variables are typed. Throws <see cref="InvalidOperationException"/> when the variables are not JSON.</summary>
    public static GraphQLPayload? Of(RequestDef r, EnvironmentSet? env, GraphQLPersistStep step = GraphQLPersistStep.HashAndQuery)
    {
        var query = VariableResolver.Resolve(r.GraphQLQuery ?? "", env);
        var variables = VariableResolver.Resolve(r.GraphQLVariables ?? "", env);
        if (string.IsNullOrWhiteSpace(query) && string.IsNullOrWhiteSpace(variables)) return null;

        var json = new JsonObject();
        if (!r.GraphQLPersisted || step != GraphQLPersistStep.HashOnly) json["query"] = query;
        if (OperationName(r, env, query) is { } name) json["operationName"] = name;
        if (!string.IsNullOrWhiteSpace(variables))
            try { json["variables"] = JsonNode.Parse(variables); }
            catch (JsonException ex) { throw new InvalidOperationException($"GraphQL variables must be valid JSON: {ex.Message}"); }

        var files = r.GraphQLFiles.Where(f => f.Enabled && f.Key.Trim() != "")
            .Select(f => (Path: PathOf(VariableResolver.Resolve(f.Key, env)), File: VariableResolver.Resolve(f.Value, env))).ToList();
        foreach (var (path, _) in files) SetNull(json, path);

        if (r.GraphQLPersisted && step != GraphQLPersistStep.QueryOnly)
            json["extensions"] = new JsonObject
            {
                ["persistedQuery"] = new JsonObject { ["version"] = 1, ["sha256Hash"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(query))) },
            };
        return new(json, files);
    }

    /// <summary>True when a send of <paramref name="r"/> opens a subscription.</summary>
    public static bool IsSubscription(RequestDef r, EnvironmentSet? env) =>
        r.IsGraphQL && GraphQLDocuments.Chosen(VariableResolver.Resolve(r.GraphQLQuery ?? "", env), VariableResolver.Resolve(r.GraphQLOperation ?? "", env))?.Type == "subscription";

    // A name that is no longer in the query is left out: the server would refuse it, and the user has already renamed it.
    static string? OperationName(RequestDef r, EnvironmentSet? env, string query)
    {
        if (r.GraphQLOperation == null) return null;
        var name = VariableResolver.Resolve(r.GraphQLOperation, env);
        return GraphQLDocuments.Operations(query).Any(o => o.Name == name) ? name : null;
    }

    static string PathOf(string typed)
    {
        var path = typed.Trim().TrimStart('$');
        return path.StartsWith("variables.", StringComparison.Ordinal) ? path : "variables." + path;
    }

    /// <summary>The query string of a GET (GraphQL over HTTP): each part of the body as a parameter.</summary>
    public string ToQueryString() =>
        string.Join('&', json.Where(p => p.Value != null).Select(p =>
            // Not RequestBuilder.QueryPart: that keeps + and %41 as typed, which would change the query's text.
            p.Key + "=" + Uri.EscapeDataString(p.Value is JsonValue v && v.TryGetValue(out string? text) ? text : p.Value!.ToJsonString(Plain))));

    /// <summary>The "map" part of the GraphQL multipart request spec: file part name to the variable it fills.</summary>
    public string FileMap => new JsonObject(Files.Select((f, i) => KeyValuePair.Create(i.ToString(), (JsonNode?)new JsonArray(f.Path)))).ToJsonString(Plain);

    // The spec wants null where each file goes. Missing objects and lists on the way are made.
    static void SetNull(JsonObject root, string path)
    {
        var steps = path.Split('.');
        JsonNode at = root;
        for (var i = 0; i < steps.Length; i++)
        {
            var last = i == steps.Length - 1;
            JsonNode? Next() => last ? null : IsIndex(steps[i + 1]) ? new JsonArray() : new JsonObject();
            if (at is JsonArray list)
            {
                if (!IsIndex(steps[i])) throw new InvalidOperationException($"The file path \"{path}\" does not fit the variables: \"{steps[i]}\" is not a list position.");
                var index = int.Parse(steps[i]);
                while (list.Count <= index) list.Add(null);
                if (last) list[index] = null;
                else list[index] ??= Next();
                at = list[index]!;
            }
            else if (at is JsonObject o)
            {
                if (last) o[steps[i]] = null;
                else o[steps[i]] ??= Next();
                at = o[steps[i]]!;
            }
            else throw new InvalidOperationException($"The file path \"{path}\" does not fit the variables.");
        }
    }

    static bool IsIndex(string step) => step.Length is > 0 and <= 3 && step.All(char.IsAsciiDigit);
}
