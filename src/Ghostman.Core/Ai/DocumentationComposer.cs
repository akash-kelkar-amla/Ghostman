using System.Text;
using Ghostman.Core.Models;

namespace Ghostman.Core.Ai;

/// <summary>
/// Composes live Markdown documentation for a request, folder (recursively), or collection (recursively)
/// from stored overviews and child items (ADR 0087).
/// </summary>
public static class DocumentationComposer
{
    public static string ComposeRequest(RequestDef request, int headingLevel = 1)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sb = new StringBuilder();
        AppendRequest(sb, request, headingLevel);
        return sb.ToString().TrimEnd();
    }

    public static string ComposeFolder(Collection collection, Folder folder, int headingLevel = 1)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(folder);

        var layout = FolderTree.LayoutOf(collection);
        var sb = new StringBuilder();
        AppendFolder(sb, layout, folder, headingLevel);
        return sb.ToString().TrimEnd();
    }

    public static string ComposeCollection(Collection collection)
    {
        ArgumentNullException.ThrowIfNull(collection);

        var layout = FolderTree.LayoutOf(collection);
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(string.IsNullOrWhiteSpace(collection.Name) ? "Untitled Collection" : collection.Name);
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(collection.Documentation))
        {
            sb.AppendLine(collection.Documentation.Trim());
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("*No collection overview yet.*");
            sb.AppendLine();
        }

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

        if (!string.IsNullOrWhiteSpace(folder.Documentation))
        {
            sb.AppendLine(folder.Documentation.Trim());
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("*No folder overview yet.*");
            sb.AppendLine();
        }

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

        if (!string.IsNullOrWhiteSpace(req.Documentation))
        {
            sb.AppendLine(req.Documentation.Trim());
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine("*No documentation yet.*");
            sb.AppendLine();
        }
    }
}
