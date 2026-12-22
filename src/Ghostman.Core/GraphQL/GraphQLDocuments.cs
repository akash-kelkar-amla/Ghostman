using System.Text;
using System.Text.RegularExpressions;
using Ghostman.Core.Http;
using GraphQLParser;
using GraphQLParser.AST;
using GraphQLParser.Exceptions;

namespace Ghostman.Core.GraphQL;

public enum GqlTokenKind { Punctuation, Name, Variable, Number, String, Comment, Placeholder }

/// <summary>A lexical token of a query; <c>$name</c> is one token and so is a Ghostman <c>{{variable}}</c>.</summary>
public readonly record struct GqlToken(int Start, int Length, GqlTokenKind Kind, string Text)
{
    public int End => Start + Length;
}

/// <summary>One operation of a query document. <see cref="Type"/> is query, mutation or subscription; <see cref="Name"/> is "" when it has none.</summary>
public sealed record GqlOperation(string Type, string Name, int Start);

/// <summary>Something wrong in a query (or its variables), at a place in the text.</summary>
public sealed record GqlProblem(int Start, int Length, string Message);

/// <summary>
/// Reading GraphQL query text (ADR 0094). The token scanner never fails, so colours, the operation list and completion
/// work while the user types; <see cref="Parse"/> gives the syntax tree once the text is whole.
/// </summary>
public static partial class GraphQLDocuments
{
    static readonly HashSet<string> Keywords = ["query", "mutation", "subscription", "fragment", "on", "true", "false", "null"];

    public static List<GqlToken> Scan(string text)
    {
        var tokens = new List<GqlToken>();
        foreach (Match m in Part().Matches(text))
        {
            var kind = m.Groups["placeholder"].Success ? GqlTokenKind.Placeholder
                : m.Groups["comment"].Success ? GqlTokenKind.Comment
                : m.Groups["string"].Success ? GqlTokenKind.String
                : m.Groups["variable"].Success ? GqlTokenKind.Variable
                : m.Groups["name"].Success ? GqlTokenKind.Name
                : m.Groups["number"].Success ? GqlTokenKind.Number
                : GqlTokenKind.Punctuation;
            tokens.Add(new(m.Index, m.Length, kind, m.Value));
        }
        return tokens;
    }

    /// <summary>Colours for the editor: keywords, names before a colon, strings, numbers, $variables, comments and {{variables}}.</summary>
    public static IReadOnlyList<JsonToken> Colours(string text)
    {
        if (text.Length is 0 or > BodyHighlighter.MaxLength) return [];
        var colours = new List<JsonToken>();
        foreach (var t in Scan(text))
        {
            JsonTokenKind? kind = t.Kind switch
            {
                GqlTokenKind.Placeholder => JsonTokenKind.Variable,
                GqlTokenKind.Comment or GqlTokenKind.Punctuation => JsonTokenKind.Punctuation,
                GqlTokenKind.String => JsonTokenKind.String,
                GqlTokenKind.Number => JsonTokenKind.Number,
                GqlTokenKind.Variable => JsonTokenKind.Key,
                _ => Keywords.Contains(t.Text) ? JsonTokenKind.Literal : null,
            };
            if (kind is not { } k) continue;
            // A {{variable}} inside a string keeps its own colour.
            var from = t.Start;
            if (t.Kind == GqlTokenKind.String)
                foreach (Match v in Placeholder().Matches(t.Text))
                {
                    if (t.Start + v.Index > from) colours.Add(new(from, t.Start + v.Index - from, k));
                    colours.Add(new(t.Start + v.Index, v.Length, JsonTokenKind.Variable));
                    from = t.Start + v.Index + v.Length;
                }
            if (t.End > from) colours.Add(new(from, t.End - from, k));
        }
        return colours;
    }

    /// <summary>Every operation in the document, in order. Works on text that does not parse yet.</summary>
    public static List<GqlOperation> Operations(string text)
    {
        var found = new List<GqlOperation>();
        var depth = 0;
        var inDefinition = false;   // between a keyword and its closing brace
        var tokens = Scan(text).Where(t => t.Kind != GqlTokenKind.Comment).ToList();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Text is "{" or "(")
            {
                if (depth == 0 && t.Text == "{" && !inDefinition) found.Add(new("query", "", t.Start));
                depth++;
                inDefinition = true;
            }
            else if (t.Text is "}" or ")")
            {
                depth = Math.Max(0, depth - 1);
                if (depth == 0 && t.Text == "}") inDefinition = false;
            }
            else if (depth == 0 && !inDefinition && t.Text is "query" or "mutation" or "subscription" or "fragment")
            {
                inDefinition = true;
                if (t.Text == "fragment") continue;
                var name = i + 1 < tokens.Count && tokens[i + 1].Kind is GqlTokenKind.Name or GqlTokenKind.Placeholder ? tokens[i + 1].Text : "";
                found.Add(new(t.Text, name, t.Start));
            }
        }
        return found;
    }

    /// <summary>The operation a send runs: the named one, else the only one; null when the choice is open.</summary>
    public static GqlOperation? Chosen(string text, string? name)
    {
        var all = Operations(text);
        return all.FirstOrDefault(o => o.Name != "" && o.Name == name) ?? (all.Count == 1 ? all[0] : null);
    }

    /// <summary>
    /// The text with each {{variable}} swapped for a valid name of the same length, so it parses and every offset still
    /// fits the editor's text.
    /// </summary>
    public static string Mask(string text) => Placeholder().Replace(text, m => new string('_', m.Length));

    /// <summary>True when the text is one {{variable}} and nothing else.</summary>
    public static bool IsPlaceholder(string text) => IsMasked(Mask(text.Trim()));

    /// <summary>True for a name <see cref="Mask"/> put there: what the {{variable}} will hold is not known.</summary>
    public static bool IsMasked(string name) => name.Length >= 4 && name.All(c => c == '_');

    /// <summary>The syntax tree, or the first syntax error. An empty text is neither.</summary>
    public static (GraphQLDocument? Document, GqlProblem? Error) Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, null);
        // Comments go first: the parser stretches a node over a comment after it, and edits cut and insert at its end.
        var plain = Mask(text).ToCharArray();
        foreach (var c in Scan(text)) if (c.Kind == GqlTokenKind.Comment) Array.Fill(plain, ' ', c.Start, c.Length);
        try { return (Parser.Parse(plain, new ParserOptions { Ignore = IgnoreOptions.Comments }), null); }
        catch (GraphQLParserException e)
        {
            var at = Offset(text, e.Location.Line, e.Location.Column);
            var token = Scan(text).FirstOrDefault(t => t.End > at);
            var message = e.Description.TrimEnd('.');
            return (null, token.Length == 0 ? new(Math.Max(0, text.TrimEnd().Length - 1), 1, message) : new(token.Start, token.Length, message));
        }
    }

    static int Offset(string text, int line, int column)
    {
        var at = 0;
        for (var l = 1; l < line; l++)
        {
            var next = text.IndexOf('\n', at);
            if (next < 0) break;
            at = next + 1;
        }
        return Math.Clamp(at + column - 1, 0, text.Length);
    }

    /// <summary>Lays the query out one field per line. Comments and {{variables}} stay; text that does not parse comes back unchanged with the reason.</summary>
    public static BeautifyResult Prettify(string text, int indent = 2)
    {
        if (string.IsNullOrWhiteSpace(text)) return new(text, "Nothing to beautify.");
        if (Parse(text).Error is { } error)
            return new(text, $"Not valid GraphQL (line {text.AsSpan(0, error.Start).Count('\n') + 1}): {error.Message}");
        var tokens = Scan(text);
        var pretty = Layout(tokens, text, indent);
        // Only the white space and commas between tokens may differ.
        return Scan(pretty).Select(t => t.Text).SequenceEqual(tokens.Select(t => t.Text))
            ? new(pretty, "Formatted as GraphQL.")
            : new(text, "Could not format this query.");
    }

    static string Layout(List<GqlToken> tokens, string source, int indent)
    {
        var sb = new StringBuilder();
        var open = new Stack<char>();   // '{' a selection set, 'o' an input object, '(' and '['
        var level = 0;
        void Line() { while (sb.Length > 0 && sb[^1] == ' ') sb.Length--; if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n'); sb.Append(' ', level * indent); }
        void Space() { if (sb.Length > 0 && sb[^1] is not (' ' or '\n')) sb.Append(' '); }
        var atLineStart = true;
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            var before = i > 0 ? tokens[i - 1] : default;
            var inside = open.TryPeek(out var top) ? top : ' ';
            if (t.Kind == GqlTokenKind.Comment)
            {
                if (i > 0 && !source.AsSpan(before.End, t.Start - before.End).Contains('\n')) Space();
                else { Line(); if (i > 0 && open.Count == 0 && before.Text == "}") sb.Append('\n'); }
                sb.Append(t.Text);
                atLineStart = true;
                continue;
            }
            if (t.Text is "}" && inside == '{')
            {
                open.Pop();
                level--;
                Line();
                sb.Append('}');
                atLineStart = false;
                continue;
            }
            if (atLineStart) { if (i > 0) Line(); }
            else if (open.Count == 0)
            {
                if (before.Text == "}") { Line(); sb.Append('\n'); }
                else if (t.Text != "(" && before.Text != "@") Space();
            }
            else if (inside == '{')
            {
                var alias = before.Text == ":";
                var spreadPart = before.Text == "..." || before.Text == "@" || (before.Text == "on" && i > 1 && tokens[i - 2].Text == "...");
                if (t.Text is "{" or "@" || alias) Space();
                else if (t.Text is "(" or ":") { }
                else if (spreadPart) { if (before.Text == "on" || t.Text == "on") Space(); }
                else Line();
            }
            else if (t.Text is ")" or "]" or "}" or ":" or "!" || before.Text is "(" or "[" or "@" || (before.Text == "{" && inside == 'o')) { }
            else if (t.Text == "=" || t.Text == "@" || before.Text is ":" or "=") Space();
            else if (t.Text != "(") sb.Append(", ");   // the next argument, value or variable
            sb.Append(t.Text);
            atLineStart = false;
            switch (t.Text)
            {
                case "{" when open.Contains('('): open.Push('o'); break;
                case "{": open.Push('{'); level++; atLineStart = true; break;
                case "(" or "[": open.Push(t.Text[0]); break;
                case ")" or "]" or "}" when open.Count > 0: open.Pop(); break;
            }
        }
        return sb.ToString().TrimEnd() + "\n";
    }

    [GeneratedRegex(@"\{\{[^{}\r\n]+\}\}")]
    private static partial Regex Placeholder();

    // White space, commas and anything unknown have no token.
    [GeneratedRegex(""""
        (?<placeholder>\{\{[^{}\r\n]+\}\})
        |(?<comment>\#[^\r\n]*)
        |(?<string>"""(?:\\"""|(?!""").)*(?:"""|\z)|"(?:\\[^\r\n]|[^"\\\r\n])*"?)
        |(?<variable>\$[A-Za-z_]\w*)
        |(?<name>[A-Za-z_]\w*)
        |(?<number>-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)
        |\.\.\.|[{}()\[\]:=!@|&$]
        """", RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Part();
}
