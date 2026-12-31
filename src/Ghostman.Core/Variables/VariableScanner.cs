using System.Text.RegularExpressions;
using Ghostman.Core.Http;

namespace Ghostman.Core.Variables;

/// <summary>Finds {{variables}} in a text, flags the unknown ones, and works out what to offer while one is being typed.</summary>
public static partial class VariableScanner
{
    /// <summary>Every {{...}} in <paramref name="text"/> as a Variable token.</summary>
    public static IReadOnlyList<JsonToken> Find(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("{{")) return [];
        var matches = Braces().Matches(text);
        if (matches.Count == 0) return [];
        var tokens = new List<JsonToken>(matches.Count);
        foreach (Match m in matches)
            tokens.Add(new JsonToken(m.Index, m.Length, JsonTokenKind.Variable));
        return tokens;
    }

    /// <summary>The name of the {{variable}} that covers <paramref name="index"/>; null when there is none.</summary>
    public static string? NameAt(string? text, int index)
    {
        if (string.IsNullOrEmpty(text) || index < 0) return null;
        foreach (var t in Find(text))
            if (index >= t.Start && index < t.Start + t.Length)
                return NameOf(text.AsSpan(t.Start, t.Length));
        return null;
    }

    /// <summary>The name inside a {{token}}, without braces or surrounding blanks.</summary>
    public static string NameOf(string token) => NameOf(token.AsSpan());

    /// <summary>The name inside a {{token}} span, without braces or surrounding blanks.</summary>
    public static string NameOf(ReadOnlySpan<char> span) =>
        span.Trim(['{', '}', ' ', '\t']).ToString();

    /// <summary>The tokens with each Variable that <paramref name="isKnown"/> rejects turned into a MissingVariable.</summary>
    public static IReadOnlyList<JsonToken> Flag(IReadOnlyList<JsonToken> tokens, string text, Func<string, bool> isKnown)
    {
        if (tokens.Count == 0) return [];
        var result = new List<JsonToken>(tokens.Count);
        var textSpan = text.AsSpan();
        for (var i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind == JsonTokenKind.Variable)
            {
                var name = NameOf(textSpan.Slice(t.Start, t.Length));
                result.Add(!isKnown(name) ? t with { Kind = JsonTokenKind.MissingVariable } : t);
            }
            else
            {
                result.Add(t);
            }
        }
        return result;
    }

    /// <summary>When the caret sits inside an unfinished "{{na", where the name starts and what has been typed of it; otherwise null.</summary>
    public static (int Start, string Prefix)? Completing(string text, int caret)
    {
        if (caret < 0 || caret > text.Length) return null;
        var m = Typing().Match(text[..caret]);
        return m.Success ? (m.Index + 2, m.Groups[1].Value) : null;
    }

    /// <summary>
    /// What picking <paramref name="name"/> does to the text: replace [Start, caret) with Replacement (the name, plus closing
    /// braces unless they follow already), leaving the caret at Caret. A small edit, so the box's undo history survives it.
    /// </summary>
    public static (int Start, string Replacement, int Caret) Complete(string text, int caret, string name)
    {
        var (start, _) = Completing(text, caret) ?? (caret, "");
        return (start, name + (text[caret..].StartsWith("}}") ? "" : "}}"), start + name.Length + 2);
    }

    [GeneratedRegex(@"\{\{[^{}\r\n]*\}\}")]
    private static partial Regex Braces();

    [GeneratedRegex(@"\{\{([^{}\s]*)$")]
    private static partial Regex Typing();
}
