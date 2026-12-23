using System.Text;
using System.Text.Json;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;

namespace Ghostman.Tests;

public class PostmanExporterTests
{
    static Collection Sample()
    {
        var get = new RequestDef { Name = "List", Method = "GET", Url = "http://x.test/items", Auth = new() { Type = AuthType.Bearer, Token = "t0k" } };
        get.Params.Add(new() { Key = "page", Value = "2" });
        get.Params.Add(new() { Key = "off", Value = "1", Enabled = false });
        get.Headers.Add(new() { Key = "Accept", Value = "application/json" });
        get.Headers.Add(new() { Key = "X-Off", Value = "1", Enabled = false });
        get.SavedResponses.Add(new SavedResponse { Name = "ok", Status = 200, Reason = "OK", Headers = "Content-Type: application/json\nX-A: b", Body = "{\"a\":1}" });

        var post = new RequestDef { Name = "Create", Method = "POST", Url = "http://x.test/items", Body = "{\"n\":1}" };
        post.Auth = new() { Type = AuthType.ApiKey, KeyName = "k", KeyValue = "v", InQuery = true };
        return new Collection { Name = "Shop", Requests = { get, post } };
    }

    static JsonElement Export(Collection c) => JsonDocument.Parse(PostmanExporter.Export(c)).RootElement;

    [Fact]
    public void Export_to_stream_writes_identical_json_as_export_to_string()
    {
        var sample = Sample();
        var asString = PostmanExporter.Export(sample);

        using var ms = new MemoryStream();
        PostmanExporter.Export(sample, ms);
        var asStream = Encoding.UTF8.GetString(ms.ToArray());

        Assert.Equal(asString, asStream);
    }

    [Fact]
    public void Writes_v21_info_and_one_item_per_request()
    {
        var root = Export(Sample());

        Assert.Equal("Shop", root.GetProperty("info").GetProperty("name").GetString());
        Assert.Equal(PostmanExporter.SchemaUrl, root.GetProperty("info").GetProperty("schema").GetString());
        Assert.Equal(["List", "Create"], root.GetProperty("item").EnumerateArray().Select(i => i.GetProperty("name").GetString()));
    }

    [Fact]
    public void Url_raw_has_the_enabled_query_and_the_query_array_keeps_disabled_ones()
    {
        var url = Export(Sample()).GetProperty("item")[0].GetProperty("request").GetProperty("url");

        Assert.Equal("http://x.test/items?page=2", url.GetProperty("raw").GetString());
        var query = url.GetProperty("query");
        Assert.Equal(2, query.GetArrayLength());
        Assert.True(query[1].GetProperty("disabled").GetBoolean());
        Assert.False(query[0].TryGetProperty("disabled", out _));
    }

    [Fact]   // #116
    public void Url_raw_puts_the_query_before_the_fragment()
    {
        var c = Sample();
        c.Requests[0].Url = "http://x.test/items#top";

        var url = Export(c).GetProperty("item")[0].GetProperty("request").GetProperty("url");

        Assert.Equal("http://x.test/items?page=2#top", url.GetProperty("raw").GetString());
    }

    [Fact]
    public void Headers_carry_the_disabled_flag()
    {
        var headers = Export(Sample()).GetProperty("item")[0].GetProperty("request").GetProperty("header");

        Assert.Equal(2, headers.GetArrayLength());
        Assert.True(headers[1].GetProperty("disabled").GetBoolean());
    }

    [Fact]
    public void Auth_is_written_in_postmans_key_value_array_form()
    {
        var items = Export(Sample()).GetProperty("item");

        var bearer = items[0].GetProperty("request").GetProperty("auth");
        Assert.Equal("bearer", bearer.GetProperty("type").GetString());
        Assert.Equal("token", bearer.GetProperty("bearer")[0].GetProperty("key").GetString());
        Assert.Equal("t0k", bearer.GetProperty("bearer")[0].GetProperty("value").GetString());

        var apikey = items[1].GetProperty("request").GetProperty("auth").GetProperty("apikey");
        Assert.Equal(["key", "value", "in"], apikey.EnumerateArray().Select(e => e.GetProperty("key").GetString()));
        Assert.Equal("query", apikey[2].GetProperty("value").GetString());
    }

    [Fact]
    public void Body_is_raw_with_a_language_hint_and_absent_when_empty()
    {
        var items = Export(Sample()).GetProperty("item");

        var body = items[1].GetProperty("request").GetProperty("body");
        Assert.Equal("raw", body.GetProperty("mode").GetString());
        Assert.Equal("{\"n\":1}", body.GetProperty("raw").GetString());
        Assert.Equal("json", body.GetProperty("options").GetProperty("raw").GetProperty("language").GetString());
        Assert.False(items[0].GetProperty("request").TryGetProperty("body", out _));
    }

    [Fact]
    public void Saved_responses_are_exported_as_examples()
    {
        var example = Export(Sample()).GetProperty("item")[0].GetProperty("response")[0];

        Assert.Equal("ok", example.GetProperty("name").GetString());
        Assert.Equal("OK", example.GetProperty("status").GetString());
        Assert.Equal(200, example.GetProperty("code").GetInt32());
        Assert.Equal(["Content-Type", "X-A"], example.GetProperty("header").EnumerateArray().Select(h => h.GetProperty("key").GetString()));
        Assert.Equal("{\"a\":1}", example.GetProperty("body").GetString());
    }

    [Fact]
    public void An_unnamed_request_is_named_after_its_url()
    {
        var c = new Collection { Name = "c", Requests = { new RequestDef { Url = "http://x.test" } } };

        Assert.Equal("http://x.test", Export(c).GetProperty("item")[0].GetProperty("name").GetString());
    }

    [Fact]
    public void Export_then_import_round_trips_what_ghostman_supports()
    {
        var original = Sample();

        var back = PostmanImporter.Import(PostmanExporter.Export(original));

        Assert.Empty(back.Warnings);
        Assert.Equal("Shop", back.Collection.Name);
        var (a, b) = (original.Requests[0], back.Collection.Requests[0]);
        Assert.Equal((a.Name, a.Method, a.Url), (b.Name, b.Method, b.Url));
        Assert.Equal(a.Params.Select(p => (p.Key, p.Value, p.Enabled)), b.Params.Select(p => (p.Key, p.Value, p.Enabled)));
        Assert.Equal(a.Headers.Select(h => (h.Key, h.Value, h.Enabled)), b.Headers.Select(h => (h.Key, h.Value, h.Enabled)));
        Assert.Equal((a.Auth.Type, a.Auth.Token), (b.Auth.Type, b.Auth.Token));
        Assert.Equal(a.SavedResponses[0].Body, b.SavedResponses[0].Body);
        Assert.Equal(a.SavedResponses[0].Headers, b.SavedResponses[0].Headers);

        var (c, d) = (original.Requests[1], back.Collection.Requests[1]);
        Assert.Equal(c.Body, d.Body);
        Assert.Equal((AuthType.ApiKey, "k", "v", true), (d.Auth.Type, d.Auth.KeyName, d.Auth.KeyValue, d.Auth.InQuery));
    }

    // The parts of the QA-026 file that #56 is about: collection variables, collection-level bearer, nested folders,
    // requests that inherit, one with its own basic auth and one with No Auth; plus a collection script (#120).
    const string Qa026 = """
    { "info": { "name": "PM Sample", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
      "auth": { "type": "bearer", "bearer": [ { "type": "string", "key": "token", "value": "{{tok}}" } ] },
      "event": [ { "listen": "prerequest", "script": { "exec": [ "pm.request.headers.add({key:'X-Sig',value:'abc'})" ] } } ],
      "variable": [ { "value": "http://127.0.0.1:8765", "key": "base" }, { "value": "two", "key": "cv2" } ],
      "item": [
        { "name": "Folder A", "item": [
          { "name": "Req 1", "request": { "method": "GET", "url": "{{base}}/echo?a=1" } },
          { "name": "Sub", "item": [ { "name": "Deep POST", "request": { "method": "POST", "url": "{{base}}/echo" } } ] } ] },
        { "name": "Scripted", "event": [ { "listen": "prerequest", "script": { "exec": [ "pm.environment.set(\"a\",1)" ] } } ],
          "request": { "method": "GET", "url": "{{base}}/echo",
            "auth": { "type": "basic", "basic": [ { "value": "u", "key": "username" }, { "value": "p", "key": "password" } ] } } },
        { "name": "NoAuth", "request": { "method": "GET", "url": "{{base}}/echo", "auth": { "type": "noauth" } } }
      ] }
    """;

    [Fact]   // #56
    public void Import_then_export_keeps_collection_variables_and_auth_at_their_own_level()
    {
        var root = Export(PostmanImporter.Import(Qa026).Collection);

        Assert.Equal([("base", "http://127.0.0.1:8765"), ("cv2", "two")],
            root.GetProperty("variable").EnumerateArray().Select(v => (v.GetProperty("key").GetString(), v.GetProperty("value").GetString())));
        var auth = root.GetProperty("auth");
        Assert.Equal("bearer", auth.GetProperty("type").GetString());
        Assert.Equal("{{tok}}", auth.GetProperty("bearer")[0].GetProperty("value").GetString());

        var items = root.GetProperty("item");
        var folder = items[0];
        Assert.Equal("Folder A", folder.GetProperty("name").GetString());
        Assert.False(folder.TryGetProperty("auth", out _));
        Assert.False(folder.GetProperty("item")[0].GetProperty("item")[0].GetProperty("request").TryGetProperty("auth", out _));   // Deep POST (Sub is written first) inherits
        Assert.False(folder.GetProperty("item")[1].GetProperty("request").TryGetProperty("auth", out _));                          // Req 1 inherits
        Assert.Equal("basic", items[1].GetProperty("request").GetProperty("auth").GetProperty("type").GetString());
        Assert.Equal("noauth", items[2].GetProperty("request").GetProperty("auth").GetProperty("type").GetString());
    }

    [Fact]   // #56, #120: Postman file -> Ghostman -> Postman file -> Ghostman gives the same collection
    public void Postman_import_export_import_round_trips_variables_auth_and_scripts()
    {
        var first = PostmanImporter.Import(Qa026).Collection;
        var second = PostmanImporter.Import(PostmanExporter.Export(first));

        Assert.Empty(second.Warnings);
        var c = second.Collection;
        Assert.Equal(first.Variables.Select(v => (v.Key, v.Value)), c.Variables.Select(v => (v.Key, v.Value)));
        Assert.Equal((AuthType.Bearer, "{{tok}}"), (c.Auth!.Type, c.Auth.Token));
        Assert.Equal(first.PreRequestScript, c.PreRequestScript);
        Assert.Equal(["Folder A", "Sub"], c.Folders.Select(f => f.Name));
        Assert.Equal(c.Folders[0].Id, c.Folders[1].ParentId);
        Assert.Equal(first.Requests.Select(r => (r.Name, r.Auth.Type, r.PreRequestScript)).Order(), c.Requests.Select(r => (r.Name, r.Auth.Type, r.PreRequestScript)).Order());   // folders are written first
        Assert.Equal(AuthType.Inherit, c.Requests.Single(r => r.Name == "Deep POST").Auth.Type);
        Assert.Equal("pm.environment.set(\"a\",1)", c.Requests.Single(r => r.Name == "Scripted").PreRequestScript);
    }

    [Fact]   // ADR 0035 point 10: scripts are written as Postman events, one "exec" entry per line
    public void Scripts_are_exported_as_events_on_the_collection_folder_and_request()
    {
        var c = new Collection { Name = "c", PreRequestScript = "a\nb", PostResponseScript = "t" };
        var f = c.AddFolder("F");
        f.PostResponseScript = "f";
        c.Requests.Add(new RequestDef { Name = "r", Url = "http://x", FolderId = f.Id, PreRequestScript = "r" });
        c.Requests.Add(new RequestDef { Name = "plain", Url = "http://y" });

        var root = Export(c);

        static string[] Events(JsonElement e) => e.GetProperty("event").EnumerateArray()
            .Select(ev => ev.GetProperty("listen").GetString() + ":" + string.Join("|", ev.GetProperty("script").GetProperty("exec").EnumerateArray().Select(l => l.GetString()))).ToArray();
        Assert.Equal(["prerequest:a|b", "test:t"], Events(root));
        var folder = root.GetProperty("item")[0];
        Assert.Equal(["test:f"], Events(folder));
        Assert.Equal(["prerequest:r"], Events(folder.GetProperty("item")[0]));
        Assert.False(root.GetProperty("item")[1].TryGetProperty("event", out _));
    }

    [Fact]
    public void Special_characters_survive_json_escaping()
    {
        var c = new Collection { Name = "q\"uote \\ and é", Requests = { new RequestDef { Name = "n", Url = "http://x", Body = "line1\nline2 \"x\"" } } };

        var back = PostmanImporter.Import(PostmanExporter.Export(c)).Collection;

        Assert.Equal(c.Name, back.Name);
        Assert.Equal(c.Requests[0].Body, back.Requests[0].Body);
    }

    [Fact]
    public void Export_writes_descriptions_when_present()
    {
        var req = new RequestDef { Name = "R", Url = "http://x.test/:id" };
        req.Params.Add(new() { Key = "q", Value = "1", Description = "Query desc" });
        req.Headers.Add(new() { Key = "H", Value = "2", Description = "Header desc" });
        req.PathVariables.Add(new() { Key = "id", Value = "3", Description = "Path desc" });
        var col = new Collection
        {
            Name = "C",
            Variables = { new() { Key = "v", Value = "val", Initial = "val", Description = "Var desc" } },
            Requests = { req }
        };

        var root = Export(col);
        var item = root.GetProperty("item")[0].GetProperty("request");
        Assert.Equal("Query desc", item.GetProperty("url").GetProperty("query")[0].GetProperty("description").GetString());
        Assert.Equal("Path desc", item.GetProperty("url").GetProperty("variable")[0].GetProperty("description").GetString());
        Assert.Equal("Header desc", item.GetProperty("header")[0].GetProperty("description").GetString());
        Assert.Equal("Var desc", root.GetProperty("variable")[0].GetProperty("description").GetString());
    }

    [Fact]
    public void Export_writes_and_round_trips_documentation_on_collection_folder_and_request()
    {
        var col = new Collection { Name = "Docs", Documentation = "# Docs\nCollection overview." };
        var folder = col.AddFolder("Users");
        folder.Documentation = "Folder **overview**.";
        var documented = new RequestDef { Name = "Get", FolderId = folder.Id, Method = "GET", Url = "http://x.test/users/1", Documentation = "Fetches one user." };
        var plain = new RequestDef { Name = "Ping", Method = "GET", Url = "http://x.test/ping" };
        col.Requests.Add(documented);
        col.Requests.Add(plain);

        var json = PostmanExporter.Export(col);
        var root = JsonDocument.Parse(json).RootElement;

        Assert.Equal("# Docs\nCollection overview.", root.GetProperty("info").GetProperty("description").GetString());
        var folderItem = root.GetProperty("item")[0];
        Assert.Equal("Folder **overview**.", folderItem.GetProperty("description").GetString());
        Assert.Equal("Fetches one user.", folderItem.GetProperty("item")[0].GetProperty("request").GetProperty("description").GetString());
        Assert.False(root.GetProperty("item")[1].GetProperty("request").TryGetProperty("description", out _));

        var back = PostmanImporter.Import(json).Collection;
        Assert.Equal(col.Documentation, back.Documentation);
        Assert.Equal(folder.Documentation, Assert.Single(back.Folders).Documentation);
        Assert.Equal(documented.Documentation, Assert.Single(back.Requests, r => r.Name == "Get").Documentation);
        Assert.Null(Assert.Single(back.Requests, r => r.Name == "Ping").Documentation);
    }
}
