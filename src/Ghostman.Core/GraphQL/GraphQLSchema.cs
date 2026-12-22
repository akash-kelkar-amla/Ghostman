using System.Text.Json;
using GraphQLParser;
using GraphQLParser.AST;
using GraphQLParser.Exceptions;

namespace Ghostman.Core.GraphQL;

public enum GqlKind { Scalar, Object, Interface, Union, Enum, Input }

/// <summary>A type as a field or argument uses it: a named type, or a list of <see cref="Item"/>; Required is the "!".</summary>
public sealed record GqlTypeRef(string Name, GqlTypeRef? Item, bool Required)
{
    /// <summary>The named type inside every list.</summary>
    public string Named => Item?.Named ?? Name;
    public override string ToString() => (Item == null ? Name : $"[{Item}]") + (Required ? "!" : "");
}

/// <summary>An argument, or a field of an input type. Default is its GraphQL text, null when it has none.</summary>
public sealed record GqlInput(string Name, GqlTypeRef Type, string? Default, string? Description, string? Deprecated)
{
    public bool MustBeGiven => Type.Required && Default == null;
    public override string ToString() => $"{Name}: {Type}" + (Default == null ? "" : $" = {Default}");
}

public sealed record GqlField(string Name, IReadOnlyList<GqlInput> Args, GqlTypeRef Type, string? Description, string? Deprecated)
{
    public override string ToString() => Name + (Args.Count == 0 ? "" : $"({string.Join(", ", Args)})") + $": {Type}";
}

public sealed record GqlEnumValue(string Name, string? Description, string? Deprecated);
public sealed record GqlDirective(string Name, IReadOnlyList<GqlInput> Args, IReadOnlyList<string> Locations, string? Description);

public sealed record GqlType(string Name, GqlKind Kind, string? Description, IReadOnlyList<GqlField> Fields, IReadOnlyList<GqlInput> Inputs,
    IReadOnlyList<GqlEnumValue> Values, IReadOnlyList<string> Interfaces, IReadOnlyList<string> PossibleTypes, bool IsOneOf)
{
    /// <summary>Object, interface or union: a field of this type needs a selection.</summary>
    public bool IsComposite => Kind is GqlKind.Object or GqlKind.Interface or GqlKind.Union;
    public GqlField? Field(string name) => Fields.FirstOrDefault(f => f.Name == name);
}

/// <summary>A GraphQL schema read from an introspection result or from SDL text (ADR 0094); both give the same model.</summary>
public sealed class GraphQLSchema
{
    static readonly string[] BuiltInScalars = ["String", "Int", "Float", "Boolean", "ID"];

    readonly Dictionary<string, GqlType> types;

    GraphQLSchema(IEnumerable<GqlType> types, string? query, string? mutation, string? subscription, IReadOnlyList<GqlDirective> directives)
    {
        this.types = types.GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First());
        (Query, Mutation, Subscription, Directives) = (query, mutation, subscription, directives);
    }

    public string? Query { get; }
    public string? Mutation { get; }
    public string? Subscription { get; }
    public IReadOnlyList<GqlDirective> Directives { get; }

    /// <summary>The schema's own types by name, without the introspection types.</summary>
    public IEnumerable<GqlType> Types => types.Values.Where(t => !t.Name.StartsWith("__", StringComparison.Ordinal)).OrderBy(t => t.Name, StringComparer.Ordinal);

    public GqlType? Type(string? name) => name != null && types.TryGetValue(name, out var type) ? type : null;

    /// <summary>The root type of "query", "mutation" or "subscription"; null when the schema has none.</summary>
    public GqlType? Root(string operation) => Type(operation switch { "mutation" => Mutation, "subscription" => Subscription, _ => Query });

    /// <summary>Reads introspection JSON (with or without the "data" around it) or SDL. Throws <see cref="FormatException"/> with the reason.</summary>
    public static GraphQLSchema Read(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new FormatException("The schema is empty.");
        return text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith('{') ? FromIntrospection(text) : FromSdl(text);
    }

    public static GraphQLSchema FromIntrospection(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('\uFEFF'), new() { MaxDepth = 128 });
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object) root = data;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("__schema", out var schema) || schema.ValueKind != JsonValueKind.Object)
                throw new FormatException("This JSON is not an introspection result: it has no __schema.");
            return new(Items(schema, "types").Select(JsonType).ToList(), RootName("queryType"), RootName("mutationType"), RootName("subscriptionType"),
                Items(schema, "directives").Select(d => new GqlDirective(Str(d, "name") ?? "", Inputs(d, "args"),
                    d.TryGetProperty("locations", out var l) && l.ValueKind == JsonValueKind.Array ? [.. l.EnumerateArray().Select(x => x.ToString())] : [], Str(d, "description"))).ToList());

            string? RootName(string property) => schema.TryGetProperty(property, out var t) && t.ValueKind == JsonValueKind.Object ? Str(t, "name") : null;
        }
        catch (JsonException e) { throw new FormatException($"The schema is not valid JSON: {e.Message}", e); }
    }

    static IEnumerable<JsonElement> Items(JsonElement owner, string property) =>
        owner.TryGetProperty(property, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object) : [];

    static string? Str(JsonElement e, string property) =>
        e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    static bool True(JsonElement e, string property) => e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.True;
    static string? Deprecation(JsonElement e) => True(e, "isDeprecated") ? Str(e, "deprecationReason") ?? "No longer supported" : null;

    static GqlType JsonType(JsonElement t) => new(Str(t, "name") ?? "",
        Str(t, "kind") switch
        {
            "OBJECT" => GqlKind.Object, "INTERFACE" => GqlKind.Interface, "UNION" => GqlKind.Union,
            "ENUM" => GqlKind.Enum, "INPUT_OBJECT" => GqlKind.Input, _ => GqlKind.Scalar,
        },
        Str(t, "description"),
        Items(t, "fields").Select(f => new GqlField(Str(f, "name") ?? "", Inputs(f, "args"), Ref(f), Str(f, "description"), Deprecation(f))).ToList(),
        Inputs(t, "inputFields"),
        Items(t, "enumValues").Select(v => new GqlEnumValue(Str(v, "name") ?? "", Str(v, "description"), Deprecation(v))).ToList(),
        Items(t, "interfaces").Select(i => Str(i, "name") ?? "").ToList(),
        Items(t, "possibleTypes").Select(i => Str(i, "name") ?? "").ToList(),
        True(t, "isOneOf"));

    static List<GqlInput> Inputs(JsonElement owner, string property) =>
        Items(owner, property).Select(a => new GqlInput(Str(a, "name") ?? "", Ref(a), Str(a, "defaultValue"), Str(a, "description"), Deprecation(a))).ToList();

    static GqlTypeRef Ref(JsonElement owner)
    {
        return owner.TryGetProperty("type", out var type) ? Read(type) : new("String", null, false);

        static GqlTypeRef Read(JsonElement t)
        {
            if (t.ValueKind != JsonValueKind.Object) throw new FormatException("The introspection result nests a type deeper than was asked for.");
            t.TryGetProperty("ofType", out var inner);
            return Str(t, "kind") switch
            {
                "NON_NULL" => Read(inner) with { Required = true },
                "LIST" => new("", Read(inner), false),
                _ => new(Str(t, "name") ?? "", null, false),
            };
        }
    }

    public static GraphQLSchema FromSdl(string sdl)
    {
        GraphQLDocument doc;
        try { doc = Parser.Parse(sdl.TrimStart('\uFEFF'), new ParserOptions { Ignore = IgnoreOptions.Comments }); }
        catch (GraphQLParserException e) { throw new FormatException($"The schema is not valid GraphQL (line {e.Location.Line}): {e.Description}", e); }

        var found = BuiltInScalars.ToDictionary(n => n, n => Empty(n, GqlKind.Scalar));
        var directives = new List<GqlDirective>
        {
            new("include", [Condition()], ["FIELD", "FRAGMENT_SPREAD", "INLINE_FRAGMENT"], "Included only when the argument is true."),
            new("skip", [Condition()], ["FIELD", "FRAGMENT_SPREAD", "INLINE_FRAGMENT"], "Skipped when the argument is true."),
        };
        string? query = null, mutation = null, subscription = null;
        var explicitRoots = false;

        // Definitions first, so an extension written above its type still finds it.
        foreach (var node in doc.Definitions.OrderBy(d => d.GetType().Name.EndsWith("Extension", StringComparison.Ordinal)))
            switch (node)
            {
                case GraphQLSchemaDefinition s: explicitRoots = true; Roots(s.OperationTypes); break;
                case GraphQLSchemaExtension s: Roots(s.OperationTypes); break;
                case GraphQLDirectiveDefinition d:
                    directives.RemoveAll(x => x.Name == d.Name.StringValue);
                    directives.Add(new(d.Name.StringValue, Inputs(d.Arguments), [.. d.Locations.Items.Select(l => LocationName(l.ToString()))], Text(d.Description)));
                    break;
                case GraphQLScalarTypeDefinition t: Add(t, GqlKind.Scalar); break;
                case GraphQLObjectTypeDefinition t: Add(t, GqlKind.Object, Fields(t.Fields), interfaces: Names(t.Interfaces)); break;
                case GraphQLInterfaceTypeDefinition t: Add(t, GqlKind.Interface, Fields(t.Fields), interfaces: Names(t.Interfaces)); break;
                case GraphQLUnionTypeDefinition t: Add(t, GqlKind.Union, possible: Names(t.Types)); break;
                case GraphQLEnumTypeDefinition t: Add(t, GqlKind.Enum, values: Values(t.Values)); break;
                case GraphQLInputObjectTypeDefinition t: Add(t, GqlKind.Input, inputs: Inputs(t.Fields), oneOf: Has(t.Directives, "oneOf")); break;
                case GraphQLObjectTypeExtension x: Extend(x, GqlKind.Object, t => t with { Fields = [.. t.Fields, .. Fields(x.Fields)], Interfaces = [.. t.Interfaces, .. Names(x.Interfaces)] }); break;
                case GraphQLInterfaceTypeExtension x: Extend(x, GqlKind.Interface, t => t with { Fields = [.. t.Fields, .. Fields(x.Fields)], Interfaces = [.. t.Interfaces, .. Names(x.Interfaces)] }); break;
                case GraphQLUnionTypeExtension x: Extend(x, GqlKind.Union, t => t with { PossibleTypes = [.. t.PossibleTypes, .. Names(x.Types)] }); break;
                case GraphQLEnumTypeExtension x: Extend(x, GqlKind.Enum, t => t with { Values = [.. t.Values, .. Values(x.Values)] }); break;
                case GraphQLInputObjectTypeExtension x: Extend(x, GqlKind.Input, t => t with { Inputs = [.. t.Inputs, .. Inputs(x.Fields)] }); break;
            }

        if (!explicitRoots)
        {
            query ??= found.ContainsKey("Query") ? "Query" : null;
            mutation ??= found.ContainsKey("Mutation") ? "Mutation" : null;
            subscription ??= found.ContainsKey("Subscription") ? "Subscription" : null;
        }
        if (query == null && mutation == null && subscription == null)
            throw new FormatException("This file has no Query, Mutation or Subscription type, so it is not a schema.");

        foreach (var type in found.Values.Where(t => t.Kind == GqlKind.Interface).ToList())
            found[type.Name] = type with { PossibleTypes = [.. found.Values.Where(o => o.Kind == GqlKind.Object && o.Interfaces.Contains(type.Name)).Select(o => o.Name)] };
        return new(found.Values, query, mutation, subscription, directives);

        static GqlInput Condition() => new("if", new("Boolean", null, true), null, null, null);
        static GqlType Empty(string name, GqlKind kind) => new(name, kind, null, [], [], [], [], [], false);

        void Roots(IEnumerable<GraphQLRootOperationTypeDefinition>? roots)
        {
            foreach (var r in roots ?? [])
                switch (r.Operation)
                {
                    case OperationType.Query: query = r.Type!.Name.StringValue; break;
                    case OperationType.Mutation: mutation = r.Type!.Name.StringValue; break;
                    default: subscription = r.Type!.Name.StringValue; break;
                }
        }

        void Add(GraphQLTypeDefinition node, GqlKind kind, List<GqlField>? fields = null, List<GqlInput>? inputs = null, List<GqlEnumValue>? values = null,
            List<string>? interfaces = null, List<string>? possible = null, bool oneOf = false) =>
            found[node.Name.StringValue] = new(node.Name.StringValue, kind, Text(node.Description), fields ?? [], inputs ?? [], values ?? [], interfaces ?? [], possible ?? [], oneOf);

        // A federated subgraph may extend a type it does not define.
        void Extend(GraphQLTypeExtension node, GqlKind kind, Func<GqlType, GqlType> change) =>
            found[node.Name.StringValue] = change(found.GetValueOrDefault(node.Name.StringValue) ?? Empty(node.Name.StringValue, kind));
    }

    // The parser's enum names a location "FieldDefinition"; the spec writes FIELD_DEFINITION.
    static string LocationName(string name) => string.Concat(name.Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + c : c.ToString())).ToUpperInvariant();

    static List<string> Names(IEnumerable<GraphQLNamedType>? list) => [.. (list ?? []).Select(t => t.Name.StringValue)];
    static List<GqlField> Fields(IEnumerable<GraphQLFieldDefinition>? list) =>
        [.. (list ?? []).Select(f => new GqlField(f.Name.StringValue, Inputs(f.Arguments), Ref(f.Type), Text(f.Description), Deprecation(f.Directives)))];
    static List<GqlInput> Inputs(IEnumerable<GraphQLInputValueDefinition>? list) =>
        [.. (list ?? []).Select(a => new GqlInput(a.Name.StringValue, Ref(a.Type), a.DefaultValue == null ? null : Literal(a.DefaultValue), Text(a.Description), Deprecation(a.Directives)))];
    static List<GqlEnumValue> Values(IEnumerable<GraphQLEnumValueDefinition>? list) =>
        [.. (list ?? []).Select(v => new GqlEnumValue(v.Name.StringValue, Text(v.Description), Deprecation(v.Directives)))];

    static string? Text(GraphQLDescription? d) => d == null || d.Value.Length == 0 ? null : d.Value.ToString();
    static bool Has(GraphQLDirectives? list, string name) => list?.Any(d => d.Name.StringValue == name) == true;

    static string? Deprecation(GraphQLDirectives? list) =>
        list?.FirstOrDefault(d => d.Name.StringValue == "deprecated") is not { } d ? null
        : d.Arguments?.FirstOrDefault(a => a.Name.StringValue == "reason")?.Value is GraphQLStringValue reason ? reason.Value.ToString() : "No longer supported";

    /// <summary>A type written in a document (<c>[ID!]!</c>).</summary>
    public static GqlTypeRef Ref(GraphQLParser.AST.GraphQLType type) => type switch
    {
        GraphQLNonNullType n => Ref(n.Type) with { Required = true },
        GraphQLListType l => new("", Ref(l.Type), false),
        GraphQLNamedType n => new(n.Name.StringValue, null, false),
        _ => new("", null, false),
    };

    static string Literal(GraphQLValue value) => value switch
    {
        GraphQLStringValue s => JsonSerializer.Serialize(s.Value.ToString()),
        GraphQLIntValue i => i.Value.ToString(),
        GraphQLFloatValue f => f.Value.ToString(),
        GraphQLBooleanValue b => b.BoolValue ? "true" : "false",
        GraphQLEnumValue e => e.Name.StringValue,
        GraphQLListValue l => $"[{string.Join(", ", (l.Values ?? []).Select(Literal))}]",
        GraphQLObjectValue o => $"{{{string.Join(", ", (o.Fields ?? []).Select(f => $"{f.Name.StringValue}: {Literal(f.Value)}"))}}}",
        _ => "null",
    };
}
