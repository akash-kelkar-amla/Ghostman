using System.Text.Encodings.Web;
using System.Text.Json;

namespace Ghostman.Core.Http;

public static class BodyFormatter
{
    // Readable output: quotes as \" and non-ASCII kept as typed (the default encoder writes " and é).
    // The text goes to a text box, never into HTML, so the relaxed escaping is safe.
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Indents JSON; anything that is not JSON is returned unchanged.</summary>
    public static string Pretty(string text) => TryPretty(text, out var pretty, out _) ? pretty : text;

    /// <summary>Indents JSON. When the text is not JSON, returns false and the 1-based line of the problem (0 when unknown).</summary>
    public static bool TryPretty(string text, out string pretty, out int errorLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            pretty = JsonSerializer.Serialize(doc.RootElement, Indented);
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
