using Ghostman.Core.Models;
using Ghostman.Core.Scripting;

namespace Ghostman.Core.Ai;

public enum TestGenerationMode
{
    /// <summary>Only generate tests for requests whose PostResponseScript is currently empty.</summary>
    MissingOnly,

    /// <summary>Append newly generated tests to any existing PostResponseScript.</summary>
    AppendToExisting,

    /// <summary>Regenerate PostResponseScript for all requests in scope, overwriting existing tests.</summary>
    RegenerateAll,
}

/// <summary>
/// Orchestrates batch AI test generation (<c>gm.test</c> / <c>gm.expect</c>) for a collection,
/// folder, or selected request list, with progress and cancellation support.
/// </summary>
public sealed class TestSuiteGenerator
{
    readonly IAiClient client;

    public TestSuiteGenerator(IAiClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public Task<AiBatchResult> GenerateForFolderAsync(
        Collection collection,
        Folder folder,
        TestGenerationMode mode,
        string? instructions,
        RequestSettings settings,
        IProgress<AiBatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(folder);

        var requests = CollectionRunner.CollectRequests(collection, folder);
        return GenerateForRequestsAsync(requests, mode, instructions, settings, progress, cancellationToken);
    }

    public Task<AiBatchResult> GenerateForCollectionAsync(
        Collection collection,
        TestGenerationMode mode,
        string? instructions,
        RequestSettings settings,
        IProgress<AiBatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);

        var requests = CollectionRunner.CollectRequests(collection);
        return GenerateForRequestsAsync(requests, mode, instructions, settings, progress, cancellationToken);
    }

    public async Task<AiBatchResult> GenerateForRequestsAsync(
        IReadOnlyList<RequestDef> requests,
        TestGenerationMode mode,
        string? instructions,
        RequestSettings settings,
        IProgress<AiBatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);

        var batch = new AiBatch(mode == TestGenerationMode.MissingOnly, requests.Count, progress, cancellationToken);
        foreach (var req in requests)
            await batch.StepAsync("Request", req.Name, req.PostResponseScript, async () =>
            {
                var avoidDuplicates = mode != TestGenerationMode.RegenerateAll;
                var script = await client.GenerateRequestTestsAsync(req, AiBatch.LastSavedResponse(req), instructions, settings, cancellationToken, avoidDuplicates);
                req.PostResponseScript = mode == TestGenerationMode.AppendToExisting && !string.IsNullOrWhiteSpace(req.PostResponseScript)
                    ? $"{req.PostResponseScript.TrimEnd()}\n\n{script.Trim()}"
                    : script;
            });
        return batch.Finish(requests.LastOrDefault()?.Name ?? "");
    }
}
