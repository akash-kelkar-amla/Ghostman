using System.Text.Json;
using System.Text.RegularExpressions;
using GraphQLParser.AST;

namespace Ghostman.Core.GraphQL;

/// <summary>
/// Checks a query against the schema while it is edited (ADR 0094). It covers the mistakes people make by hand, not
/// every rule of the spec; the server has the last word, so a problem here never stops a send.
/// </summary>
public static partial class GraphQLValidator
{
    /// <summary>The problems of a query, in text order. Without a schema: syntax, fragments and variables only.</summary>
    public static IReadOnlyList<GqlProblem> Check(string query, GraphQLSchema? schema)
    {
        var (document, error) = GraphQLDocuments.Parse(query);
        if (error != null) return GraphQLDocuments.IsPlaceholder(query) ? [] : [error];   // a whole query from a {{variable}}
        return document == null ? [] : [.. new Walk(document, schema).Run().DistinctBy(p => (p.Start, p.Message)).OrderBy(p => p.Start)];
    }

    /// <summary>A name given twice is an error: JsonObject throws on it only when it is first read.</summary>
    internal static readonly JsonDocumentOptions NoRepeats = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// What is wrong with the variables JSON for the operation that will run: not JSON, a required variable that is
    /// missing, a name the operation does not declare, a value of the wrong type. Text with {{variables}} is checked for names only.
    /// </summary>
    public static IReadOnlyList<string> CheckVariables(string query, string? operationName, string variables, GraphQLSchema? schema)
    {
        var (document, _) = GraphQLDocuments.Parse(query);
        if (document == null || Operation(document, query, operationName) is not { } operation) return [];
        var declared = operation.Variables?.Items.ToDictionary2(v => v.Variable.Name.StringValue) ?? [];
        var masked = Quoted().Replace(variables, m => m.Groups["string"].Success ? m.Value : "\"__masked__\"");
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(masked) ? "{}" : masked, NoRepeats);
            root = doc.RootElement.Clone();
        }
        catch (JsonException e)
        {
            return [e.LineNumber is { } line ? $"The variables are not valid JSON (line {line + 1})." : "The variables JSON gives a name twice."];
        }
        if (root.ValueKind == JsonValueKind.Null) return [];
        if (root.ValueKind != JsonValueKind.Object) return ["The variables must be a JSON object."];

        var problems = new List<string>();
        foreach (var (name, v) in declared)
        {
            var type = GraphQLSchema.Ref(v.Type);
            if (!root.TryGetProperty(name, out var value))
            {
                if (type.Required && v.DefaultValue == null) problems.Add($"${name} ({type}) needs a value.");
            }
            else if (schema != null) CheckJson($"${name}", value, type, schema, problems);
        }
        foreach (var p in root.EnumerateObject())
            if (!declared.ContainsKey(p.Name)) problems.Add($"\"{p.Name}\" is not a variable of this operation.");
        return problems;
    }

    /// <summary>The syntax node of the operation a send would run; null when that is not settled.</summary>
    internal static GraphQLOperationDefinition? Operation(GraphQLDocument document, string query, string? name) =>
        GraphQLDocuments.Chosen(query, name) is { } chosen
            ? document.Definitions.OfType<GraphQLOperationDefinition>().FirstOrDefault(o => o.Location.Start == chosen.Start)
            : null;

    static Dictionary<string, T> ToDictionary2<T>(this IEnumerable<T> items, Func<T, string> key) =>
        items.GroupBy(key).ToDictionary(g => g.Key, g => g.First());   // a duplicate name is reported by Check, not thrown

    static void CheckJson(string where, JsonElement value, GqlTypeRef type, GraphQLSchema schema, List<string> problems)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            if (type.Required) problems.Add($"{where} ({type}) cannot be null.");
            return;
        }
        if (value.ValueKind == JsonValueKind.String && value.GetString()!.Contains("__masked__")) return;   // a {{variable}}: not known here
        if (value.ValueKind == JsonValueKind.String && value.GetString()!.Contains("{{")) return;
        if (type.Item != null)
        {
            if (value.ValueKind != JsonValueKind.Array) { CheckJson(where, value, type.Item, schema, problems); return; }   // one value is a list of one
            var i = 0;
            foreach (var item in value.EnumerateArray()) CheckJson($"{where}[{i++}]", item, type.Item, schema, problems);
            return;
        }
        if (schema.Type(type.Name) is not { } t) return;
        if (t.Kind == GqlKind.Input)
        {
            if (value.ValueKind != JsonValueKind.Object) { problems.Add($"{where} must be an object ({type})."); return; }
            foreach (var p in value.EnumerateObject())
                if (t.Inputs.FirstOrDefault(f => f.Name == p.Name) is { } field) CheckJson($"{where}.{p.Name}", p.Value, field.Type, schema, problems);
                else problems.Add($"{where}.{p.Name} is not a field of {t.Name}.");
            foreach (var f in t.Inputs.Where(f => f.MustBeGiven && !value.TryGetProperty(f.Name, out _))) problems.Add($"{where}.{f.Name} ({f.Type}) needs a value.");
            if (t.IsOneOf && value.EnumerateObject().Count() != 1) problems.Add($"{where} must have exactly one field ({t.Name} is @oneOf).");
            return;
        }
        var good = t.Kind == GqlKind.Enum
            ? value.ValueKind == JsonValueKind.String && t.Values.Any(v => v.Name == value.GetString())
            : t.Name switch
            {
                "Int" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out _),
                "Float" => value.ValueKind == JsonValueKind.Number,
                "Boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "String" => value.ValueKind == JsonValueKind.String,
                "ID" => value.ValueKind is JsonValueKind.String or JsonValueKind.Number,
                _ => true,   // a custom scalar takes what the server says it takes
            };
        if (!good) problems.Add($"{where} is not a valid {t.Name}.");
    }

    // A JSON string, or a {{variable}} outside one.
    [GeneratedRegex(@"(?<string>""(?:\\.|[^""\\])*"")|\{\{[^{}\r\n]+\}\}")]
    internal static partial Regex Quoted();

    sealed class Walk(GraphQLDocument document, GraphQLSchema? schema)
    {
        readonly List<GqlProblem> problems = [];
        readonly Dictionary<string, GraphQLFragmentDefinition> fragments =
            document.Definitions.OfType<GraphQLFragmentDefinition>().ToDictionary2(f => f.FragmentName.Name.StringValue);
        // The variables each executable definition uses, with where; and the fragments it spreads.
        readonly Dictionary<ASTNode, List<(GraphQLVariable Node, GqlTypeRef? Expected, bool HasDefault)>> uses = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<ASTNode, HashSet<string>> spreads = new(ReferenceEqualityComparer.Instance);
        ASTNode current = document;

        void Add(ASTNode at, string message) => problems.Add(new(at.Location.Start, Math.Max(1, at.Location.End - at.Location.Start), message));

        public List<GqlProblem> Run()
        {
            var operations = document.Definitions.OfType<GraphQLOperationDefinition>().ToList();
            foreach (var d in document.Definitions)
            {
                current = d;
                uses[d] = [];
                spreads[d] = [];
                switch (d)
                {
                    case GraphQLOperationDefinition o: Operation(o, operations); break;
                    case GraphQLFragmentDefinition f:
                        var type = Condition(f.TypeCondition);
                        Directives(f.Directives);
                        Selection(f.SelectionSet, type);
                        break;
                    default: Add(d, "A request holds operations and fragments, not type definitions."); break;
                }
            }
            foreach (var g in document.Definitions.OfType<GraphQLFragmentDefinition>().GroupBy(f => f.FragmentName.Name.StringValue).Where(g => g.Count() > 1))
                Add(g.Last().FragmentName, $"There is already a fragment named {g.Key}.");
            foreach (var o in operations) Variables(o);
            var used = operations.SelectMany(Reached).ToHashSet();
            foreach (var (name, f) in fragments)
            {
                if (Cyclic(name)) Add(f.FragmentName, $"Fragment {name} spreads itself.");
                else if (!used.Contains(name)) Add(f.FragmentName, $"Fragment {name} is never used.");
            }
            return problems;
        }

        void Operation(GraphQLOperationDefinition o, List<GraphQLOperationDefinition> all)
        {
            var name = o.Name?.StringValue;
            if (name is null && all.Count > 1) problems.Add(new(o.Location.Start, 1, "Name every operation when the query has more than one."));
            else if (name != null && !GraphQLDocuments.IsMasked(name) && all.First(x => x.Name?.StringValue == name) != o) Add(o.Name!, $"There is already an operation named {name}.");
            GqlType? root = null;
            if (schema != null)
            {
                var kind = o.Operation.ToString().ToLowerInvariant();
                root = schema.Root(kind);
                if (root == null) problems.Add(new(o.Location.Start, kind.Length, $"The schema has no {kind} type."));
            }
            foreach (var v in o.Variables?.Items ?? [])
                if (schema != null && Known(GraphQLSchema.Ref(v.Type).Named, v.Type) is { IsComposite: true } t) Add(v.Type, $"{t.Name} is an output type; a variable needs an input type.");
            Directives(o.Directives);
            Selection(o.SelectionSet, root);
            if (o.Operation == OperationType.Subscription && o.SelectionSet.Selections.Count > 1 && o.SelectionSet.Selections.All(s => s is GraphQLField))
                Add(o.SelectionSet.Selections[1], "A subscription can select only one top-level field.");
        }

        GqlType? Known(string name, ASTNode at)
        {
            if (schema == null || GraphQLDocuments.IsMasked(name)) return null;
            if (schema.Type(name) is { } t) return t;
            Add(at, $"Unknown type {name}.{Suggest(name, schema.Types.Select(x => x.Name))}");
            return null;
        }

        GqlType? Condition(GraphQLTypeCondition? c)
        {
            if (c == null) return null;
            var type = Known(c.Type.Name.StringValue, c.Type);
            if (type is not { IsComposite: false }) return type;
            Add(c.Type, $"A fragment cannot be on {type.Name}: it has no fields.");
            return null;
        }

        void Selection(GraphQLSelectionSet? set, GqlType? parent)
        {
            foreach (var s in set?.Selections ?? [])
                switch (s)
                {
                    case GraphQLField f: Field(f, parent); break;
                    case GraphQLFragmentSpread spread:
                        Directives(spread.Directives);
                        var name = spread.FragmentName.Name.StringValue;
                        if (GraphQLDocuments.IsMasked(name)) break;
                        spreads[current].Add(name);
                        if (!fragments.TryGetValue(name, out var target)) Add(spread.FragmentName, $"There is no fragment named {name}.{Suggest(name, fragments.Keys)}");
                        else if (schema?.Type(target.TypeCondition.Type.Name.StringValue) is { } on) Overlaps(spread.FragmentName, parent, on);
                        break;
                    case GraphQLInlineFragment inline:
                        Directives(inline.Directives);
                        var type = inline.TypeCondition == null ? parent : Condition(inline.TypeCondition);
                        if (inline.TypeCondition != null && type != null) Overlaps(inline.TypeCondition.Type, parent, type);
                        Selection(inline.SelectionSet, type);
                        break;
                }
        }

        void Overlaps(ASTNode at, GqlType? parent, GqlType on)
        {
            if (parent == null || !on.IsComposite || !parent.IsComposite) return;
            static IEnumerable<string> Concrete(GqlType t) => t.Kind == GqlKind.Object ? [t.Name] : t.PossibleTypes;
            if (!Concrete(parent).Intersect(Concrete(on)).Any()) Add(at, $"A {parent.Name} is never a {on.Name}.");
        }

        void Field(GraphQLField f, GqlType? parent)
        {
            Directives(f.Directives);
            var name = f.Name.StringValue;
            if (name is "__schema" or "__type") return;   // introspection by hand: an SDL schema does not hold its types
            var field = name == "__typename" ? new GqlField(name, [], new("String", null, true), null, null) : parent?.Field(name);
            if (parent != null && field == null && !GraphQLDocuments.IsMasked(name))
                Add(f.Name, $"{parent.Name} has no field {name}.{Suggest(name, parent.Fields.Select(x => x.Name))}");
            Arguments(f.Arguments?.Items, field?.Args, f.Name, field == null ? null : $"field {name}");
            var type = field == null ? null : schema?.Type(field.Type.Named);
            if (type is { IsComposite: true } && f.SelectionSet == null) Add(f.Name, $"{name} is a {type.Name}: choose its fields with {{ }}.");
            if (type is { IsComposite: false } && f.SelectionSet != null) Add(f.Name, $"{name} is a {type.Name}: it has no fields to choose.");
            Selection(f.SelectionSet, type is { IsComposite: true } ? type : null);
        }

        void Directives(GraphQLDirectives? list)
        {
            foreach (var d in list?.Items ?? [])
            {
                var known = schema?.Directives.FirstOrDefault(x => x.Name == d.Name.StringValue);
                if (schema != null && known == null) Add(d.Name, $"Unknown directive @{d.Name.StringValue}.");
                Arguments(d.Arguments?.Items, known?.Args, d.Name, known == null ? null : $"@{known.Name}");
            }
        }

        // owner is null when what the arguments belong to is unknown: only the variables in them are read.
        void Arguments(IReadOnlyList<GraphQLArgument>? given, IReadOnlyList<GqlInput>? known, ASTNode at, string? owner)
        {
            foreach (var a in given ?? [])
            {
                var name = a.Name.StringValue;
                var input = known?.FirstOrDefault(k => k.Name == name);
                if (owner != null && input == null && !GraphQLDocuments.IsMasked(name)) Add(a.Name, $"The {owner} has no argument {name}.{Suggest(name, known!.Select(k => k.Name))}");
                if (given!.First(x => x.Name.StringValue == name) != a) Add(a.Name, $"The argument {name} is given twice.");
                Value(a.Value, input?.Type, input?.Default != null);
            }
            if (owner == null) return;
            foreach (var k in known!.Where(k => k.MustBeGiven && given?.Any(a => a.Name.StringValue == k.Name) != true))
                Add(at, $"The {owner} needs the argument {k.Name}: {k.Type}.");
        }

        void Value(GraphQLValue value, GqlTypeRef? type, bool hasDefault = false)
        {
            if (value is GraphQLVariable v) { uses[current].Add((v, type, hasDefault)); return; }
            if (value is GraphQLNullValue)
            {
                if (type is { Required: true }) Add(value, $"{type} cannot be null.");
                return;
            }
            if (value is GraphQLListValue list)
            {
                if (type is { Item: null } && schema?.Type(type.Name) is { } single && (single.Kind != GqlKind.Scalar || IsBuiltIn(single.Name))) Add(value, $"Expected {type}, not a list.");
                foreach (var item in list.Values ?? []) Value(item, type?.Item);
                return;
            }
            while (type?.Item != null) type = type.Item;   // one value stands for a list of one
            var t = schema?.Type(type?.Name);
            if (value is GraphQLObjectValue o)
            {
                if (t != null && t.Kind != GqlKind.Input && (t.Kind != GqlKind.Scalar || IsBuiltIn(t.Name))) Add(value, $"Expected {type}, not an object.");
                var input = t?.Kind == GqlKind.Input ? t : null;
                foreach (var f in o.Fields ?? [])
                {
                    var known = input?.Inputs.FirstOrDefault(i => i.Name == f.Name.StringValue);
                    if (input != null && known == null && !GraphQLDocuments.IsMasked(f.Name.StringValue)) Add(f.Name, $"{input.Name} has no field {f.Name.StringValue}.{Suggest(f.Name.StringValue, input.Inputs.Select(i => i.Name))}");
                    Value(f.Value, known?.Type, known?.Default != null);
                }
                foreach (var i in input?.Inputs.Where(i => i.MustBeGiven && o.Fields?.Any(f => f.Name.StringValue == i.Name) != true) ?? [])
                    Add(value, $"{input!.Name} needs {i.Name}: {i.Type}.");
                if (input is { IsOneOf: true } && o.Fields?.Count != 1) Add(value, $"{input.Name} takes exactly one field (@oneOf).");
                return;
            }
            if (t == null || value is GraphQLEnumValue e && GraphQLDocuments.IsMasked(e.Name.StringValue)) return;
            var good = t.Kind switch
            {
                GqlKind.Enum => value is GraphQLEnumValue x && t.Values.Any(y => y.Name == x.Name.StringValue),
                GqlKind.Scalar => t.Name switch
                {
                    "Int" => value is GraphQLIntValue,
                    "Float" => value is GraphQLIntValue or GraphQLFloatValue,
                    "Boolean" => value is GraphQLBooleanValue,
                    "String" => value is GraphQLStringValue,
                    "ID" => value is GraphQLStringValue or GraphQLIntValue,
                    _ => true,
                },
                _ => false,
            };
            if (!good)
                Add(value, $"Expected {type}." + (t.Kind == GqlKind.Enum ? value is GraphQLEnumValue w ? Suggest(w.Name.StringValue, t.Values.Select(y => y.Name)) : $" Write one of {string.Join(", ", t.Values.Take(5).Select(y => y.Name))} without quotes." : ""));
        }

        static bool IsBuiltIn(string name) => name is "String" or "Int" or "Float" or "Boolean" or "ID";

        HashSet<string> Reached(ASTNode from)
        {
            var seen = new HashSet<string>();
            var next = new Stack<string>(spreads[from]);
            while (next.TryPop(out var name))
                if (seen.Add(name) && fragments.TryGetValue(name, out var f) && spreads.TryGetValue(f, out var more))
                    foreach (var m in more) next.Push(m);
            return seen;
        }

        bool Cyclic(string name) => Reached(fragments[name]).Contains(name);

        void Variables(GraphQLOperationDefinition o)
        {
            var declared = new Dictionary<string, GraphQLVariableDefinition>();
            foreach (var v in o.Variables?.Items ?? [])
                if (!declared.TryAdd(v.Variable.Name.StringValue, v)) Add(v.Variable, $"${v.Variable.Name.StringValue} is declared twice.");
            var used = new HashSet<string>();
            foreach (var (node, expected, hasDefault) in uses[o].Concat(Reached(o).Where(fragments.ContainsKey).SelectMany(n => uses[fragments[n]])))
            {
                var name = node.Name.StringValue;
                used.Add(name);
                if (!declared.TryGetValue(name, out var v))
                {
                    if (!GraphQLDocuments.IsMasked(name)) Add(node, $"${name} is not declared{(o.Name is null ? "" : $" by {o.Name.StringValue}")}.");
                    continue;
                }
                var type = GraphQLSchema.Ref(v.Type);
                if (expected != null && !GraphQLDocuments.IsMasked(type.Named) && !Fits(type, expected, hasDefault || v.DefaultValue is not (null or GraphQLNullValue))) Add(node, $"${name} is {type}, but {expected} is expected here.");
            }
            foreach (var (name, v) in declared)
                if (!used.Contains(name)) Add(v.Variable, $"${name} is never used.");
        }

        static bool Fits(GqlTypeRef variable, GqlTypeRef place, bool hasDefault)
        {
            if (place.Required && !variable.Required && !hasDefault) return false;
            if (place.Item != null) return variable.Item != null && Fits(variable.Item, place.Item, false);
            return variable.Item == null && variable.Name == place.Name;
        }

        // The closest known name, when it is close enough to be a typo.
        static string Suggest(string name, IEnumerable<string> known)
        {
            var best = known.Select(k => (Name: k, Distance: Distance(name.ToLowerInvariant(), k.ToLowerInvariant()))).OrderBy(k => k.Distance).FirstOrDefault();
            return best.Name != null && best.Distance <= Math.Max(1, name.Length / 3) ? $" Did you mean {best.Name}?" : "";
        }

        static int Distance(string a, string b)
        {
            var row = Enumerable.Range(0, b.Length + 1).ToArray();
            for (var i = 1; i <= a.Length; i++)
            {
                var diagonal = row[0];
                row[0] = i;
                for (var j = 1; j <= b.Length; j++)
                    (diagonal, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1)));
            }
            return row[b.Length];
        }
    }
}
