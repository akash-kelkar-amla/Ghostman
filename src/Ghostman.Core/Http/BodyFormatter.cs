using System.Text.Encodings.Web;
using System.Text.Json;

namespace Ghostman.Core.Http;

public static class BodyFormatter
{
    // Readable output: quotes as \" and non-ASCII kept as typed (the default encoder writes " and é).
    // The text goes to a text box, never into HTML, so the relaxed escaping is safe.
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Indents JSON; anything that is not JSON is returned unchanged.</summary>
    public static string Pretty(string text, int indent = 2) => TryPretty(text, out var pretty, out _, indent) ? pretty : text;

    /// <summary>The indent as spaces, kept within 0 to 10: the size comes from a data file anyone can edit.</summary>
    public static string Pad(int indent) => new(' ', Math.Clamp(indent, 0, 10));

    // The serializer always indents by two spaces (.NET 8 has no indent size), so each line's indent is rewritten.
    // Safe because indented JSON never has a line break inside a string: leading spaces are always indentation.
    static string Reindent(string pretty, string pad) => pad.Length == 2 ? pretty
        : System.Text.RegularExpressions.Regex.Replace(pretty, "(?m)^ +", m => string.Concat(Enumerable.Repeat(pad, m.Length / 2)));

    /// <summary>
    /// Indents JSON by <paramref name="indent"/> spaces per level (Settings: 2 to 10). When the text is not JSON,
    /// returns false and the 1-based line of the problem (0 when unknown).
    /// </summary>
    public static bool TryPretty(string text, out string pretty, out int errorLine, int indent = 2)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            pretty = Reindent(JsonSerializer.Serialize(doc.RootElement, Indented), Pad(indent));
            errorLine = 0;
            return true;
        }
        catch (JsonException e)
        {
            pretty = text;
            errorLine = (int)(e.LineNumber ?? -1) + 1;
            return false;
        }
    }
}
