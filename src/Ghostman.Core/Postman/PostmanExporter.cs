using System.Text;
using System.Text.Json;
using Ghostman.Core.Models;

namespace Ghostman.Core.Postman;

/// <summary>Writes a collection as Postman Collection v2.1 JSON, saved responses included as examples.</summary>
public static class PostmanExporter
{
    public const string SchemaUrl = "https://schema.getpostman.com/json/collection/v2.1.0/collection.json";

    public static string Export(Collection collection)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteStartObject("info");
            w.WriteString("name", collection.Name);
            w.WriteString("schema", SchemaUrl);
            w.WriteEndObject();

            w.WriteStartArray("item");
            foreach (var request in collection.Requests) WriteItem(w, request);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    static void WriteItem(Utf8JsonWriter w, RequestDef r)
    {
        w.WriteStartObject();
        w.WriteString("name", r.Name != "" ? r.Name : r.Url);

        w.WriteStartObject("request");
        w.WriteString("method", r.Method);
        WriteHeaders(w, r.Headers);
        WriteBody(w, r.Body);
        WriteAuth(w, r.Auth);
        WriteUrl(w, r);
        w.WriteEndObject();

        w.WriteStartArray("response");
        foreach (var saved in r.SavedResponses) WriteExample(w, saved);
        w.WriteEndArray();

        w.WriteEndObject();
    }

    static void WriteHeaders(Utf8JsonWriter w, IEnumerable<KeyValue> headers)
    {
        w.WriteStartArray("header");
        foreach (var h in headers)
        {
            w.WriteStartObject();
            w.WriteString("key", h.Key);
            w.WriteString("value", h.Value);
            w.WriteString("type", "text");
            if (!h.Enabled) w.WriteBoolean("disabled", true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    static void WriteBody(Utf8JsonWriter w, string body)
    {
        if (body == "") return;
        var trimmed = body.TrimStart();
        w.WriteStartObject("body");
        w.WriteString("mode", "raw");
        w.WriteString("raw", body);
        w.WriteStartObject("options");
        w.WriteStartObject("raw");
        w.WriteString("language", trimmed.StartsWith('{') || trimmed.StartsWith('[') ? "json" : "text");
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
    }

    static void WriteAuth(Utf8JsonWriter w, AuthDef a)
    {
        if (a.Type == AuthType.None) return;
        w.WriteStartObject("auth");
        switch (a.Type)
        {
            case AuthType.Bearer:
                w.WriteString("type", "bearer");
                WriteAuthPairs(w, "bearer", ("token", a.Token));
                break;
            case AuthType.Basic:
                w.WriteString("type", "basic");
                WriteAuthPairs(w, "basic", ("username", a.User), ("password", a.Pass));
                break;
            case AuthType.ApiKey:
                w.WriteString("type", "apikey");
                WriteAuthPairs(w, "apikey", ("key", a.KeyName), ("value", a.KeyValue), ("in", a.InQuery ? "query" : "header"));
                break;
        }
        w.WriteEndObject();
    }

    static void WriteAuthPairs(Utf8JsonWriter w, string property, params (string key, string value)[] pairs)
    {
        w.WriteStartArray(property);
        foreach (var (key, value) in pairs)
        {
            w.WriteStartObject();
            w.WriteString("key", key);
            w.WriteString("value", value);
            w.WriteString("type", "string");
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    // "raw" carries the full URL with its enabled query; "query" keeps every param including disabled ones.
    static void WriteUrl(Utf8JsonWriter w, RequestDef r)
    {
        var enabled = r.Params.Where(p => p.Enabled && p.Key != "").Select(p => $"{p.Key}={p.Value}").ToList();
        w.WriteStartObject("url");
        w.WriteString("raw", enabled.Count == 0 ? r.Url : r.Url + (r.Url.Contains('?') ? "&" : "?") + string.Join("&", enabled));
        if (r.Params.Count > 0)
        {
            w.WriteStartArray("query");
            foreach (var p in r.Params)
            {
                w.WriteStartObject();
                w.WriteString("key", p.Key);
                w.WriteString("value", p.Value);
                if (!p.Enabled) w.WriteBoolean("disabled", true);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    static void WriteExample(Utf8JsonWriter w, SavedResponse s)
    {
        w.WriteStartObject();
        w.WriteString("name", s.Name);
        w.WriteString("status", s.Reason);
        w.WriteNumber("code", s.Status);
        w.WriteStartArray("header");
        foreach (var line in s.Headers.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            w.WriteStartObject();
            w.WriteString("key", line[..colon].Trim());
            w.WriteString("value", line[(colon + 1)..].Trim());
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteString("body", s.Body);
        w.WriteEndObject();
    }
}
