using System.Net;
using System.Text;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;

namespace Ghostman.Tests;

/// <summary>The gm API of ADR 0035 step 2: gm.request, gm.expect and its chains, CryptoJS, btoa and atob.</summary>
public class ScriptApiTests
{
    static readonly ResponseResult Ok = new(200, "OK", 42, 25, "Content-Type: application/json\nX-Trace: abc", """{"id":7,"tags":["a","b"]}""", null);

    static ScriptReport Run(string script, RequestDef? request = null, ResponseResult? response = null) =>
        ScriptRunner.Run(script, new(response == null ? "prerequest" : "test", "Login", response, request ?? new RequestDef()), new(new(), new(), new()));

    static string Log(ScriptReport r) => string.Join("\n", r.Console.Select(l => l.Text));

    /// <summary>Null when the expectation holds, else the failure message of the test it ran in.</summary>
    static string? Expect(string expectation, ResponseResult? response = null)
    {
        var report = Run($"gm.test('t', function () {{ {expectation}; }});", response: response);
        Assert.Null(report.Error);
        return Assert.Single(report.Tests).Error;
    }

    // ---- gm.request ----

    [Fact]
    public void The_request_is_readable()
    {
        var request = new RequestDef { Method = "POST", Url = "http://x.test/{{id}}", Body = "{}" };
        request.Headers.Add(new KeyValue { Key = "X-Off", Value = "no", Enabled = false });
        request.Headers.Add(new KeyValue { Key = "X-Trace", Value = "abc" });

        var report = Run("console.log(gm.request.method, gm.request.url, gm.request.url.toString(), gm.request.body.raw, gm.request.headers.get('x-trace'), String(gm.request.headers.get('X-Off')));", request);

        Assert.Null(report.Error);
        Assert.Equal("POST http://x.test/{{id}} http://x.test/{{id}} {} abc undefined", Log(report));
    }

    [Fact]
    public void A_script_changes_the_url_method_and_raw_body()
    {
        var request = new RequestDef { Url = "http://x.test", BodyType = BodyType.FormData };

        var report = Run("gm.request.url = 'http://y.test/a'; gm.request.method = 'put'; gm.request.body.raw = { a: 1 };", request);

        Assert.Null(report.Error);
        Assert.Equal(("http://y.test/a", "PUT", "{\"a\":1}", BodyType.Raw), (request.Url, request.Method, request.Body, request.BodyType));
    }

    [Fact]
    public void The_raw_body_of_a_form_request_is_undefined()
    {
        var report = Run("console.log(String(gm.request.body.raw));", new RequestDef { Body = "left over", BodyType = BodyType.UrlEncoded });

        Assert.Equal("undefined", Log(report));
    }

    [Fact]
    public void Headers_are_added_upserted_and_removed()
    {
        var request = new RequestDef();
        request.Headers.Add(new KeyValue { Key = "Accept", Value = "text/plain" });
        request.Headers.Add(new KeyValue { Key = "X-Old", Value = "1" });

        var report = Run("""
            gm.request.headers.upsert({ key: 'accept', value: 'application/json' });
            gm.request.headers.upsert({ key: 'X-New', value: 1 });
            gm.request.headers.add('X-Dup', 'a');
            gm.request.headers.add({ key: 'X-Dup', value: 'b' });
            gm.request.headers.remove('x-old');
            """, request);

        Assert.Null(report.Error);
        Assert.Equal(["Accept=application/json", "X-New=1", "X-Dup=a", "X-Dup=b"], request.Headers.Select(h => $"{h.Key}={h.Value}"));
    }


    class Recorder : HttpMessageHandler
    {
        public HttpRequestMessage? Sent;
        public string? Body;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Sent = request;
            Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
            return new(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    [Fact]
    public async Task What_the_script_changes_is_sent_and_the_callers_request_is_untouched()
    {
        var recorder = new Recorder();
        var request = new RequestDef
        {
            Method = "POST", Url = "http://x.test/old", Body = "hello",
            PreRequestScript = """
                gm.request.url = 'http://x.test/new';
                gm.request.headers.upsert({ key: 'X-Signature', value: CryptoJS.HmacSHA256(gm.request.body.raw, 'secret').toString() });
                """,
            PostResponseScript = "gm.test('sees what was sent', function () { gm.expect(gm.request.url).to.equal('http://x.test/new'); });",
        };

        var result = await ScriptedRequest.SendAsync(new RequestExecutor(new HttpClient(recorder)), request, new(null, null, null));

        Assert.Null(result.PreRequest!.Error);
        Assert.Equal("http://x.test/new", recorder.Sent!.RequestUri!.ToString());
        Assert.Equal("88aab3ede8d3adf94d26ab90d3bafd4a2083070c3bcce9c014ee04a443847c0b", Assert.Single(recorder.Sent.Headers.GetValues("X-Signature")));
        Assert.Equal("hello", recorder.Body);
        Assert.True(Assert.Single(result.PostResponse!.Tests).Passed);
        Assert.Equal("http://x.test/old", request.Url);
        Assert.Empty(request.Headers);
    }

    // ---- gm.expect ----

    [Theory]
    [InlineData("gm.expect(1).to.equal(1)")]
    [InlineData("gm.expect('1').to.not.equal(1)")]
    [InlineData("gm.expect({ a: [1, { b: 2 }] }).to.eql({ a: [1, { b: 2 }] })")]
    [InlineData("gm.expect([1, 2]).to.not.eql([1, 2, 3])")]
    [InlineData("gm.expect(NaN).to.eql(NaN)")]
    [InlineData("gm.expect('hello').to.include('ell')")]
    [InlineData("gm.expect([1, 2]).to.include(2)")]
    [InlineData("gm.expect({ a: 1, b: 2 }).to.include({ a: 1 })")]
    [InlineData("gm.expect('x').to.be.ok")]
    [InlineData("gm.expect(0).to.not.be.ok")]
    [InlineData("gm.expect(true).to.be.true")]
    [InlineData("gm.expect(false).to.be.false")]
    [InlineData("gm.expect(1).to.not.be.true")]
    [InlineData("gm.expect('s').to.be.a('string')")]
    [InlineData("gm.expect([]).to.be.an('array')")]
    [InlineData("gm.expect({}).to.be.an('object')")]
    [InlineData("gm.expect(null).to.be.a('null')")]
    [InlineData("gm.expect([]).to.not.be.an('object')")]
    [InlineData("gm.expect(5).to.be.above(4)")]
    [InlineData("gm.expect(5).to.be.below(6)")]
    [InlineData("gm.expect({ a: 1 }).to.have.property('a')")]
    [InlineData("gm.expect({ a: 1 }).to.have.property('a', 1)")]
    [InlineData("gm.expect({ a: 1 }).to.not.have.property('b')")]
    [InlineData("gm.expect({ a: [1, 2] }).to.have.property('a').to.have.lengthOf(2)")]
    [InlineData("gm.expect('abc').to.have.lengthOf(3)")]
    [InlineData("gm.expect(1).to.equal(1).to.be.above(0)")]
    [InlineData("gm.expect({ a: [1, 2] }).to.deep.equal({ a: [1, 2] })")]
    [InlineData("gm.expect(1).to.be.oneOf([1, 2])")]
    [InlineData("gm.expect([1, 2, 3]).to.have.members([2, 1, 3])")]
    [InlineData("gm.expect('abc').to.match(/^[a-z]+$/)")]
    [InlineData("gm.expect(1.5).to.be.closeTo(1.6, 0.2)")]
    [InlineData("gm.expect({ a: 1, b: 2 }).to.have.all.keys('a', 'b')")]
    [InlineData("gm.expect(5).to.be.within(1, 10)")]
    [InlineData("gm.expect([]).to.be.an.instanceOf(Array)")]
    [InlineData("gm.expect(10).to.satisfy(function(n) { return n > 0; })")]
    [InlineData("gm.expect([{ a: 1 }]).to.deep.include({ a: 1 })")]
    [InlineData("gm.expect({ a: { b: 2 } }).to.have.nested.property('a.b', 2)")]
    [InlineData("gm.expect(1).to.not.be.oneOf([2, 3])")]
    [InlineData("gm.expect([1, 2]).to.not.have.members([3, 4])")]
    public void Expectations_that_hold_pass(string expectation)
    {
        Assert.Null(Expect(expectation));
    }

    [Theory]
    [InlineData("gm.expect(1).to.equal(2)", "expected 1 to equal 2")]
    [InlineData("gm.expect(1).to.eql(2)", "expected 1 to deeply equal 2")]
    [InlineData("gm.expect(1).to.not.equal(1)", "expected 1 to not equal 1")]
    [InlineData("gm.expect({ a: 1 }).to.eql({ a: 2 })", "expected { a: 1 } to deeply equal { a: 2 }")]
    [InlineData("gm.expect('hello').to.include('z')", "expected 'hello' to include 'z'")]
    [InlineData("gm.expect(0).to.be.ok", "expected +0 to be truthy")]
    [InlineData("gm.expect(1).to.be.true", "expected 1 to be true")]
    [InlineData("gm.expect(1).to.be.a('string')", "expected 1 to be a string")]
    [InlineData("gm.expect({}).to.be.an('array')", "expected {} to be an array")]
    [InlineData("gm.expect(1).to.be.above(1)", "expected 1 to be above 1")]
    [InlineData("gm.expect(1).to.be.below(1)", "expected 1 to be below 1")]
    [InlineData("gm.expect({ a: 1 }).to.have.property('b')", "expected { a: 1 } to have property 'b'")]
    [InlineData("gm.expect({ a: 1 }).to.have.property('a', 2)", "expected { a: 1 } to have property 'a' of 2, but got 1")]
    [InlineData("gm.expect(undefined).to.have.property('a')", "Target cannot be null or undefined.")]
    [InlineData("gm.expect([1]).to.have.lengthOf(2)", "expected [ 1 ] to have a length of 2 but got 1")]
    [InlineData("gm.expect(1).to.have.status(200)", "status can only be checked on gm.response.")]
    [InlineData("gm.expect(3).to.be.oneOf([1, 2])", "expected 3 to be one of [ 1, 2 ]")]
    [InlineData("gm.expect(1).to.deep.equal(2)", "expected 1 to deeply equal 2")]
    [InlineData("gm.expect([1, 2]).to.have.members([3, 4])", "expected [ 1, 2 ] to have the same members as [ 3, 4 ]")]
    [InlineData("gm.expect('abc').to.match(/^\\d+$/)", "expected 'abc' to match /^\\d+$/")]
    [InlineData("gm.expect(1.5).to.be.closeTo(2.0, 0.1)", "expected 1.5 to be close to 2 +/- 0.1")]
    [InlineData("gm.expect({ a: 1 }).to.have.all.keys('b')", "expected { a: 1 } to have key 'b'")]
    [InlineData("gm.expect(15).to.be.within(1, 10)", "expected 15 to be within 1..10")]
    [InlineData("gm.expect('foo').to.be.an.instanceOf(Array)", "expected 'foo' to be an instance of Array")]
    [InlineData("gm.expect(0).to.satisfy(function(n) { return n > 0; })", "expected +0 to satisfy [Function]")]
    [InlineData("gm.expect([{ a: 2 }]).to.deep.include({ a: 1 })", "expected [ { a: 2 } ] to deep include { a: 1 }")]
    [InlineData("gm.expect({ a: { b: 3 } }).to.have.nested.property('a.b', 2)", "expected { a: { b: 3 } } to have nested property 'a.b' of 2, but got 3")]
    [InlineData("gm.expect(1).to.be.tru", "Invalid Chai property: tru. Did you mean \"true\"?")]
    public void Expectations_that_do_not_hold_fail_the_test_with_a_message(string expectation, string message)
    {
        Assert.Equal(message, Expect(expectation));
    }

    [Theory]
    [InlineData("gm.response.to.have.status(200)", null)]
    [InlineData("gm.response.to.have.status('OK')", null)]
    [InlineData("gm.response.to.be.ok", null)]
    [InlineData("gm.response.to.have.header('content-type')", null)]
    [InlineData("gm.response.to.have.header('X-Trace', 'abc')", null)]
    [InlineData("gm.response.to.have.header('x-trace', 'abc')", null)]
    [InlineData("gm.response.to.not.have.header('X-None')", null)]
    [InlineData("gm.response.to.have.jsonBody()", null)]
    [InlineData("gm.expect(gm.response.json().tags).to.eql(['a', 'b'])", null)]
    [InlineData("gm.response.to.have.status(201)", "expected response to have status code 201 but got 200")]
    [InlineData("gm.response.to.have.status('Created')", "expected response to have status Created but got OK")]
    [InlineData("gm.response.to.not.be.ok", "expected response not to have status code 200 but got 200")]
    [InlineData("gm.response.to.have.header('X-None')", "expected response to have header X-None")]
    [InlineData("gm.response.to.have.header('X-Trace', 'zzz')", "expected response to have header X-Trace with value zzz but got abc")]
    [InlineData("gm.response.to.not.have.header('X-Trace')", "expected response not to have header X-Trace")]
    [InlineData("gm.response.to.have.body('x')", "Invalid Chai property: body. Did you mean \"by\"?")]
    public void The_response_is_checked_through_to(string expectation, string? message)
    {
        Assert.Equal(message, Expect(expectation, Ok));
    }

    [Fact]
    public void A_response_that_is_not_json_fails_jsonBody()
    {
        Assert.Equal("expected response to have a JSON body", Expect("gm.response.to.have.jsonBody()", Ok with { Body = "<html>" }));
    }

    [Theory]
    [InlineData("var a = 1;\npm.expect(a).to.equal(2);", "expected 1 to equal 2 (line 2)")]
    [InlineData("var a = 1;\npm.expect(a).to.be.true;", "expected 1 to be true (line 2)")]
    [InlineData("var a = 1;\npm.expect(a).to.be.tru;", "Invalid Chai property: tru. Did you mean \"true\"? (line 2)")]
    public void Expectation_failures_outside_a_test_stop_the_script_with_user_line(string script, string expected)
    {
        var report = Run(script);
        Assert.Equal(expected, report.Error);
    }

    [Theory]
    [InlineData("var a = 1;\npm.response.to.not.be.ok;", "expected response not to have status code 200 but got 200 (line 2)")]
    [InlineData("var a = 1;\npm.response.to.have.status(201);", "expected response to have status code 201 but got 200 (line 2)")]
    [InlineData("var a = 1;\npm.response.to.have.header('X-Missing');", "expected response to have header X-Missing (line 2)")]
    [InlineData("var a = 1;\npm.response.to.have.jsonBody();", "expected response to have a JSON body (line 2)")]
    public void Response_failures_outside_a_test_stop_the_script_with_user_line(string script, string expected)
    {
        var report = Run(script, response: Ok with { Body = "not-json" });
        Assert.Equal(expected, report.Error);
    }

    [Fact]
    public void Postman_documentation_snippets_run_unchanged()
    {
        var script = """
            pm.test("Status code is 200", function () {
                pm.response.to.have.status(200);
            });
            pm.test("Status code name has string", function () {
                pm.response.to.have.status("OK");
            });
            pm.test("Successful POST request", function () {
                pm.expect(pm.response.code).to.be.oneOf([200, 201, 202]);
            });
            pm.test("Response time is less than 200ms", function () {
                pm.expect(pm.response.responseTime).to.be.below(200);
            });
            pm.test("Headers check", function () {
                pm.response.to.have.header("Content-Type");
            });
            """;

        var report = Run(script, response: Ok);

        Assert.Null(report.Error);
        Assert.Equal(5, report.Tests.Count);
        Assert.All(report.Tests, t => Assert.True(t.Passed));
    }

    [Fact]
    public void Performance_measurements()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var report1 = Run("pm.expect(1).to.equal(1);", response: Ok);
        sw.Stop();
        var t1 = sw.ElapsedMilliseconds;

        sw.Restart();
        var report2 = Run("pm.expect(1).to.equal(1);", response: Ok);
        sw.Stop();
        var t2 = sw.ElapsedMilliseconds;

        var sb = new StringBuilder();
        for (var i = 0; i < 200; i++)
            sb.AppendLine($"pm.expect({i}).to.equal({i});");

        sw.Restart();
        var report3 = Run(sb.ToString(), response: Ok);
        sw.Stop();
        var t3 = sw.ElapsedMilliseconds;

        Assert.Null(report1.Error);
        Assert.Null(report2.Error);
        Assert.Null(report3.Error);
    }

    // ---- CryptoJS, btoa, atob ----

    // Expected values: RFC 1321 / FIPS 180 test vectors for "abc" and RFC 2202 / RFC 4231 for the HMACs.
    [Theory]
    [InlineData("CryptoJS.MD5('abc').toString()", "900150983cd24fb0d6963f7d28e17f72")]
    [InlineData("CryptoJS.SHA1('abc').toString()", "a9993e364706816aba3e25717850c26c9cd0d89d")]
    [InlineData("CryptoJS.SHA256('abc').toString()", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData("CryptoJS.SHA512('abc').toString()", "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f")]
    [InlineData("CryptoJS.HmacSHA1('what do ya want for nothing?', 'Jefe').toString()", "effcdf6ae5eb2fa2d27416d5f184df9c259a7c79")]
    [InlineData("CryptoJS.HmacSHA256('what do ya want for nothing?', 'Jefe').toString()", "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843")]
    [InlineData("CryptoJS.HmacSHA512('what do ya want for nothing?', 'Jefe').toString()", "164b7a7bfcf819e2e395fbe73b56e0a387bd64222e831fd610270cd7ea2505549758bf75c05a994a6d034f65f8f0e6fdcaeab1a34d4a6b4b636e070a38bce737")]
    [InlineData("CryptoJS.SHA256('abc').toString(CryptoJS.enc.Hex)", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData("CryptoJS.SHA256('abc').toString(CryptoJS.enc.Base64)", "ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0=")]
    [InlineData("CryptoJS.enc.Base64.stringify(CryptoJS.MD5('abc'))", "kAFQmDzST7DWlj99KOF/cg==")]
    [InlineData("'' + CryptoJS.MD5('abc')", "900150983cd24fb0d6963f7d28e17f72")]
    [InlineData("CryptoJS.enc.Utf8.parse('héllo').toString()", "68c3a96c6c6f")]
    [InlineData("CryptoJS.enc.Base64.stringify(CryptoJS.enc.Utf8.parse('user:pass'))", "dXNlcjpwYXNz")]
    [InlineData("CryptoJS.enc.Base64.parse('aMOpbGxv').toString(CryptoJS.enc.Utf8)", "héllo")]
    [InlineData("CryptoJS.enc.Hex.parse('616263').toString(CryptoJS.enc.Utf8)", "abc")]
    // A key that is bytes, not text: the HMAC of a digest, as request signing does.
    [InlineData("CryptoJS.HmacSHA256('abc', CryptoJS.enc.Hex.parse('4a656665')).toString() === CryptoJS.HmacSHA256('abc', 'Jefe').toString()", "true")]
    [InlineData("btoa('user:pass')", "dXNlcjpwYXNz")]
    [InlineData("btoa('\\xe9')", "6Q==")]
    [InlineData("atob('dXNlcjpwYXNz')", "user:pass")]
    [InlineData("atob(' dXNlcjpwYXN6 \\n')", "user:pasz")]
    [InlineData("atob('YQ')", "a")]   // padding left off
    [InlineData("atob(btoa('\\xe9')).charCodeAt(0)", "233")]
    public void Hashes_and_encodings_give_the_known_values(string expression, string expected)
    {
        var report = Run($"console.log({expression});");

        Assert.Null(report.Error);
        Assert.Equal(expected, Log(report));
    }

    [Theory]
    [InlineData("btoa('€');", "btoa: the text has characters outside Latin1; encode it first. (line 1)")]
    [InlineData("atob('!!');", "Malformed Base64 data. (line 1)")]
    [InlineData("CryptoJS.enc.Hex.parse('xyz');", "Malformed Hex data. (line 1)")]
    [InlineData("CryptoJS.AES.encrypt('a', 'b');", "CryptoJS.AES is not supported by Ghostman yet.")]
    [InlineData("CryptoJS.enc.Latin1.parse('a');", "CryptoJS.enc.Latin1 is not supported by Ghostman yet.")]
    [InlineData("CryptoJS.SHA256('a').words;", "CryptoJS WordArray.words is not supported by Ghostman yet.")]
    public void Bad_input_and_what_is_outside_the_subset_fail_loudly(string script, string expected)
    {
        Assert.Equal(expected, Run(script).Error);
    }
}
