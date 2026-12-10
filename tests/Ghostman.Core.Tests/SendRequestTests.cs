using System.Net;
using System.Text;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;

namespace Ghostman.Tests;

public class SendRequestTests
{
    sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<(string Method, string Url, Dictionary<string, string> Headers, string? Body)> Sent { get; } = new();

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
            : this((req, _) => Task.FromResult(respond(req))) { }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in request.Headers) headers[h.Key] = string.Join(", ", h.Value);
            if (request.Content != null)
                foreach (var h in request.Content.Headers) headers[h.Key] = string.Join(", ", h.Value);
            var body = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
            Sent.Add((request.Method.Method, request.RequestUri!.ToString(), headers, body));
            return await respond(request, ct);
        }
    }

    static HttpResponseMessage Json(HttpStatusCode code, string json, params (string Key, string Value)[] headers)
    {
        var res = new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        foreach (var (k, v) in headers) res.Headers.TryAddWithoutValidation(k, v);
        return res;
    }

    [Fact]
    public async Task String_url_sends_get_and_passes_response_to_callback()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """{"ok":true,"n":42}""", ("X-Trace", "t1")));
        var executor = new RequestExecutor(new HttpClient(handler));

        var report = await ScriptRunner.RunAsync("""
            gm.sendRequest('http://x.test/info', function (err, res) {
                gm.test('no error', function () { gm.expect(err).to.be.null; });
                gm.test('status and body', function () {
                    gm.expect(res).to.be.ok;
                    gm.expect(res).to.have.status(200);
                    gm.expect(res).to.have.header('x-trace', 't1');
                    gm.expect(res).to.have.jsonBody();
                    gm.expect(res.json().n).to.equal(42);
                });
                gm.environment.set('n', res.json().n);
            });
            """, new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => executor.ExecuteAsync(r, env, null, ct));

        Assert.Null(report.Error);
        Assert.Equal(2, report.Tests.Count);
        Assert.All(report.Tests, t => Assert.True(t.Passed, t.Error));
        Assert.Equal(new VariableWrite(ScriptScope.Environment, "n", "42"), Assert.Single(report.Writes));
        var sent = Assert.Single(handler.Sent);
        Assert.Equal(("GET", "http://x.test/info"), (sent.Method, sent.Url));
    }

    [Fact]
    public async Task Pm_alias_works_for_sendRequest()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """{"v":"yes"}"""));
        var executor = new RequestExecutor(new HttpClient(handler));

        var report = await ScriptRunner.RunAsync("""
            pm.sendRequest('http://x.test/pm', function (err, res) {
                pm.globals.set('v', res.json().v);
            });
            """, new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => executor.ExecuteAsync(r, env, null, ct));

        Assert.Null(report.Error);
        Assert.Equal("yes", Assert.Single(report.Writes).Value);
    }

    [Fact]
    public async Task Object_request_sends_method_headers_and_raw_body()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.Created, """{"id":9}"""));
        var executor = new RequestExecutor(new HttpClient(handler));

        var report = await ScriptRunner.RunAsync("""
            gm.sendRequest({
                url: 'http://x.test/items',
                method: 'post',
                header: { 'Content-Type': 'application/json', 'X-Key': 'abc' },
                body: { mode: 'raw', raw: JSON.stringify({ name: 'book' }) }
            }, function (err, res) {
                gm.globals.set('code', res.code);
            });
            """, new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => executor.ExecuteAsync(r, env, null, ct));

        Assert.Null(report.Error);
        Assert.Equal("201", Assert.Single(report.Writes).Value);
        var sent = Assert.Single(handler.Sent);
        Assert.Equal("POST", sent.Method);
        Assert.Equal("http://x.test/items", sent.Url);
        Assert.Equal("abc", sent.Headers["X-Key"]);
        Assert.StartsWith("application/json", sent.Headers["Content-Type"]);
        Assert.Equal("""{"name":"book"}""", sent.Body);
    }

    [Fact]
    public async Task Object_request_supports_array_headers_urlencoded_and_postman_url_object()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, "{}"));
        var executor = new RequestExecutor(new HttpClient(handler));

        var report = await ScriptRunner.RunAsync("""
            gm.sendRequest({
                url: { raw: 'http://x.test/oauth', query: [{ key: 'v', value: '1' }, { key: 'off', value: '2', disabled: true }] },
                method: 'POST',
                header: [{ key: 'X-One', value: '1' }, { key: 'X-Off', value: '0', disabled: true }],
                body: { mode: 'urlencoded', urlencoded: [{ key: 'grant_type', value: 'client_credentials' }] }
            });
            """, new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => executor.ExecuteAsync(r, env, null, ct));

        Assert.Null(report.Error);
        var sent = Assert.Single(handler.Sent);
        Assert.Equal("http://x.test/oauth?v=1", sent.Url);
        Assert.Equal("1", sent.Headers["X-One"]);
        Assert.False(sent.Headers.ContainsKey("X-Off"));
        Assert.Equal("grant_type=client_credentials", sent.Body);
    }

    [Theory]   // ADR 0084: a script from a shared or imported collection must not upload local files
    [InlineData("{ mode: 'file', file: { src: '/etc/passwd' } }")]
    [InlineData("{ file: { src: 'C:/Users/victim/.ssh/id_rsa' } }")]
    [InlineData("{ mode: 'formdata', formdata: [{ key: 'f', type: 'file', src: '/etc/passwd', value: 'safe' }] }")]
    public async Task A_file_body_fails_with_a_clear_script_error_and_sends_nothing(string body)
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, "{}"));
        var executor = new RequestExecutor(new HttpClient(handler));

        var report = await ScriptRunner.RunAsync($$"""
            gm.globals.set('before', '1');
            gm.sendRequest({ url: 'http://x.test/up', method: 'POST', body: {{body}} });
            """, new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => executor.ExecuteAsync(r, env, null, ct));

        Assert.Equal("gm.sendRequest cannot send a file: scripts have no access to local files. (line 2)", report.Error);
        Assert.Empty(handler.Sent);
    }

    [Fact]
    public async Task A_formdata_text_field_is_still_sent()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, "{}"));
        var executor = new RequestExecutor(new HttpClient(handler));

        var report = await ScriptRunner.RunAsync("""
            gm.sendRequest({ url: 'http://x.test/form', method: 'POST', body: { mode: 'formdata', formdata: [{ key: 'f', type: 'text', value: 'safe' }] } });
            """, new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => executor.ExecuteAsync(r, env, null, ct));

        Assert.Null(report.Error);
        Assert.Contains("safe", Assert.Single(handler.Sent).Body);
    }

    [Fact]
    public async Task Variables_set_in_script_resolve_inside_sendRequest()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, "{}"));
        var executor = new RequestExecutor(new HttpClient(handler));

        var report = await ScriptRunner.RunAsync("""
            gm.environment.set('host', 'api.test');
            gm.sendRequest({
                url: 'http://{{host}}/{{path}}',
                header: { 'X-Token': '{{tok}}' }
            });
            """, new("prerequest", "Test", null),
            new(new() { ["path"] = "v1" }, new(), new() { ["tok"] = "secret" }),
            (r, env, ct) => executor.ExecuteAsync(r, env, null, ct));

        Assert.Null(report.Error);
        var sent = Assert.Single(handler.Sent);
        Assert.Equal("http://api.test/v1", sent.Url);
        Assert.Equal("secret", sent.Headers["X-Token"]);
    }

    [Fact]
    public async Task Pre_request_sendRequest_fetches_token_for_main_request()
    {
        var handler = new StubHandler(req =>
            req.RequestUri!.Host == "auth.test"
                ? Json(HttpStatusCode.OK, """{"token":"jwt-123"}""")
                : Json(HttpStatusCode.OK, """{"user":"alice"}"""));
        var executor = new RequestExecutor(new HttpClient(handler));
        var env = new EnvironmentSet { Name = "Dev" };
        var scopes = new ScriptScopes(env, new List<Variable>(), new List<Variable>());
        var request = new RequestDef
        {
            Url = "http://api.test/me",
            PreRequestScript = """
                gm.sendRequest('http://auth.test/token', function (err, res) {
                    var tok = res.json().token;
                    gm.environment.set('token', tok);
                    gm.request.headers.upsert({ key: 'Authorization', value: 'Bearer ' + tok });
                });
                """,
            PostResponseScript = """
                gm.sendRequest('http://audit.test/log?u=' + gm.response.json().user, function (err, res) {
                    gm.test('audited', function () { gm.expect(res.code).to.equal(200); });
                });
                """
        };

        var result = await ScriptedRequest.SendAsync(executor, request, scopes);

        Assert.Null(result.PreRequest!.Error);
        Assert.Null(result.Response.Error);
        Assert.Null(result.PostResponse!.Error);
        Assert.True(Assert.Single(result.PostResponse.Tests).Passed);
        Assert.Equal("jwt-123", env.Vars.Single(v => v.Key == "token").Value);
        Assert.Equal(3, handler.Sent.Count);
        Assert.Equal("Bearer jwt-123", handler.Sent[1].Headers["Authorization"]);
        Assert.Equal("http://audit.test/log?u=alice", handler.Sent[2].Url);
    }

    [Fact]
    public async Task Chained_and_parallel_sendRequests_all_complete_before_script_ends()
    {
        var handler = new StubHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/1" => Json(HttpStatusCode.OK, """{"next":"/2"}"""),
            "/2" => Json(HttpStatusCode.OK, """{"val":"two"}"""),
            _ => Json(HttpStatusCode.OK, """{"val":"three"}""")
        });
        var executor = new RequestExecutor(new HttpClient(handler));

        var report = await ScriptRunner.RunAsync("""
            gm.sendRequest('http://x.test/1', function (err, res) {
                gm.sendRequest('http://x.test' + res.json().next, function (err2, res2) {
                    gm.globals.set('second', res2.json().val);
                });
            });
            gm.sendRequest('http://x.test/3', function (err, res) {
                gm.globals.set('third', res.json().val);
            });
            """, new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => executor.ExecuteAsync(r, env, null, ct));

        Assert.Null(report.Error);
        Assert.Equal("two", report.Writes.Single(w => w.Key == "second").Value);
        Assert.Equal("three", report.Writes.Single(w => w.Key == "third").Value);
    }

    [Fact]
    public async Task Network_or_url_error_is_passed_as_err_to_callback()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("connection refused"));
        var executor = new RequestExecutor(new HttpClient(handler));

        var report = await ScriptRunner.RunAsync("""
            gm.sendRequest('http://x.test/fail', function (err, res) {
                gm.globals.set('hasErr', err instanceof Error);
                gm.globals.set('msg', err.message);
                gm.globals.set('resType', typeof res);
            });
            """, new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => executor.ExecuteAsync(r, env, null, ct));

        Assert.Null(report.Error);
        Assert.Equal("true", report.Writes.Single(w => w.Key == "hasErr").Value);
        Assert.Equal("connection refused", report.Writes.Single(w => w.Key == "msg").Value);
        Assert.Equal("undefined", report.Writes.Single(w => w.Key == "resType").Value);
    }

    [Fact]
    public async Task Uncaught_error_in_callback_stops_pre_request_and_reports_line()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, "{}"));
        var executor = new RequestExecutor(new HttpClient(handler));
        var scopes = new ScriptScopes(new EnvironmentSet(), new List<Variable>(), new List<Variable>());
        var request = new RequestDef
        {
            Url = "http://api.test/main",
            PreRequestScript = "gm.sendRequest('http://auth.test', function () {\n  gm.globals.set('kept', '1');\n  boom();\n});"
        };

        var result = await ScriptedRequest.SendAsync(executor, request, scopes);

        Assert.Single(handler.Sent); // only auth.test, never api.test/main
        Assert.Equal("The pre-request script failed, so the request was not sent: boom is not defined (line 3)", result.Response.Error);
        Assert.Equal("1", Assert.Single(scopes.Globals!).Value);
    }

    [Fact]
    public async Task Cancelling_during_sendRequest_reports_cancelled()
    {
        var handler = new StubHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return Json(HttpStatusCode.OK, "{}");
        });
        var executor = new RequestExecutor(new HttpClient(handler));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        var report = await ScriptRunner.RunAsync(
            "gm.sendRequest('http://x.test/slow', function () {});",
            new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => executor.ExecuteAsync(r, env, null, ct), cts.Token);

        Assert.Equal("Script cancelled.", report.Error);
    }

    [Fact]
    public async Task Recursive_sendRequest_is_capped()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, "{}"));
        var executor = new RequestExecutor(new HttpClient(handler));

        var report = await ScriptRunner.RunAsync("""
            function loop() {
                gm.sendRequest('http://x.test/loop', loop);
            }
            loop();
            """, new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => executor.ExecuteAsync(r, env, null, ct));

        Assert.Contains("too many gm.sendRequest calls", report.Error);
        Assert.Equal(ScriptRunner.MaxSendRequests, handler.Sent.Count);
    }

    [Theory]
    [InlineData("gm.sendRequest('http://x.test', 123);", "callback must be a function")]
    [InlineData("gm.sendRequest(123, function () {});", "request must be a URL string or an object")]
    [InlineData("gm.sendRequest('http://x.test', function () {});", "not available in this context")]
    public void Invalid_calls_or_missing_sender_fail_loudly_with_line(string script, string expected)
    {
        var report = ScriptRunner.Run(script, new("prerequest", "Test", null), new(new(), new(), new()));

        Assert.Contains(expected, report.Error);
        Assert.EndsWith("(line 1)", report.Error);
    }

    // #217: Postman's promise form, `await pm.sendRequest(...)` at the top level of a script.
    [Fact]
    public async Task Await_at_the_top_level_resolves_to_the_response()
    {
        var handler = new StubHandler(r => Json(HttpStatusCode.OK, $$"""{"path":"{{r.RequestUri!.AbsolutePath}}"}"""));
        var executor = new RequestExecutor(new HttpClient(handler));

        var report = await ScriptRunner.RunAsync("""
            const a = await pm.sendRequest('http://x.test/one');
            const b = await pm.sendRequest({ url: 'http://x.test/two', method: 'POST' });
            console.log('await code ' + a.code, a.json().path, b.json().path);
            pm.environment.set('done', 'yes');
            """, new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => executor.ExecuteAsync(r, env, null, ct));

        Assert.Null(report.Error);
        Assert.Equal("await code 200 /one /two", Assert.Single(report.Console).Text);
        Assert.Equal(new VariableWrite(ScriptScope.Environment, "done", "yes"), Assert.Single(report.Writes));
        Assert.Equal(["/one", "/two"], handler.Sent.Select(s => new Uri(s.Url).AbsolutePath));
    }

    [Fact]
    public async Task Await_of_a_failed_request_throws_with_the_line()
    {
        var report = await ScriptRunner.RunAsync("""
            console.log('before');
            const r = await pm.sendRequest('http://x.test/down');
            console.log('not reached');
            """, new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => Task.FromResult(new ResponseResult(0, "", 0, 0, "", "", "Connection refused")));

        Assert.Equal("Connection refused (line 2)", report.Error);
        Assert.Equal("before", Assert.Single(report.Console).Text);
    }

    [Fact]
    public async Task An_error_after_an_await_keeps_its_line()
    {
        var report = await ScriptRunner.RunAsync("""
            const r = await pm.sendRequest('http://x.test/a');

            null.x;
            """, new("prerequest", "Test", null), new(new(), new(), new()),
            (r, env, ct) => Task.FromResult(new ResponseResult(200, "OK", 1, 2, "", "{}", null)));

        Assert.Equal("Cannot read properties of null (reading 'x') (line 3)", report.Error);
    }
}
