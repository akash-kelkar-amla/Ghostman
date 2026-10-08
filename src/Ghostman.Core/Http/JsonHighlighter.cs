using System.Text.Json;

namespace Ghostman.Core.Http;

public enum JsonTokenKind { Punctuation, Key, String, Number, Literal }

/// <summary>A coloured run in a JSON text: where it starts, how long it is, and what it is. Whitespace has no token.</summary>
public readonly record struct JsonToken(int Start, int Length, JsonTokenKind Kind);

/// <summary>Splits a JSON text into coloured tokens. Pure and UI-free; a view decides the actual colours.</summary>
public static class JsonHighlighter
{
    /// <summary>
    /// Tokens for <paramref name="text"/>, or an empty list when it is not valid JSON, so plain text is never
    /// coloured by accident. Offsets are character offsets into <paramref name="text"/>.
    /// </summary>
    public static IReadOnlyList<JsonToken> Tokenize(string text)
    {
        if (!IsJson(text)) return [];

        var tokens = new List<JsonToken>();
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (c == '"')
            {
                var end = EndOfString(text, i);
                tokens.Add(new(i, end - i, FollowedByColon(text, end) ? JsonTokenKind.Key : JsonTokenKind.String));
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
