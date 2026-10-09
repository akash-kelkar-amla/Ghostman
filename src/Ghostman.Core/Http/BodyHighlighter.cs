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
        foreach (Capture c in tag.Groups["value"].Captures) AddValue(tokens, text, c);
        foreach (Capture c in tag.Groups["punct"].Captures) tokens.Add(new(c.Index, c.Length, JsonTokenKind.Punctuation));
        tokens.Sort((a, b) => a.Start.CompareTo(b.Start));
    }

    // An attribute value is a String token, cut around any {{variable}} in it.
    static void AddValue(List<JsonToken> tokens, string text, Capture value)
    {
        var from = value.Index;
        var end = value.Index + value.Length;
        for (var i = from; i < end;)
        {
            if (JsonHighlighter.VariableEnd(text, i) is var v and > 0 && v <= end)
            {
                if (i > from) tokens.Add(new(from, i - from, JsonTokenKind.String));
                tokens.Add(new(i, v - i, JsonTokenKind.Variable));
                from = i = v;
            }
            else i++;
        }
        if (end > from) tokens.Add(new(from, end - from, JsonTokenKind.String));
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
