using System.Text.Json;
using Ghostman.Core.GraphQL;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;

namespace Ghostman.Core.Tests;

/// <summary>Sending GraphQL over HTTP, WebSocket and SSE to a real server (ADR 0094).</summary>
public sealed class GraphQLSendTests(GraphQLTestServer server) : IClassFixture<GraphQLTestServer>, IDisposable
{
    readonly RequestExecutor executor = new();
    // Only a safety net: the first test here starts while the whole suite warms up, and took over 20 s to connect on a CI Mac.
    readonly RequestSettings settings = new() { TimeoutSeconds = 120 };

    public void Dispose() => executor.Dispose();

    RequestDef Request(string path, string query = "{ a }", string method = "POST") =>
        new() { Method = method, Url = server.Url + path, BodyType = BodyType.GraphQL, GraphQLQuery = query };

    RequestDef Subscription(string path, GraphQLTransport transport = GraphQLTransport.Auto) { var r = Request(path, "subscription S { n }"); r.GraphQLTransport = transport; return r; }

    static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    async Task<JsonElement> Echo(RequestDef r)
    {
        var res = await executor.ExecuteAsync(r, null, settings);
        Assert.Null(res.Error);
        return Parse(res.Body);
    }

    [Fact]
    public async Task Post_sends_the_operation_name_only_while_the_query_has_it()
    {
        var r = Request("/echo", "query A { a } query B { b }");
        r.GraphQLOperation = "B";
        var sent = await Echo(r);
        Assert.Equal("""{"query":"query A { a } query B { b }","operationName":"B"}""", sent.GetProperty("body").GetString());
        Assert.StartsWith("application/graphql-response+json", sent.GetProperty("accept").GetString());

        r.GraphQLOperation = "Gone";
        Assert.DoesNotContain("operationName", (await Echo(r)).GetProperty("body").GetString());
    }

    [Fact]
    public async Task Get_puts_the_query_in_the_url_unchanged()
    {
        var r = Request("/echo?x=1", "query A($q: String) { a(q: $q, s: \"1+1 & %41 #é\") }", "GET");
        r.GraphQLOperation = "A";
        r.GraphQLVariables = """{ "q": "a+b" }""";
        var sent = await Echo(r);
        var query = sent.GetProperty("query");
        Assert.Equal(r.GraphQLQuery, query.GetProperty("query").GetString());
        Assert.Equal("""{"q":"a+b"}""", query.GetProperty("variables").GetString());
        Assert.Equal(("A", "1", "", "true"), (query.GetProperty("operationName").GetString(), query.GetProperty("x").GetString(), sent.GetProperty("body").GetString(), sent.GetProperty("preflight").GetString()));
    }

    [Fact]
    public async Task Files_go_as_a_multipart_request_with_null_where_each_file_belongs()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "file text");
            var r = Request("/echo", "mutation($input: I, $files: [Upload!]) { up(input: $input, files: $files) }");
            r.GraphQLVariables = """{"input":{"name":"n"}}""";
            r.GraphQLFiles.Add(new() { Key = "input.avatar", Value = file, IsFile = true });
            r.GraphQLFiles.Add(new() { Key = "$files.1", Value = file, IsFile = true });

            var refused = await executor.ExecuteAsync(r, null, settings);
            Assert.Contains("was not chosen on this computer", refused.Error);   // ADR 0084

            ChosenFiles.Allow(settings, [file]);
            var sent = await Echo(r);
            var body = sent.GetProperty("body").GetString()!;
            Assert.StartsWith("multipart/form-data; boundary=", sent.GetProperty("type").GetString());
            Assert.Contains("\"variables\":{\"input\":{\"name\":\"n\",\"avatar\":null},\"files\":[null,null]}", body);
            Assert.Contains("""{"0":["variables.input.avatar"],"1":["variables.files.1"]}""", body);
            Assert.Equal(3, body.Split("file text").Length);
            Assert.True(body.IndexOf("name=operations") < body.IndexOf("name=map") && body.IndexOf("name=map") < body.IndexOf("name=0"));

            r.Method = "GET";
            Assert.Contains("Change the method to POST", (await executor.ExecuteAsync(r, null, settings)).Error);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task A_persisted_query_goes_as_its_hash_and_in_full_only_when_the_server_asks()
    {
        var r = Request("/persisted", $"{{ a_{Guid.NewGuid():N} }}");
        r.GraphQLPersisted = true;
        Assert.Equal("""{"data":{"full":true}}""", (await executor.ExecuteAsync(r, null, settings)).Body);
        Assert.Equal("""{"data":{"full":false}}""", (await executor.ExecuteAsync(r, null, settings)).Body);

        r.Url = server.Url + "/unsupported";
        Assert.Equal("""{"data":{"plain":true}}""", (await executor.ExecuteAsync(r, null, settings)).Body);
    }

    [Theory]
    [InlineData("/defer")]
    [InlineData("/defer-id")]
    public async Task Deferred_parts_are_reported_and_merged(string path)
    {
        var events = new List<StreamEvent>();
        var res = await executor.ExecuteAsync(Request(path, "{ user { id ... @defer { name } } }"), null, settings, progress: events.Add);
        Assert.Equal("""{"data":{"user":{"id":"1","posts":[{"t":"a"},{"t":"b"},{"t":"c"}],"name":"Ann"}},"errors":[{"message":"late"}]}""", res.Body);
        Assert.Equal(3, events.Count);
        Assert.False(res.Streamed);
    }

    [Theory]
    [InlineData("/defer-stuck", true)]
    [InlineData("/defer-drop", false)]
    public async Task A_deferred_query_that_ends_early_keeps_its_parts_while_someone_watches(string path, bool stopIt)
    {
        using var stop = new CancellationTokenSource();
        var events = new List<StreamEvent>();
        var r = Request(path, "{ user { id ... @defer { name } } }");
        r.PostResponseScript = "gm.test('one', () => gm.expect(gm.response.json().data.user.id).to.equal('1'));";
        var result = await ScriptedRequest.SendAsync(executor, r, new(null, null, null), settings, stop.Token, progress: e =>
        {
            events.Add(e);
            if (stopIt) stop.Cancel();
        });
        Assert.Equal(200, result.Response.Status);
        Assert.Equal("""{"data":{"user":{"id":"1"}}}""", result.Response.Body);
        Assert.Equal([StreamEventKind.Message, StreamEventKind.Closed], events.Select(e => e.Kind));
        Assert.True(Assert.Single(result.PostResponse!.Tests).Passed);

        if (!stopIt) Assert.NotNull((await executor.ExecuteAsync(r, null, settings)).Error);   // a run must not take half an answer for a whole one
    }

    [Theory]
    [InlineData("/ws/current", GraphQLTransport.Auto, "graphql-transport-ws")]
    [InlineData("/ws/current", GraphQLTransport.WebSocket, "graphql-transport-ws")]
    [InlineData("/ws/legacy", GraphQLTransport.Auto, "graphql-ws")]
    [InlineData("/ws/legacy", GraphQLTransport.LegacyWebSocket, "graphql-ws")]
    [InlineData("/sse", GraphQLTransport.Auto, "server-sent events")]   // no upgrade there, so events are tried
    [InlineData("/sse", GraphQLTransport.ServerSentEvents, "server-sent events")]
    public async Task A_subscription_collects_its_messages(string path, GraphQLTransport transport, string how)
    {
        var events = new List<StreamEvent>();
        var res = await executor.ExecuteAsync(Subscription(path, transport), null, settings, progress: events.Add);
        Assert.Null(res.Error);
        Assert.Equal("[\n{\"data\":{\"n\":1}},\n{\"data\":{\"n\":2}}\n]", res.Body);
        Assert.True(res.Streamed);
        Assert.Equal([StreamEventKind.Connected, StreamEventKind.Message, StreamEventKind.Message, StreamEventKind.Closed], events.Select(e => e.Kind));
        Assert.Equal(("Connected with " + how, "Completed by the server"), (events[0].Text, events[^1].Text));
    }

    [Fact]
    public async Task The_handshake_carries_auth_cookies_and_connection_params()
    {
        var env = new EnvironmentSet();
        env.Vars.Add(new() { Key = "token", Value = "s3cret" });
        executor.Cookies.Add(new Uri(server.Url), new System.Net.Cookie("sid", "7"));
        var r = Subscription("/ws/params");
        r.GraphQLSubscriptionUrl = server.Url.Replace("http://", "ws://") + "/ws/params";
        r.Url = "http://not-used.invalid";
        r.Auth = new() { Type = AuthType.Bearer, Token = "{{token}}" };
        r.GraphQLConnectionParams = """{"authToken":"{{token}}"}""";
        var res = await executor.ExecuteAsync(r, env, settings, progress: _ => { });
        Assert.Null(res.Error);
        var got = server.Received.Where(m => m.StartsWith("params: ")).ToList();
        Assert.Equal("params: auth=Bearer s3cret cookie=sid=7 agent=1", got[0]);
        Assert.Equal("""params: {"type":"connection_init","payload":{"authToken":"s3cret"}}""", got[1]);
        Assert.Contains("""{"id":"1","type":"subscribe","payload":{"query":"subscription S { n }"}}""", got[3]);
    }

    [Theory]
    [InlineData("/ws/forever")]
    [InlineData("/sse")]
    public async Task Stop_keeps_what_arrived_and_the_scripts_still_run(string path)
    {
        using var stop = new CancellationTokenSource();
        var r = Subscription(path);
        r.GraphQLQuery = "subscription Forever { n }";
        r.PostResponseScript = "gm.test('two', () => gm.expect(gm.response.json().length).to.equal(2));";
        var seen = 0;
        var result = await ScriptedRequest.SendAsync(executor, r, new(null, null, null), settings, stop.Token,
            progress: e => { if (e.Kind == StreamEventKind.Message && ++seen == 2) stop.Cancel(); });
        Assert.Null(result.Response.Error);
        Assert.Equal(2, Parse(result.Response.Body).GetArrayLength());
        Assert.Null(result.PostResponse!.Error);
        Assert.True(Assert.Single(result.PostResponse.Tests).Passed);
        if (path == "/ws/forever")   // the server is told, not just cut off
            Assert.True(SpinWait.SpinUntil(() => server.Received.Contains("forever: {\"id\":\"1\",\"type\":\"complete\"}") && server.Received.Contains("forever: close 1000"), 5000));
    }

    [Fact]
    public async Task With_nobody_to_stop_it_the_timeout_ends_a_subscription()
    {
        var r = Subscription("/ws/forever");
        r.TimeoutSeconds = 3;   // connecting has to fit in it too
        var res = await executor.ExecuteAsync(r, null, settings);
        Assert.Null(res.Error);
        Assert.Equal(2, Parse(res.Body).GetArrayLength());
    }

    [Theory]
    [InlineData("/ws/refuse", "did not accept a WebSocket connection (HTTP 403)")]
    [InlineData("/ws/forbidden", "4403 Forbidden")]
    [InlineData("/ws/bad", "4400 Bad request")]
    public async Task A_subscription_that_never_starts_says_why(string path, string error) =>
        Assert.Contains(error, (await executor.ExecuteAsync(Subscription(path), null, settings, progress: _ => { })).Error);

    [Fact]
    public async Task Connecting_has_a_time_limit_and_can_be_cancelled()
    {
        var r = Subscription("/ws/silent");
        r.TimeoutSeconds = 1;
        Assert.Contains("No response within 1 s", (await executor.ExecuteAsync(r, null, settings, progress: _ => { })).Error);
        using var stop = new CancellationTokenSource(200);
        r.TimeoutSeconds = null;
        Assert.Equal("Request cancelled.", (await executor.ExecuteAsync(r, null, settings, stop.Token, _ => { })).Error);
    }

    [Theory]
    [InlineData("/ws/error", 1, "Ended by an error")]
    [InlineData("/ws/garbage", 2, "Connection lost")]
    [InlineData("/ws/drop", 2, "Connection lost")]
    public async Task A_stream_that_breaks_keeps_what_arrived(string path, int messages, string how)
    {
        var events = new List<StreamEvent>();
        var res = await executor.ExecuteAsync(Subscription(path), null, settings, progress: events.Add);
        Assert.Null(res.Error);
        Assert.Equal(messages, Parse(res.Body).GetArrayLength());
        Assert.StartsWith(how, events[^1].Text);
    }

    [Fact]
    public async Task What_cannot_work_is_refused_with_a_reason()
    {
        var digest = Subscription("/ws/current");
        digest.Auth = new() { Type = AuthType.Digest };
        Assert.Contains("Digest", (await executor.ExecuteAsync(digest, null, settings)).Error);
        var bad = Subscription("/ws/current");
        bad.GraphQLConnectionParams = "{ nope";
        Assert.Contains("connection params must be valid JSON", (await executor.ExecuteAsync(bad, null, settings)).Error);
        Assert.Contains("Only http:// and https://", (await executor.ExecuteAsync(new RequestDef { Url = "ws://x.test" }, null, settings)).Error);
    }

    [Fact]
    public async Task The_schema_loads_by_introspection_from_an_old_server_with_the_requests_auth()
    {
        var r = Request("/old-introspection", "subscription { x }", "GET");
        await Assert.ThrowsAsync<FormatException>(() => GraphQLSchemaLoader.LoadAsync(executor, r, null, settings));
        r.Auth = new() { Type = AuthType.Bearer, Token = "key" };
        Assert.NotNull((await GraphQLSchemaLoader.LoadAsync(executor, r, null, settings)).Root("query")!.Field("old"));
    }

    [Fact]
    public async Task The_schema_loads_from_a_url_without_auth_or_from_a_chosen_file()
    {
        var r = Request("/no-introspection");
        r.Auth = new() { Type = AuthType.Bearer, Token = "key" };
        Assert.Contains("introspection is off", (await Assert.ThrowsAsync<FormatException>(() => GraphQLSchemaLoader.LoadAsync(executor, r, null, settings))).Message);

        r.GraphQLSchemaSource = server.Url + "/schema.graphql";
        Assert.NotNull((await GraphQLSchemaLoader.LoadAsync(executor, r, null, settings)).Root("query")!.Field("fromUrl"));

        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "type Query { fromFile: Int }");
            r.GraphQLSchemaSource = file;
            Assert.Contains("was not chosen", (await Assert.ThrowsAsync<FormatException>(() => GraphQLSchemaLoader.LoadAsync(executor, r, null, settings))).Message);
            ChosenFiles.Allow(settings, [file]);
            Assert.NotNull((await GraphQLSchemaLoader.LoadAsync(executor, r, null, settings)).Root("query")!.Field("fromFile"));
        }
        finally { File.Delete(file); }
    }
}
