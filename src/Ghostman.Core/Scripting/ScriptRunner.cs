using System.Security.Cryptography;
using System.Text;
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

/// <summary>
/// What the script sees of the run. Response is null for a pre-request script. Request is the copy being sent: the
/// script changes it through <c>gm.request</c>, so never pass the tab's or the saved request (ADR 0035, point 5).
/// </summary>
public record ScriptInput(string EventName, string RequestName, ResponseResult? Response, RequestDef? Request = null);

/// <summary>
/// The enabled variables of each scope (first enabled value per name), copied before the run so the script never
/// touches the model. Environment is null when no environment is selected; Collection is null when the request is not
/// saved in a collection.
/// </summary>
public record VariableSnapshot(Dictionary<string, string>? Environment, Dictionary<string, string>? Collection, Dictionary<string, string> Globals)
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
        Dictionary<string, string>?[] scopes = [variables.Environment is { } e ? new(e) : null, variables.Collection is { } c ? new(c) : null, new(variables.Globals)];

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
                (Func<string, string>)ReplaceIn, (Func<string, string?, string?, string?>)Request, (Func<string, string, string, string?>)Convert,
                (Func<string, string, string?, string>)Hash, req != null,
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
    /// The line in the user's script. An error thrown by a gm function points into the prelude, so the innermost
    /// frame of the user's script is taken from the stack instead. Jint records frames for calls only, so an
    /// unsupported <c>gm.x</c> (failing on the property read) has no line; its message names the member.
    /// </summary>
    static int? LineOf(JavaScriptException j) =>
        j.Location.SourceFile == Source ? j.Location.Start.Line
        : ScriptFrame.Match(j.JavaScriptStackTrace ?? "") is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;

    /// <summary>
    /// Builds <c>gm</c>, <c>console</c> and the stubs from the host functions it is called with. Anything on
    /// <c>gm</c> or <c>postman</c> Ghostman does not provide throws "... is not supported by Ghostman yet" instead
    /// of being silently undefined (ADR 0035, point 6).
    /// </summary>
    const string Prelude = """
        (function (get, set, unset, log, test, replaceIn, request, convert, hash, hasRequest, hasResponse, code, reason, time, headers, body, eventName, requestName) {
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
          // gm.expect: the Chai chains of ADR 0035, point 6. Anything else on the chain throws "not supported".
          function kind(v) { return v === null ? 'null' : Array.isArray(v) ? 'array' : typeof v; }
          function eql(x, y) {
            if (x === y) return true;
            if (!x || !y || typeof x !== 'object' || typeof y !== 'object' || Array.isArray(x) !== Array.isArray(y)) return x !== x && y !== y;
            var kx = Object.keys(x);
            return kx.length === Object.keys(y).length && kx.every(function (k) { return Object.prototype.hasOwnProperty.call(y, k) && eql(x[k], y[k]); });
          }
          function includes(v, x) {
            if (typeof v === 'string' || Array.isArray(v)) return v.indexOf(x) >= 0;
            return !!v && !!x && typeof x === 'object' && Object.keys(x).every(function (k) { return v[k] === x[k]; });
          }
          function expect(v, res) {
            var not = false, name = res ? 'response' : show(v), a = {}, chain;
            // A check is never the last call of a function ("return check(...)"): Jint then loses the caller's stack
            // frame, and with it the line in the user's script.
            function check(ok, what) { if (ok === not) throw new Error('expected ' + name + (not ? ' not ' : ' ') + what); }
            function word(n, fn) { Object.defineProperty(a, n, { enumerable: true, get: function () { if (fn) fn(); return chain; } }); }
            function does(n, fn, onlyResponse) {
              a[n] = function () {
                if (onlyResponse && !res) throw new Error(n + ' can only be checked on gm.response.');
                fn.apply(null, arguments);
                return chain;
              };
            }
            ['to', 'be', 'have'].forEach(function (n) { word(n); });
            word('not', function () { not = !not; });
            word('ok', function () { if (res) check(v.code === 200, 'to have status code 200 but got ' + v.code); else check(!!v, 'to be truthy'); });
            word('true', function () { check(v === true, 'to be true'); });
            word('false', function () { check(v === false, 'to be false'); });
            does('equal', function (x) { check(v === x, 'to equal ' + show(x)); });
            does('eql', function (x) { check(eql(v, x), 'to deeply equal ' + show(x)); });
            does('include', function (x) { check(includes(v, x), 'to include ' + show(x)); });
            does('a', function (t) { check(kind(v) === String(t).toLowerCase(), 'to be ' + (/^[aeiou]/i.test(t) ? 'an ' : 'a ') + t); });
            a.an = a.a;
            does('above', function (n) { check(v > n, 'to be above ' + show(n)); });
            does('below', function (n) { check(v < n, 'to be below ' + show(n)); });
            does('lengthOf', function (n) { check(v != null && v.length === n, 'to have a length of ' + show(n) + ' but got ' + show(v == null ? undefined : v.length)); });
            does('property', function (k, x) {
              var has = v != null && k in Object(v);
              if (arguments.length > 1) check(has && v[k] === x, 'to have property ' + show(k) + ' of ' + show(x) + (has ? ', but got ' + show(v[k]) : ''));
              else check(has, 'to have property ' + show(k));
              if (has) { v = v[k]; name = show(v); }   // as in Chai, the chain goes on with the property's value
            });
            does('status', function (x) {
              if (typeof x === 'number') check(v.code === x, 'to have status code ' + x + ' but got ' + v.code);
              else check(v.status === x, 'to have status ' + show(x) + ' but got ' + show(v.status));
            }, true);
            does('header', function (k, x) {
              var h = v.headers.get(k);
              if (arguments.length > 1) check(h === x, 'to have header ' + show(k) + ' with value ' + show(x) + ' but got ' + show(h));
              else check(h !== undefined, 'to have header ' + show(k));
            }, true);
            does('jsonBody', function () {
              var ok = true;
              try { v.json(); } catch (e) { ok = false; }
              check(ok, 'to have a JSON body');
            }, true);
            return chain = unsupported('gm.expect().', a);
          }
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
            json: function () { return JSON.parse(body); },
            get to() { return expect(response, true); }
          };
          // gm is Ghostman's name; pm is the same object, so Postman scripts run unchanged (ADR 0035, point 6).
          g.pm = g.gm = unsupported('gm.', {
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
            request: requestApi,
            response: response,
            expect: function (v) { return expect(v, false); },
            info: { eventName: eventName, requestName: requestName },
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
            var text = must(convert('base64', 'latin1', s), 'Base64');   // not "return must(...)": see check() above
            return text;
          };
          function out(level) { return function () { log(level, Array.prototype.map.call(arguments, show).join(' ')); }; }
          g.console = { log: out('log'), info: out('info'), warn: out('warn'), error: out('error') };
          ['require', 'setTimeout', 'setInterval', 'setImmediate', 'clearTimeout', 'clearInterval'].forEach(function (n) {
            g[n] = function () { throw new Error(n + ' is not supported by Ghostman yet.'); };
          });
        })
        """;
}
