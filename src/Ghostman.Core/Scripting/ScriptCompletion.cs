using System.Text.RegularExpressions;

namespace Ghostman.Core.Scripting;

/// <summary>One completion: <see cref="Text"/> is inserted, <see cref="Detail"/> explains it (signature and meaning).</summary>
public record ScriptSuggestion(string Text, string Detail);

/// <summary>What to offer at the caret: replace the text from <see cref="Start"/> to the caret with the picked item.</summary>
public record ScriptCompletionResult(int Start, IReadOnlyList<ScriptSuggestion> Items);

/// <summary>
/// Completion for the script editors (ADR 0035, point 11, amended by ADR 0047): members of the <c>gm</c> API after a
/// dot, Chai assertion words along assertion chains, the top-level names with the names the script itself declares,
/// and variable names inside <c>gm.environment.get('…')</c> and friends. Of the API it offers exactly what
/// <see cref="ScriptRunner"/> provides; ScriptCompletionTests runs every member through it.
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

    /// <summary>Common Chai assertion words offered on expect() and assertion chains (ADR 0047).</summary>
    public static IReadOnlyList<ScriptSuggestion> ChaiWords { get; } =
    [
        // Language chains
        new("to", "to: language chain"),
        new("be", "be: language chain or type/value check"),
        new("been", "been: language chain"),
        new("is", "is: language chain"),
        new("that", "that: language chain"),
        new("which", "which: language chain"),
        new("and", "and: language chain"),
        new("has", "has: language chain"),
        new("have", "have: language chain"),
        new("with", "with: language chain"),
        new("at", "at: language chain"),
        new("of", "of: language chain"),
        new("same", "same: language chain"),
        new("but", "but: language chain"),
        new("does", "does: language chain"),
        new("still", "still: language chain"),
        new("also", "also: language chain"),

        // Flags & Modifiers
        new("not", "not: negates the assertion"),
        new("deep", "deep: deep equality or inclusion"),
        new("nested", "nested: enables dot-and-bracket notation for properties"),
        new("own", "own: own properties only"),
        new("ordered", "ordered: requires elements to be in the same order"),
        new("any", "any: any of the keys must be present"),
        new("all", "all: all keys must be present"),

        // Assertions & methods
        new("a", "a(type): asserts value's type"),
        new("an", "an(type): asserts value's type"),
        new("include", "include(val): asserts inclusion"),
        new("includes", "includes(val): asserts inclusion"),
        new("contain", "contain(val): asserts inclusion"),
        new("contains", "contains(val): asserts inclusion"),
        new("ok", "ok: truthy"),
        new("true", "true: asserts value is true"),
        new("false", "false: asserts value is false"),
        new("null", "null: asserts value is null"),
        new("undefined", "undefined: asserts value is undefined"),
        new("NaN", "NaN: asserts value is NaN"),
        new("exist", "exist: asserts value is not null or undefined"),
        new("empty", "empty: asserts length or size is 0"),
        new("arguments", "arguments: asserts value is an Arguments object"),
        new("Arguments", "Arguments: asserts value is an Arguments object"),
        new("equal", "equal(val): strict equality (===)"),
        new("equals", "equals(val): strict equality (===)"),
        new("eq", "eq(val): strict equality (===)"),
        new("eql", "eql(val): deep equality"),
        new("eqls", "eqls(val): deep equality"),
        new("above", "above(n): greater than (>)"),
        new("least", "least(n): greater than or equal (>=)"),
        new("below", "below(n): less than (<)"),
        new("most", "most(n): less than or equal (<=)"),
        new("within", "within(start, finish): within range [start, finish]"),
        new("instanceof", "instanceof(constructor): instanceof check"),
        new("instanceOf", "instanceOf(constructor): instanceof check"),
        new("property", "property(name[, val]): property presence and optional value"),
        new("lengthOf", "lengthOf(n): asserts length or size"),
        new("match", "match(regex): matches regular expression"),
        new("matches", "matches(regex): matches regular expression"),
        new("string", "string(substr): substring check"),
        new("keys", "keys(key1[, ...]): asserts object keys"),
        new("key", "key(name): asserts object key"),
        new("throw", "throw([errorLike]): asserts function throws"),
        new("throws", "throws([errorLike]): asserts function throws"),
        new("respondTo", "respondTo(method): responds to a method"),
        new("respondsTo", "respondsTo(method): responds to a method"),
        new("itself", "itself: forces method to be read from constructor itself"),
        new("satisfy", "satisfy(fn): passes target to testing function"),
        new("satisfies", "satisfies(fn): passes target to testing function"),
        new("closeTo", "closeTo(expected, delta): within delta of expected"),
        new("members", "members(set): members subset or set equality"),
        new("oneOf", "oneOf(list): target is a member of list"),
        new("change", "change(fn): asserts function changes value"),
        new("changes", "changes(fn): asserts function changes value"),
        new("increase", "increase(fn): asserts function increases value"),
        new("increases", "increases(fn): asserts function increases value"),
        new("decrease", "decrease(fn): asserts function decreases value"),
        new("decreases", "decreases(fn): asserts function decreases value"),
        new("by", "by(delta): delta for change/increase/decrease"),
        new("sealed", "sealed: asserts object is sealed"),
        new("frozen", "frozen: asserts object is frozen"),
        new("finite", "finite: asserts value is a finite number"),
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
            new("require", "require(name): load a bundled module (lodash, moment, crypto-js, uuid, cheerio)"),
        ],
        ["gm"] =
        [
            new("environment", "environment: variables of the selected environment"),
            new("collectionVariables", "collectionVariables: variables of this request's collection"),
            new("globals", "globals: global variables"),
            new("iterationData", "iterationData: variables from the current runner CSV/JSON row"),
            new("execution", "execution: setNextRequest to control runner flow"),
            new("variables", "variables: read in lookup order (data, environment, collection, globals)"),
            new("request", "request: the request being sent; a pre-request script can change it"),
            new("response", "response: the response (post-response script only)"),
            new("sendRequest", "sendRequest(request, callback): send an HTTP request and run callback(err, res)"),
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
        ["gm.iterationData"] =
        [
            new("get", "get(name): the value from the current iteration data row, or undefined"),
            new("has", "has(name): true when the current iteration data row has this key"),
            new("toObject", "toObject(): returns the current iteration data row as an object"),
        ],
        ["gm.execution"] =
        [
            new("setNextRequest", "setNextRequest(nameOrNull): jump to another request or pass null to stop"),
        ],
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

    /// <summary>Common members offered on variables assigned from <c>require('&lt;module&gt;')</c> (ADR 0091).</summary>
    public static IReadOnlyDictionary<string, ScriptSuggestion[]> ModuleMembers { get; } = new Dictionary<string, ScriptSuggestion[]>(StringComparer.Ordinal)
    {
        ["lodash"] =
        [
            new("chunk", "chunk(array, size): split an array into groups"),
            new("compact", "compact(array): remove falsey values"),
            new("uniq", "uniq(array): deduplicate values"),
            new("uniqBy", "uniqBy(array, iteratee): deduplicate by key"),
            new("flatten", "flatten(array): flatten one level"),
            new("flattenDeep", "flattenDeep(array): recursively flatten"),
            new("get", "get(obj, path, default?): safe nested property read"),
            new("set", "set(obj, path, value): nested property write"),
            new("has", "has(obj, path): check nested property"),
            new("pick", "pick(obj, keys): object with selected keys"),
            new("omit", "omit(obj, keys): object without selected keys"),
            new("merge", "merge(target, ...sources): deep merge objects"),
            new("cloneDeep", "cloneDeep(value): deep clone"),
            new("isEqual", "isEqual(a, b): deep equality comparison"),
            new("isEmpty", "isEmpty(value): true if empty"),
            new("isNil", "isNil(value): true if null or undefined"),
            new("map", "map(collection, iteratee): transform values"),
            new("filter", "filter(collection, predicate): keep matching values"),
            new("find", "find(collection, predicate): first matching value"),
            new("groupBy", "groupBy(collection, iteratee): group into object"),
            new("keyBy", "keyBy(collection, iteratee): index by key"),
            new("sortBy", "sortBy(collection, iteratees): sort ascending"),
            new("sum", "sum(array): sum numbers"),
            new("sumBy", "sumBy(array, iteratee): sum projected numbers"),
            new("camelCase", "camelCase(str): convert to camelCase"),
            new("snakeCase", "snakeCase(str): convert to snake_case"),
            new("kebabCase", "kebabCase(str): convert to kebab-case"),
            new("trim", "trim(str): trim whitespace"),
            new("debounce", "debounce(fn, wait): debounce helper"),
            new("throttle", "throttle(fn, wait): throttle helper"),
        ],
        ["moment"] =
        [
            new("utc", "utc(input?): create a UTC moment"),
            new("unix", "unix(seconds): create from Unix seconds"),
            new("duration", "duration(input, unit?): create a duration"),
            new("isMoment", "isMoment(obj): true if moment instance"),
            new("isDate", "isDate(obj): true if JS Date"),
            new("isDuration", "isDuration(obj): true if duration"),
            new("locale", "locale(key?): get or set locale"),
            new("min", "min(...moments): earliest moment"),
            new("max", "max(...moments): latest moment"),
            new("ISO_8601", "ISO_8601: ISO 8601 format token"),
        ],
        ["crypto-js"] =
        [
            new("MD5", "MD5(message): MD5 hash"),
            new("SHA1", "SHA1(message): SHA-1 hash"),
            new("SHA256", "SHA256(message): SHA-256 hash"),
            new("SHA512", "SHA512(message): SHA-512 hash"),
            new("SHA3", "SHA3(message): SHA-3 hash"),
            new("HmacMD5", "HmacMD5(message, key): HMAC-MD5"),
            new("HmacSHA1", "HmacSHA1(message, key): HMAC-SHA1"),
            new("HmacSHA256", "HmacSHA256(message, key): HMAC-SHA256"),
            new("HmacSHA512", "HmacSHA512(message, key): HMAC-SHA512"),
            new("AES", "AES: encrypt(msg, key) / decrypt(cipher, key)"),
            new("TripleDES", "TripleDES: encrypt / decrypt"),
            new("PBKDF2", "PBKDF2(password, salt, cfg): key derivation"),
            new("enc", "enc: Hex, Base64, Utf8, Latin1"),
            new("lib", "lib: WordArray, CipherParams"),
        ],
        ["crypto-js.enc"] =
        [
            new("Hex", "Hex: hex encoder"),
            new("Base64", "Base64: Base64 encoder"),
            new("Base64url", "Base64url: URL-safe Base64 encoder"),
            new("Utf8", "Utf8: UTF-8 encoder"),
            new("Latin1", "Latin1: Latin-1 encoder"),
        ],
        ["crypto-js.lib"] =
        [
            new("WordArray", "WordArray: random(nBytes), create(words)"),
        ],
        ["uuid"] =
        [
            new("v1", "v1(options?): timestamp-based UUID"),
            new("v3", "v3(name, namespace): MD5 namespace UUID"),
            new("v4", "v4(options?): random UUID"),
            new("v5", "v5(name, namespace): SHA-1 namespace UUID"),
            new("v6", "v6(options?): reordered timestamp UUID"),
            new("v7", "v7(options?): Unix epoch timestamp UUID"),
            new("NIL", "NIL: all-zero UUID string"),
            new("MAX", "MAX: all-f UUID string"),
            new("validate", "validate(uuid): true if valid UUID string"),
            new("version", "version(uuid): return UUID version number"),
            new("parse", "parse(uuid): UUID string to bytes"),
            new("stringify", "stringify(bytes): bytes to UUID string"),
        ],
        ["cheerio"] =
        [
            new("load", "load(html, options?): parse HTML and return selector $"),
            new("contains", "contains(container, contained): DOM containment check"),
            new("merge", "merge(first, second): merge array-like objects"),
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
                if (prefix.Contains('\n')) return null;
                if (RequireCall().IsMatch(before[..quote]))
                {
                    var modules = ScriptRunner.SupportedModules
                        .Where(m => m.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        .Select(m => new ScriptSuggestion(m, "bundled module (ADR 0091)"));
                    return Result(quote + 1, prefix, modules);
                }
                if (VariableCall().Match(before[..quote]) is not { Success: true } call) return null;
                var scope = Canonical(call.Groups[1].Value);
                if (scope == "gm.variables" && call.Groups[2].Value is not ("get" or "has")) return null;
                var names = variableNames(scope).Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .Distinct().Order(StringComparer.OrdinalIgnoreCase).Select(n => new ScriptSuggestion(n, $"{scope} variable"));
                return Result(quote + 1, prefix, names);
            default:
                if (ExpectChain().Match(before) is { Success: true } expectMatch)
                {
                    var chainPrefix = expectMatch.Groups[1].Value;
                    return Result(caret - chainPrefix.Length, chainPrefix, ChaiWords.Where(i => Starts(i, chainPrefix)));
                }
                if (MemberAccess().Match(before) is { Success: true } member)
                {
                    var rawPath = Regex.Replace(member.Groups[1].Value, @"\s", "");
                    var canonicalPath = Canonical(rawPath);
                    if (Members.TryGetValue(canonicalPath, out var items))
                        return Result(caret - member.Groups[2].Length, member.Groups[2].Value, items.Where(i => Starts(i, member.Groups[2].Value)));
                    if (ResolveRequiredPath(text, rawPath) is { } modPath && ModuleMembers.TryGetValue(modPath, out var modItems))
                        return Result(caret - member.Groups[2].Length, member.Groups[2].Value, modItems.Where(i => Starts(i, member.Groups[2].Value)));
                    return null;
                }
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

    static string? ResolveRequiredPath(string script, string path)
    {
        var dot = path.IndexOf('.');
        var root = dot < 0 ? path : path[..dot];
        var rest = dot < 0 ? "" : path[dot..];
        foreach (Match m in RequireBinding().Matches(script))
        {
            if (m.Groups[1].Value == root)
                return m.Groups[2].Value + rest;
        }
        return null;
    }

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

    // After expect(…) and along assertion chains: expect(1). / pm.expect(1).to. / etc.
    [GeneratedRegex(@"(?<![\w$.])(?:(?:gm|pm)\.)?expect\s*\((?:[^()]|\([^()]*\))*\)(?:\s*\.\s*[A-Za-z_$][\w$]*(?:\s*\((?:[^()]|\([^()]*\))*\))?)*\s*\.\s*([\w$]*)$")]
    private static partial Regex ExpectChain();

    // require(   right before the opening quote.
    [GeneratedRegex(@"(?<![\w$.])require\s*\(\s*$")]
    private static partial Regex RequireCall();

    // var/let/const alias = require('module')
    [GeneratedRegex(@"\b(?:var|let|const)\s+([A-Za-z_$][\w$]*)\s*=\s*require\s*\(\s*['""]([^'""]+)['""]\s*\)")]
    private static partial Regex RequireBinding();

    // gm.environment.get(   gm.globals.set (   ... right before the opening quote.
    [GeneratedRegex(@"((?:gm|pm)\.(?:environment|collectionVariables|globals|variables))\s*\.\s*(get|set|unset|has)\s*\(\s*$")]
    private static partial Regex VariableCall();

    // a.b.c.pre  ->  path "a.b.c", prefix "pre"
    [GeneratedRegex(@"(?<![\w$.])([A-Za-z_$][\w$]*(?:\s*\.\s*[A-Za-z_$][\w$]*)*)\s*\.\s*([\w$]*)$")]
    private static partial Regex MemberAccess();

    [GeneratedRegex(@"(?<![\w$.])[A-Za-z_$][\w$]*$|$")]
    private static partial Regex Word();
}
