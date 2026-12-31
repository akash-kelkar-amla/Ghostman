using System.Text.Json;

namespace Ghostman.Core.Http;

/// <summary>Naming the file a response body is saved to.</summary>
public static class ResponseFile
{
    /// <summary>"response.json" when the body is JSON, otherwise "response.txt".</summary>
    public static string SuggestedName(ResponseResult r)
    {
        try { JsonDocument.Parse(r.Body); return "response.json"; }
        catch (JsonException) { return "response.txt"; }
    }
}
