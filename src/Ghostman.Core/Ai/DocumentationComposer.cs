using System.Text;
using Ghostman.Core.Models;

namespace Ghostman.Core.Ai;

/// <summary>
/// Composes live Markdown documentation for a request, folder (recursively), or collection (recursively)
/// from stored overviews and child items (ADR 0087).
/// </summary>
public static class DocumentationComposer
{
    public static string ComposeRequest(RequestDef request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sb = new StringBuilder();
        AppendRequest(sb, request, 1);
        return sb.ToString().TrimEnd();
    }

    public static string ComposeFolder(Collection collection, Folder folder)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(folder);

        var layout = FolderTree.LayoutOf(collection);
        var sb = new StringBuilder();
        AppendFolder(sb, layout, folder, 1);
        return sb.ToString().TrimEnd();
    }

    public static string ComposeCollection(Collection collection)
    {
        ArgumentNullException.ThrowIfNull(collection);

        var layout = FolderTree.LayoutOf(collection);
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(string.IsNullOrWhiteSpace(collection.Name) ? "Untitled Collection" : collection.Name);
        sb.AppendLine();

        sb.AppendLine(string.IsNullOrWhiteSpace(collection.Documentation) ? "*No collection overview yet.*" : collection.Documentation.Trim()).AppendLine();

        var rootRequests = layout.RequestsIn(FolderTree.Root);
        foreach (var req in rootRequests)
            AppendRequest(sb, req, 2);

        var rootFolders = layout.FoldersIn(FolderTree.Root);
        foreach (var folder in rootFolders)
            AppendFolder(sb, layout, folder, 2);

        return sb.ToString().TrimEnd();
    }

    static void AppendFolder(StringBuilder sb, FolderTree.Layout layout, Folder folder, int level)
    {
        var hashes = new string('#', Math.Clamp(level, 1, 6));
        sb.Append(hashes).Append(' ').AppendLine(string.IsNullOrWhiteSpace(folder.Name) ? "Untitled Folder" : folder.Name);
        sb.AppendLine();

        sb.AppendLine(string.IsNullOrWhiteSpace(folder.Documentation) ? "*No folder overview yet.*" : folder.Documentation.Trim()).AppendLine();

        foreach (var req in layout.RequestsIn(folder.Id))
            AppendRequest(sb, req, level + 1);

        foreach (var child in layout.FoldersIn(folder.Id))
            AppendFolder(sb, layout, child, level + 1);
    }

    static void AppendRequest(StringBuilder sb, RequestDef req, int level)
    {
        var hashes = new string('#', Math.Clamp(level, 1, 6));
        var title = string.IsNullOrWhiteSpace(req.Name) ? $"{req.Method} {req.Url}".Trim() : req.Name;
        sb.Append(hashes).Append(' ').AppendLine(string.IsNullOrWhiteSpace(title) ? "Untitled Request" : title);
        sb.AppendLine();
        sb.Append("`").Append(req.Method).Append(' ').Append(string.IsNullOrWhiteSpace(req.Url) ? "(no URL)" : req.Url).AppendLine("`");
        sb.AppendLine();

        sb.AppendLine(string.IsNullOrWhiteSpace(req.Documentation) ? "*No documentation yet.*" : req.Documentation.Trim()).AppendLine();
    }
}
