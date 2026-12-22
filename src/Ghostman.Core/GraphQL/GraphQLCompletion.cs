using Ghostman.Core.Scripting;

namespace Ghostman.Core.GraphQL;

/// <summary>
/// What can be written at the caret of a query (ADR 0094). It reads tokens, not the syntax tree, so it works on the
/// half-typed text completion is for. <see cref="Describe"/> uses the same reading to explain the name under the pointer.
/// </summary>
public static class GraphQLCompletion
{
    enum Place { Selection, Arguments, Object, List, Variables }

    sealed class Frame(Place place)
    {
        public Place Place { get; } = place;
        /// <summary>The type whose fields a selection offers.</summary>
        public GqlType? Parent;
        /// <summary>The type of the last field written, for the "{" that follows it.</summary>
        public GqlType? Next;
        public IReadOnlyList<GqlInput>? LastArgs;
        /// <summary>The arguments or input fields offered here.</summary>
        public IReadOnlyList<GqlInput> Inputs = [];
        /// <summary>The type of the value being written after a colon; null before one.</summary>
        public GqlTypeRef? Expected;
        public readonly HashSet<string> Used = [];
    }

    static readonly string[] TopLevel = ["query", "mutation", "subscription", "fragment"];

    /// <summary>
    /// The names that fit at <paramref name="caret"/>, those starting with what is typed first; null when nothing does.
    /// Unless <paramref name="invoked"/> (Ctrl+Space), nothing is offered where nothing has been typed.
    /// </summary>
    public static ScriptCompletionResult? Suggest(string text, int caret, GraphQLSchema? schema, bool invoked = false)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        var tokens = GraphQLDocuments.Scan(text);
        var at = tokens.FirstOrDefault(t => t.Start < caret && t.End >= caret);
        if (at.Length > 0 && (at.Kind is GqlTokenKind.Comment or GqlTokenKind.Placeholder || at.Kind == GqlTokenKind.String && at.End > caret)) return null;
        var start = at.Kind is GqlTokenKind.Name or GqlTokenKind.Variable && at.Length > 0 ? at.Start : caret;
        if (at is { Text: "$", Length: > 0 }) start = at.Start;
        var typed = text[start..caret];
        if (typed == "" && !invoked && !(at.Text is "@")) return null;
        var items = At(text, tokens, start, schema);
        var fits = items.Where(i => i.Text.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
            .Concat(items.Where(i => typed.Length > 1 && !i.Text.StartsWith(typed, StringComparison.OrdinalIgnoreCase) && i.Text.Contains(typed, StringComparison.OrdinalIgnoreCase)))
            .DistinctBy(i => i.Text).ToList();
        if (fits.Count == 0 || fits.Count == 1 && fits[0].Text == typed && !invoked) return null;
        return new(start, fits);
    }

    /// <summary>The signature and description of the field, argument, enum value, type or directive at <paramref name="index"/>; null when there is none.</summary>
    public static string? Describe(string text, int index, GraphQLSchema? schema)
    {
        if (schema == null) return null;
        var tokens = GraphQLDocuments.Scan(text);
        var token = tokens.FirstOrDefault(t => t.Start <= index && t.End > index);
        if (token.Length == 0 || token.Kind != GqlTokenKind.Name) return null;
        // An alias is written where a field is: explain the field after the colon.
        return At(text, tokens, token.Start, schema).FirstOrDefault(i => i.Text == token.Text)?.Detail;
    }

    static IReadOnlyList<ScriptSuggestion> At(string text, List<GqlToken> tokens, int end, GraphQLSchema? schema)
    {
        var before = tokens.Where(t => t.End <= end && t.Kind != GqlTokenKind.Comment).ToList();
        var frames = new Stack<Frame>();
        GqlType? root = null, fragmentOn = null;
        for (var i = 0; i < before.Count; i++)
        {
            var t = before[i];
            var previous = i > 0 ? before[i - 1].Text : "";
            var top = frames.TryPeek(out var f) ? f : null;
            switch (t.Text)
            {
                case "{" when top == null || top.Place == Place.Selection:
                    var selected = top == null ? fragmentOn ?? root ?? schema?.Root("query") : top.Next;
                    frames.Push(new(Place.Selection) { Parent = selected });
                    if (top != null) top.LastArgs = null;
                    break;
                case "{": frames.Push(new(Place.Object) { Inputs = schema?.Type(top.Expected?.Named)?.Inputs ?? [] }); break;
                case "(" when top == null: frames.Push(new(Place.Variables)); break;
                case "(": frames.Push(new(Place.Arguments) { Inputs = top.LastArgs ?? [] }); break;
                case "[" when top != null: frames.Push(new(Place.List) { Expected = top.Expected?.Item ?? top.Expected }); break;
                case "}" or ")" or "]":
                    if (frames.Count > 0) frames.Pop();
                    if (frames.Count == 0 && t.Text == "}") (root, fragmentOn) = (null, null);
                    if (frames.TryPeek(out var outer) && outer.Place is Place.Arguments or Place.Object) outer.Expected = null;
                    break;
                case ":" when top?.Place is Place.Arguments or Place.Object:
                    top.Expected = top.Inputs.FirstOrDefault(a => a.Name == previous)?.Type;
                    top.Used.Add(previous);
                    break;
                default:
                    if (previous == "@") { if (top != null) top.LastArgs = Directive(t.Text); break; }
                    if (top == null)
                    {
                        if (previous == "on") fragmentOn = schema?.Type(t.Text);
                        else if (t.Text is "query" or "mutation" or "subscription" && root == null && previous is "" or "}") root = schema?.Root(t.Text);
                    }
                    else if (top.Place == Place.Selection)
                    {
                        if (previous == "on" && i > 1 && before[i - 2].Text == "...") top.Next = schema?.Type(t.Text);
                        else if (t.Text == "...") top.Next = top.Parent;   // "... {" and "... @include" stay on the parent type
                        else if (t.Kind == GqlTokenKind.Name && previous != "...")
                        {
                            var field = top.Parent?.Field(t.Text);
                            (top.Next, top.LastArgs) = (schema?.Type(field?.Type.Named), field?.Args);
                        }
                    }
                    else if (top.Place is Place.Arguments or Place.Object && previous == ":") top.Expected = null;   // the value is written
                    break;
            }
        }

        var here = frames.TryPeek(out var last) ? last : null;
        var prior = before.Count > 0 ? before[^1].Text : "";
        var beforePrior = before.Count > 1 ? before[^2].Text : "";
        if (prior == "@") return [.. (schema?.Directives ?? []).Where(d => d.Locations.Any(l => l is "FIELD" or "FRAGMENT_SPREAD" or "INLINE_FRAGMENT" or "QUERY" or "MUTATION" or "SUBSCRIPTION")).Select(d => new ScriptSuggestion(d.Name, Explain($"@{d.Name}{(d.Args.Count == 0 ? "" : $"({string.Join(", ", d.Args)})")}", d.Description)))];
        if (here == null)
        {
            if (prior == "on") return Types(t => t.IsComposite);
            return prior is "" or "}" ? [.. TopLevel.Select(k => new ScriptSuggestion(k, k == "fragment" ? "fragment Name on Type { ... }" : $"{k} Name {{ ... }}"))] : [];
        }
        switch (here.Place)
        {
            case Place.Selection:
                if (prior == "on" && beforePrior == "...")
                    return Types(t => t.IsComposite && (here.Parent == null || t.Name == here.Parent.Name || here.Parent.PossibleTypes.Contains(t.Name) || here.Parent.Interfaces.Contains(t.Name)));
                if (prior == "...")
                    return [new("on", "... on Type { ... }: fields of one type"), .. Fragments(tokens)];
                if (here.Parent == null) return [];
                return [.. here.Parent.Fields.Select(f => new ScriptSuggestion(f.Name, Explain(f.ToString(), f.Description, f.Deprecated))),
                    new("__typename", "__typename: String!\nThe name of the object's type.")];
            case Place.Variables:
                return prior is ":" or "[" ? Types(t => t.Kind is GqlKind.Scalar or GqlKind.Enum or GqlKind.Input) : [];
            case Place.List:
                return Values(here.Expected);
            default:
                if (prior == ":") return Values(here.Expected);
                return [.. here.Inputs.Where(a => !here.Used.Contains(a.Name) || text[end..].TrimStart('_').Length > 0 && tokens.Any(t => t.Start == end && t.Text == a.Name))
                    .Select(a => new ScriptSuggestion(a.Name, Explain(a.ToString(), a.Description, a.Deprecated)))];
        }

        IReadOnlyList<GqlInput>? Directive(string name) => schema?.Directives.FirstOrDefault(d => d.Name == name)?.Args;

        IReadOnlyList<ScriptSuggestion> Types(Func<GqlType, bool> which) =>
            [.. (schema?.Types ?? []).Where(which).Select(t => new ScriptSuggestion(t.Name, Explain($"{t.Kind.ToString().ToLowerInvariant()} {t.Name}", t.Description)))];

        List<ScriptSuggestion> Values(GqlTypeRef? type)
        {
            var values = new List<ScriptSuggestion>();
            if (schema?.Type(type?.Named) is { } t)
            {
                values.AddRange(t.Values.Select(v => new ScriptSuggestion(v.Name, Explain($"{t.Name}.{v.Name}", v.Description, v.Deprecated))));
                if (t.Name == "Boolean") values.AddRange([new("true", "Boolean"), new("false", "Boolean")]);
            }
            values.AddRange(tokens.Where(x => x.Kind == GqlTokenKind.Variable).Select(x => x.Text).Distinct().Select(n => new ScriptSuggestion(n, "a variable of this query")));
            return values;
        }
    }

    static IEnumerable<ScriptSuggestion> Fragments(List<GqlToken> tokens)
    {
        for (var i = 0; i + 3 < tokens.Count; i++)
            if (tokens[i].Text == "fragment" && tokens[i + 2].Text == "on")
                yield return new(tokens[i + 1].Text, $"fragment {tokens[i + 1].Text} on {tokens[i + 3].Text}");
    }

    static string Explain(string signature, string? description, string? deprecated = null) =>
        signature + (deprecated == null ? "" : $"\nDeprecated: {deprecated}") + (description == null ? "" : $"\n{description}");
}
