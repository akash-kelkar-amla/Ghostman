namespace Ghostman.ViewModels;

/// <summary>How the requests of a collection can be ordered.</summary>
public enum RequestSort
{
    NameAscending,
    NameDescending,
    /// <summary>GET, POST, PUT, PATCH, DELETE, HEAD, OPTIONS; then by name.</summary>
    Method,
}
