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

        var pad = new string(' ', Math.Clamp(indent, 0, 10));   // clamped: the value comes from a data file anyone can edit
        return (language == RawLanguage.Auto ? RawLanguages.Detect(body) : language) switch
        {
            RawLanguage.Json => Json(body, pad),
            RawLanguage.Xml => Xml(body, pad),
            _ => new(body, language == RawLanguage.Auto ? "Can't tell the language: pick JSON or XML." : "Beautify supports JSON and XML."),
        };
    }

    // The serializer always indents by two spaces (.NET 8 has no indent size), so each line's indent is rewritten.
    // Safe because indented JSON never has a line break inside a string: leading spaces are always indentation.
    static string Reindent(string pretty, string pad) => pad.Length == 2 ? pretty
        : System.Text.RegularExpressions.Regex.Replace(pretty, "(?m)^ +", m => string.Concat(Enumerable.Repeat(pad, m.Length / 2)));

    static BeautifyResult Json(string body, string pad)
    {
        if (BodyFormatter.TryPretty(body, out var pretty, out var line)) return new(Reindent(Lf(pretty), pad), "Formatted as JSON.");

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
            return new(Reindent(Lf(pretty), pad), "Formatted as JSON.");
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
