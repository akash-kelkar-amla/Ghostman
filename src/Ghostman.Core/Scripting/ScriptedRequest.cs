using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;

namespace Ghostman.Core.Scripting;

/// <summary>
/// The three variable lists a request uses, kept apart so a script's write lands in the scope it names (ADR 0035,
/// point 7). Environment is null when none is selected.
/// </summary>
public record ScriptScopes(EnvironmentSet? Environment, IList<Variable>? Collection, IList<Variable>? Globals)
{
    /// <summary>One set in lookup order, as the request is resolved against (ADR 0024).</summary>
    public EnvironmentSet? Merge() => VariableScope.Merge(Environment, Collection, Globals);

    public VariableSnapshot Snapshot() =>
        new(Environment == null ? null : VariableSnapshot.Of(Environment.Vars), VariableSnapshot.Of(Collection), VariableSnapshot.Of(Globals));

    /// <summary>
    /// Applies a script's writes to the real lists. A set changes the first enabled variable of that name (else the
    /// first one, which it enables), keeping its Secret flag, or adds a new plain variable. An unset removes every
    /// variable of that name.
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
/// </summary>
public static class ScriptedRequest
{
    public static async Task<ScriptedResult> SendAsync(RequestExecutor executor, RequestDef request, ScriptScopes scopes,
        RequestSettings? settings = null, CancellationToken ct = default)
    {
        ScriptReport? pre = null, post = null;
        // gm.request changes this copy, never the tab's or the saved request (point 5).
        if (!string.IsNullOrWhiteSpace(request.PreRequestScript) || !string.IsNullOrWhiteSpace(request.PostResponseScript)) request = request.Clone();
        if (!string.IsNullOrWhiteSpace(request.PreRequestScript))
        {
            pre = await RunAsync(request.PreRequestScript, new("prerequest", request.Name, null, request), scopes, ct);
            if (pre.Error != null)   // like Postman: nothing leaves the machine (point 8)
                return new(new(0, "", 0, 0, "", "", ct.IsCancellationRequested
                    ? "Request cancelled."
                    : $"The pre-request script failed, so the request was not sent: {pre.Error}"), pre, null);
        }
        var response = await executor.ExecuteAsync(request, scopes.Merge(), settings, ct);
        if (response.IsHttpResponse && !string.IsNullOrWhiteSpace(request.PostResponseScript))
            post = await RunAsync(request.PostResponseScript, new("test", request.Name, response, request), scopes, ct);
        return new(response, pre, post);
    }

    // The snapshot and the writes happen on the caller's thread (the UI thread in the app), so the model never changes
    // while the script runs; the script itself runs on the thread pool so a slow one cannot freeze the window.
    static async Task<ScriptReport> RunAsync(string script, ScriptInput input, ScriptScopes scopes, CancellationToken ct)
    {
        var snapshot = scopes.Snapshot();
        var report = await Task.Run(() => ScriptRunner.Run(script, input, snapshot, ct));
        scopes.Apply(report.Writes);
        return report;
    }
}
