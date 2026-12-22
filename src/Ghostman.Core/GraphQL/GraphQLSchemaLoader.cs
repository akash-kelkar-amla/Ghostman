using System.Text.Json;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;

namespace Ghostman.Core.GraphQL;

/// <summary>Gets a request's schema: from the server by introspection, from a file the user picked, or from a URL (ADR 0094).</summary>
public static class GraphQLSchemaLoader
{
    const long MaxFile = 64 * 1024 * 1024;

    /// <summary>What identifies the schema of <paramref name="r"/> in a cache.</summary>
    public static string Key(RequestDef r, EnvironmentSet? env) =>
        r.GraphQLSchemaSource is { } source ? "source:" + VariableResolver.Resolve(source, env).Trim() : "introspection:" + VariableResolver.Resolve(r.Url, env).Trim();

    public static bool IsUrl(string source) =>
        source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || source.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Loads the schema. <paramref name="r"/> carries the auth it is sent with (its own or inherited). Throws
    /// <see cref="FormatException"/> with a message for the user when it cannot.
    /// </summary>
    public static async Task<GraphQLSchema> LoadAsync(RequestExecutor executor, RequestDef r, EnvironmentSet? env, RequestSettings settings, CancellationToken ct = default)
    {
        if (r.GraphQLSchemaSource is { } raw)
        {
            var source = VariableResolver.Resolve(raw, env).Trim();
            if (!IsUrl(source)) return FromFile(source, settings);
            // Another address: the request's auth and headers are not for it.
            var fetched = await executor.ExecuteAsync(new RequestDef { Url = source, Auth = new() { Type = AuthType.None } }, null, settings, ct);
            if (!fetched.IsHttpResponse) throw new FormatException(fetched.Error ?? "The schema URL did not answer.");
            if (fetched.Status is < 200 or > 299) throw new FormatException($"The schema URL answered {fetched.Status}.");
            return GraphQLSchema.Read(fetched.Body);
        }

        var ask = r.Clone();
        ask.Method = "POST";
        ask.BodyType = BodyType.GraphQL;
        ask.GraphQLVariables = ask.GraphQLOperation = null;
        ask.GraphQLPersisted = false;
        ask.GraphQLFiles.Clear();
        ask.GraphQLQuery = Full;
        var answer = await executor.ExecuteAsync(ask, env, settings, ct);
        if (answer.IsHttpResponse && !HasSchema(answer.Body))
        {
            ask.GraphQLQuery = Basic;   // a server older than @oneOf and deprecated arguments refuses the full query
            var second = await executor.ExecuteAsync(ask, env, settings, ct);
            if (HasSchema(second.Body)) answer = second;
        }
        if (!answer.IsHttpResponse) throw new FormatException(answer.Error ?? "The server did not answer.");
        if (!HasSchema(answer.Body))
            throw new FormatException(FirstError(answer.Body) is { } error ? $"The server refused introspection: {error}" : $"The server answered {answer.Status} without a schema.");
        return GraphQLSchema.FromIntrospection(answer.Body);
    }

    static GraphQLSchema FromFile(string path, RequestSettings settings)
    {
        // A path that came with an imported or synced request is not read until the user picks it here (ADR 0084).
        if (!ChosenFiles.IsChosen(path, settings)) throw new FormatException($"The schema file '{path}' was not chosen on this computer. Choose it again with Use file.");
        try
        {
            if (new FileInfo(path).Length > MaxFile) throw new FormatException("The schema file is larger than 64 MB.");
            return GraphQLSchema.Read(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { throw new FormatException(e.Message, e); }
    }

    static bool HasSchema(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body, new() { MaxDepth = 128 });
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("__schema", out var s) && s.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }

    static string? FirstError(string body) => GraphQLErrors.Read(body).FirstOrDefault();

    static string Query(string inputs, string args, string type) => $$"""
        query IntrospectionQuery {
          __schema {
            queryType { name }
            mutationType { name }
            subscriptionType { name }
            types { ...FullType }
            directives { name description locations args{{args}} { ...InputValue } }
          }
        }
        fragment FullType on __Type {
          kind name description{{type}}
          fields(includeDeprecated: true) { name description args{{args}} { ...InputValue } type { ...TypeRef } isDeprecated deprecationReason }
          inputFields{{args}} { ...InputValue }
          interfaces { name }
          enumValues(includeDeprecated: true) { name description isDeprecated deprecationReason }
          possibleTypes { name }
        }
        fragment InputValue on __InputValue { name description type { ...TypeRef } defaultValue{{inputs}} }
        fragment TypeRef on __Type {
          kind name
          ofType { kind name ofType { kind name ofType { kind name ofType { kind name ofType { kind name ofType { kind name ofType { kind name ofType { kind name } } } } } } } }
        }
        """;

    static readonly string Full = Query(" isDeprecated deprecationReason", "(includeDeprecated: true)", " isOneOf");
    static readonly string Basic = Query("", "", "");
}

/// <summary>The messages of a GraphQL response's <c>errors</c>; a GraphQL server reports most failures with HTTP 200.</summary>
public static class GraphQLErrors
{
    public static IReadOnlyList<string> Read(string body)
    {
        if (!body.Contains("\"errors\"", StringComparison.Ordinal)) return [];
        try
        {
            using var doc = JsonDocument.Parse(body, new() { MaxDepth = 128 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array) return [];
            return [.. errors.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : e.ToString())];
        }
        catch (JsonException) { return []; }
    }
}
