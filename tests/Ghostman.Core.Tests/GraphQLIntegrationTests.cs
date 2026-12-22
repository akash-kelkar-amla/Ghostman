using Ghostman.Core.Ai;
using Ghostman.Core.GraphQL;
using Ghostman.Core.Http;
using Ghostman.Core.Mock;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;

namespace Ghostman.Core.Tests;

/// <summary>GraphQL requests in the rest of the app (ADR 0094): Postman, cURL, generated code, the mock server, AI prompts.</summary>
public class GraphQLIntegrationTests
{
    static RequestDef Request(string query, string? operation = null, string? variables = null) => new()
    {
        Method = "POST", Url = "http://api.test/graphql", BodyType = BodyType.GraphQL, GraphQLQuery = query, GraphQLOperation = operation, GraphQLVariables = variables,
    };

    [Fact]
    public void Operation_name_survives_a_Postman_round_trip_and_what_does_not_is_known()
    {
        var r = Request("query A { a } query B { b }", "B");
        var back = PostmanImporter.Import(PostmanExporter.Export(new Collection { Name = "c", Requests = [r] })).Collection.Requests[0];
        Assert.Equal("B", back.GraphQLOperation);
        Assert.DoesNotContain("operationName", PostmanExporter.Export(new Collection { Name = "c", Requests = [Request("{ a }")] }));

        Assert.False(PostmanExporter.LosesGraphQLSettings(r));
        r.GraphQLPersisted = true;
        Assert.True(PostmanExporter.LosesGraphQLSettings(r));
        r.BodyType = BodyType.Raw;
        Assert.False(PostmanExporter.LosesGraphQLSettings(r));
    }

    [Fact]
    public void Pasted_curl_with_a_GraphQL_body_becomes_a_GraphQL_request()
    {
        var r = CurlImporter.Parse("""curl https://x.test/graphql -H 'content-type: application/json' -H 'X-A: 1' --data-raw '{"operationName":"A","variables":{"n":1},"query":"query A($n: Int) {\n  a(n: $n)\n}","extensions":{"persistedQuery":{"version":1,"sha256Hash":"x"}}}'""")!;
        Assert.True(r.IsGraphQL);
        Assert.Equal(("query A($n: Int) {\n  a(n: $n)\n}", "A", "{\n  \"n\": 1\n}", true, ""), (r.GraphQLQuery, r.GraphQLOperation, r.GraphQLVariables!.ReplaceLineEndings("\n"), r.GraphQLPersisted, r.Body));
        Assert.Equal("X-A", Assert.Single(r.Headers).Key);
    }

    [Theory]
    [InlineData("""{"query":"SELECT * FROM t"}""")]
    [InlineData("""{"query":{"match_all":{}}}""")]
    [InlineData("""{"query":"{ a }","size":5}""")]
    [InlineData("""{"query":"{ a }","extensions":{"trace":true}}""")]
    [InlineData("""[{"query":"{ a }"}]""")]
    [InlineData("""{"query":""")]
    public void Any_other_JSON_body_stays_raw(string body)
    {
        var r = CurlImporter.Parse($"curl https://x.test/s -H 'Content-Type: application/json' -d '{body}'")!;
        Assert.Equal((BodyType.Raw, body), (r.BodyType, r.Body));
    }

    [Fact]
    public void Code_covers_GET_uploads_and_events_and_says_when_there_is_no_HTTP_request()
    {
        var get = Request("{ a }");
        get.Method = "GET";
        Assert.Contains("graphql?query=%7B%20a%20%7D", CodeGenerator.Generate("cURL", get, null));

        var upload = Request("mutation($f: Upload!) { up(f: $f) }");
        upload.GraphQLFiles.Add(new FormField { Key = "f", Value = "a.txt", IsFile = true });
        Assert.Contains("--form '0=@\"a.txt\"'", CodeGenerator.Generate("cURL", upload, null));
        var ps = CodeGenerator.Generate("PowerShell", upload, null);
        Assert.Contains("[ordered]@{", ps);
        Assert.True(ps.IndexOf("'operations'") < ps.IndexOf("'map'") && ps.IndexOf("'map'") < ps.IndexOf("'0'"));

        var live = Request("subscription { a }");
        foreach (var language in CodeGenerator.Languages)
            Assert.Contains("over a WebSocket has no HTTP request", CodeGenerator.Generate(language, live, null));

        live.GraphQLTransport = GraphQLTransport.ServerSentEvents;
        live.GraphQLSubscriptionUrl = "http://events.test/s";
        var curl = CodeGenerator.Generate("cURL", live, null);
        Assert.Contains("'http://events.test/s'", curl);
        Assert.Contains("'Accept: text/event-stream'", curl);
        Assert.Contains("--no-buffer", curl);
        Assert.Contains("ResponseHeadersRead", CodeGenerator.Generate("C# HttpClient", live, null));
        Assert.Contains("getReader()", CodeGenerator.Generate("JavaScript fetch", live, null));
    }

    static RequestDef Saved(string name, RequestDef r)
    {
        r.Name = name;
        r.SavedResponses.Add(new SavedResponse { Name = "ok", Status = 200, Body = name });
        return r;
    }

    [Fact]
    public void Mock_routes_on_one_path_are_told_apart_by_operation_then_query_then_variables()
    {
        var routes = MockMatcher.BuildRoutes(new Collection
        {
            Requests =
            [
                Saved("one", Request("query A($n: Int) { a(n: $n) }", null, """{"n":1}""")), Saved("two", Request("query A($n: Int) { a(n: $n) }", null, """{"n":2}""")),
                Saved("b", Request("query B { b }")), Saved("nameless", Request("{ c }")),
            ],
        });
        string? Match(string? body, string method = "POST", string path = "/graphql") => MockMatcher.Match(routes, method, path, body: body)?.Route.Request.Name;

        Assert.Equal("one", Match("""{"query":"query A($n: Int) { a(n: $n) }","variables":{"n":1}}"""));
        Assert.Equal("two", Match("""{"query":"query A($n: Int) { a(n: $n) }","variables":{"n":2}}"""));
        Assert.Equal("b", Match("""{"query":"query B{b,}"}"""));
        Assert.Equal("b", Match("""{"operationName":"B","extensions":{}}"""));   // persisted: no text
        Assert.Equal("nameless", Match("""{"query":"{c}"}"""));
        Assert.Equal("b", Match("--x\r\nContent-Disposition: form-data; name=\"operations\"\r\n\r\n{\"query\":\"query B { b }\"}\r\n--x\r\n"));
        Assert.Equal("nameless", Match("""{"query":"query Named { c d }"}"""));   // a route without a name goes by the fields it starts with
        Assert.Null(Match("""{"query":"query Other { o }"}"""));
        Assert.Null(Match("""{"query":"{ o }"}"""));
        Assert.Equal("one", Match(null));      // as before, without a body to look at
        Assert.Equal("one", Match("{ oops"));

        var named = MockMatcher.BuildRoutes(new Collection { Requests = [Saved("b", Request("query B { b }"))] });
        Assert.Null(MockMatcher.Match(named, "POST", "/graphql", body: """{"query":"query Other { o }"}"""));   // another operation's answer would mislead
        var get = Saved("g", Request("query B { b }"));
        get.Method = "GET";
        Assert.NotNull(MockMatcher.Match(MockMatcher.BuildRoutes(new Collection { Requests = [get] }), "GET", "/graphql?query=query%20B%20%7B%20b%20%7D"));
    }

    [Fact]
    public async Task Mock_server_reads_the_operation_from_the_body()
    {
        using var server = new MockServer(new Collection { Requests = [Saved("a", Request("query A { a }")), Saved("b", Request("query B { b }"))] });
        var port = Random.Shared.Next(20000, 60000);
        server.Start(port);
        using var client = new HttpClient();
        var res = await client.PostAsync($"http://127.0.0.1:{port}/graphql", new StringContent("""{"query":"query B { b }"}"""));
        Assert.Equal("b", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Mock_server_answers_a_saved_subscription_with_200()
    {
        var saved = Request("subscription S { n }");
        saved.SavedResponses.Add(new SavedResponse { Name = "live", Status = 101, Reason = "Switching Protocols", Headers = "Upgrade: websocket\nConnection: Upgrade", Body = "[1]" });
        using var server = new MockServer(new Collection { Requests = [saved] });
        var port = Random.Shared.Next(20000, 60000);
        server.Start(port);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var res = await client.PostAsync($"http://127.0.0.1:{port}/graphql", new StringContent("""{"query":"subscription S { n }"}"""));
        Assert.Equal(200, (int)res.StatusCode);
        Assert.Equal("[1]", await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public void Postman_variables_may_be_an_object()
    {
        var json = """{"info":{"name":"c","schema":"https://schema.getpostman.com/json/collection/v2.1.0/collection.json"},"item":[{"name":"r","request":{"method":"POST","url":"http://a/graphql","body":{"mode":"graphql","graphql":{"query":"{ a }","variables":{"n":1}}}}}]}""";
        Assert.Contains("\"n\":1", PostmanImporter.Import(json).Collection!.Requests[0].GraphQLVariables);
    }

    [Fact]
    public void Used_types_name_what_the_query_touches_and_reach_the_AI_prompt()
    {
        var schema = GraphQLSchema.FromSdl("type Query { user(by: By): User other: Other } input By { id: ID } type User { name: String role: Role } enum Role { A B } type Other { x: Int }");
        var r = Request("query U { user { role } }", "U");
        r.GraphQLTypes = GraphQLQueryEdits.UsedTypes(r.GraphQLQuery!, null, schema);
        Assert.Equal("type Query {\n  user(by: By): User\n}\ntype User {\n  name: String\n  role: Role\n}\ninput By {\n  id: ID\n}\nenum Role {\n  A\n  B\n}", r.GraphQLTypes);
        Assert.Null(GraphQLQueryEdits.UsedTypes("{ nope }", null, schema));
        Assert.Null(GraphQLQueryEdits.UsedTypes("query A { user } query B { user }", null, schema));

        var prompt = AiPrompts.BuildRequestDocumentation(r, null, null).Prompt;
        Assert.Contains("GraphQL Operation to run: U", prompt);
        Assert.Contains("enum Role", prompt);
        Assert.DoesNotContain("GraphQLTypes", System.Text.Json.JsonSerializer.Serialize(r));
    }
}
