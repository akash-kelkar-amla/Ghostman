using System.Text;
using System.Text.Json;
using Ghostman.Core.Models;

namespace Ghostman.Core.Postman;

/// <summary>
/// Reads a Postman Collection (v2.0 / v2.1 JSON). Ghostman collections are flat, so folders are flattened
/// into "Folder / Request" names. Features Ghostman has no equivalent for are skipped and reported as warnings.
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
                throw new PostmanFormatException("Not a Postman collection (no \"item\" list).");

            var name = Str(Prop(root, "info"), "name");
            var collection = new Collection { Name = name == "" ? "Imported collection" : name };
            var skipped = new Skipped();
            if (Prop(root, "variable") is { ValueKind: JsonValueKind.Array } vars && vars.GetArrayLength() > 0) skipped.Variables = true;

            Walk(items, "", Prop(root, "auth"), collection, skipped);
            return new(collection, skipped.ToWarnings());
        }
    }

    static void Walk(JsonElement items, string prefix, JsonElement? inheritedAuth, Collection into, Skipped skipped)
    {
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var itemName = Str(item, "name");
            var auth = Prop(item, "auth") ?? inheritedAuth;
            if (Prop(item, "event") is { ValueKind: JsonValueKind.Array } events && events.GetArrayLength() > 0) skipped.Scripts++;

            if (Prop(item, "item") is { ValueKind: JsonValueKind.Array } children)
                Walk(children, prefix + itemName + " / ", auth, into, skipped);
            else if (Prop(item, "request") is { } request)
                into.Requests.Add(ReadRequest(prefix + itemName, request, auth, item, skipped));
        }
    }

    static RequestDef ReadRequest(string name, JsonElement request, JsonElement? inheritedAuth, JsonElement item, Skipped skipped)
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
                    def.Headers.Add(new KeyValue { Key = key, Value = Str(h, "value"), Enabled = !Bool(h, "disabled") });

        ReadBody(Prop(request, "body"), def, skipped);
        ReadAuth(Prop(request, "auth") ?? inheritedAuth, def, skipped);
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
                    def.Params.Add(new KeyValue { Key = key, Value = Str(p, "value"), Enabled = !Bool(p, "disabled") });
        }
        else if (q >= 0) AddQueryString(raw[(q + 1)..], def);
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
        var mode = Str(b, "mode");
        if (mode == "raw") def.Body = Str(b, "raw");
        else if (mode is not ("" or "none")) skipped.Bodies++;
    }

    static void ReadAuth(JsonElement? auth, RequestDef def, Skipped skipped)
    {
        if (auth is not { ValueKind: JsonValueKind.Object } a) return;
        var type = Str(a, "type");
        switch (type)
        {
            case "" or "noauth":
                break;
            case "bearer":
                var bearer = Pairs(a, "bearer");
                def.Auth = new AuthDef { Type = AuthType.Bearer, Token = bearer.GetValueOrDefault("token", "") };
                break;
            case "basic":
                var basic = Pairs(a, "basic");
                def.Auth = new AuthDef { Type = AuthType.Basic, User = basic.GetValueOrDefault("username", ""), Pass = basic.GetValueOrDefault("password", "") };
                break;
            case "apikey":
                var key = Pairs(a, "apikey");
                def.Auth = new AuthDef
                {
                    Type = AuthType.ApiKey,
                    KeyName = key.GetValueOrDefault("key", "X-API-Key"),
                    KeyValue = key.GetValueOrDefault("value", ""),
                    InQuery = key.GetValueOrDefault("in", "header") == "query",
                };
                break;
            default:
                skipped.AuthTypes.Add(type);
                break;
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

    static JsonElement? Prop(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    static string Str(JsonElement? e, string name) => Prop(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() ?? "" : "";

    static bool Bool(JsonElement? e, string name) => Prop(e, name) is { ValueKind: JsonValueKind.True };

    class Skipped
    {
        public int Bodies, Scripts;
        public bool Variables;
        public SortedSet<string> AuthTypes = new();

        public List<string> ToWarnings()
        {
            var w = new List<string>();
            if (Bodies > 0) w.Add($"{Bodies} request(s) with form-data/urlencoded/file/graphql bodies imported without a body");
            if (AuthTypes.Count > 0) w.Add($"unsupported auth skipped ({string.Join(", ", AuthTypes)})");
            if (Scripts > 0) w.Add($"scripts in {Scripts} item(s) not imported");
            if (Variables) w.Add("collection variables not imported");
            return w;
        }
    }
}
