using Ghostman.Core.Http;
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

public sealed record DocumentationProgress(int Completed, int Total, string CurrentItemName);

public sealed record DocumentationGenerationResult(
    int GeneratedCount,
    int SkippedCount,
    IReadOnlyList<string> Errors);

/// <summary>
/// Orchestrates recursive AI documentation generation for a folder or collection (ADR 0087).
/// Traverses bottom-up (requests -> nested folders -> target overview) with progress and cancellation support.
/// </summary>
public sealed class DocumentationGenerator
{
    readonly IGeminiClient client;

    public DocumentationGenerator(IGeminiClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public async Task<DocumentationGenerationResult> GenerateForFolderAsync(
        Collection collection,
        Folder folder,
        DocumentationGenerationMode mode,
        string? instructions,
        string apiKey,
        string model = GeminiClient.DefaultModel,
        IProgress<DocumentationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(folder);

        var layout = FolderTree.LayoutOf(collection);
        var foldersPostOrder = CollectFoldersPostOrder(layout, folder);
        var folderIds = foldersPostOrder.Select(f => f.Id).ToHashSet();
        var requests = CollectRequestsInFolders(layout, folderIds);

        var total = (mode == DocumentationGenerationMode.OverviewOnly ? 0 : requests.Count + foldersPostOrder.Count - 1) + 1;
        var state = new BatchState();
        if (mode != DocumentationGenerationMode.OverviewOnly)
            await GenerateRequestsAsync(requests, mode, instructions, apiKey, model, progress, total, state, cancellationToken);

        var targetFolders = mode == DocumentationGenerationMode.OverviewOnly ? [folder] : foldersPostOrder;
        await GenerateFoldersAsync(layout, targetFolders, mode, instructions, apiKey, model, progress, total, state, cancellationToken);

        progress?.Report(new DocumentationProgress(total, total, folder.Name));
        return new DocumentationGenerationResult(state.Generated, state.Skipped, state.Errors);
    }

    public async Task<DocumentationGenerationResult> GenerateForCollectionAsync(
        Collection collection,
        DocumentationGenerationMode mode,
        string? instructions,
        string apiKey,
        string model = GeminiClient.DefaultModel,
        IProgress<DocumentationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);

        var layout = FolderTree.LayoutOf(collection);
        var foldersPostOrder = new List<Folder>();
        foreach (var rootFolder in layout.FoldersIn(FolderTree.Root))
            foldersPostOrder.AddRange(CollectFoldersPostOrder(layout, rootFolder));

        var allRequests = new List<RequestDef>(layout.RequestsIn(FolderTree.Root));
        allRequests.AddRange(CollectRequestsInFolders(layout, foldersPostOrder.Select(f => f.Id).ToHashSet()));

        var total = (mode == DocumentationGenerationMode.OverviewOnly ? 0 : allRequests.Count + foldersPostOrder.Count) + 1;
        var state = new BatchState();

        if (mode != DocumentationGenerationMode.OverviewOnly)
        {
            await GenerateRequestsAsync(allRequests, mode, instructions, apiKey, model, progress, total, state, cancellationToken);
            await GenerateFoldersAsync(layout, foldersPostOrder, mode, instructions, apiKey, model, progress, total, state, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new DocumentationProgress(state.Completed, total, collection.Name));

        if (mode == DocumentationGenerationMode.MissingOnly && !string.IsNullOrWhiteSpace(collection.Documentation))
        {
            state.Skipped++;
        }
        else
        {
            try
            {
                var sectionSummaries = new List<string>();
                foreach (var req in layout.RequestsIn(FolderTree.Root))
                    sectionSummaries.Add(SummarizeRequest(req));
                foreach (var f in layout.FoldersIn(FolderTree.Root))
                    sectionSummaries.Add(SummarizeFolder(f));

                collection.Documentation = await client.GenerateCollectionOverviewAsync(collection, sectionSummaries, instructions, apiKey, model, cancellationToken);
                state.Generated++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                state.Errors.Add($"Collection \"{collection.Name}\": {ex.Message}");
            }
        }

        progress?.Report(new DocumentationProgress(total, total, collection.Name));
        return new DocumentationGenerationResult(state.Generated, state.Skipped, state.Errors);
    }

    sealed class BatchState
    {
        public int Completed;
        public int Generated;
        public int Skipped;
        public List<string> Errors { get; } = new();
    }

    async Task GenerateRequestsAsync(
        IReadOnlyList<RequestDef> requests,
        DocumentationGenerationMode mode,
        string? instructions,
        string apiKey,
        string model,
        IProgress<DocumentationProgress>? progress,
        int total,
        BatchState state,
        CancellationToken cancellationToken)
    {
        foreach (var req in requests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new DocumentationProgress(state.Completed, total, req.Name));

            if (mode == DocumentationGenerationMode.MissingOnly && !string.IsNullOrWhiteSpace(req.Documentation))
            {
                state.Skipped++;
                state.Completed++;
                continue;
            }

            try
            {
                var sample = LastSavedResponse(req);
                req.Documentation = await client.GenerateRequestDocumentationAsync(req, sample, instructions, apiKey, model, cancellationToken);
                state.Generated++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                state.Errors.Add($"Request \"{req.Name}\": {ex.Message}");
            }

            state.Completed++;
        }
    }

    async Task GenerateFoldersAsync(
        FolderTree.Layout layout,
        IReadOnlyList<Folder> folders,
        DocumentationGenerationMode mode,
        string? instructions,
        string apiKey,
        string model,
        IProgress<DocumentationProgress>? progress,
        int total,
        BatchState state,
        CancellationToken cancellationToken)
    {
        foreach (var f in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new DocumentationProgress(state.Completed, total, f.Name));

            if (mode == DocumentationGenerationMode.MissingOnly && !string.IsNullOrWhiteSpace(f.Documentation))
            {
                state.Skipped++;
                state.Completed++;
                continue;
            }

            try
            {
                var summaries = SummarizeFolderChildren(layout, f);
                f.Documentation = await client.GenerateFolderOverviewAsync(f, summaries, instructions, apiKey, model, cancellationToken);
                state.Generated++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                state.Errors.Add($"Folder \"{f.Name}\": {ex.Message}");
            }

            state.Completed++;
        }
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

    static ResponseResult? LastSavedResponse(RequestDef req)
    {
        var s = req.SavedResponses.LastOrDefault();
        return s == null ? null : new ResponseResult(s.Status, s.Reason, s.ElapsedMs, s.SizeBytes, s.Headers, s.Body, null);
    }
}
