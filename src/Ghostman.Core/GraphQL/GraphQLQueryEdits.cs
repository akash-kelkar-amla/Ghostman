using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using GraphQLParser.AST;

namespace Ghostman.Core.GraphQL;

/// <summary>
/// The edits the schema explorer makes (ADR 0094): a field or argument is put in or taken out of the query text, and
/// the rest of the text stays as the user wrote it. A path is field names from the root type ("user", "posts", "title"); an
/// argument is named apart.
/// </summary>
public static class GraphQLQueryEdits
{
    const int MaxDepth = 4;   // examples stop here: input types may contain themselves

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What the operation of this type selects: "user/posts" for a field, "user/posts(first)" for an argument.</summary>
    public static HashSet<string> Selected(string query, string? operationName, string operationType)
    {
        var found = new HashSet<string>();
        if (GraphQLDocuments.Parse(query).Document is { } document && Target(document, query, operationName, operationType) is { } operation)
            Collect(operation.SelectionSet, "");
        return found;

        void Collect(GraphQLSelectionSet? set, string path)
        {
            foreach (var f in Fields(set))
            {
                var here = path + f.Name.StringValue;
                found.Add(here);
                foreach (var a in f.Arguments?.Items ?? []) found.Add($"{here}({a.Name.StringValue})");
                Collect(f.SelectionSet, here + "/");
            }
        }
    }

    /// <summary>The types the chosen operation touches, as SDL: the root with the fields used, then each type on the way and
    /// those of the arguments. Null when no operation is chosen or it names nothing the schema has.</summary>
    public static string? UsedTypes(string query, string? operationName, GraphQLSchema schema)
    {
        if (GraphQLDocuments.Chosen(query, operationName) is not { } chosen || schema.Root(chosen.Type) is not { } root) return null;
        var top = new List<string>();
        var types = new List<GqlType>();
        void Use(string name)
        {
            if (schema.Type(name) is { Kind: not GqlKind.Scalar } t && t != root && !types.Contains(t)) types.Add(t);
        }
        foreach (var key in Selected(query, operationName, chosen.Type).Where(k => !k.EndsWith(')')))
        {
            GqlType? at = root;
            foreach (var name in key.Split('/'))
            {
                if (at?.Field(name) is not { } field) break;
                if (at == root && !top.Contains(field.ToString())) top.Add(field.ToString());
                Use(field.Type.Named);
                foreach (var a in field.Args) Use(a.Type.Named);
                at = schema.Type(field.Type.Named);
            }
        }
        if (top.Count == 0) return null;
        return string.Join("\n", types.Select(t => t.Kind == GqlKind.Union ? $"union {t.Name} = {string.Join(" | ", t.PossibleTypes)}"
            : Sdl(t.Kind == GqlKind.Object ? "type" : t.Kind.ToString().ToLowerInvariant(), t.Name,
                [.. t.Fields.Select(f => f.ToString()), .. t.Inputs.Select(i => i.ToString()), .. t.Values.Select(v => v.Name)])).Prepend(Sdl("type", root.Name, top)));

        static string Sdl(string kind, string name, IEnumerable<string> lines) => $"{kind} {name} {{\n  {string.Join("\n  ", lines)}\n}}";
    }

    /// <summary>
    /// Puts the field at <paramref name="path"/> (or its argument) into the query, or takes it out when it is there. Null
    /// when the query has a syntax error, or the schema does not hold the path.
    /// </summary>
    public static string? Toggle(string query, string? operationName, string operationType, IReadOnlyList<string> path, string? argument, GraphQLSchema schema, int indent = 2)
    {
        var (document, error) = GraphQLDocuments.Parse(query);
        if (error != null || path.Count == 0 || schema.Root(operationType) is not { } root) return null;

        var chain = new List<GqlField>();
        for (var type = root; chain.Count < path.Count; type = schema.Type(chain[^1].Type.Named))
        {
            if (type?.Field(path[chain.Count]) is not { } field) return null;
            chain.Add(field);
        }

        var operation = document == null ? null : Target(document, query, operationName, operationType);
        if (operation == null)
        {
            var body = Block([.. chain], argument, schema, indent, 1);
            var head = NameAll(document, query).TrimEnd();
            var name = head == "" ? "" : " " + FreeName(head, chain[0].Name);   // several operations need names
            return $"{head}{(head == "" ? "" : "\n\n")}{operationType}{name} {{\n{body}}}\n";
        }

        // As far as the query already goes along the path.
        var nodes = new List<GraphQLField>();
        for (GraphQLSelectionSet? set = operation.SelectionSet; nodes.Count < path.Count; set = nodes[^1].SelectionSet)
        {
            if (Fields(set).FirstOrDefault(f => f.Name.StringValue == path[nodes.Count]) is not { } node) break;
            nodes.Add(node);
        }

        if (nodes.Count == path.Count)
        {
            var node = nodes[^1];
            if (argument == null) return Remove(query, document!, operation, nodes);
            if (node.Arguments?.Items.FirstOrDefault(a => a.Name.StringValue == argument) is { } given)
                return node.Arguments.Count == 1 ? Cut(query, node.Arguments.Location.Start, node.Arguments.Location.End, line: false) : CutArgument(query, given);
            if (chain[^1].Args.FirstOrDefault(a => a.Name == argument) is not { } input) return null;
            var text = $"{input.Name}: {Example(input.Type, schema, json: false)}";
            return node.Arguments == null
                ? query.Insert(node.Name.Location.End, $"({text})")
                : query.Insert(node.Arguments.Location.End - 1, (query[node.Arguments.Location.End - 2] is ',' or ' ' ? "" : ", ") + text);
        }

        var rest = chain.Skip(nodes.Count).ToList();
        var parent = nodes.Count == 0 ? operation.SelectionSet : nodes[^1].SelectionSet;
        var depth = nodes.Count + 1;
        if (parent == null)   // a field written without its { } yet
            return query.Insert(nodes[^1].Location.End, $" {{\n{Block(rest, argument, schema, indent, depth)}{Pad(depth - 1, indent)}}}");
        var close = parent.Location.End - 1;
        var from = close;
        while (from > 0 && query[from - 1] is ' ' or '\t' or '\r' or '\n') from--;
        return query[..from] + "\n" + Block(rest, argument, schema, indent, depth) + Pad(depth - 1, indent) + query[close..];
    }

    /// <summary>The operation the explorer edits: the one a send runs when it has this type, else the first of this type.</summary>
    static GraphQLOperationDefinition? Target(GraphQLDocument document, string query, string? name, string type)
    {
        bool Fits(GraphQLOperationDefinition o) => o.Operation.ToString().Equals(type, StringComparison.OrdinalIgnoreCase);
        return GraphQLValidator.Operation(document, query, name) is { } chosen && Fits(chosen)
            ? chosen
            : document.Definitions.OfType<GraphQLOperationDefinition>().FirstOrDefault(Fits);
    }

    /// <summary>The names of the fields the operation starts with; null when it cannot be read or starts with a fragment.</summary>
    internal static HashSet<string>? RootFields(string query, string? operationName) =>
        GraphQLDocuments.Parse(query).Document is { } document && GraphQLValidator.Operation(document, query, operationName) is { } o
        && o.SelectionSet.Selections.All(s => s is GraphQLField) ? [.. Fields(o.SelectionSet).Select(f => f.Name.StringValue)] : null;

    static IEnumerable<GraphQLField> Fields(GraphQLSelectionSet? set) => set?.Selections.OfType<GraphQLField>() ?? [];

    static string Pad(int depth, int indent) => new(' ', depth * indent);

    // Another operation is about to join these, and several operations need names.
    static string NameAll(GraphQLDocument? document, string query)
    {
        foreach (var o in document?.Definitions.OfType<GraphQLOperationDefinition>().Where(o => o.Name is null).Reverse() ?? [])
        {
            var name = FreeName(query, Fields(o.SelectionSet).FirstOrDefault()?.Name.StringValue ?? "Query");
            var start = o.Location.Start;
            query = query[start] == '{' ? query.Insert(start, $"query {name} ") : query.Insert(start + o.Operation.ToString().Length, " " + name);
        }
        return query;
    }

    static string FreeName(string query, string field)
    {
        var name = char.ToUpperInvariant(field[0]) + field[1..];
        var taken = GraphQLDocuments.Operations(query).Select(o => o.Name).ToHashSet();
        var free = name;
        for (var i = 2; taken.Contains(free); i++) free = name + i;
        return free;
    }

    // The fields of a chain, nested, with the arguments they cannot do without; the last one selects something when it must.
    static string Block(List<GqlField> chain, string? argument, GraphQLSchema schema, int indent, int depth)
    {
        var field = chain[0];
        var last = chain.Count == 1;
        var args = field.Args.Where(a => a.MustBeGiven || last && a.Name == argument).Select(a => $"{a.Name}: {Example(a.Type, schema, json: false)}").ToList();
        var line = Pad(depth, indent) + field.Name + (args.Count == 0 ? "" : $"({string.Join(", ", args)})");
        if (!last) return $"{line} {{\n{Block(chain[1..], argument, schema, indent, depth + 1)}{Pad(depth, indent)}}}\n";
        return schema.Type(field.Type.Named) is { IsComposite: true } type
            ? $"{line} {{\n{Pad(depth + 1, indent)}{FirstLeaf(type, schema)}\n{Pad(depth, indent)}}}\n"
            : line + "\n";
    }

    static IEnumerable<GqlField> Leaves(GqlType type, GraphQLSchema schema) =>
        type.Fields.Where(f => f.Deprecated == null && !f.Args.Any(a => a.MustBeGiven) && schema.Type(f.Type.Named) is not { IsComposite: true });

    static string FirstLeaf(GqlType type, GraphQLSchema schema)
    {
        var leaves = Leaves(type, schema).ToList();
        return (leaves.FirstOrDefault(f => f.Name == "id") ?? leaves.FirstOrDefault())?.Name ?? "__typename";
    }

    static string Remove(string query, GraphQLDocument document, GraphQLOperationDefinition operation, List<GraphQLField> nodes)
    {
        // A { } left empty is not valid, so the parents of an only child go with it.
        var i = nodes.Count - 1;
        while (i > 0 && nodes[i - 1].SelectionSet!.Selections.Count == 1) i--;
        if (i > 0 || operation.SelectionSet.Selections.Count > 1) return Cut(query, nodes[i].Location.Start, nodes[i].Location.End, line: true);
        return document.Definitions.Count == 1 ? "" : Cut(query, operation.Location.Start, operation.Location.End, line: true).Trim('\r', '\n') + "\n";
    }

    // Takes the text out, with its line when nothing else is on it.
    static string Cut(string text, int start, int end, bool line)
    {
        if (!line) return text.Remove(start, end - start);
        var from = start;
        while (from > 0 && text[from - 1] is ' ' or '\t') from--;
        var to = end;
        while (to < text.Length && text[to] is ' ' or '\t' or ',' or '\r') to++;
        if ((from == 0 || text[from - 1] == '\n') && (to == text.Length || text[to] == '\n')) return text.Remove(from, Math.Min(to + 1, text.Length) - from);
        return text.Remove(start, end - start);
    }

    static string CutArgument(string text, GraphQLArgument a)
    {
        var (start, end) = (a.Location.Start, a.Location.End);
        while (end < text.Length && text[end] is ' ' or ',' or '\r' or '\n' or '\t') end++;
        if (text[end] == ')')   // the last one: the comma before it goes instead
        {
            end = a.Location.End;
            while (text[start - 1] is ' ' or ',' or '\r' or '\n' or '\t') start--;
        }
        var cut = text.Remove(start, end - start);
        // With a line break gone, a comment before it would swallow what follows: then only the argument itself goes.
        return GraphQLDocuments.Parse(cut).Error == null ? cut : text.Remove(a.Location.Start, a.Location.End - a.Location.Start);
    }

    /// <summary>
    /// The variables JSON with an example for each variable the operation declares that has no value yet; values that are
    /// there stay. Null when the query or the JSON cannot be read.
    /// </summary>
    public static string? FillVariables(string query, string? operationName, string variables, GraphQLSchema? schema)
    {
        if (GraphQLDocuments.Parse(query).Document is not { } document || GraphQLValidator.Operation(document, query, operationName) is not { } operation) return null;
        JsonObject json;
        var held = new List<string>();   // each {{variable}} outside quotes, a string of its own while this is JSON
        var plain = GraphQLValidator.Quoted().Replace(variables, m =>
        {
            if (m.Groups["string"].Success) return m.Value;
            held.Add(m.Value);
            return $"\"__held{held.Count - 1}__\"";
        });
        try { json = string.IsNullOrWhiteSpace(plain) ? [] : JsonNode.Parse(plain, null, GraphQLValidator.NoRepeats) as JsonObject ?? throw new JsonException(); }
        catch (JsonException) { return null; }
        foreach (var v in operation.Variables?.Items ?? [])
            if (!json.ContainsKey(v.Variable.Name.StringValue))
                json[v.Variable.Name.StringValue] = JsonNode.Parse(Example(GraphQLSchema.Ref(v.Type), schema, json: true));
        var text = json.ToJsonString(Indented).ReplaceLineEndings("\n");
        for (var i = 0; i < held.Count; i++) text = text.Replace($"\"__held{i}__\"", held[i]);
        return text;
    }

    /// <summary>A whole operation for one root field, its arguments as variables: what "Create collection" puts in each request.</summary>
    public static (string Query, string Variables) ForField(string operationType, GqlField field, GraphQLSchema schema)
    {
        var sb = new StringBuilder(operationType).Append(' ').Append(char.ToUpperInvariant(field.Name[0])).Append(field.Name.AsSpan(1));
        if (field.Args.Count > 0) sb.Append('(').AppendJoin(", ", field.Args.Select(a => $"${a}")).Append(')');
        sb.Append(" {\n  ").Append(field.Name);
        if (field.Args.Count > 0) sb.Append('(').AppendJoin(", ", field.Args.Select(a => $"{a.Name}: ${a.Name}")).Append(')');
        if (schema.Type(field.Type.Named) is { IsComposite: true } type) Select(type, 2, []);
        var query = sb.Append("\n}\n").ToString();
        // Only what must be given: an optional argument left out is not the same as a null one.
        var json = new JsonObject();
        foreach (var a in field.Args.Where(a => a.MustBeGiven)) json[a.Name] = JsonNode.Parse(Example(a.Type, schema, json: true));
        return (query, json.Count == 0 ? "" : json.ToJsonString(Indented).ReplaceLineEndings("\n"));

        void Select(GqlType t, int depth, HashSet<string> above)
        {
            sb.Append(" {");
            var before = sb.Length;
            foreach (var leaf in Leaves(t, schema)) sb.Append('\n').Append(' ', depth * 2).Append(leaf.Name);
            if (depth < 3)
                foreach (var f in t.Fields.Where(f => f.Deprecated == null && !f.Args.Any(a => a.MustBeGiven)))
                    if (schema.Type(f.Type.Named) is { IsComposite: true } inner && inner.Name != t.Name && !above.Contains(inner.Name) && Leaves(inner, schema).Any())
                    {
                        sb.Append('\n').Append(' ', depth * 2).Append(f.Name);
                        Select(inner, depth + 1, [.. above, t.Name]);
                    }
            if (sb.Length == before) sb.Append('\n').Append(' ', depth * 2).Append("__typename");
            sb.Append('\n').Append(' ', (depth - 1) * 2).Append('}');
        }
    }

    /// <summary>An example value as JSON, or as GraphQL text (names and enum values without quotes).</summary>
    public static string Example(GqlTypeRef type, GraphQLSchema? schema, bool json, int depth = 0)
    {
        if (type.Item != null) return depth >= MaxDepth ? "[]" : $"[{Example(type.Item, schema, json, depth + 1)}]";
        switch (type.Name)
        {
            case "Int": return "0";
            case "Float": return "0.5";
            case "Boolean": return "true";
        }
        if (schema?.Type(type.Name) is not { } t) return "\"\"";
        if (t.Kind == GqlKind.Enum) return t.Values.Count == 0 ? "null" : json ? $"\"{t.Values[0].Name}\"" : t.Values[0].Name;
        if (t.Kind != GqlKind.Input) return "\"\"";
        var fields = t.IsOneOf ? t.Inputs.Take(1) : depth == 0 && json ? t.Inputs : t.Inputs.Where(i => i.MustBeGiven);
        if (depth >= MaxDepth) return "{}";
        return $"{{{string.Join(", ", fields.Select(f => $"{(json ? $"\"{f.Name}\"" : f.Name)}: {Example(f.Type, schema, json, depth + 1)}"))}}}";
    }
}
