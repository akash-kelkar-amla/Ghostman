using System.Net;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Scripting;

namespace Ghostman.Tests;

/// <summary>The pm API of ADR 0035 step 2: pm.request, pm.expect and its chains, CryptoJS, btoa and atob.</summary>
public class ScriptApiTests
{
    static readonly ResponseResult Ok = new(200, "OK", 42, 25, "Content-Type: application/json\nX-Trace: abc", """{"id":7,"tags":["a","b"]}""", null);

    static ScriptReport Run(string script, RequestDef? request = null, ResponseResult? response = null) =>
        ScriptRunner.Run(script, new(response == null ? "prerequest" : "test", "Login", response, request ?? new RequestDef()), new(new(), new(), new()));

    static string Log(ScriptReport r) => string.Join("\n", r.Console.Select(l => l.Text));

    /// <summary>Null when the expectation holds, else the failure message of the test it ran in.</summary>
    static string? Expect(string expectation, ResponseResult? response = null)
    {
        var report = Run($"pm.test('t', function () {{ {expectation}; }});", response: response);
        Assert.Null(report.Error);
        return Assert.Single(report.Tests).Error;
    }

    // ---- pm.request ----

    [Fact]
    public void The_request_is_readable()
    {
        var request = new RequestDef { Method = "POST", Url = "http://x.test/{{id}}", Body = "{}" };
        request.Headers.Add(new KeyValue { Key = "X-Off", Value = "no", Enabled = false });
        request.Headers.Add(new KeyValue { Key = "X-Trace", Value = "abc" });

        var report = Run("console.log(pm.request.method, pm.request.url, pm.request.url.toString(), pm.request.body.raw, pm.request.headers.get('x-trace'), String(pm.request.headers.get('X-Off')));", request);

        Assert.Null(report.Error);
        Assert.Equal("POST http://x.test/{{id}} http://x.test/{{id}} {} abc undefined", Log(report));
    }

    [Fact]
    public void A_script_changes_the_url_method_and_raw_body()
    {
        var request = new RequestDef { Url = "http://x.test", BodyType = BodyType.FormData };

        var report = Run("pm.request.url = 'http://y.test/a'; pm.request.method = 'put'; pm.request.body.raw = { a: 1 };", request);

        Assert.Null(report.Error);
        Assert.Equal(("http://y.test/a", "PUT", "{\"a\":1}", BodyType.Raw), (request.Url, request.Method, request.Body, request.BodyType));
    }

    [Fact]
    public void The_raw_body_of_a_form_request_is_undefined()
    {
        var report = Run("console.log(String(pm.request.body.raw));", new RequestDef { Body = "left over", BodyType = BodyType.UrlEncoded });

        Assert.Equal("undefined", Log(report));
    }

    [Fact]
    public void Headers_are_added_upserted_and_removed()
    {
        var request = new RequestDef();
        request.Headers.Add(new KeyValue { Key = "Accept", Value = "text/plain" });
        request.Headers.Add(new KeyValue { Key = "X-Old", Value = "1" });

        var report = Run("""
            pm.request.headers.upsert({ key: 'accept', value: 'application/json' });
            pm.request.headers.upsert({ key: 'X-New', value: 1 });
            pm.request.headers.add('X-Dup', 'a');
            pm.request.headers.add({ key: 'X-Dup', value: 'b' });
            pm.request.headers.remove('x-old');
            """, request);

        Assert.Null(report.Error);
        Assert.Equal(["Accept=application/json", "X-New=1", "X-Dup=a", "X-Dup=b"], request.Headers.Select(h => $"{h.Key}={h.Value}"));
    }

    [Theory]
    [InlineData("pm.request.headers.add({ value: 'x' });", "A header needs a name: use { key: \"X-Name\", value: \"...\" }. (line 1)")]
    [InlineData("pm.request.auth;", "pm.request.auth is not supported by Ghostman yet.")]
    [InlineData("pm.request.headers.each(function () {});", "pm.request.headers.each is not supported by Ghostman yet.")]
    [InlineData("pm.request.body.mode;", "pm.request.body.mode is not supported by Ghostman yet.")]
    public void Misuse_of_the_request_fails_loudly(string script, string expected)
    {
        Assert.Equal(expected, Run(script).Error);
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
                pm.request.url = 'http://x.test/new';
                pm.request.headers.upsert({ key: 'X-Signature', value: CryptoJS.HmacSHA256(pm.request.body.raw, 'secret').toString() });
                """,
            PostResponseScript = "pm.test('sees what was sent', function () { pm.expect(pm.request.url).to.equal('http://x.test/new'); });",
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

    // ---- pm.expect ----

    [Theory]
    [InlineData("pm.expect(1).to.equal(1)")]
    [InlineData("pm.expect('1').to.not.equal(1)")]
    [InlineData("pm.expect({ a: [1, { b: 2 }] }).to.eql({ a: [1, { b: 2 }] })")]
    [InlineData("pm.expect([1, 2]).to.not.eql([1, 2, 3])")]
    [InlineData("pm.expect(NaN).to.eql(NaN)")]
    [InlineData("pm.expect('hello').to.include('ell')")]
    [InlineData("pm.expect([1, 2]).to.include(2)")]
    [InlineData("pm.expect({ a: 1, b: 2 }).to.include({ a: 1 })")]
    [InlineData("pm.expect('x').to.be.ok")]
    [InlineData("pm.expect(0).to.not.be.ok")]
    [InlineData("pm.expect(true).to.be.true")]
    [InlineData("pm.expect(false).to.be.false")]
    [InlineData("pm.expect(1).to.not.be.true")]
    [InlineData("pm.expect('s').to.be.a('string')")]
    [InlineData("pm.expect([]).to.be.an('array')")]
    [InlineData("pm.expect({}).to.be.an('object')")]
    [InlineData("pm.expect(null).to.be.a('null')")]
    [InlineData("pm.expect([]).to.not.be.an('object')")]
    [InlineData("pm.expect(5).to.be.above(4)")]
    [InlineData("pm.expect(5).to.be.below(6)")]
    [InlineData("pm.expect({ a: 1 }).to.have.property('a')")]
    [InlineData("pm.expect({ a: 1 }).to.have.property('a', 1)")]
    [InlineData("pm.expect({ a: 1 }).to.not.have.property('b')")]
    [InlineData("pm.expect({ a: [1, 2] }).to.have.property('a').to.have.lengthOf(2)")]
    [InlineData("pm.expect('abc').to.have.lengthOf(3)")]
    [InlineData("pm.expect(1).to.equal(1).to.be.above(0)")]
    public void Expectations_that_hold_pass(string expectation)
    {
        Assert.Null(Expect(expectation));
    }

    [Theory]
    [InlineData("pm.expect(1).to.equal(2)", "expected 1 to equal 2")]
    [InlineData("pm.expect(1).to.eql(2)", "expected 1 to deeply equal 2")]
    [InlineData("pm.expect(1).to.not.equal(1)", "expected 1 not to equal 1")]
    [InlineData("pm.expect({ a: 1 }).to.eql({ a: 2 })", "expected {\"a\":1} to deeply equal {\"a\":2}")]
    [InlineData("pm.expect('hello').to.include('z')", "expected hello to include z")]
    [InlineData("pm.expect(0).to.be.ok", "expected 0 to be truthy")]
    [InlineData("pm.expect(1).to.be.true", "expected 1 to be true")]
    [InlineData("pm.expect(1).to.be.a('string')", "expected 1 to be a string")]
    [InlineData("pm.expect({}).to.be.an('array')", "expected {} to be an array")]
    [InlineData("pm.expect(1).to.be.above(1)", "expected 1 to be above 1")]
    [InlineData("pm.expect(1).to.be.below(1)", "expected 1 to be below 1")]
    [InlineData("pm.expect({ a: 1 }).to.have.property('b')", "expected {\"a\":1} to have property b")]
    [InlineData("pm.expect({ a: 1 }).to.have.property('a', 2)", "expected {\"a\":1} to have property a of 2, but got 1")]
    [InlineData("pm.expect(undefined).to.have.property('a')", "expected undefined to have property a")]
    [InlineData("pm.expect([1]).to.have.lengthOf(2)", "expected [1] to have a length of 2 but got 1")]
    [InlineData("pm.expect(1).to.have.status(200)", "status can only be checked on pm.response.")]
    [InlineData("pm.expect(1).to.be.oneOf([1, 2])", "pm.expect().oneOf is not supported by Ghostman yet.")]
    [InlineData("pm.expect(1).to.deep.equal(1)", "pm.expect().deep is not supported by Ghostman yet.")]
    public void Expectations_that_do_not_hold_fail_the_test_with_a_message(string expectation, string message)
    {
        Assert.Equal(message, Expect(expectation));
    }

    [Theory]
    [InlineData("pm.response.to.have.status(200)", null)]
    [InlineData("pm.response.to.have.status('OK')", null)]
    [InlineData("pm.response.to.be.ok", null)]
    [InlineData("pm.response.to.have.header('content-type')", null)]
    [InlineData("pm.response.to.have.header('X-Trace', 'abc')", null)]
    [InlineData("pm.response.to.not.have.header('X-None')", null)]
    [InlineData("pm.response.to.have.jsonBody()", null)]
    [InlineData("pm.expect(pm.response.json().tags).to.eql(['a', 'b'])", null)]
    [InlineData("pm.response.to.have.status(201)", "expected response to have status code 201 but got 200")]
    [InlineData("pm.response.to.have.status('Created')", "expected response to have status Created but got OK")]
    [InlineData("pm.response.to.not.be.ok", "expected response not to have status code 200 but got 200")]
    [InlineData("pm.response.to.have.header('X-None')", "expected response to have header X-None")]
    [InlineData("pm.response.to.have.header('X-Trace', 'zzz')", "expected response to have header X-Trace with value zzz but got abc")]
    [InlineData("pm.response.to.have.body('x')", "pm.expect().body is not supported by Ghostman yet.")]
    public void The_response_is_checked_through_to(string expectation, string? message)
    {
        Assert.Equal(message, Expect(expectation, Ok));
    }

    [Fact]
    public void A_response_that_is_not_json_fails_jsonBody()
    {
        Assert.Equal("expected response to have a JSON body", Expect("pm.response.to.have.jsonBody()", Ok with { Body = "<html>" }));
    }

    [Fact]
    public void A_failing_expectation_outside_a_test_stops_the_script_with_its_line()
    {
        var report = Run("var a = 1;\npm.expect(a).to.equal(2);");

        Assert.Equal("expected 1 to equal 2 (line 2)", report.Error);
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
