using Ghostman.Core.Http;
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

public sealed record TestGenerationProgress(int Completed, int Total, string CurrentItemName);

public sealed record TestGenerationResult(
    int GeneratedCount,
    int SkippedCount,
    IReadOnlyList<string> Errors);

/// <summary>
/// Orchestrates batch AI test generation (<c>gm.test</c> / <c>gm.expect</c>) for a collection,
/// folder, or selected request list, with progress and cancellation support.
/// </summary>
public sealed class TestSuiteGenerator
{
    readonly IGeminiClient client;

    public TestSuiteGenerator(IGeminiClient client)
    {
        this.client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public Task<TestGenerationResult> GenerateForFolderAsync(
        Collection collection,
        Folder folder,
        TestGenerationMode mode,
        string? instructions,
        string apiKey,
        string model = GeminiClient.DefaultModel,
        IProgress<TestGenerationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(folder);

        var requests = CollectionRunner.CollectRequests(collection, folder);
        return GenerateForRequestsAsync(requests, mode, instructions, apiKey, model, progress, cancellationToken);
    }

    public Task<TestGenerationResult> GenerateForCollectionAsync(
        Collection collection,
        TestGenerationMode mode,
        string? instructions,
        string apiKey,
        string model = GeminiClient.DefaultModel,
        IProgress<TestGenerationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);

        var requests = CollectionRunner.CollectRequests(collection);
        return GenerateForRequestsAsync(requests, mode, instructions, apiKey, model, progress, cancellationToken);
    }

    public async Task<TestGenerationResult> GenerateForRequestsAsync(
        IReadOnlyList<RequestDef> requests,
        TestGenerationMode mode,
        string? instructions,
        string apiKey,
        string model = GeminiClient.DefaultModel,
        IProgress<TestGenerationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);

        var total = requests.Count;
        var completed = 0;
        var generated = 0;
        var skipped = 0;
        var errors = new List<string>();

        foreach (var req in requests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new TestGenerationProgress(completed, total, req.Name));

            if (mode == TestGenerationMode.MissingOnly && !string.IsNullOrWhiteSpace(req.PostResponseScript))
            {
                skipped++;
                completed++;
                continue;
            }

            try
            {
                var sample = LastSavedResponse(req);
                var avoidDuplicates = mode != TestGenerationMode.RegenerateAll;
                var script = await client.GenerateRequestTestsAsync(req, sample, instructions, apiKey, model, cancellationToken, avoidDuplicates);

                if (mode == TestGenerationMode.AppendToExisting && !string.IsNullOrWhiteSpace(req.PostResponseScript))
                    req.PostResponseScript = $"{req.PostResponseScript.TrimEnd()}\n\n{script.Trim()}";
                else
                    req.PostResponseScript = script;

                generated++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                errors.Add($"Request \"{req.Name}\": {ex.Message}");
            }

            completed++;
        }

        progress?.Report(new TestGenerationProgress(total, total, requests.LastOrDefault()?.Name ?? ""));
        return new TestGenerationResult(generated, skipped, errors);
    }

    static ResponseResult? LastSavedResponse(RequestDef req)
    {
        var s = req.SavedResponses.LastOrDefault();
        return s == null ? null : new ResponseResult(s.Status, s.Reason, s.ElapsedMs, s.SizeBytes, s.Headers, s.Body, null);
    }
}
