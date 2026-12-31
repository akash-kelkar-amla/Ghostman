using System.Text.Json;

namespace Ghostman.Core.Http;

/// <summary>What a coloured run is. Named for JSON, reused for XML (Key = element name, Literal = attribute name, String = attribute value).</summary>
public enum JsonTokenKind { Punctuation, Key, String, Number, Literal, Variable, MissingVariable }

/// <summary>A coloured run in a text: where it starts, how long it is, and what it is. Whitespace has no token.</summary>
public readonly record struct JsonToken(int Start, int Length, JsonTokenKind Kind);

/// <summary>Splits a JSON text into coloured tokens. Pure and UI-free; a view decides the actual colours.</summary>
public static class JsonHighlighter
{
    /// <summary>
    /// Tokens for <paramref name="text"/>, or an empty list when it is not valid JSON, so plain text is never
    /// coloured by accident. Offsets are character offsets into <paramref name="text"/>.
    /// </summary>
    public static IReadOnlyList<JsonToken> Tokenize(string text) => IsJson(text) ? Scan(text, variables: false) : [];

    /// <summary>
    /// Tokens for a text that is being edited: it need not be valid JSON (half-typed, or with {{variables}} where a
    /// value should be), and each {{variable}} - also inside a string - is a token of its own.
    /// </summary>
    public static IReadOnlyList<JsonToken> TokenizeLoose(string text) => Scan(text, variables: true);

    static List<JsonToken> Scan(string text, bool variables)
    {
        var tokens = new List<JsonToken>();
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (variables && VariableEnd(text, i) is var v and > 0)
            {
                tokens.Add(new(i, v - i, JsonTokenKind.Variable));
                i = v;
            }
            else if (c == '"')
            {
                var end = EndOfString(text, i);
                var kind = FollowedByColon(text, end) ? JsonTokenKind.Key : JsonTokenKind.String;
                if (variables) AddStringParts(tokens, text, i, end, kind);
                else tokens.Add(new(i, end - i, kind));
                i = end;
            }
            else if (c is '-' or (>= '0' and <= '9'))
            {
                var end = i + 1;
                while (end < text.Length && text[end] is (>= '0' and <= '9') or '.' or 'e' or 'E' or '+' or '-') end++;
                tokens.Add(new(i, end - i, JsonTokenKind.Number));
                i = end;
            }
            else if (char.IsLetter(c))          // true, false, null
            {
                var end = i + 1;
                while (end < text.Length && char.IsLetter(text[end])) end++;
                tokens.Add(new(i, end - i, JsonTokenKind.Literal));
                i = end;
            }
            else
            {
                if (c is '{' or '}' or '[' or ']' or ',' or ':') tokens.Add(new(i, 1, JsonTokenKind.Punctuation));
                i++;                            // punctuation or whitespace
            }
        }
        return tokens;
    }

    // A string token, cut around each {{variable}} inside it so the variable gets its own colour.
    internal static void AddStringParts(List<JsonToken> tokens, string text, int start, int end, JsonTokenKind kind)
    {
        var from = start;
        for (var i = start; i < end;)
        {
            if (VariableEnd(text, i) is var v and > 0 && v <= end)
            {
                if (i > from) tokens.Add(new(from, i - from, kind));
                tokens.Add(new(i, v - i, JsonTokenKind.Variable));
                from = i = v;
            }
            else i++;
        }
        if (end > from) tokens.Add(new(from, end - from, kind));
    }

    /// <summary>Index just past the {{...}} that starts at <paramref name="at"/>, or 0 when none starts there.</summary>
    internal static int VariableEnd(string text, int at)
    {
        if (at + 1 >= text.Length || text[at] != '{' || text[at + 1] != '{') return 0;
        var close = text.IndexOf("}}", at + 2, StringComparison.Ordinal);
        return close < 0 || text.IndexOfAny(['\n', '"'], at + 2, close - at - 2) >= 0 ? 0 : close + 2;
    }

    static bool IsJson(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        try { using var _ = JsonDocument.Parse(text); return true; }
        catch (JsonException) { return false; }
    }

    // Index just past the closing quote of the string that starts at 'start'.
    static int EndOfString(string text, int start)
    {
        var i = start + 1;
        while (i < text.Length && text[i] != '"') i += text[i] == (char)92 ? 2 : 1;   // a backslash escapes the next character
        return Math.Min(i + 1, text.Length);
    }

    // A string is a property name when the next non-blank character is a colon.
    static bool FollowedByColon(string text, int from)
    {
        while (from < text.Length && char.IsWhiteSpace(text[from])) from++;
        return from < text.Length && text[from] == ':';
    }
}
