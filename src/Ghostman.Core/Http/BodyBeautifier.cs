using System.Xml;
using System.Xml.Linq;
using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

/// <summary>Result of beautifying a request body: the text to show (unchanged when it could not be formatted) and what happened.</summary>
public record BeautifyResult(string Text, string Message);

/// <summary>Formats a raw request body as indented JSON or XML. Never throws: a body it cannot format comes back unchanged with the reason.</summary>
public static class BodyBeautifier
{
    public static BeautifyResult Beautify(string body, RawLanguage language)
    {
        var first = body.TrimStart().FirstOrDefault();
        if (first == default) return new(body, "Nothing to beautify.");

        var kind = language switch
        {
            RawLanguage.Json => "JSON",
            RawLanguage.Xml => "XML",
            RawLanguage.Auto => first is '{' or '[' ? "JSON" : first == '<' ? "XML" : null,
            _ => null,
        };
        return kind switch
        {
            "JSON" => Json(body),
            "XML" => Xml(body),
            _ => new(body, language == RawLanguage.Auto ? "Can't tell the language: pick JSON or XML." : "Beautify supports JSON and XML."),
        };
    }

    static BeautifyResult Json(string body)
    {
        if (BodyFormatter.TryPretty(body, out var pretty, out var line)) return new(Lf(pretty), "Formatted as JSON.");

        // {{variables}} outside quotes are not JSON; swap each for a number that cannot occur by accident, format, then swap back.
        var tokens = new List<string>();
        var swapped = System.Text.RegularExpressions.Regex.Replace(body, @"\{\{[^{}]*\}\}", m =>
        {
            tokens.Add(m.Value);
            return "31415926" + (tokens.Count - 1).ToString("D6");
        });
        if (tokens.Count > 0 && BodyFormatter.TryPretty(swapped, out pretty, out _))
        {
            for (var i = 0; i < tokens.Count; i++) pretty = pretty.Replace("31415926" + i.ToString("D6"), tokens[i]);
            return new(Lf(pretty), "Formatted as JSON.");
        }
        return new(body, line > 0 ? $"Not valid JSON (line {line})." : "Not valid JSON.");
    }

    static BeautifyResult Xml(string body)
    {
        try
        {
            // DTDs are refused: a request body has no use for them and they are how XML bombs are built.
            using var reader = XmlReader.Create(new StringReader(body), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            var doc = XDocument.Load(reader);
            var text = (doc.Declaration is { } d ? d + "\n" : "") + Lf(doc.ToString());
            return new(text, "Formatted as XML.");
        }
        catch (XmlException e)
        {
            return new(body, $"Not valid XML (line {e.LineNumber}).");
        }
    }

    static string Lf(string text) => text.Replace("\r\n", "\n");
}
