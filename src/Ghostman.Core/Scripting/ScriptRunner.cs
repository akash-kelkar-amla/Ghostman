using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Variables;
using Jint;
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
/// touches the model. Environment is null when no environment is selected; Collection is null when the request is not
/// saved in a collection.
/// </summary>
public record VariableSnapshot(Dictionary<string, string>? Environment, Dictionary<string, string>? Collection, Dictionary<string, string> Globals,
    Dictionary<string, string>? IterationData = null)
{
    public static Dictionary<string, string> Of(IEnumerable<Variable>? list)
    {
        var d = new Dictionary<string, string>();
        foreach (var v in list ?? []) if (v.Enabled && v.Key != "") d.TryAdd(v.Key, v.Value);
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
    public const int DepthLimit = 256;
    public const int ConsoleLimit = 1000;
    public const int MaxSendRequests = 50;

    /// <summary>Chai 5.3.3 module AST prepared once per process (ADR 0047).</summary>
    private static readonly Lazy<Prepared<Acornima.Ast.Module>> PreparedChai = new(() =>
    {
        using var stream = typeof(ScriptRunner).Assembly.GetManifestResourceStream("Ghostman.Core.Scripting.Vendor.chai.js")
            ?? throw new InvalidOperationException("Embedded resource 'Ghostman.Core.Scripting.Vendor.chai.js' not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Engine.PrepareModule(reader.ReadToEnd(), "chai.js");
    });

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
        Dictionary<string, string>?[] scopes = [variables.Environment is { } e ? new(e) : null, variables.Collection is { } c ? new(c) : null, new(variables.Globals)];
        var dataScope = variables.IterationData is { } id ? new Dictionary<string, string>(id) : null;

        string? Get(int s, string key) => scopes[s] is { } d && d.TryGetValue(key, out var v) ? v : null;
        string? GetData(string key) => dataScope != null && dataScope.TryGetValue(key, out var v) ? v : null;
        string GetDataJson() => dataScope == null ? "{}" : JsonSerializer.Serialize(dataScope);
        void SetNextRequest(string? name)
        {
            report.HasNextRequest = true;
            report.NextRequest = name;
        }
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
        // Iteration data, then environment, then collection, then globals, as for {{variables}} in the request (ADR 0024).
        EnvironmentSet CurrentEnv() => new()
        {
            Vars = new((dataScope ?? Enumerable.Empty<KeyValuePair<string, string>>())
                .Concat(scopes.Where(d => d != null).SelectMany(d => d!))
                .Select(kv => new Variable { Key = kv.Key, Value = kv.Value })),
        };
        string ReplaceIn(string text) => VariableResolver.Resolve(text, CurrentEnv());

        var req = input.Request;
        // gm.request (point 6): url, method, the raw body and the headers of the copy being sent. A null value reads.
        string? Request(string op, string? name, string? value)
        {
            var header = req!.Headers.FirstOrDefault(h => h.Enabled && h.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
            switch (op)
            {
                case "url": if (value != null) req.Url = value; return req.Url;
                case "method": if (value != null) req.Method = value.ToUpperInvariant(); return req.Method;
                case "body":
                    if (value != null) { req.Body = value; req.BodyType = BodyType.Raw; }   // a script that sets raw text wants it sent
                    return req.BodyType == BodyType.Raw ? req.Body : null;
                case "get": return header?.Value;
                case "upsert" when header != null: header.Value = value!; return null;
                case "add" or "upsert": req.Headers.Add(new KeyValue { Key = name!, Value = value! }); return null;
                default:   // remove
                    for (var i = req.Headers.Count - 1; i >= 0; i--) if (req.Headers[i].Key.Equals(name, StringComparison.OrdinalIgnoreCase)) req.Headers.RemoveAt(i);
                    return null;
            }
        }

        int? lastLine = null;
        void SetLastLine(int line) => lastLine = line;

        var responseLines = new List<int>();
        var scriptLines = script.Split('\n');
        for (var i = 0; i < scriptLines.Length; i++)
        {
            if (Regex.IsMatch(scriptLines[i], @"\bresponse\s*\.\s*to\b"))
                responseLines.Add(i + 1);
        }
        var responseIndex = 0;
        void OnResponseTo()
        {
            if (responseIndex < responseLines.Count)
                lastLine = responseLines[responseIndex++];
        }

        var pending = new Dictionary<int, Task<ResponseResult>>();
        var nextRequestId = 0;
        var totalRequests = 0;
        int EnqueueSendRequest(string specJson)
        {
            if (sendRequest == null) return -1;
            if (totalRequests >= MaxSendRequests) return -2;
            totalRequests++;
            var id = nextRequestId++;
            var def = ParseSendRequest(specJson);
            var envSnapshot = CurrentEnv();
            pending[id] = sendRequest(def, envSnapshot, ct);
            return id;
        }

        Engine? engine = null;
        try
        {
            engine = new Engine(o => o
                .TimeoutInterval(TimeLimit)
                .LimitMemory(MemoryLimitBytes)
                .LimitRecursion(DepthLimit)
                .CancellationToken(ct));   // AllowClr is never called: scripts cannot reach .NET types (ADR 0035, point 2)

            engine.Modules.Add("chai", builder => builder.AddModule(PreparedChai.Value));
            var chai = engine.Modules.Import("chai");
            var chaiExpect = chai.Get("expect");
            var chaiUse = chai.Get("use");

            var r = input.Response;
            var bridge = engine.Invoke(engine.Evaluate(Prelude, "ghostman"),
                chaiExpect, chaiUse, (Action<int>)SetLastLine, (Action)OnResponseTo,
                (Func<int, string, string?>)Get, (Func<int, string, string, bool>)Set, (Action<int, string>)Unset,
                (Func<string, string?>)GetData, (Func<string>)GetDataJson, (Action<string?>)SetNextRequest,
                (Action<string, string>)Log, (Action<string, bool, string?>)((n, ok, err) => report.Tests.Add(new(n, ok, err))),
                (Func<string, string>)ReplaceIn, (Func<string, string?, string?, string?>)Request, (Func<string, string, string, string?>)Convert,
                (Func<string, string, string?, string>)Hash, (Func<string, int>)EnqueueSendRequest, req != null,
                r != null, r?.Status ?? 0, r?.Reason ?? "", r?.ElapsedMs ?? 0, r?.Headers ?? "", r?.Body ?? "",
                input.EventName, input.RequestName, input.Iteration, input.IterationCount);
            var deliver = bridge.Get("deliver");
            engine.Execute(script, Source);

            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending.Values).WaitAsync(ct);
                var completedId = pending.First(kv => ReferenceEquals(kv.Value, completed)).Key;
                pending.Remove(completedId);
                var res = await completed;
                ct.ThrowIfCancellationRequested();
                var hasRes = res.Error == null && res.IsHttpResponse;
                engine.Invoke(deliver, completedId, res.Error, hasRes, res.Status, res.Reason, res.ElapsedMs, res.Headers, res.Body);
            }
        }
        catch (JavaScriptException j)
        {
            var line = LineOf(j, lastLine);
            report.Error = Position.Replace(j.Message, "") + (line is { } l ? $" (line {l})" : "");
        }
        catch (TimeoutException) { report.Error = $"Script stopped: it ran longer than {TimeLimit.TotalSeconds:0} s."; }
        catch (MemoryLimitExceededException) { report.Error = $"Script stopped: it used more than {MemoryLimitBytes / 1_000_000} MB."; }
        catch (RecursionDepthOverflowException) { report.Error = $"Script stopped: calls nested deeper than {DepthLimit}."; }
        catch (ExecutionCanceledException) { report.Error = "Script cancelled."; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { report.Error = "Script cancelled."; }
        catch (Exception x) { report.Error = x.Message; }   // the sandbox boundary: nothing a script does may end the app
        return report;
    }

    /// <summary>Parses a JSON request specification from <c>gm.sendRequest</c> into a <see cref="RequestDef"/>.</summary>
    static RequestDef ParseSendRequest(string specJson)
    {
        using var doc = JsonDocument.Parse(specJson);
        var root = doc.RootElement;
        var def = new RequestDef { Auth = new() { Type = AuthType.None } };

        if (root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(m.GetString()))
            def.Method = m.GetString()!.Trim().ToUpperInvariant();

        if (root.TryGetProperty("url", out var u))
        {
            if (u.ValueKind == JsonValueKind.String)
            {
                def.Url = u.GetString() ?? "";
            }
            else if (u.ValueKind == JsonValueKind.Object)
            {
                if (u.TryGetProperty("raw", out var raw) && raw.ValueKind == JsonValueKind.String)
                    def.Url = raw.GetString() ?? "";
                if (u.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.Array)
                    ReadKeyValues(q, def.Params);
            }
        }

        if (root.TryGetProperty("header", out var hdr) || root.TryGetProperty("headers", out hdr))
            ReadKeyValues(hdr, def.Headers);

        if (root.TryGetProperty("body", out var body))
        {
            if (body.ValueKind == JsonValueKind.String)
            {
                def.BodyType = BodyType.Raw;
                def.Body = body.GetString() ?? "";
            }
            else if (body.ValueKind == JsonValueKind.Object)
            {
                var mode = body.TryGetProperty("mode", out var modeEl) && modeEl.ValueKind == JsonValueKind.String
                    ? modeEl.GetString()?.ToLowerInvariant()
                    : null;
                mode ??= body.TryGetProperty("raw", out _) ? "raw"
                    : body.TryGetProperty("urlencoded", out _) ? "urlencoded"
                    : body.TryGetProperty("formdata", out _) ? "formdata"
                    : body.TryGetProperty("graphql", out _) ? "graphql"
                    : body.TryGetProperty("file", out _) ? "file"
                    : null;

                switch (mode)
                {
                    case "raw":
                        def.BodyType = BodyType.Raw;
                        def.Body = body.TryGetProperty("raw", out var rawBody) ? JsonText(rawBody) : "";
                        if (body.TryGetProperty("options", out var opts) && opts.ValueKind == JsonValueKind.Object
                            && opts.TryGetProperty("raw", out var rawOpts) && rawOpts.ValueKind == JsonValueKind.Object
                            && rawOpts.TryGetProperty("language", out var lang) && lang.ValueKind == JsonValueKind.String)
                        {
                            def.RawLanguage = RawLanguages.FromPostman(lang.GetString()!);
                        }
                        break;
                    case "urlencoded":
                        def.BodyType = BodyType.UrlEncoded;
                        if (body.TryGetProperty("urlencoded", out var ue)) ReadKeyValues(ue, def.UrlEncodedFields);
                        break;
                    case "formdata":
                        def.BodyType = BodyType.FormData;
                        if (body.TryGetProperty("formdata", out var fd))
                        {
                            var pairs = new List<KeyValue>();
                            ReadKeyValues(fd, pairs);
                            foreach (var kv in pairs)
                                def.FormDataFields.Add(new FormField { Key = kv.Key, Value = kv.Value, Enabled = kv.Enabled });
                        }
                        break;
                    case "graphql":
                        def.BodyType = BodyType.GraphQL;
                        if (body.TryGetProperty("graphql", out var gql) && gql.ValueKind == JsonValueKind.Object)
                        {
                            if (gql.TryGetProperty("query", out var qEl)) def.GraphQLQuery = JsonText(qEl);
                            if (gql.TryGetProperty("variables", out var vEl)) def.GraphQLVariables = vEl.ValueKind == JsonValueKind.String ? vEl.GetString() : vEl.GetRawText();
                        }
                        break;
                    case "file":
                        def.BodyType = BodyType.Binary;
                        if (body.TryGetProperty("file", out var fileEl) && fileEl.ValueKind == JsonValueKind.Object
                            && fileEl.TryGetProperty("src", out var srcEl) && srcEl.ValueKind == JsonValueKind.String)
                        {
                            def.BinaryFilePath = srcEl.GetString();
                        }
                        break;
                }
            }
        }

        return def;
    }

    static void ReadKeyValues(JsonElement el, IList<KeyValue> target)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in el.EnumerateObject())
                if (!string.IsNullOrEmpty(prop.Name))
                    target.Add(new KeyValue { Key = prop.Name, Value = JsonText(prop.Value) });
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var key = item.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                if (string.IsNullOrEmpty(key)) continue;
                var disabled = item.TryGetProperty("disabled", out var d) && d.ValueKind == JsonValueKind.True;
                var val = item.TryGetProperty("value", out var v) ? JsonText(v) : "";
                target.Add(new KeyValue { Key = key, Value = val, Enabled = !disabled });
            }
        }
    }

    static string JsonText(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? "",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        _ => el.GetRawText(),
    };

    const string Source = "script";

    /// <summary>Text from one encoding (utf8, latin1, hex, base64) to another; null when it is not valid in the first.</summary>
    static string? Convert(string from, string to, string text)
    {
        try
        {
            var bytes = from switch
            {
                "hex" => System.Convert.FromHexString(text),
                "base64" => System.Convert.FromBase64String(text),
                "latin1" => Encoding.Latin1.GetBytes(text),
                _ => Encoding.UTF8.GetBytes(text),
            };
            return to switch
            {
                "hex" => System.Convert.ToHexString(bytes).ToLowerInvariant(),
                "base64" => System.Convert.ToBase64String(bytes),
                "latin1" => Encoding.Latin1.GetString(bytes),
                _ => Encoding.UTF8.GetString(bytes),
            };
        }
        catch (FormatException) { return null; }
    }

    /// <summary>The digest (or, with a key, the HMAC) of hex-encoded bytes, as hex: what the CryptoJS lookalike calls.</summary>
    static string Hash(string algorithm, string hex, string? keyHex)
    {
        var data = System.Convert.FromHexString(hex);
        var key = keyHex == null ? null : System.Convert.FromHexString(keyHex);
        return System.Convert.ToHexString(algorithm switch
        {
            "MD5" => MD5.HashData(data),
            "SHA1" => key == null ? SHA1.HashData(data) : HMACSHA1.HashData(key, data),
            "SHA256" => key == null ? SHA256.HashData(data) : HMACSHA256.HashData(key, data),
            _ => key == null ? SHA512.HashData(data) : HMACSHA512.HashData(key, data),
        }).ToLowerInvariant();
    }

    // A syntax error's message already ends with "(script:1:5)"; the line is added uniformly instead.
    static readonly Regex Position = new(@"\s*\(\w+:\d+:\d+\)$");
    static readonly Regex ScriptFrame = new($@"\b{Source}:(\d+):\d+");

    /// <summary>
    /// The line in the user's script. An error thrown by a gm function points into the prelude or vendor library,
    /// so the innermost frame of the user's script is taken from the stack or tracked caller line (ADR 0047).
    /// </summary>
    static int? LineOf(JavaScriptException j, int? fallbackLine) =>
        j.Location.SourceFile == Source ? j.Location.Start.Line
        : ScriptFrame.Match(j.JavaScriptStackTrace ?? "") is { Success: true } m ? int.Parse(m.Groups[1].Value)
        : (j.Error.IsObject() && (j.Error.AsObject().Get("name").ToString() == "AssertionError" || j.Message.StartsWith("Invalid Chai property"))) ? fallbackLine
        : null;

    /// <summary>
    /// Builds <c>gm</c>, <c>console</c> and the stubs from the host functions it is called with. Anything on
    /// <c>gm</c> or <c>postman</c> Ghostman does not provide throws "... is not supported by Ghostman yet" instead
    /// of being silently undefined (ADR 0035, point 6, amended by ADR 0047).
    /// </summary>
    const string Prelude = """
        (function (chaiExpect, chaiUse, setLastLine, onResponseTo, get, set, unset, getData, getDataJson, setNextRequest, log, test, replaceIn, request, convert, hash, enqueueSendRequest, hasRequest, hasResponse, code, reason, time, headers, body, eventName, requestName, iteration, iterationCount) {
          'use strict';
          var g = globalThis;
          function show(v) {
            if (typeof v === 'string') return v;
            if (v === undefined || typeof v === 'function' || typeof v === 'symbol') return String(v);
            try { var j = JSON.stringify(v); return j === undefined ? String(v) : j; } catch (e) { return String(v); }
          }
          function value(v) { return v === undefined || v === null ? '' : typeof v === 'object' ? show(v) : String(v); }
          function scope(i, name, reason) {
            return {
              get: function (k) { var v = get(i, String(k)); return v === null ? undefined : v; },
              set: function (k, v) { if (!set(i, String(k), value(v))) log('warn', name + '.set("' + k + '") was ignored: ' + reason + '.'); },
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
          var environment = scope(0, 'gm.environment', 'no environment is selected'),
              collectionVariables = scope(1, 'gm.collectionVariables', 'this request is not saved in a collection'),
              globals = scope(2, 'gm.globals', 'no globals');

          chaiUse(function (chai, utils) {
            var Assertion = chai.Assertion;
            Assertion.overwriteProperty('ok', function (_super) {
              return function () {
                var obj = this._obj;
                if (obj && obj._isResponse) {
                  this.assert(
                    obj.code === 200,
                    'expected response to have status code 200 but got ' + obj.code,
                    'expected response not to have status code 200 but got ' + obj.code
                  );
                } else {
                  _super.call(this);
                }
              };
            });
            Assertion.addMethod('status', function (x) {
              var obj = this._obj;
              if (!obj || !obj._isResponse) throw new Error('status can only be checked on gm.response.');
              if (typeof x === 'number') {
                this.assert(
                  obj.code === x,
                  'expected response to have status code ' + x + ' but got ' + obj.code,
                  'expected response not to have status code ' + x + ' but got ' + obj.code
                );
              } else {
                this.assert(
                  obj.status === x,
                  'expected response to have status ' + show(x) + ' but got ' + show(obj.status),
                  'expected response not to have status ' + show(x) + ' but got ' + show(obj.status)
                );
              }
            });
            Assertion.addMethod('header', function (k, x) {
              var obj = this._obj;
              if (!obj || !obj._isResponse) throw new Error('header can only be checked on gm.response.');
              var h = obj.headers.get(k);
              if (arguments.length > 1) {
                this.assert(
                  h === x,
                  'expected response to have header ' + show(k) + ' with value ' + show(x) + ' but got ' + show(h),
                  'expected response not to have header ' + show(k) + ' with value ' + show(x) + ' but got ' + show(h)
                );
              } else {
                this.assert(
                  h !== undefined,
                  'expected response to have header ' + show(k),
                  'expected response not to have header ' + show(k)
                );
              }
            });
            Assertion.addMethod('jsonBody', function () {
              var obj = this._obj;
              if (!obj || !obj._isResponse) throw new Error('jsonBody can only be checked on gm.response.');
              var ok = true;
              try { obj.json(); } catch (e) { ok = false; }
              this.assert(
                ok,
                'expected response to have a JSON body',
                'expected response not to have a JSON body'
              );
            });
          });

          function markLine() {
            try { throw new Error(); } catch (e) {
              var m = /\bscript:(\d+):\d+/.exec(e.stack || '');
              if (m) setLastLine(Number(m[1]));
            }
          }
          function wrapExpect(v) {
            markLine();
            return chaiExpect(v);
          }
          g.expect = wrapExpect;

          function pair(h, v) {
            if (h && typeof h === 'object') { v = h.value; h = h.key; }
            if (h === undefined || h === null || h === '') throw new Error('A header needs a name: use { key: "X-Name", value: "..." }.');
            return { key: String(h), value: value(v) };
          }
          var requestApi = !hasRequest ? undefined : unsupported('gm.request.', {
            get url() { return request('url', null, null); }, set url(v) { request('url', null, String(v)); },
            get method() { return request('method', null, null); }, set method(v) { request('method', null, String(v)); },
            headers: unsupported('gm.request.headers.', {
              get: function (k) { var v = request('get', String(k), null); return v === null ? undefined : v; },
              // Postman passes { key, value }; a name and a value are taken too.
              add: function (h, v) { h = pair(h, v); request('add', h.key, h.value); },
              upsert: function (h, v) { h = pair(h, v); request('upsert', h.key, h.value); },
              remove: function (k) { request('remove', String(k), null); }
            }),
            body: unsupported('gm.request.body.', {
              get raw() { var v = request('body', null, null); return v === null ? undefined : v; }, set raw(v) { request('body', null, value(v)); }
            })
          });
          function makeResponse(c, s, t, h, b) {
            var res = {
              _isResponse: true,
              code: c, status: s, responseTime: t,
              headers: { get: function (n) {
                n = String(n).toLowerCase();
                var lines = h.split('\n');
                for (var i = 0; i < lines.length; i++) {
                  var idx = lines[i].indexOf(':');
                  if (idx > 0 && lines[i].slice(0, idx).trim().toLowerCase() === n) return lines[i].slice(idx + 1).trim();
                }
                return undefined;
              } },
              text: function () { return b; },
              json: function () { return JSON.parse(b); },
              get to() { onResponseTo(); markLine(); return chaiExpect(res).to; }
            };
            return res;
          }
          var response = !hasResponse ? undefined : makeResponse(code, reason, time, headers, body);
          var pendingCallbacks = Object.create(null);
          function sendRequest(req, cb) {
            if (cb !== undefined && typeof cb !== 'function') throw new TypeError('gm.sendRequest: callback must be a function.');
            var spec;
            if (typeof req === 'string') spec = { url: req };
            else if (req && typeof req === 'object') spec = req;
            else throw new TypeError('gm.sendRequest: request must be a URL string or an object.');
            var id = enqueueSendRequest(JSON.stringify(spec));
            if (id === -1) throw new Error('gm.sendRequest is not available in this context.');
            if (id === -2) throw new Error('Script stopped: too many gm.sendRequest calls.');
            if (typeof cb === 'function') pendingCallbacks[id] = cb;
          }
          // gm is Ghostman's name; pm is the same object, so Postman scripts run unchanged (ADR 0035, point 6).
          var iterationData = unsupported('gm.iterationData.', {
            get: function (k) { var v = getData(String(k)); return v === null ? undefined : v; },
            has: function (k) { return getData(String(k)) !== null; },
            toObject: function () { return JSON.parse(getDataJson()); }
          });
          var execution = unsupported('gm.execution.', {
            setNextRequest: function (name) {
              if (name === null || name === undefined) setNextRequest(null);
              else setNextRequest(String(name));
            }
          });
          g.pm = g.gm = unsupported('gm.', {
            environment: environment, collectionVariables: collectionVariables, globals: globals,
            iterationData: iterationData,
            execution: execution,
            variables: {
              get: function (k) {
                var v = iterationData.get(k);
                if (v === undefined) v = environment.get(k);
                if (v === undefined) v = collectionVariables.get(k);
                if (v === undefined) v = globals.get(k);
                return v;
              },
              has: function (k) { return iterationData.has(k) || environment.has(k) || collectionVariables.has(k) || globals.has(k); },
              replaceIn: function (s) { return replaceIn(String(s)); }
            },
            request: requestApi,
            response: response,
            sendRequest: sendRequest,
            expect: wrapExpect,
            info: { eventName: eventName, requestName: requestName, iteration: iteration, iterationCount: iterationCount },
            test: function (name, fn) {
              try { if (typeof fn === 'function') fn(); test(String(name), true, null); }
              catch (e) { test(String(name), false, e && e.message !== undefined ? String(e.message) : String(e)); }
            }
          });
          g.postman = unsupported('postman.', {});
          // CryptoJS lookalike (point 6): the digests are computed by the host; a result only knows toString(encoder).
          function must(v, what) { if (v === null) throw new Error('Malformed ' + what + ' data.'); return v; }
          function words(hex) {
            return unsupported('CryptoJS WordArray.', { _hex: hex, toString: function (e) { return (e || enc.Hex).stringify(this); } });
          }
          function bytes(v) { return v && typeof v._hex === 'string' ? v._hex : convert('utf8', 'hex', String(v)); }
          function encoder(n, what) {
            return {
              stringify: function (w) { return convert('hex', n, bytes(w)); },
              parse: function (s) { return words(must(convert(n, 'hex', String(s)), what)); }
            };
          }
          var enc = unsupported('CryptoJS.enc.', { Hex: encoder('hex', 'Hex'), Base64: encoder('base64', 'Base64'), Utf8: encoder('utf8', 'UTF-8') });
          var crypto = { enc: enc };
          ['MD5', 'SHA1', 'SHA256', 'SHA512'].forEach(function (n) {
            crypto[n] = function (m) { return words(hash(n, bytes(m), null)); };
            if (n !== 'MD5') crypto['Hmac' + n] = function (m, k) { return words(hash(n, bytes(m), bytes(k))); };
          });
          g.CryptoJS = unsupported('CryptoJS.', crypto);
          g.btoa = function (s) {
            s = String(s);
            if (/[^\0-\xff]/.test(s)) throw new Error('btoa: the text has characters outside Latin1; encode it first.');
            return convert('latin1', 'base64', s);
          };
          g.atob = function (s) {
            s = String(s).replace(/\s/g, '');
            while (s.length % 4) s += '=';
            var text = must(convert('base64', 'latin1', s), 'Base64');
            return text;
          };
          function out(level) { return function () { log(level, Array.prototype.map.call(arguments, show).join(' ')); }; }
          g.console = { log: out('log'), info: out('info'), warn: out('warn'), error: out('error') };
          ['require', 'setTimeout', 'setInterval', 'setImmediate', 'clearTimeout', 'clearInterval'].forEach(function (n) {
            g[n] = function () { throw new Error(n + ' is not supported by Ghostman yet.'); };
          });
          return {
            deliver: function (id, errMsg, hasRes, c, s, t, h, b) {
              var cb = pendingCallbacks[id];
              delete pendingCallbacks[id];
              if (!cb) return;
              var err = errMsg !== null ? new Error(errMsg) : null;
              var res = hasRes ? makeResponse(c, s, t, h, b) : undefined;
              cb(err, res);
            }
          };
        })
        """;
}
