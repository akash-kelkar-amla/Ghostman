using System.Xml;
using System.Xml.Linq;
using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

/// <summary>Result of beautifying a request body: the text to show (unchanged when it could not be formatted) and what happened.</summary>
public record BeautifyResult(string Text, string Message);

/// <summary>Formats a raw request body as indented JSON or XML. Never throws: a body it cannot format comes back unchanged with the reason.</summary>
public static class BodyBeautifier
{
    /// <param name="indent">Spaces per indent level (Settings: 2 to 10).</param>
    public static BeautifyResult Beautify(string body, RawLanguage language, int indent = 2)
    {
        if (string.IsNullOrWhiteSpace(body)) return new(body, "Nothing to beautify.");

        return (language == RawLanguage.Auto ? RawLanguages.Detect(body) : language) switch
        {
            RawLanguage.Json => Json(body, indent),
            RawLanguage.Xml => Xml(body, BodyFormatter.Pad(indent)),
            _ => new(body, language == RawLanguage.Auto ? "Can't tell the language: pick JSON or XML." : "Beautify supports JSON and XML."),
        };
    }

    static BeautifyResult Json(string body, int indent)
    {
        if (BodyFormatter.TryPretty(body, out var pretty, out var line, indent)) return new(Lf(pretty), "Formatted as JSON.");

        // {{variables}} outside quotes are not JSON; swap each for a number, format, then swap back. The number's prefix
        // is one the body does not contain, so swapping back can never touch a number the user wrote (#122).
        var prefix = 31415926L;
        while (body.Contains(prefix.ToString())) prefix++;
        var tokens = new List<string>();
        var swapped = System.Text.RegularExpressions.Regex.Replace(body, @"\{\{[^{}]*\}\}", m =>
        {
            tokens.Add(m.Value);
            return prefix + (tokens.Count - 1).ToString("D6");
        });
        if (tokens.Count > 0 && BodyFormatter.TryPretty(swapped, out pretty, out _, indent))
        {
            for (var i = 0; i < tokens.Count; i++) pretty = pretty.Replace(prefix + i.ToString("D6"), tokens[i]);
            return new(Lf(pretty), "Formatted as JSON.");
        }
        return new(body, line > 0 ? $"Not valid JSON (line {line})." : "Not valid JSON.");
    }

    static BeautifyResult Xml(string body, string pad)
    {
        try
        {
            // DTDs are refused: a request body has no use for them and they are how XML bombs are built.
            using var reader = XmlReader.Create(new StringReader(body), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            var doc = XDocument.Load(reader);
            var text = new StringWriter();
            // Same output as doc.ToString(), with the indent chosen in Settings.
            using (var writer = XmlWriter.Create(text, new XmlWriterSettings { Indent = true, IndentChars = pad, OmitXmlDeclaration = true, NewLineChars = "\n" }))
                doc.Save(writer);
            return new((doc.Declaration is { } d ? d + "\n" : "") + text, "Formatted as XML.");
        }
        catch (XmlException e)
        {
            return new(body, $"Not valid XML (line {e.LineNumber}).");
        }
    }

    static string Lf(string text) => text.Replace("\r\n", "\n");
}
