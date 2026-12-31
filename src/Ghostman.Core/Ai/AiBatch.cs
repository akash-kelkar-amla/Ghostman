using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Core.Ai;

public sealed record AiBatchProgress(int Completed, int Total, string CurrentItemName);

public sealed record AiBatchResult(int GeneratedCount, int SkippedCount, IReadOnlyList<string> Errors);

/// <summary>
/// One run of an AI generator over many items: progress, cancellation, skipping what is already written, and
/// collecting errors, so one failing item does not stop the rest.
/// </summary>
sealed class AiBatch(bool missingOnly, int total, IProgress<AiBatchProgress>? progress, CancellationToken ct)
{
    readonly List<string> errors = [];
    int completed, generated, skipped;

    public async Task StepAsync(string kind, string name, string? existing, Func<Task> generate)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Report(new(completed++, total, name));
        if (missingOnly && !string.IsNullOrWhiteSpace(existing))
        {
            skipped++;
            return;
        }
        try
        {
            await generate();
            generated++;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Add($"{kind} \"{name}\": {ex.Message}");
        }
    }

    public AiBatchResult Finish(string name)
    {
        progress?.Report(new(total, total, name));
        return new(generated, skipped, errors);
    }

    /// <summary>The newest saved response of a request, as the sample the AI sees.</summary>
    public static ResponseResult? LastSavedResponse(RequestDef req) =>
        req.SavedResponses.LastOrDefault() is { } s ? new(s.Status, s.Reason, s.ElapsedMs, s.SizeBytes, s.Headers, s.Body, null) : null;
}
