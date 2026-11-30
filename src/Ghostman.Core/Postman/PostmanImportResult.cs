using Ghostman.Core.Models;

namespace Ghostman.Core.Postman;

/// <summary>A collection read from a Postman file (its variables in <see cref="Collection.Variables"/>), and what could not be carried over.</summary>
public record PostmanImportResult(Collection Collection, IReadOnlyList<string> Warnings)
{
    public int RequestCount => Collection.Requests.Count;
}

/// <summary>The file is not a readable Postman collection.</summary>
public class PostmanFormatException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>A file that does not parse, in plain words (#59); the parser's text stays in <see cref="Exception.InnerException"/>.</summary>
    public static PostmanFormatException NotJson(System.Text.Json.JsonException e) =>
        new($"The file is not valid JSON{(e.LineNumber is { } line ? $" (near line {line + 1})" : "")}: it may be cut off or damaged.", e);
}
