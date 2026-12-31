using System.Text.RegularExpressions;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;

namespace Ghostman.Core.Http;

/// <summary>Coloured tokens for a raw request body being edited; only the {{variables}} when the language has no colours.</summary>
public static partial class BodyHighlighter
{
    // Above this the editor skips colouring: the coloured copy is rebuilt on every keystroke.
    public const int MaxLength = 200_000;

    public static IReadOnlyList<JsonToken> Tokenize(string body, RawLanguage language)
    {
        if (body.Length is 0 or > MaxLength) return [];
        return (language == RawLanguage.Auto ? RawLanguages.Detect(body) : language) switch
        {
            RawLanguage.Json => JsonHighlighter.TokenizeLoose(body),
            RawLanguage.Xml => Xml(body),
            _ => VariableScanner.Find(body),   // no language colours, but {{variables}} still stand out
        };
    }

    // Comments, tags (the < or </, the name, then attributes), and {{variables}}; text between tags is left plain.
    static List<JsonToken> Xml(string text)
    {
        var tokens = new List<JsonToken>();
        foreach (Match m in XmlPart().Matches(text))
        {
            if (m.Groups["var"].Success) tokens.Add(new(m.Index, m.Length, JsonTokenKind.Variable));
            else if (m.Groups["comment"].Success) tokens.Add(new(m.Index, m.Length, JsonTokenKind.Punctuation));
            else if (m.Groups["tag"].Success) AddTag(tokens, text, m);
        }
        return tokens;
    }

    static void AddTag(List<JsonToken> tokens, string text, Match tag)
    {
        var open = tag.Groups["open"];
        tokens.Add(new(open.Index, open.Length, JsonTokenKind.Punctuation));
        var name = tag.Groups["name"];
        if (name.Length > 0) tokens.Add(new(name.Index, name.Length, JsonTokenKind.Key));
        foreach (Capture c in tag.Groups["attr"].Captures) tokens.Add(new(c.Index, c.Length, JsonTokenKind.Literal));
        foreach (Capture c in tag.Groups["value"].Captures) JsonHighlighter.AddStringParts(tokens, text, c.Index, c.Index + c.Length, JsonTokenKind.String);
        foreach (Capture c in tag.Groups["punct"].Captures) tokens.Add(new(c.Index, c.Length, JsonTokenKind.Punctuation));
        tokens.Sort((a, b) => a.Start.CompareTo(b.Start));
    }

    [GeneratedRegex("""
        (?<comment><!--.*?(?:-->|$))
        |(?<var>\{\{[^{}\n]*\}\})
        |(?<tag>(?<open></?|<[?!])(?<name>[\w:.-]*)
            (?:\s+(?<attr>[\w:.-]+)(?:\s*(?<punct>=)\s*(?<value>"[^"]*"|'[^']*'))?)*
            \s*(?<punct>\??/?>|\?>))
        """, RegexOptions.Singleline | RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex XmlPart();
}
