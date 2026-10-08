using System.Text.Encodings.Web;
using System.Text.Json;

namespace Ghostman.Core.Http;

public static class BodyFormatter
{
    // Readable output: quotes as \" and non-ASCII kept as typed (the default encoder writes " and é).
    // The text goes to a text box, never into HTML, so the relaxed escaping is safe.
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Indents JSON; anything that is not JSON is returned unchanged.</summary>
    public static string Pretty(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return JsonSerializer.Serialize(doc.RootElement, Indented);
        }
        catch (JsonException) { return text; }
    }
}
