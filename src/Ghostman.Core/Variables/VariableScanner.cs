using System.Text.RegularExpressions;
using Ghostman.Core.Http;

namespace Ghostman.Core.Variables;

/// <summary>Finds {{variables}} in a text, flags the unknown ones, and works out what to offer while one is being typed.</summary>
public static partial class VariableScanner
{
    /// <summary>Every {{...}} in <paramref name="text"/> as a Variable token.</summary>
    public static IReadOnlyList<JsonToken> Find(string text) =>
        text.Length == 0 ? [] : [.. Braces().Matches(text).Select(m => new JsonToken(m.Index, m.Length, JsonTokenKind.Variable))];

    /// <summary>The name inside a {{token}}, without braces or surrounding blanks.</summary>
    public static string NameOf(string token) => token.Trim('{', '}', ' ', '\t');

    /// <summary>The tokens with each Variable that <paramref name="isKnown"/> rejects turned into a MissingVariable.</summary>
    public static IReadOnlyList<JsonToken> Flag(IReadOnlyList<JsonToken> tokens, string text, Func<string, bool> isKnown) =>
        [.. tokens.Select(t => t.Kind == JsonTokenKind.Variable && !isKnown(NameOf(text.Substring(t.Start, t.Length))) ? t with { Kind = JsonTokenKind.MissingVariable } : t)];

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
