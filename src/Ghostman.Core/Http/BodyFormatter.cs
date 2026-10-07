using System.Text.Json;

namespace Ghostman.Core.Http;

public static class BodyFormatter
{
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Indents JSON; anything that is not JSON is returned unchanged.</summary>
    public static string Pretty(string text)
    {
        try { return JsonSerializer.Serialize(JsonDocument.Parse(text).RootElement, Indented); }
        catch (JsonException) { return text; }
    }
}
