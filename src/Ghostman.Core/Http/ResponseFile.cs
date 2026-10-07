using System.Text.Json;

namespace Ghostman.Core.Http;

/// <summary>Writing a response body to disk.</summary>
public static class ResponseFile
{
    /// <summary>"response.json" when the body is JSON, otherwise "response.txt".</summary>
    public static string SuggestedName(ResponseResult r)
    {
        try { JsonDocument.Parse(r.Body); return "response.json"; }
        catch (JsonException) { return "response.txt"; }
    }

    public static void Write(string path, ResponseResult r) => File.WriteAllText(path, r.Body);

    /// <summary>Writes exactly the text a viewer is showing (pretty or raw).</summary>
    public static void WriteText(string path, string text) => File.WriteAllText(path, text);
}
