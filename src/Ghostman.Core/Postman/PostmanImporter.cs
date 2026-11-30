using System.Text;
using System.Text.Json;
using Ghostman.Core.Models;

namespace Ghostman.Core.Postman;

/// <summary>
/// Reads a Postman Collection (v2.0 / v2.1 JSON). Nested items become folders (empty ones included).
/// Features Ghostman has no equivalent for are skipped and reported as warnings.
/// </summary>
public static class PostmanImporter
{
    public static PostmanImportResult Import(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException e) { throw new PostmanFormatException($"Not valid JSON ({e.Message})"); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("item", out var items) || items.ValueKind != JsonValueKind.Array)
                throw new PostmanFormatException("Not a valid Ghostman collection (no \"item\" list).");

            var name = Str(Prop(root, "info"), "name");
            var collection = new Collection { Name = name == "" ? "Imported collection" : name };
            var skipped = new Skipped();
            if (Prop(root, "variable") is { ValueKind: JsonValueKind.Array } variables)
                foreach (var v in variables.EnumerateArray())
                    if (Str(v, "key") is { Length: > 0 } key)
                        collection.Variables.Add(new() { Key = key, Value = VariableValue(v), Description = Description(v), Enabled = !Bool(v, "disabled"), Secret = IsSecret(v) });

            collection.Auth = ReadAuth(Prop(root, "auth"), skipped);
            (collection.PreRequestScript, collection.PostResponseScript) = ReadScripts(root, skipped);
            Walk(items, null, collection, skipped);
            return new(collection, skipped.ToWarnings());
        }
    }

    /// <summary>Postman marks a secret variable with "type": "secret".</summary>
    internal static bool IsSecret(JsonElement v) => Str(v, "type") == "secret";

    // Auth stays where Postman has it (ADR 0036): on the collection, a folder or a request; without one of its own an item inherits.
    static void Walk(JsonElement items, Folder? parent, Collection into, Skipped skipped)
    {
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var itemName = Str(item, "name");
            var (pre, post) = ReadScripts(item, skipped);

            if (Prop(item, "item") is { ValueKind: JsonValueKind.Array } children)
            {
                var folder = into.AddFolder(itemName == "" ? "Folder" : itemName, parent);
                folder.Auth = ReadAuth(Prop(item, "auth"), skipped);
                (folder.PreRequestScript, folder.PostResponseScript) = (pre, post);
                Walk(children, folder, into, skipped);
            }
            else if (Prop(item, "request") is { } request)
            {
                var def = ReadRequest(itemName, request, item, skipped);
                def.FolderId = parent?.Id;
                (def.PreRequestScript, def.PostResponseScript) = (pre, post);
                into.Requests.Add(def);
            }
        }
    }

    static RequestDef ReadRequest(string name, JsonElement request, JsonElement item, Skipped skipped)
    {
        var def = new RequestDef { Name = name };

        if (request.ValueKind == JsonValueKind.String)   // v1-style: just a URL
        {
            SplitUrl(request.GetString() ?? "", def);
            return def;
        }

        def.Method = Str(request, "method") is { Length: > 0 } m ? m.ToUpperInvariant() : "GET";
        ReadUrl(Prop(request, "url"), def);

        if (Prop(request, "header") is { ValueKind: JsonValueKind.Array } headers)
            foreach (var h in headers.EnumerateArray())
                if (Str(h, "key") is { Length: > 0 } key)
                    def.Headers.Add(new KeyValue { Key = key, Value = Str(h, "value"), Description = Description(h), Enabled = !Bool(h, "disabled") });

        ReadBody(Prop(request, "body"), def, skipped);
        if (ReadAuth(Prop(request, "auth"), skipped) is { } auth) def.Auth = auth;   // none of its own: Inherit, the default
        ReadResponses(Prop(item, "response"), def);
        return def;
    }

    static void ReadUrl(JsonElement? url, RequestDef def)
    {
        if (url is not { } u) return;
        if (u.ValueKind == JsonValueKind.String) { SplitUrl(u.GetString() ?? "", def); return; }
        if (u.ValueKind != JsonValueKind.Object) return;

        var raw = Str(u, "raw");
        if (raw == "") raw = BuildUrl(u);
        var q = raw.IndexOf('?');
        def.Url = q < 0 ? raw : raw[..q];

        if (Prop(u, "query") is { ValueKind: JsonValueKind.Array } query)
        {
            foreach (var p in query.EnumerateArray())
                if (Str(p, "key") is { Length: > 0 } key)
                    def.Params.Add(new KeyValue { Key = key, Value = Str(p, "value"), Description = Description(p), Enabled = !Bool(p, "disabled") });
        }
        else if (q >= 0) AddQueryString(raw[(q + 1)..], def);

        // Postman keeps the values of the URL's /:name segments in url.variable.
        if (Prop(u, "variable") is { ValueKind: JsonValueKind.Array } pathVariables)
            foreach (var v in pathVariables.EnumerateArray())
                if (Str(v, "key") is { Length: > 0 } key)
                    def.PathVariables.Add(new KeyValue { Key = key, Value = Str(v, "value"), Description = Description(v) });
        Http.PathVariables.Sync(def.Url, def.PathVariables);
    }

    static void SplitUrl(string raw, RequestDef def)
    {
        var q = raw.IndexOf('?');
        def.Url = q < 0 ? raw : raw[..q];
        if (q >= 0) AddQueryString(raw[(q + 1)..], def);
    }

    static void AddQueryString(string query, RequestDef def)
    {
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            def.Params.Add(eq < 0
                ? new KeyValue { Key = pair }
                : new KeyValue { Key = pair[..eq], Value = pair[(eq + 1)..] });
        }
    }

    // Postman may give only protocol/host/path parts instead of "raw".
    static string BuildUrl(JsonElement u)
    {
        string Join(string prop, string sep) =>
            Prop(u, prop) is { ValueKind: JsonValueKind.Array } a ? string.Join(sep, a.EnumerateArray().Select(e => e.GetString() ?? "")) :
            Str(u, prop);

        var protocol = Str(u, "protocol");
        var host = Join("host", ".");
        var port = Str(u, "port");
        var path = Join("path", "/");
        return (protocol == "" ? "" : protocol + "://") + host + (port == "" ? "" : ":" + port) + (path == "" ? "" : "/" + path);
    }

    static void ReadBody(JsonElement? body, RequestDef def, Skipped skipped)
    {
        if (body is not { ValueKind: JsonValueKind.Object } b) return;
        switch (Str(b, "mode"))
        {
            case "" or "none":
                break;
            case "raw":
                def.Body = Str(b, "raw");
                def.RawLanguage = RawLanguages.FromPostman(Str(Prop(Prop(b, "options"), "raw"), "language"));
                break;
            case "urlencoded":
                def.BodyType = BodyType.UrlEncoded;
                foreach (var f in Items(b, "urlencoded"))
                    if (Str(f, "key") is { Length: > 0 } key)
                        def.UrlEncodedFields.Add(new KeyValue { Key = key, Value = Str(f, "value"), Description = Description(f), Enabled = !Bool(f, "disabled") });
                break;
            case "formdata":
                def.BodyType = BodyType.FormData;
                foreach (var f in Items(b, "formdata"))
                    if (Str(f, "key") is { Length: > 0 } key)
                    {
                        var isFile = Str(f, "type") == "file";
                        var desc = Description(f);
                        // Several files on one Postman field become one row each with the same key, which is how they are sent.
                        foreach (var value in isFile ? FilePaths(f) : [Str(f, "value")])
                            def.FormDataFields.Add(new FormField { Key = key, IsFile = isFile, Enabled = !Bool(f, "disabled"), Value = value, Description = desc });
                    }
                break;
            default:   // binary file, graphql
                skipped.Bodies++;
                break;
        }
    }

    /// <summary>
    /// The pre-request ("prerequest") and post-response ("test") scripts of a collection, folder or request, its
    /// <c>exec</c> lines joined (ADR 0035 point 10, ADR 0036). A disabled script or another kind of event cannot be
    /// kept, so it is counted as not imported.
    /// </summary>
    static (string? Pre, string? Post) ReadScripts(JsonElement owner, Skipped skipped)
    {
        string? pre = null, post = null;
        var dropped = false;
        foreach (var e in Items(owner, "event"))
        {
            var script = Prop(e, "script");
            var code = Prop(script, "exec") switch
            {
                { ValueKind: JsonValueKind.Array } lines => string.Join("\n", lines.EnumerateArray().Select(l => l.ValueKind == JsonValueKind.String ? l.GetString() : "")),
                { ValueKind: JsonValueKind.String } text => text.GetString() ?? "",
                _ => "",
            };
            if (code.Trim() == "") continue;
            var listen = Str(e, "listen");
            if (Bool(e, "disabled") || listen is not ("prerequest" or "test")) { dropped = true; continue; }
            if (listen == "prerequest") pre = pre == null ? code : pre + "\n" + code;
            else post = post == null ? code : post + "\n" + code;
        }
        if (dropped) skipped.Scripts++;
        return (pre, post);
    }

    static IEnumerable<JsonElement> Items(JsonElement parent, string name) =>
        Prop(parent, name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray() : [];

    // "src" is a path string, or a list of paths when several files were chosen; an empty one still gives one (blank) row.
    static List<string> FilePaths(JsonElement field)
    {
        var paths = Prop(field, "src") switch
        {
            { ValueKind: JsonValueKind.String } s => [s.GetString() ?? ""],
            { ValueKind: JsonValueKind.Array } a => a.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString() ?? "").ToList(),
            _ => new List<string>(),
        };
        return paths.Count > 0 ? paths : [""];
    }

    /// <summary>Null when the item has no auth of its own (it inherits). An auth Ghostman cannot send becomes No Auth, with a warning.</summary>
    static AuthDef? ReadAuth(JsonElement? auth, Skipped skipped)
    {
        if (auth is not { ValueKind: JsonValueKind.Object } a) return null;
        var type = Str(a, "type");
        switch (type)
        {
            case "" or "noauth":
                return new AuthDef();
            case "bearer":
                var bearer = Pairs(a, "bearer");
                return new AuthDef { Type = AuthType.Bearer, Token = bearer.GetValueOrDefault("token", "") };
            case "basic":
                var basic = Pairs(a, "basic");
                return new AuthDef { Type = AuthType.Basic, User = basic.GetValueOrDefault("username", ""), Pass = basic.GetValueOrDefault("password", "") };
            case "apikey":
                var key = Pairs(a, "apikey");
                return new AuthDef
                {
                    Type = AuthType.ApiKey,
                    KeyName = key.GetValueOrDefault("key", "X-API-Key"),
                    KeyValue = key.GetValueOrDefault("value", ""),
                    InQuery = key.GetValueOrDefault("in", "header") == "query",
                };
            default:
                skipped.AuthTypes.Add(type);
                return new AuthDef();
        }
    }

    // Postman stores auth settings as [{ "key": "token", "value": "..." }, ...].
    static Dictionary<string, string> Pairs(JsonElement auth, string prop)
    {
        var result = new Dictionary<string, string>();
        if (Prop(auth, prop) is { ValueKind: JsonValueKind.Array } list)
            foreach (var e in list.EnumerateArray())
                if (Str(e, "key") is { Length: > 0 } k) result[k] = Str(e, "value");
        return result;
    }

    static void ReadResponses(JsonElement? responses, RequestDef def)
    {
        if (responses is not { ValueKind: JsonValueKind.Array } list) return;
        foreach (var r in list.EnumerateArray())
        {
            if (r.ValueKind != JsonValueKind.Object) continue;
            var body = Str(r, "body");
            var headers = Prop(r, "header") is { ValueKind: JsonValueKind.Array } hs
                ? string.Join("\n", hs.EnumerateArray().Where(h => Str(h, "key") != "").Select(h => $"{Str(h, "key")}: {Str(h, "value")}"))
                : "";
            def.SavedResponses.Add(new SavedResponse
            {
                Name = Str(r, "name") is { Length: > 0 } n ? n : "Saved response",
                Status = Prop(r, "code") is { ValueKind: JsonValueKind.Number } c && c.TryGetInt32(out var code) ? code : 0,
                Reason = Str(r, "status"),
                Headers = headers,
                Body = body,
                SizeBytes = Encoding.UTF8.GetByteCount(body),
                SavedAt = DateTime.UtcNow,
            });
        }
    }

    internal static JsonElement? Prop(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    internal static string Str(JsonElement? e, string name) => Prop(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() ?? "" : "";

    internal static string Description(JsonElement? e)
    {
        var p = Prop(e, "description");
        if (p is { ValueKind: JsonValueKind.String } s) return s.GetString() ?? "";
        if (p is { ValueKind: JsonValueKind.Object } obj && Prop(obj, "content") is { ValueKind: JsonValueKind.String } c) return c.GetString() ?? "";
        return "";
    }

    /// <summary>A variable's value: Postman writes it as "value", sometimes only as "currentValue"/"initialValue", and may store a number or true/false instead of text.</summary>
    internal static string VariableValue(JsonElement v)
    {
        foreach (var name in new[] { "value", "currentValue", "initialValue" })
            if (Prop(v, name) is { } e && e.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
            {
                var text = e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.ToString().ToLowerInvariant();
                if (text != "") return text;
            }
        return "";
    }

    static bool Bool(JsonElement? e, string name) => Prop(e, name) is { ValueKind: JsonValueKind.True };

    class Skipped
    {
        public int Bodies, Scripts;
        public SortedSet<string> AuthTypes = new();

        public List<string> ToWarnings()
        {
            var w = new List<string>();
            if (Bodies > 0) w.Add($"{Bodies} request(s) with binary-file or graphql bodies imported without a body");
            if (AuthTypes.Count > 0) w.Add($"unsupported auth skipped ({string.Join(", ", AuthTypes)})");
            if (Scripts > 0) w.Add($"disabled or unsupported scripts in {Scripts} item(s) not imported");
            return w;
        }
    }
}
