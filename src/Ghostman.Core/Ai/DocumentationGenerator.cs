using Ghostman.Core.Models;

namespace Ghostman.Core.Ai;

public enum DocumentationGenerationMode
{
    /// <summary>Only generate documentation for items whose Documentation is currently empty.</summary>
    MissingOnly,

    /// <summary>Regenerate documentation for all items in scope, overwriting existing text.</summary>
    RegenerateAll,

    /// <summary>Only generate the target folder or collection overview from existing child docs.</summary>
    OverviewOnly,
}

/// <summary>
/// Orchestrates recursive AI documentation generation for a folder or collection (ADR 0087).
/// Traverses bottom-up (requests -> nested folders -> target overview) with progress and cancellation support.
/// </summary>
public sealed class DocumentationGenerator
{
    readonly IAiClient client;

    public DocumentationGenerator(IAiClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public async Task<AiBatchResult> GenerateForFolderAsync(
        Collection collection,
        Folder folder,
        DocumentationGenerationMode mode,
        string? instructions,
        RequestSettings settings,
        IProgress<AiBatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(folder);

        var layout = FolderTree.LayoutOf(collection);
        var foldersPostOrder = CollectFoldersPostOrder(layout, folder);
        var folderIds = foldersPostOrder.Select(f => f.Id).ToHashSet();
        var requests = CollectRequestsInFolders(layout, folderIds);

        var overviewOnly = mode == DocumentationGenerationMode.OverviewOnly;
        var total = (overviewOnly ? 0 : requests.Count + foldersPostOrder.Count - 1) + 1;
        var batch = new AiBatch(mode == DocumentationGenerationMode.MissingOnly, total, progress, cancellationToken);
        if (!overviewOnly) await GenerateRequestsAsync(batch, requests, instructions, settings, cancellationToken);
        await GenerateFoldersAsync(batch, layout, overviewOnly ? [folder] : foldersPostOrder, instructions, settings, cancellationToken);
        return batch.Finish(folder.Name);
    }

    public async Task<AiBatchResult> GenerateForCollectionAsync(
        Collection collection,
        DocumentationGenerationMode mode,
        string? instructions,
        RequestSettings settings,
        IProgress<AiBatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);

        var layout = FolderTree.LayoutOf(collection);
        var foldersPostOrder = new List<Folder>();
        foreach (var rootFolder in layout.FoldersIn(FolderTree.Root))
            foldersPostOrder.AddRange(CollectFoldersPostOrder(layout, rootFolder));

        var allRequests = new List<RequestDef>(layout.RequestsIn(FolderTree.Root));
        allRequests.AddRange(CollectRequestsInFolders(layout, foldersPostOrder.Select(f => f.Id).ToHashSet()));

        var overviewOnly = mode == DocumentationGenerationMode.OverviewOnly;
        var total = (overviewOnly ? 0 : allRequests.Count + foldersPostOrder.Count) + 1;
        var batch = new AiBatch(mode == DocumentationGenerationMode.MissingOnly, total, progress, cancellationToken);
        if (!overviewOnly)
        {
            await GenerateRequestsAsync(batch, allRequests, instructions, settings, cancellationToken);
            await GenerateFoldersAsync(batch, layout, foldersPostOrder, instructions, settings, cancellationToken);
        }

        await batch.StepAsync("Collection", collection.Name, collection.Documentation, async () =>
        {
            var summaries = layout.RequestsIn(FolderTree.Root).Select(SummarizeRequest)
                .Concat(layout.FoldersIn(FolderTree.Root).Select(SummarizeFolder)).ToList();
            collection.Documentation = await client.GenerateCollectionOverviewAsync(collection, summaries, instructions, settings, cancellationToken);
        });
        return batch.Finish(collection.Name);
    }

    async Task GenerateRequestsAsync(AiBatch batch, IReadOnlyList<RequestDef> requests, string? instructions, RequestSettings settings, CancellationToken ct)
    {
        foreach (var req in requests)
            await batch.StepAsync("Request", req.Name, req.Documentation, async () =>
                req.Documentation = await client.GenerateRequestDocumentationAsync(req, AiBatch.LastSavedResponse(req), instructions, settings, ct));
    }

    async Task GenerateFoldersAsync(AiBatch batch, FolderTree.Layout layout, IReadOnlyList<Folder> folders, string? instructions, RequestSettings settings, CancellationToken ct)
    {
        foreach (var f in folders)
            await batch.StepAsync("Folder", f.Name, f.Documentation, async () =>
                f.Documentation = await client.GenerateFolderOverviewAsync(f, SummarizeFolderChildren(layout, f), instructions, settings, ct));
    }

    static List<Folder> CollectFoldersPostOrder(FolderTree.Layout layout, Folder root)
    {
        var result = new List<Folder>();
        void Walk(Folder f)
        {
            foreach (var child in layout.FoldersIn(f.Id))
                Walk(child);
            result.Add(f);
        }
        Walk(root);
        return result;
    }

    static List<RequestDef> CollectRequestsInFolders(FolderTree.Layout layout, HashSet<string> folderIds)
    {
        var result = new List<RequestDef>();
        foreach (var id in folderIds)
            result.AddRange(layout.RequestsIn(id));
        return result;
    }

    static List<string> SummarizeFolderChildren(FolderTree.Layout layout, Folder folder)
    {
        var list = new List<string>();
        foreach (var req in layout.RequestsIn(folder.Id))
            list.Add(SummarizeRequest(req));
        foreach (var sub in layout.FoldersIn(folder.Id))
            list.Add(SummarizeFolder(sub));
        return list;
    }

    static string SummarizeRequest(RequestDef req)
    {
        var docPreview = string.IsNullOrWhiteSpace(req.Documentation) ? "(no doc)" : FirstLine(req.Documentation);
        return $"- Request \"{req.Name}\": {req.Method} {req.Url} — {docPreview}";
    }

    static string SummarizeFolder(Folder folder)
    {
        var docPreview = string.IsNullOrWhiteSpace(folder.Documentation) ? "(no overview)" : FirstLine(folder.Documentation);
        return $"- Folder \"{folder.Name}\" — {docPreview}";
    }

    static string FirstLine(string text)
    {
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return line.Length > 200 ? line[..200] + "..." : line;
    }
}
