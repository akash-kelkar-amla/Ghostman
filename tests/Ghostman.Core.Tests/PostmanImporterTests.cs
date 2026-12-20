using Ghostman.Core.Models;
using Ghostman.Core.Postman;

namespace Ghostman.Tests;

public class PostmanImporterTests
{
    const string Sample = """
    {
      "info": { "name": "Shop API", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
      "auth": { "type": "bearer", "bearer": [ { "key": "token", "value": "{{token}}", "type": "string" } ] },
      "variable": [ { "key": "baseUrl", "value": "http://x.test" } ],
      "item": [
        {
          "name": "List products",
          "request": {
            "method": "get",
            "header": [ { "key": "Accept", "value": "application/json" }, { "key": "X-Off", "value": "1", "disabled": true } ],
            "url": {
              "raw": "{{baseUrl}}/products?page=2&sort=name",
              "host": [ "{{baseUrl}}" ], "path": [ "products" ],
              "query": [ { "key": "page", "value": "2" }, { "key": "sort", "value": "name", "disabled": true } ]
            }
          },
          "response": [
            {
              "name": "ok", "status": "OK", "code": 200,
              "header": [ { "key": "Content-Type", "value": "application/json" } ],
              "body": "{\"items\":[]}"
            }
          ]
        },
        {
          "name": "Admin",
          "item": [
            {
              "name": "Create user",
              "request": {
                "method": "POST",
                "auth": { "type": "basic", "basic": [ { "key": "username", "value": "u" }, { "key": "password", "value": "p" } ] },
                "body": { "mode": "raw", "raw": "{ \"name\": \"ann\" }" },
                "url": "http://x.test/users"
              }
            },
            {
              "name": "Nested",
              "item": [
                { "name": "Ping", "request": { "method": "GET", "url": { "raw": "http://x.test/ping" } } }
              ]
            }
          ]
        }
      ]
    }
    """;

    static PostmanImportResult Import(string json = Sample) => PostmanImporter.Import(json);

    [Fact]
    public void Reads_name_and_turns_nested_items_into_folders()
    {
        var c = Import().Collection;
        var admin = Assert.Single(c.Folders, f => f.Name == "Admin");
        var nested = Assert.Single(c.Folders, f => f.Name == "Nested");

        Assert.Equal("Shop API", c.Name);
        Assert.Equal(["List products", "Create user", "Ping"], c.Requests.Select(r => r.Name));
        Assert.Null(admin.ParentId);
        Assert.Equal(admin.Id, nested.ParentId);
        Assert.Equal([null, admin.Id, nested.Id], c.Requests.Select(r => r.FolderId));
    }

    [Fact]
    public void Maps_method_url_params_and_headers_with_disabled_flags()
    {
        var r = Import().Collection.Requests[0];

        Assert.Equal("GET", r.Method);
        Assert.Equal("{{baseUrl}}/products", r.Url);
        Assert.Equal([("page", "2", true), ("sort", "name", false)], r.Params.Select(p => (p.Key, p.Value, p.Enabled)));
        Assert.Equal([("Accept", true), ("X-Off", false)], r.Headers.Select(h => (h.Key, h.Enabled)));
    }

    [Fact]
    public void Collection_level_auth_is_inherited_by_requests_without_their_own()
    {
        var c = Import().Collection;

        // The auth stays on the collection (ADR 0036); a request without its own is set to Inherit and resolves to it.
        Assert.Equal((AuthType.Bearer, "{{token}}"), (c.Auth!.Type, c.Auth.Token));
        Assert.Equal(AuthType.Inherit, c.Requests[0].Auth.Type);
        Assert.Equal(AuthType.Bearer, RequestParents.EffectiveAuth(c, c.Requests[0]).Type);
        Assert.Equal(AuthType.Bearer, RequestParents.EffectiveAuth(c, c.Requests[2]).Type);   // two folders deep
    }

    [Fact]
    public void Import_FolderAuthAndNoAuth_StayWhereTheyWere()
    {
        const string json = """
        { "info": { "name": "C" }, "auth": { "type": "bearer", "bearer": [ { "key": "token", "value": "c" } ] },
          "item": [ { "name": "F", "auth": { "type": "basic", "basic": [ { "key": "username", "value": "u" } ] },
                      "item": [ { "name": "inherits", "request": { "method": "GET", "url": "http://x.test" } },
                                { "name": "none", "request": { "method": "GET", "url": "http://x.test", "auth": { "type": "noauth" } } } ] } ] }
        """;

        var c = PostmanImporter.Import(json).Collection;

        Assert.Equal(AuthType.Basic, c.Folders[0].Auth!.Type);
        Assert.Equal(AuthType.Basic, RequestParents.EffectiveAuth(c, c.Requests[0]).Type);
        Assert.Equal(AuthType.None, c.Requests[1].Auth.Type);
    }

    [Fact]
    public void Request_level_auth_overrides_the_inherited_one()
    {
        var r = Import().Collection.Requests[1];

        Assert.Equal(AuthType.Basic, r.Auth.Type);
        Assert.Equal(("u", "p"), (r.Auth.User, r.Auth.Pass));
    }

    [Fact]
    public void Raw_body_and_string_url_are_read()
    {
        var r = Import().Collection.Requests[1];

        Assert.Equal("POST", r.Method);
        Assert.Equal("http://x.test/users", r.Url);
        Assert.Equal("{ \"name\": \"ann\" }", r.Body);
    }

    [Fact]
    public void Examples_become_saved_responses()
    {
        var saved = Import().Collection.Requests[0].SavedResponses.Single();

        Assert.Equal("ok", saved.Name);
        Assert.Equal((200, "OK"), (saved.Status, saved.Reason));
        Assert.Equal("Content-Type: application/json", saved.Headers);
        Assert.Equal("{\"items\":[]}", saved.Body);
        Assert.Equal(12, saved.SizeBytes);
    }

    [Fact]
    public void Collection_variable_values_given_as_numbers_or_current_values_are_kept()
    {
        var result = Import("""{ "info": { "name": "C" }, "item": [], "variable": [ { "key": "n", "value": 5 }, { "key": "c", "currentValue": "x" } ] }""");

        Assert.Equal(["5", "x"], result.Collection.Variables.Select(v => v.Value));
    }

    [Fact]
    public void Collection_variables_stay_with_the_collection()
    {
        var result = Import();

        Assert.Equal("Shop API", result.Collection.Name);
        Assert.Equal([("baseUrl", "http://x.test", true, false)], result.Collection.Variables.Select(v => (v.Key, v.Value, v.Enabled, v.Secret)));
        Assert.DoesNotContain(result.Warnings, w => w.Contains("variables"));
    }

    [Fact]
    public void Unsupported_bodies_auth_and_scripts_are_reported()
    {
        var json = """
        { "info": { "name": "x" }, "item": [
          { "name": "form", "event": [ { "listen": "test", "disabled": true, "script": { "exec": [ "x" ] } } ],
            "request": { "method": "POST", "url": "http://a", "body": { "mode": "unknown" }, "auth": { "type": "edgegrid" } } },
          { "name": "form2", "request": { "method": "POST", "url": "http://b", "body": { "mode": "unknown" } } }
        ] }
        """;

        var result = Import(json);

        Assert.Equal(2, result.RequestCount);
        Assert.All(result.Collection.Requests, r => Assert.Equal("", r.Body));
        Assert.Contains(result.Warnings, w => w.StartsWith("2 request(s)"));
        Assert.Contains(result.Warnings, w => w.Contains("edgegrid"));
        Assert.Contains(result.Warnings, w => w.Contains("scripts in 1 item"));
    }

    [Fact]   // #120: the QA-038 file, a collection pre-request script and nothing else
    public void Collection_level_script_is_imported_not_silently_dropped()
    {
        var json = """
        {"info":{"name":"root script"},"event":[{"listen":"prerequest","script":{"type":"text/javascript","exec":["pm.request.headers.add({key:'X-Sig',value:'abc'})"]}}],"item":[{"name":"r","request":{"method":"GET","url":"http://127.0.0.1:8765/echo"}}]}
        """;

        var result = Import(json);

        Assert.Equal("pm.request.headers.add({key:'X-Sig',value:'abc'})", result.Collection.PreRequestScript);
        Assert.Null(result.Collection.PostResponseScript);
        Assert.Empty(result.Warnings);
    }

    [Fact]   // #120, ADR 0035 point 10 / ADR 0036: scripts go where Postman has them
    public void Collection_folder_and_request_scripts_are_imported_where_they_are()
    {
        var json = """
        { "info": { "name": "x" },
          "event": [ { "listen": "prerequest", "script": { "exec": [ "a1", "a2" ] } }, { "listen": "test", "script": { "exec": "t" } } ],
          "item": [
            { "name": "F", "event": [ { "listen": "test", "script": { "exec": [ "f" ] } }, { "listen": "prerequest", "script": { "exec": [ "" ] } } ],
              "item": [ { "name": "r", "event": [ { "listen": "prerequest", "script": { "exec": [ "r" ] } } ], "request": { "url": "http://a" } } ] },
            { "name": "off", "event": [ { "listen": "prerequest", "disabled": true, "script": { "exec": [ "x" ] } } ], "request": { "url": "http://b" } }
          ] }
        """;

        var result = Import(json);
        var c = result.Collection;

        Assert.Equal(("a1\na2", "t"), (c.PreRequestScript, c.PostResponseScript));
        Assert.Equal((null, "f"), (c.Folders[0].PreRequestScript, c.Folders[0].PostResponseScript));   // an empty script is not one
        Assert.Equal(("r", null), (c.Requests[0].PreRequestScript, c.Requests[0].PostResponseScript));
        Assert.Null(c.Requests[1].PreRequestScript);
        Assert.Equal(["disabled or unsupported scripts in 1 item(s) not imported"], result.Warnings);   // only the disabled one
    }

    [Fact]
    public void Url_without_raw_is_assembled_from_parts_and_query_string_url_is_split()
    {
        var json = """
        { "info": { "name": "x" }, "item": [
          { "name": "parts", "request": { "method": "GET", "url": { "protocol": "https", "host": [ "api", "example", "com" ], "port": "8443", "path": [ "v1", "things" ] } } },
          { "name": "qs", "request": "http://a.test/p?x=1&y=2" }
        ] }
        """;

        var c = Import(json).Collection;

        Assert.Equal("https://api.example.com:8443/v1/things", c.Requests[0].Url);
        Assert.Equal("http://a.test/p", c.Requests[1].Url);
        Assert.Equal(["x", "y"], c.Requests[1].Params.Select(p => p.Key));
    }

    [Fact]
    public void ApiKey_auth_reads_name_value_and_location()
    {
        var json = """
        { "info": { "name": "x" }, "item": [ { "name": "k", "request": { "method": "GET", "url": "http://a",
          "auth": { "type": "apikey", "apikey": [ { "key": "key", "value": "api_key" }, { "key": "value", "value": "s" }, { "key": "in", "value": "query" } ] } } } ] }
        """;

        var a = Import(json).Collection.Requests[0].Auth;

        Assert.Equal((AuthType.ApiKey, "api_key", "s", true), (a.Type, a.KeyName, a.KeyValue, a.InQuery));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("{ \"info\": { \"name\": \"x\" } }")]
    [InlineData("{ \"item\": \"nope\" }")]
    public void Rejects_files_that_are_not_collections(string json) =>
        Assert.Throws<PostmanFormatException>(() => PostmanImporter.Import(json));

    [Fact]
    public void Missing_name_gets_a_default_and_empty_collection_is_fine()
    {
        var result = Import("{ \"item\": [] }");

        Assert.Equal("Imported collection", result.Collection.Name);
        Assert.Equal(0, result.RequestCount);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Import_reads_descriptions_on_variables_params_headers_path_variables()
    {
        var json = """
        {
          "info": { "name": "API" },
          "variable": [ { "key": "baseUrl", "value": "http://x", "description": "Base URL" } ],
          "item": [ {
            "name": "Get",
            "request": {
              "method": "GET",
              "header": [ { "key": "H", "value": "1", "description": "Header D" } ],
              "url": {
                "raw": "http://x/:id?page=1",
                "query": [ { "key": "page", "value": "1", "description": "Query D" } ],
                "variable": [ { "key": "id", "value": "42", "description": { "content": "Path D", "type": "text/plain" } } ]
              }
            }
          } ]
        }
        """;

        var col = Import(json).Collection;
        Assert.Equal("Base URL", col.Variables[0].Description);
        var req = col.Requests[0];
        Assert.Equal("Header D", req.Headers[0].Description);
        Assert.Equal("Query D", req.Params[0].Description);
        Assert.Equal("Path D", req.PathVariables[0].Description);
    }

    [Fact]
    public void Import_reads_documentation_on_collection_folders_and_requests()
    {
        var json = """
        {
          "info": { "name": "Docs API", "description": "# Docs API\nOverview text." },
          "item": [
            {
              "name": "Users",
              "description": { "content": "User **endpoints**.", "type": "text/markdown" },
              "item": [
                {
                  "name": "Get User",
                  "request": {
                    "method": "GET",
                    "description": "Returns a single user.",
                    "url": "http://x.test/users/1"
                  }
                },
                {
                  "name": "Fallback",
                  "description": "Item-level fallback.",
                  "request": {
                    "method": "GET",
                    "url": "http://x.test/fallback"
                  }
                }
              ]
            },
            {
              "name": "Undocumented",
              "request": { "method": "GET", "url": "http://x.test/plain" }
            }
          ]
        }
        """;

        var col = Import(json).Collection;

        Assert.Equal("# Docs API\nOverview text.", col.Documentation);
        Assert.Equal("User **endpoints**.", Assert.Single(col.Folders).Documentation);
        Assert.Equal("Returns a single user.", Assert.Single(col.Requests, r => r.Name == "Get User").Documentation);
        Assert.Equal("Item-level fallback.", Assert.Single(col.Requests, r => r.Name == "Fallback").Documentation);
        Assert.Null(Assert.Single(col.Requests, r => r.Name == "Undocumented").Documentation);
    }
}
