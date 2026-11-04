using Ghostman.Core.Models;

namespace Ghostman.Core.Postman;

/// <summary>A collection read from a Postman file (its variables in <see cref="Collection.Variables"/>), and what could not be carried over.</summary>
public record PostmanImportResult(Collection Collection, IReadOnlyList<string> Warnings)
{
    public int RequestCount => Collection.Requests.Count;
}

/// <summary>The file is not a readable Postman collection.</summary>
public class PostmanFormatException(string message) : Exception(message);
