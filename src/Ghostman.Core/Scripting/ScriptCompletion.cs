using System.Text.RegularExpressions;

namespace Ghostman.Core.Scripting;

/// <summary>One completion: <see cref="Text"/> is inserted, <see cref="Detail"/> explains it (signature and meaning).</summary>
public record ScriptSuggestion(string Text, string Detail);

/// <summary>What to offer at the caret: replace the text from <see cref="Start"/> to the caret with the picked item.</summary>
public record ScriptCompletionResult(int Start, IReadOnlyList<ScriptSuggestion> Items);

/// <summary>
/// Completion for the script editors (ADR 0035, point 11): members of the <c>gm</c> API after a dot, the top-level
/// names with the names the script itself declares, and variable names inside <c>gm.environment.get('…')</c> and
/// friends. Of the API it offers exactly what <see cref="ScriptRunner"/> provides; ScriptCompletionTests runs every
/// member through it.
/// </summary>
public static partial class ScriptCompletion
{
    static ScriptSuggestion[] VariableScope(string what) =>
    [
        new("get", $"get(name): the value of a {what} variable, or undefined"),
        new("set", $"set(name, value): set a {what} variable (saved after the script)"),
        new("unset", $"unset(name): remove a {what} variable"),
        new("has", $"has(name): true when the {what} variable exists"),
    ];

    /// <summary>The members offered after each object path; "" holds the top-level names.</summary>
    public static IReadOnlyDictionary<string, ScriptSuggestion[]> Members { get; } = new Dictionary<string, ScriptSuggestion[]>
    {
        [""] =
        [
            new("gm", "gm: variables, request, response, tests"),
            new("console", "console: log, info, warn, error"),
            new("JSON", "JSON: parse, stringify"),
            new("CryptoJS", "CryptoJS: hashes, HMACs and encoders"),
            new("btoa", "btoa(text): text as Base64"),
            new("atob", "atob(base64): the text behind Base64"),
        ],
        ["gm"] =
        [
            new("environment", "environment: variables of the selected environment"),
            new("collectionVariables", "collectionVariables: variables of this request's collection"),
            new("globals", "globals: global variables"),
            new("variables", "variables: read in lookup order (environment, collection, globals)"),
            new("request", "request: the request being sent; a pre-request script can change it"),
            new("response", "response: the response (post-response script only)"),
            new("info", "info: eventName, requestName"),
            new("test", "test(name, fn): a named check; passes unless fn throws"),
            new("expect", "expect(value): an assertion, e.g. gm.expect(x).to.equal(1)"),
        ],
        ["gm.request"] =
        [
            new("url", "url: the address, before {{variables}} are filled in"),
            new("method", "method: GET, POST, ..."),
            new("headers", "headers: get, add, upsert, remove"),
            new("body", "body: raw"),
        ],
        ["gm.request.headers"] =
        [
            new("get", "get(name): a header value (any case), or undefined"),
            new("add", "add({ key, value }): add a header"),
            new("upsert", "upsert({ key, value }): set a header, adding it when missing"),
            new("remove", "remove(name): remove a header"),
        ],
        ["gm.request.body"] = [new("raw", "raw: the raw body text; setting it sends a raw body")],
        ["gm.response.to"] =
        [
            new("have", "have: status, header, jsonBody"),
            new("be", "be: ok"),
            new("not", "not: turns the check around"),
        ],
        ["gm.response.to.have"] =
        [
            new("status", "status(code or text): the status is this"),
            new("header", "header(name, value?): the header is there (with this value)"),
            new("jsonBody", "jsonBody(): the body is JSON"),
        ],
        ["gm.response.to.be"] = [new("ok", "ok: the status is 200")],
        ["CryptoJS"] =
        [
            new("MD5", "MD5(message): digest; .toString() gives hex"),
            new("SHA1", "SHA1(message)"),
            new("SHA256", "SHA256(message)"),
            new("SHA512", "SHA512(message)"),
            new("HmacSHA1", "HmacSHA1(message, key)"),
            new("HmacSHA256", "HmacSHA256(message, key): e.g. .toString(CryptoJS.enc.Base64)"),
            new("HmacSHA512", "HmacSHA512(message, key)"),
            new("enc", "enc: Hex, Base64, Utf8"),
        ],
        ["CryptoJS.enc"] =
        [
            new("Hex", "Hex: for toString(...), or Hex.parse(text)"),
            new("Base64", "Base64: for toString(...), or Base64.parse(text)"),
            new("Utf8", "Utf8: for toString(...), or Utf8.parse(text)"),
        ],
        ["gm.environment"] = VariableScope("environment"),
        ["gm.collectionVariables"] = VariableScope("collection"),
        ["gm.globals"] = VariableScope("global"),
        ["gm.variables"] =
        [
            new("get", "get(name): the value in lookup order, or undefined"),
            new("has", "has(name): true when any scope has it"),
            new("replaceIn", "replaceIn(text): text with its {{variables}} filled in"),
        ],
        ["gm.response"] =
        [
            new("code", "code: status code, e.g. 200"),
            new("status", "status: status text, e.g. OK"),
            new("responseTime", "responseTime: in milliseconds"),
            new("headers", "headers: get(name)"),
            new("text", "text(): the body as text"),
            new("json", "json(): the body parsed as JSON"),
            new("to", "to: checks, e.g. gm.response.to.have.status(200)"),
        ],
        ["gm.response.headers"] = [new("get", "get(name): a header value (any case), or undefined")],
        ["gm.info"] =
        [
            new("eventName", "eventName: prerequest or test"),
            new("requestName", "requestName: the request's name"),
        ],
        ["console"] =
        [
            new("log", "log(...values): a line in the Console tab"),
            new("info", "info(...values)"),
            new("warn", "warn(...values)"),
            new("error", "error(...values)"),
        ],
        ["JSON"] =
        [
            new("parse", "parse(text): the value written in text"),
            new("stringify", "stringify(value): value as JSON text"),
        ],
    };

    /// <summary>
    /// What to offer with the caret at <paramref name="caret"/>; null when nothing fits (also inside comments and
    /// template strings). <paramref name="variableNames"/> gives the names of a scope by its path
    /// (<c>gm.environment</c>, <c>gm.collectionVariables</c>, <c>gm.globals</c>, or <c>gm.variables</c> for all).
    /// <paramref name="invoked"/> is true for Ctrl+Space: then the top-level names show even before a letter is typed.
    /// </summary>
    public static ScriptCompletionResult? Suggest(string text, int caret, Func<string, IEnumerable<string>> variableNames, bool invoked = false)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        var before = text[..caret];
        switch (Context(before))
        {
            case (Where.Comment or Where.Template, _):
                return null;
            case (Where.Quoted, var quote):
                var prefix = before[(quote + 1)..];
                if (prefix.Contains('\n') || VariableCall().Match(before[..quote]) is not { Success: true } call) return null;
                var scope = Canonical(call.Groups[1].Value);
                if (scope == "gm.variables" && call.Groups[2].Value is not ("get" or "has")) return null;
                var names = variableNames(scope).Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Distinct().Order(StringComparer.OrdinalIgnoreCase).Select(n => new ScriptSuggestion(n, $"{scope} variable"));
                return Result(quote + 1, prefix, names);
            default:
                if (MemberAccess().Match(before) is { Success: true } member)
                    return Members.TryGetValue(Canonical(Regex.Replace(member.Groups[1].Value, @"\s", "")), out var items)
                        ? Result(caret - member.Groups[2].Length, member.Groups[2].Value, items.Where(i => Starts(i, member.Groups[2].Value)))
                        : null;
                var word = Word().Match(before).Value;
                if (word.Length == 0 && !invoked) return null;
                // The script's own names first (not the one being typed at the caret), then the top-level names.
                var own = ScriptSyntax.Declared(text).Where(d => d.Index != caret - word.Length)
                    .Select(d => new ScriptSuggestion(d.Name, "declared in this script"));
                return Result(caret - word.Length, word, own.Concat(Members[""]).Where(i => Starts(i, word)).DistinctBy(i => i.Text));
        }
    }

    // pm is an alias of gm in the runner, so a Postman script completes the same way.
    static string Canonical(string path) => path == "pm" || path.StartsWith("pm.") ? "gm" + path[2..] : path;

    static bool Starts(ScriptSuggestion item, string prefix) => item.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    // Nothing to offer, or only what is already typed in full: no popup.
    static ScriptCompletionResult? Result(int start, string prefix, IEnumerable<ScriptSuggestion> items)
    {
        var list = items.ToList();
        return list.Count == 0 || list.Count == 1 && list[0].Text == prefix ? null : new(start, list);
    }

    enum Where { Code, Comment, Quoted, Template }

    /// <summary>Whether the end of <paramref name="code"/> is in code, a comment, or a string (and where its quote is).</summary>
    static (Where, int Quote) Context(string code)
    {
        var where = Where.Code;
        var quote = -1;
        var blockComment = false;
        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];
            var next = i + 1 < code.Length ? code[i + 1] : '\0';
            switch (where)
            {
                case Where.Code:
                    if (c == '/' && next == '/') { where = Where.Comment; blockComment = false; i++; }
                    else if (c == '/' && next == '*') { where = Where.Comment; blockComment = true; i++; }
                    else if (c is '\'' or '"') { where = Where.Quoted; quote = i; }
                    else if (c == '`') where = Where.Template;
                    break;
                case Where.Comment:
                    if (!blockComment && c == '\n') where = Where.Code;
                    else if (blockComment && c == '*' && next == '/') { where = Where.Code; i++; }
                    break;
                case Where.Quoted:
                    if (c == '\\') i++;
                    else if (c == code[quote] || c == '\n') where = Where.Code;
                    break;
                case Where.Template:
                    if (c == '\\') i++;
                    else if (c == '`') where = Where.Code;
                    break;
            }
        }
        return (where, quote);
    }

    // gm.environment.get(   gm.globals.set (   ... right before the opening quote.
    [GeneratedRegex(@"((?:gm|pm)\.(?:environment|collectionVariables|globals|variables))\s*\.\s*(get|set|unset|has)\s*\(\s*$")]
    private static partial Regex VariableCall();

    // a.b.c.pre  ->  path "a.b.c", prefix "pre"
    [GeneratedRegex(@"(?<![\w$.])([A-Za-z_$][\w$]*(?:\s*\.\s*[A-Za-z_$][\w$]*)*)\s*\.\s*([\w$]*)$")]
    private static partial Regex MemberAccess();

    [GeneratedRegex(@"(?<![\w$.])[A-Za-z_$][\w$]*$|$")]
    private static partial Regex Word();
}
