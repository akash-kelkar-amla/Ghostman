using Ghostman.Core.GraphQL;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;

namespace Ghostman.Core.Scripting;

/// <summary>
/// The three variable lists a request uses, kept apart so a script's write lands in the scope it names (ADR 0035,
/// point 7). Environment is null when none is selected.
/// </summary>
public record ScriptScopes(EnvironmentSet? Environment, IList<Variable>? Collection, IList<Variable>? Globals, IReadOnlyDictionary<string, string>? IterationData = null)
{
    /// <summary>One set in lookup order, as the request is resolved against (ADR 0024).</summary>
    public EnvironmentSet? Merge() => VariableScope.Merge(Environment, Collection, Globals, IterationData);

    public VariableSnapshot Snapshot() =>
        new(Environment == null ? null : VariableSnapshot.Of(Environment.Vars),
            Collection == null ? null : VariableSnapshot.Of(Collection),
            VariableSnapshot.Of(Globals),
            IterationData == null ? null : new Dictionary<string, string>(IterationData));

    /// <summary>
    /// Applies a script's writes to the real lists. A set changes the first enabled variable of that name (else the
    /// first one, which it enables), keeping its Secret flag, or adds a new plain variable. An unset removes every
    /// variable of that name. Only the current value is written, never the initial one that sync and exports carry (ADR 0095).
    /// </summary>
    public void Apply(IEnumerable<VariableWrite> writes)
    {
        foreach (var w in writes)
        {
            var list = w.Scope switch { ScriptScope.Environment => Environment?.Vars, ScriptScope.Collection => Collection, _ => Globals };
            if (list == null) continue;
            if (w.Value == null)
            {
                for (var i = list.Count - 1; i >= 0; i--) if (list[i].Key == w.Key) list.RemoveAt(i);
                continue;
            }
            var v = list.FirstOrDefault(x => x.Key == w.Key && x.Enabled) ?? list.FirstOrDefault(x => x.Key == w.Key);
            if (v == null) list.Add(new Variable { Key = w.Key, Value = w.Value });
            else { v.Value = w.Value; v.Enabled = true; }
        }
    }
}

/// <summary>A response with the reports of the scripts that ran around it (null when a request has no such script).</summary>
public record ScriptedResult(ResponseResult Response, ScriptReport? PreRequest, ScriptReport? PostResponse);

/// <summary>
/// Sends a request with its scripts (ADR 0035, point 5): the pre-request script, then the request resolved against
/// the variables as the script left them, then the post-response script. Never throws, like <see cref="RequestExecutor"/>.
/// With the collection the request is stored in (<c>owner</c>), it is sent with what it inherits (ADR 0036): the
/// auth of its folder or collection, and their scripts, which run before its own, outermost first.
/// </summary>
public static class ScriptedRequest
{
    public static async Task<ScriptedResult> SendAsync(RequestExecutor executor, RequestDef request, ScriptScopes scopes,
        RequestSettings? settings = null, CancellationToken ct = default, Collection? owner = null,
        int iteration = 0, int iterationCount = 1, Action<StreamEvent>? progress = null)
    {
        var parents = RequestParents.Of(owner, request);
        var pres = Scripts(parents.Select(p => (p.PreRequestScript, RequestParents.Label(p))), request.PreRequestScript);
        var posts = Scripts(parents.Select(p => (p.PostResponseScript, RequestParents.Label(p))), request.PostResponseScript);

        var sent = RequestParents.Resolve(owner, request);
        // gm.request changes this copy, never the tab's or the saved request (point 5).
        if (ReferenceEquals(sent, request) && pres.Count + posts.Count > 0) sent = request.Clone();

        Task<ResponseResult> SendFromScript(RequestDef r, EnvironmentSet? env, CancellationToken token) =>
            executor.ExecuteAsync(r, env, settings, token);

        var pre = await RunAllAsync(pres, () => new("prerequest", sent.Name, null, sent, iteration, iterationCount), scopes, SendFromScript, ct);
        if (pre?.Error != null)   // like Postman: nothing leaves the machine (point 8)
            return new(new(0, "", 0, 0, "", "", ct.IsCancellationRequested
                ? "Request cancelled."
                : $"The pre-request script failed, so the request was not sent: {pre.Error}"), pre, null);

        var response = await executor.ExecuteAsync(sent, scopes.Merge(), settings, ct, progress);
        // Stop ends a subscription or a deferred query and keeps what arrived, so its scripts still run; a script has its own time limit.
        if (progress != null && (response.Streamed || sent.IsGraphQL && ct.IsCancellationRequested)) ct = CancellationToken.None;
        var post = response.IsHttpResponse ? await RunAllAsync(posts, () => new("test", sent.Name, response, sent, iteration, iterationCount), scopes, SendFromScript, ct) : null;
        return new(response, pre, post);
    }

    // The scripts that have text, in run order: each parent's (with where it lives, for errors), then the request's own.
    static List<(string Script, string? Where)> Scripts(IEnumerable<(string? Script, string Where)> inherited, string? own) =>
        [.. from s in inherited.Select(s => (s.Script, Where: (string?)s.Where)).Append((own, null))
            where !string.IsNullOrWhiteSpace(s.Script)
            select (s.Script!, s.Where)];

    // One report for the phase (null when nothing ran). Each script sees the variables as the one before left them;
    // an error stops the scripts after it and names the parent the script lives in.
    static async Task<ScriptReport?> RunAllAsync(List<(string Script, string? Where)> scripts, Func<ScriptInput> input, ScriptScopes scopes,
        Func<RequestDef, EnvironmentSet?, CancellationToken, Task<ResponseResult>> sendRequest, CancellationToken ct)
    {
        if (scripts.Count == 0) return null;
        var all = new ScriptReport();
        foreach (var (script, where) in scripts)
        {
            var report = await RunAsync(script, input(), scopes, sendRequest, ct);
            all.Tests.AddRange(report.Tests);
            all.Console.AddRange(report.Console);
            all.Writes.AddRange(report.Writes);
            if (report.HasNextRequest)
            {
                all.HasNextRequest = true;
                all.NextRequest = report.NextRequest;
            }
            if (report.Error == null) continue;
            all.Error = where == null ? report.Error : $"{where}: {report.Error}";
            break;
        }
        return all;
    }

    // The snapshot and the writes happen on the caller's thread (the UI thread in the app), so the model never changes
    // while the script runs; the script itself runs on the thread pool so a slow one cannot freeze the window.
    static async Task<ScriptReport> RunAsync(string script, ScriptInput input, ScriptScopes scopes,
        Func<RequestDef, EnvironmentSet?, CancellationToken, Task<ResponseResult>> sendRequest, CancellationToken ct)
    {
        var snapshot = scopes.Snapshot();
        // No ct on Task.Run: a cancel before the task starts would throw instead of reporting "cancelled"; the runner honours ct.
        var report = await Task.Run(() => ScriptRunner.RunAsync(script, input, snapshot, sendRequest, ct));
        scopes.Apply(report.Writes);
        return report;
    }
}
