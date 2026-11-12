using System.Text.RegularExpressions;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;
using Jint;
using Jint.Runtime;

namespace Ghostman.Core.Scripting;

/// <summary>The variable list a script writes to (ADR 0035, point 7).</summary>
public enum ScriptScope { Environment, Collection, Globals }

/// <summary>A <c>set</c> (Value is the new value) or an <c>unset</c> (Value is null) made by a script.</summary>
public record VariableWrite(ScriptScope Scope, string Key, string? Value);

public record ScriptTest(string Name, bool Passed, string? Error);

/// <summary>A console line; Level is log, info, warn or error.</summary>
public record ConsoleLine(string Level, string Text);

/// <summary>What one script run produced. Kept in memory with the response, never saved (ADR 0035, point 9).</summary>
public sealed class ScriptReport
{
    public List<ScriptTest> Tests { get; } = new();
    public List<ConsoleLine> Console { get; } = new();
    /// <summary>In the order made; writes made before an error are kept and applied.</summary>
    public List<VariableWrite> Writes { get; } = new();
    /// <summary>Why the script stopped early (with its line where known); null when it ran to the end.</summary>
    public string? Error { get; internal set; }
}

/// <summary>What the script sees of the run. Response is null for a pre-request script.</summary>
public record ScriptInput(string EventName, string RequestName, ResponseResult? Response);

/// <summary>
/// The enabled variables of each scope (first enabled value per name), copied before the run so the script never
/// touches the model. Environment is null when no environment is selected.
/// </summary>
public record VariableSnapshot(Dictionary<string, string>? Environment, Dictionary<string, string> Collection, Dictionary<string, string> Globals)
{
    public static Dictionary<string, string> Of(IEnumerable<Variable>? list)
    {
        var d = new Dictionary<string, string>();
        foreach (var v in list ?? []) if (v.Enabled && v.Key != "") d.TryAdd(v.Key, v.Value);
        return d;
    }
}

/// <summary>
/// Runs one pre-request or post-response script in a sandboxed Jint engine (ADR 0035). Never throws: every failure,
/// a limit or a cancel ends up in <see cref="ScriptReport.Error"/>. No .NET object is handed to the script, only
/// functions that take and return strings, numbers and booleans.
/// </summary>
public static class ScriptRunner
{
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);
    public const long MemoryLimitBytes = 64_000_000;
    public const int DepthLimit = 256;
    public const int ConsoleLimit = 1000;

    public static ScriptReport Run(string script, ScriptInput input, VariableSnapshot variables, CancellationToken ct = default)
    {
        var report = new ScriptReport();
        Dictionary<string, string>?[] scopes = [variables.Environment is { } e ? new(e) : null, new(variables.Collection), new(variables.Globals)];

        string? Get(int s, string key) => scopes[s] is { } d && d.TryGetValue(key, out var v) ? v : null;
        bool Set(int s, string key, string value)
        {
            if (scopes[s] is not { } d) return false;   // no environment selected: dropped, the prelude warns
            d[key] = value;
            report.Writes.Add(new((ScriptScope)s, key, value));
            return true;
        }
        void Unset(int s, string key)
        {
            if (scopes[s] is not { } d) return;
            d.Remove(key);
            report.Writes.Add(new((ScriptScope)s, key, null));
        }
        void Log(string level, string text)
        {
            if (report.Console.Count < ConsoleLimit) report.Console.Add(new(level, text));
            else if (report.Console.Count == ConsoleLimit) report.Console.Add(new("warn", $"Console output stopped after {ConsoleLimit:N0} lines."));
        }
        // Environment, then collection, then globals, as for {{variables}} in the request (ADR 0024).
        string ReplaceIn(string text) => VariableResolver.Resolve(text, new EnvironmentSet
        {
            Vars = new(scopes.Where(d => d != null).SelectMany(d => d!).Select(kv => new Variable { Key = kv.Key, Value = kv.Value })),
        });

        try
        {
            var engine = new Engine(o => o
                .TimeoutInterval(TimeLimit)
                .LimitMemory(MemoryLimitBytes)
                .LimitRecursion(DepthLimit)
                .CancellationToken(ct));   // AllowClr is never called: scripts cannot reach .NET types (ADR 0035, point 2)
            var r = input.Response;
            engine.Invoke(engine.Evaluate(Prelude, "ghostman"),
                (Func<int, string, string?>)Get, (Func<int, string, string, bool>)Set, (Action<int, string>)Unset,
                (Action<string, string>)Log, (Action<string, bool, string?>)((n, ok, err) => report.Tests.Add(new(n, ok, err))),
                (Func<string, string>)ReplaceIn,
                r != null, r?.Status ?? 0, r?.Reason ?? "", r?.ElapsedMs ?? 0, r?.Headers ?? "", r?.Body ?? "",
                input.EventName, input.RequestName);
            engine.Execute(script, Source);
        }
        catch (JavaScriptException j)
        {
            report.Error = Position.Replace(j.Message, "") + (LineOf(j) is { } line ? $" (line {line})" : "");
        }
        catch (TimeoutException) { report.Error = $"Script stopped: it ran longer than {TimeLimit.TotalSeconds:0} s."; }
        catch (MemoryLimitExceededException) { report.Error = $"Script stopped: it used more than {MemoryLimitBytes / 1_000_000} MB."; }
        catch (RecursionDepthOverflowException) { report.Error = $"Script stopped: calls nested deeper than {DepthLimit}."; }
        catch (ExecutionCanceledException) { report.Error = "Script cancelled."; }
        catch (Exception x) { report.Error = x.Message; }   // the sandbox boundary: nothing a script does may end the app
        return report;
    }

    const string Source = "script";

    // A syntax error's message already ends with "(script:1:5)"; the line is added uniformly instead.
    static readonly Regex Position = new(@"\s*\(\w+:\d+:\d+\)$");
    static readonly Regex ScriptFrame = new($@"\b{Source}:(\d+):\d+");

    /// <summary>
    /// The line in the user's script. An error thrown by a pm function points into the prelude, so the innermost
    /// frame of the user's script is taken from the stack instead. Jint records frames for calls only, so an
    /// unsupported <c>pm.x</c> (failing on the property read) has no line; its message names the member.
    /// </summary>
    static int? LineOf(JavaScriptException j) =>
        j.Location.SourceFile == Source ? j.Location.Start.Line
        : ScriptFrame.Match(j.JavaScriptStackTrace ?? "") is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;

    /// <summary>
    /// Builds <c>pm</c>, <c>console</c> and the stubs from the host functions it is called with. Anything on
    /// <c>pm</c> or <c>postman</c> Ghostman does not provide throws "... is not supported by Ghostman yet" instead
    /// of being silently undefined (ADR 0035, point 6).
    /// </summary>
    const string Prelude = """
        (function (get, set, unset, log, test, replaceIn, hasResponse, code, reason, time, headers, body, eventName, requestName) {
          'use strict';
          var g = globalThis;
          function show(v) {
            if (typeof v === 'string') return v;
            if (v === undefined || typeof v === 'function' || typeof v === 'symbol') return String(v);
            try { var j = JSON.stringify(v); return j === undefined ? String(v) : j; } catch (e) { return String(v); }
          }
          function value(v) { return v === undefined || v === null ? '' : typeof v === 'object' ? show(v) : String(v); }
          function scope(i, name) {
            return {
              get: function (k) { var v = get(i, String(k)); return v === null ? undefined : v; },
              set: function (k, v) { if (!set(i, String(k), value(v))) log('warn', name + '.set("' + k + '") was ignored: no environment is selected.'); },
              unset: function (k) { unset(i, String(k)); },
              has: function (k) { return get(i, String(k)) !== null; }
            };
          }
          function unsupported(prefix, t) {
            return new Proxy(t, { get: function (t, k) {
              if (typeof k !== 'string' || k in t || k === 'toJSON' || k === 'then') return t[k];
              throw new Error(prefix + k + ' is not supported by Ghostman yet.');
            } });
          }
          var environment = scope(0, 'pm.environment'), collectionVariables = scope(1, 'pm.collectionVariables'), globals = scope(2, 'pm.globals');
          var response = !hasResponse ? undefined : {
            code: code, status: reason, responseTime: time,
            headers: { get: function (n) {
              n = String(n).toLowerCase();
              var lines = headers.split('\n');
              for (var i = 0; i < lines.length; i++) {
                var c = lines[i].indexOf(':');
                if (c > 0 && lines[i].slice(0, c).trim().toLowerCase() === n) return lines[i].slice(c + 1).trim();
              }
              return undefined;
            } },
            text: function () { return body; },
            json: function () { return JSON.parse(body); }
          };
          g.pm = unsupported('pm.', {
            environment: environment, collectionVariables: collectionVariables, globals: globals,
            variables: {
              get: function (k) {
                var v = environment.get(k);
                if (v === undefined) v = collectionVariables.get(k);
                if (v === undefined) v = globals.get(k);
                return v;
              },
              has: function (k) { return environment.has(k) || collectionVariables.has(k) || globals.has(k); },
              replaceIn: function (s) { return replaceIn(String(s)); }
            },
            response: response,
            info: { eventName: eventName, requestName: requestName },
            test: function (name, fn) {
              try { if (typeof fn === 'function') fn(); test(String(name), true, null); }
              catch (e) { test(String(name), false, e && e.message !== undefined ? String(e.message) : String(e)); }
            }
          });
          g.postman = unsupported('postman.', {});
          function out(level) { return function () { log(level, Array.prototype.map.call(arguments, show).join(' ')); }; }
          g.console = { log: out('log'), info: out('info'), warn: out('warn'), error: out('error') };
          ['require', 'setTimeout', 'setInterval', 'setImmediate', 'clearTimeout', 'clearInterval'].forEach(function (n) {
            g[n] = function () { throw new Error(n + ' is not supported by Ghostman yet.'); };
          });
        })
        """;
}
