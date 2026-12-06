using System.Diagnostics;
using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Core.Scripting;

/// <summary>Configuration for a sequential collection or folder run.</summary>
public sealed record CollectionRunOptions(
    int Iterations = 1,
    int DelayMs = 0,
    IReadOnlyList<IReadOnlyDictionary<string, string>>? DataRows = null,
    int MaxStepsPerIteration = 500);

/// <summary>Outcome of a single request execution inside a collection run.</summary>
public sealed record RunStepResult(
    int Iteration,
    int StepIndex,
    RequestDef Request,
    string RequestName,
    string Method,
    string Url,
    ScriptedResult Result,
    string? NextRequestRequested,
    string? Error);

/// <summary>Aggregated summary of a completed or cancelled collection run.</summary>
public sealed record CollectionRunResult(
    IReadOnlyList<RunStepResult> Steps,
    int TotalRequests,
    int PassedTests,
    int FailedTests,
    long TotalDurationMs,
    bool Cancelled);

/// <summary>
/// Executes a collection or folder sequentially with iterations, inter-request delay,
/// CSV/JSON iteration data, and <c>gm.execution.setNextRequest</c> flow control.
/// </summary>
public static class CollectionRunner
{
    /// <summary>Returns all requests in <paramref name="owner"/> (or inside <paramref name="folder"/>) in tree order.</summary>
    public static List<RequestDef> CollectRequests(Collection owner, Folder? folder = null)
    {
        var layout = FolderTree.LayoutOf(owner);
        var list = new List<RequestDef>();

        void Walk(string parentId)
        {
            foreach (var child in layout.FoldersIn(parentId))
                Walk(child.Id);
            foreach (var req in layout.RequestsIn(parentId))
                list.Add(req);
        }

        Walk(folder?.Id ?? FolderTree.Root);
        return list;
    }

    public static async Task<CollectionRunResult> RunAsync(
        RequestExecutor executor,
        Collection owner,
        IReadOnlyList<RequestDef> requests,
        ScriptScopes baseScopes,
        CollectionRunOptions? options = null,
        RequestSettings? settings = null,
        IProgress<RunStepResult>? progress = null,
        CancellationToken ct = default)
    {
        options ??= new CollectionRunOptions();
        var iterations = Math.Max(1, options.Iterations);
        var delayMs = Math.Max(0, options.DelayMs);
        var maxSteps = Math.Max(1, options.MaxStepsPerIteration);

        var steps = new List<RunStepResult>();
        var totalSw = Stopwatch.StartNew();
        var passedTests = 0;
        var failedTests = 0;
        var cancelled = false;
        var hasSentAny = false;

        if (requests.Count == 0)
            return new(steps, 0, 0, 0, 0, false);

        try
        {
            for (var iter = 0; iter < iterations; iter++)
            {
                if (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                var iterData = options.DataRows != null && iter < options.DataRows.Count
                    ? options.DataRows[iter]
                    : null;
                var stepScopes = new ScriptScopes(baseScopes.Environment, baseScopes.Collection, baseScopes.Globals, iterData);

                var index = 0;
                var stepInIter = 0;
                while (index >= 0 && index < requests.Count)
                {
                    if (ct.IsCancellationRequested)
                    {
                        cancelled = true;
                        break;
                    }

                    if (stepInIter >= maxSteps)
                        break;

                    if (hasSentAny && delayMs > 0)
                        await Task.Delay(delayMs, ct);

                    var req = requests[index];
                    hasSentAny = true;
                    stepInIter++;

                    var result = await ScriptedRequest.SendAsync(
                        executor,
                        req,
                        stepScopes,
                        settings,
                        ct,
                        owner,
                        iter,
                        iterations);

                    var (hasNext, nextTarget) = ResolveNextRequestDirective(result);
                    string? stepError = result.PreRequest?.Error
                        ?? result.PostResponse?.Error
                        ?? (result.Response.IsHttpResponse ? null : result.Response.Error);

                    var nextIndex = index + 1;
                    if (hasNext)
                    {
                        if (nextTarget == null)
                        {
                            nextIndex = -1;
                        }
                        else
                        {
                            var found = FindRequestIndex(requests, nextTarget);
                            if (found >= 0)
                            {
                                nextIndex = found;
                            }
                            else
                            {
                                stepError ??= $"setNextRequest: request '{nextTarget}' was not found in this run.";
                                nextIndex = -1;
                            }
                        }
                    }

                    if (result.PreRequest != null)
                    {
                        passedTests += result.PreRequest.Tests.Count(t => t.Passed);
                        failedTests += result.PreRequest.Tests.Count(t => !t.Passed);
                    }
                    if (result.PostResponse != null)
                    {
                        passedTests += result.PostResponse.Tests.Count(t => t.Passed);
                        failedTests += result.PostResponse.Tests.Count(t => !t.Passed);
                    }

                    var step = new RunStepResult(
                        iter + 1,
                        steps.Count + 1,
                        req,
                        req.Name,
                        req.Method,
                        req.Url,
                        result,
                        hasNext ? (nextTarget ?? "(stop)") : null,
                        stepError);
                    steps.Add(step);
                    progress?.Report(step);

                    if (ct.IsCancellationRequested)
                    {
                        cancelled = true;
                        break;
                    }

                    index = nextIndex;
                }

                if (cancelled) break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            cancelled = true;
        }

        totalSw.Stop();
        return new(steps, steps.Count, passedTests, failedTests, totalSw.ElapsedMilliseconds, cancelled);
    }

    static (bool HasNext, string? Target) ResolveNextRequestDirective(ScriptedResult result)
    {
        if (result.PostResponse is { HasNextRequest: true } post)
            return (true, post.NextRequest);
        if (result.PreRequest is { HasNextRequest: true } pre)
            return (true, pre.NextRequest);
        return (false, null);
    }

    static int FindRequestIndex(IReadOnlyList<RequestDef> requests, string target)
    {
        for (var i = 0; i < requests.Count; i++)
            if (string.Equals(requests[i].Name, target, StringComparison.Ordinal))
                return i;
        for (var i = 0; i < requests.Count; i++)
            if (string.Equals(requests[i].Name, target, StringComparison.OrdinalIgnoreCase))
                return i;
        for (var i = 0; i < requests.Count; i++)
            if (string.Equals(requests[i].Id, target, StringComparison.Ordinal))
                return i;
        return -1;
    }
}
