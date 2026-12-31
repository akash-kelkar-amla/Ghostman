using System.Text.Json;

namespace Ghostman.Core.Http;

public static class BodyFormatter
{

    /// <summary>Indents JSON; anything that is not JSON is returned unchanged.</summary>
    public static string Pretty(string text, int indent = 2) => TryPretty(text, out var pretty, out _, indent) ? pretty : text;

    /// <summary>The indent as spaces, kept within 0 to 10: the size comes from a data file anyone can edit.</summary>
    public static string Pad(int indent) => new(' ', Clamp(indent));

    static int Clamp(int indent) => Math.Clamp(indent, 0, 10);

    /// <summary>
    /// Indents JSON by <paramref name="indent"/> spaces per level (Settings: 2 to 10). When the text is not JSON,
    /// returns false and the 1-based line of the problem (0 when unknown).
    /// </summary>
    public static bool TryPretty(string text, out string pretty, out int errorLine, int indent = 2)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            pretty = ReadableJson.Serialize(doc.RootElement, Clamp(indent)); // characters kept as typed (#181)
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
