namespace Ghostman.Core.Models;

/// <summary>
/// A collection or a folder: what the requests inside it inherit (ADR 0036). Each value is null when not set, and
/// is then not saved.
/// </summary>
public interface IRequestParent
{
    string Name { get; }

    /// <summary>Null = not set: a folder then inherits from what it is in, a collection sends none.</summary>
    AuthDef? Auth { get; set; }

    /// <summary>Run before every request inside, outermost parent first, then the request's own (ADR 0036, point 4).</summary>
    string? PreRequestScript { get; set; }

    /// <summary>Run after the response of every request inside, in the same order.</summary>
    string? PostResponseScript { get; set; }

    /// <summary>Markdown overview documentation for this collection or folder (ADR 0087). Null when empty.</summary>
    string? Documentation { get; set; }
}

/// <summary>Works out what a request takes from the collection and folders it is stored in (ADR 0036, point 3).</summary>
public static class RequestParents
{
    /// <summary>The collection, then the request's folders, outermost first. Empty for a request that is not stored.</summary>
    public static List<IRequestParent> Of(Collection? collection, RequestDef request) =>
        collection == null ? [] : [collection, .. FolderTree.ChainOf(collection, request.FolderId)];

    /// <summary>The auth the request is sent with: its own, or for Inherit the nearest parent's that sets one, else none.</summary>
    public static AuthDef EffectiveAuth(Collection? collection, RequestDef request) =>
        request.Auth.Type != AuthType.Inherit ? request.Auth
        : Of(collection, request).Select(p => p.Auth).LastOrDefault(a => a != null && a.Type != AuthType.Inherit) ?? new AuthDef();

    /// <summary>The request itself, or for Inherit a copy with the inherited auth filled in, ready for the builder.</summary>
    public static RequestDef Resolve(Collection? collection, RequestDef request)
    {
        if (request.Auth.Type != AuthType.Inherit) return request;
        var copy = request.Clone();
        copy.Auth = EffectiveAuth(collection, request).Clone();
        return copy;
    }

    /// <summary>How an error names where a script lives: <c>Collection "Shop"</c> or <c>Folder "Login"</c>.</summary>
    public static string Label(IRequestParent parent) => $"{(parent is Collection ? "Collection" : "Folder")} \"{parent.Name}\"";
}
