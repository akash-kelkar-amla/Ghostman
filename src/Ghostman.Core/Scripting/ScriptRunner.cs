using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Modules;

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
    /// <summary>True when the script called <c>gm.execution.setNextRequest(...)</c>.</summary>
    public bool HasNextRequest { get; internal set; }
    /// <summary>Target request name/id passed to <c>gm.execution.setNextRequest</c>, or null to stop the run.</summary>
    public string? NextRequest { get; internal set; }
}

/// <summary>
/// What the script sees of the run. Response is null for a pre-request script. Request is the copy being sent: the
/// script changes it through <c>gm.request</c>, so never pass the tab's or the saved request (ADR 0035, point 5).
/// </summary>
public record ScriptInput(string EventName, string RequestName, ResponseResult? Response, RequestDef? Request = null, int Iteration = 0, int IterationCount = 1);

/// <summary>
/// The enabled variables of each scope (first enabled value per name), copied before the run so the script never
/// touches the model. Secret variables are left out: a script from a shared or imported collection could otherwise
/// read them and send them anywhere with <c>gm.sendRequest</c> (ADR 0084). The request itself still resolves them. Environment is null when no environment is selected; Collection is null when the request is not
/// saved in a collection.
/// </summary>
public record VariableSnapshot(Dictionary<string, string>? Environment, Dictionary<string, string>? Collection, Dictionary<string, string> Globals,
    Dictionary<string, string>? IterationData = null)
{
    public static Dictionary<string, string> Of(IEnumerable<Variable>? list)
    {
        var d = new Dictionary<string, string>();
        foreach (var v in list ?? []) if (v.Enabled && !v.Secret && v.Key != "") d.TryAdd(v.Key, v.Value);
        return d;
    }
}

/// <summary>
/// Runs one pre-request or post-response script in a sandboxed Jint engine (ADR 0035, ADR 0047). Never throws: every
/// failure, a limit or a cancel ends up in <see cref="ScriptReport.Error"/>. No .NET object is handed to the script,
/// only functions that take and return strings, numbers and booleans.
/// </summary>
public static class ScriptRunner
{
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);
    public const long MemoryLimitBytes = 64_000_000;
    public const int DepthLimit = 64;
    public const int ConsoleLimit = 1000;
    public const int MaxSendRequests = 50;
    public const int MaxRandomBytesPerCall = 65_536;
    public const int MaxRandomBytesPerRun = 1_048_576;
    /// <summary>One regular expression match; the engine's time limit cannot interrupt .NET's regex engine (ADR 0084).</summary>
    public static readonly TimeSpan RegexTimeLimit = TimeSpan.FromSeconds(1);

    private const string Source = "script";

    // A syntax error's message already ends with "(script:1:5)"; the line is added uniformly instead.
    private static readonly Regex Position = new(@"\s*\(\w+:\d+:\d+\)$");
    private static readonly Regex ScriptFrame = new($@"\b{Source}:(\d+):\d+");
    private static readonly Regex TopLevelAwait = new(@"\bawait\b");

    /// <summary>Chai 5.3.3 module AST prepared once per process (ADR 0047).</summary>
    private static readonly Lazy<Prepared<Acornima.Ast.Module>> PreparedChai = PrepareVendorModule("chai.js");

    /// <summary>Common modules exposed through <c>require(...)</c>, prepared once per process and loaded lazily per run (BL-14).</summary>
    public static readonly IReadOnlyList<string> SupportedModules = ["lodash", "moment", "crypto-js", "uuid", "cheerio"];

    private static readonly Dictionary<string, Lazy<Prepared<Acornima.Ast.Module>>> PreparedModules = new(StringComparer.Ordinal)
    {
        ["lodash"] = PrepareVendorModule("lodash.js"),
        ["moment"] = PrepareVendorModule("moment.js"),
        ["crypto-js"] = PrepareVendorModule("crypto-js.js"),
        ["uuid"] = PrepareVendorModule("uuid.js"),
        ["cheerio"] = PrepareVendorModule("cheerio.js"),
    };

    private static readonly HashSet<string> RngModules = new(StringComparer.Ordinal) { "crypto-js", "uuid" };

    private static Lazy<Prepared<Acornima.Ast.Module>> PrepareVendorModule(string fileName) => new(() =>
    {
        var resource = $"Ghostman.Core.Scripting.Vendor.{fileName}";
        using var stream = typeof(ScriptRunner).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Embedded resource '{resource}' not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Engine.PrepareModule(reader.ReadToEnd(), fileName);
    });

    private static JsValue LoadVendorModule(Engine engine, string name, Dictionary<string, JsValue> loadedModules, ref bool rngRegistered)
    {
        if (loadedModules.TryGetValue(name, out var cached))
            return cached;

        if (!PreparedModules.TryGetValue(name, out var prepared))
            return JsValue.Undefined;

        if (!rngRegistered && RngModules.Contains(name))
        {
            var rngState = new RngState(engine);
            engine.Modules.Add("ghostman:rng", builder => builder.ExportFunction("randomHex", args => rngState.NextHex(args)));
            rngRegistered = true;
        }

        engine.Modules.Add(name, builder => builder.AddModule(prepared.Value));
        var exported = engine.Modules.Import(name).Get("default");
        loadedModules[name] = exported;
        return exported;
    }

    private sealed class RngState(Engine engine)
    {
        private int _bytesUsed;

        public JsValue NextHex(JsValue[] args)
        {
            if (args.Length == 0 || !args[0].IsNumber())
                throw new JavaScriptException(engine.Intrinsics.Error, "randomHex expects a finite byte count.");

            var raw = args[0].AsNumber();
            if (!double.IsFinite(raw) || raw < 0 || raw > MaxRandomBytesPerCall)
                throw new JavaScriptException(engine.Intrinsics.Error, $"randomHex byte count must be between 0 and {MaxRandomBytesPerCall}.");

            var count = (int)raw;
            if (_bytesUsed + count > MaxRandomBytesPerRun)
                throw new JavaScriptException(engine.Intrinsics.Error, $"Script exceeded random byte limit ({MaxRandomBytesPerRun} bytes per run).");

            _bytesUsed += count;
            return System.Convert.ToHexString(RandomNumberGenerator.GetBytes(count));
        }
    }

    private static (Engine Engine, JsValue ChaiExpect, JsValue ChaiUse) CreateEngine(CancellationToken ct)
    {
        var engine = new Engine(o => o
            .TimeoutInterval(TimeLimit)
            .RegexTimeoutInterval(RegexTimeLimit)
            .LimitMemory(MemoryLimitBytes)
            .LimitRecursion(DepthLimit)
            .CancellationToken(ct));   // AllowClr is never called: scripts cannot reach .NET types (ADR 0035, point 2)

        engine.Modules.Add("chai", builder => builder.AddModule(PreparedChai.Value));
        var chai = engine.Modules.Import("chai");
        return (engine, chai.Get("expect"), chai.Get("use"));
    }

    /// <summary>
    /// Synchronous convenience wrapper for synchronous tests (no <c>sendRequest</c> handler).
    /// Runs off the caller's <see cref="SynchronizationContext"/> so it cannot deadlock UI/dispatcher threads.
    /// </summary>
    public static ScriptReport Run(string script, ScriptInput input, VariableSnapshot variables, CancellationToken ct = default) =>
        SynchronizationContext.Current == null
            ? RunAsync(script, input, variables, sendRequest: null, ct).GetAwaiter().GetResult()
            : Task.Run(() => RunAsync(script, input, variables, sendRequest: null, ct)).GetAwaiter().GetResult();

    public static async Task<ScriptReport> RunAsync(string script, ScriptInput input, VariableSnapshot variables,
        Func<RequestDef, EnvironmentSet?, CancellationToken, Task<ResponseResult>>? sendRequest = null,
        CancellationToken ct = default)
    {
        var report = new ScriptReport();
        var bridge = new ScriptContextBridge(script, input, variables, report, sendRequest, ct);

        try
        {
            var (engine, chaiExpect, chaiUse) = CreateEngine(ct);
            var loadedModules = new Dictionary<string, JsValue>(StringComparer.Ordinal);
            var rngRegistered = false;
            bridge.Bind(engine, chaiExpect, chaiUse, name => LoadVendorModule(engine, name, loadedModules, ref rngRegistered));
            // A script that awaits runs as the body of an async function, so `await pm.sendRequest(...)` works at the
            // top level as in Postman (#217). The wrapper opens on the script's first line, so line numbers stay true.
            var done = JsValue.Undefined;
            if (TopLevelAwait.IsMatch(script)) done = engine.Evaluate("(async function () {" + script + "\n})()", Source);
            else engine.Execute(script, Source);

            while (bridge.HasPendingRequests)
            {
                await bridge.DeliverNextResponseAsync(engine);
                engine.Advanced.ProcessTasks();   // runs the code after each await
            }
            done.UnwrapIfPromise();               // an error thrown after an await surfaces here
        }
        catch (PromiseRejectedException p)
        {
            var e = p.RejectedValue;
            var message = e.IsObject() && !e.AsObject().Get("message").IsUndefined() ? e.AsObject().Get("message").ToString() : e.ToString();
            var line = e.IsObject() && ScriptFrame.Match(e.AsObject().Get("stack").ToString()) is { Success: true } f ? int.Parse(f.Groups[1].Value) : bridge.LastLine;
            report.Error = message + (line is { } l ? $" (line {l})" : "");
        }
        catch (JavaScriptException j)
        {
            var line = LineOf(j, bridge.LastLine);
            report.Error = Position.Replace(j.Message, "") + (line is { } l ? $" (line {l})" : "");
        }
        catch (RegexMatchTimeoutException) { report.Error = $"Script stopped: a regular expression ran longer than {RegexTimeLimit.TotalSeconds:0} s."; }
        catch (TimeoutException) { report.Error = $"Script stopped: it ran longer than {TimeLimit.TotalSeconds:0} s."; }
        catch (MemoryLimitExceededException) { report.Error = $"Script stopped: it used more than {MemoryLimitBytes / 1_000_000} MB."; }
        catch (RecursionDepthOverflowException) { report.Error = $"Script stopped: calls nested deeper than {DepthLimit}."; }
        catch (ExecutionCanceledException) { report.Error = "Script cancelled."; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { report.Error = "Script cancelled."; }
        catch (Exception x) { report.Error = x.Message; }   // the sandbox boundary: nothing a script does may end the app
        return report;
    }

    /// <summary>
    /// The line in the user's script. An error thrown by a gm function points into the prelude or vendor library,
    /// so the innermost frame of the user's script is taken from the stack or tracked caller line (ADR 0047).
    /// </summary>
    private static int? LineOf(JavaScriptException j, int? fallbackLine) =>
        j.Location.SourceFile == Source ? j.Location.Start.Line
        : ScriptFrame.Match(j.JavaScriptStackTrace ?? "") is { Success: true } m ? int.Parse(m.Groups[1].Value)
        : (j.Error.IsObject() && (j.Error.AsObject().Get("name").ToString() == "AssertionError" || j.Message.StartsWith("Invalid Chai property"))) ? fallbackLine
        : null;
}
