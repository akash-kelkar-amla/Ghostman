namespace Ghostman.Core.Http;

/// <summary>Content type for an uploaded file, by extension; anything unknown is a generic binary.</summary>
public static class MimeTypes
{
    static readonly Dictionary<string, string> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".json"] = "application/json", [".xml"] = "application/xml", [".txt"] = "text/plain", [".csv"] = "text/csv",
        [".html"] = "text/html", [".htm"] = "text/html", [".css"] = "text/css", [".js"] = "text/javascript",
        [".pdf"] = "application/pdf", [".zip"] = "application/zip",
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".svg"] = "image/svg+xml",
    };

    public static string For(string extension) => ByExtension.GetValueOrDefault(extension, "application/octet-stream");
}
