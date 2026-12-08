using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

public class RequestBuilderTests
{
    static RequestDef Req(string url = "http://x.test/a", string method = "GET") => new() { Url = url, Method = method };

    [Fact]
    public void Appends_enabled_params_encoded_and_skips_disabled()
    {
        var r = Req("http://x.test/a?z=1");
        r.Params.Add(new() { Key = "q", Value = "a b" });
        r.Params.Add(new() { Key = "off", Value = "1", Enabled = false });

        Assert.Equal("http://x.test/a?z=1&q=a%20b", RequestBuilder.Build(r, null).RequestUri!.AbsoluteUri);
    }

    [Theory]   // #121: a param is encoded once: valid %XX escapes and + are kept, as Postman and the URL box do
    [InlineData("name%20eq%20x", "name%20eq%20x")]
    [InlineData("a+b", "a+b")]
    [InlineData("a b", "a%20b")]
    [InlineData("x&y=z#w", "x%26y%3Dz%23w")]       // would change the query's structure
    [InlineData("100%", "100%25")]                  // a lone % is text
    [InlineData("50%off", "50%25off")]              // % not followed by two hex digits
    [InlineData("東京", "%E6%9D%B1%E4%BA%AC")]
    [InlineData("😀", "%F0%9F%98%80")]
    [InlineData("a/b?c:d@e,f;g", "a/b?c:d@e,f;g")]  // allowed in a query as they are
    public void Param_values_are_encoded_once(string value, string sent)
    {
        var r = Req("http://x.test/a");
        r.Params.Add(new() { Key = "v", Value = value });

        Assert.Equal("http://x.test/a?v=" + sent, RequestBuilder.Build(r, null).RequestUri!.AbsoluteUri);
    }

    [Theory]   // #116: params and an API key in the query go before the #fragment
    [InlineData("http://x.test/a?case=1#section", "http://x.test/a?case=1&page=2&k=v#section")]
    [InlineData("http://x.test/a#section", "http://x.test/a?page=2&k=v#section")]
    public void Params_go_before_the_fragment(string url, string expected)
    {
        var r = Req(url);
        r.Params.Add(new() { Key = "page", Value = "2" });
        r.Auth = new() { Type = AuthType.ApiKey, InQuery = true, KeyName = "k", KeyValue = "v" };

        Assert.Equal(expected, RequestBuilder.Build(r, null).RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void Resolves_environment_variables_in_url()
    {
        var env = new EnvironmentSet { Vars = { new() { Key = "base", Value = "http://x.test" } } };

        Assert.Equal("http://x.test/a", RequestBuilder.Build(Req("{{base}}/a"), env).RequestUri!.AbsoluteUri);
    }

    [Fact]
    public void Adds_enabled_headers()
    {
        var r = Req();
        r.Headers.Add(new() { Key = "X-One", Value = "1" });
        r.Headers.Add(new() { Key = "X-Off", Value = "2", Enabled = false });

        var msg = RequestBuilder.Build(r, null);

        Assert.True(msg.Headers.Contains("X-One"));
        Assert.False(msg.Headers.Contains("X-Off"));
    }

    [Fact]
    public void Bearer_auth_sets_authorization_header()
    {
        var r = Req(); r.Auth = new() { Type = AuthType.Bearer, Token = "t0k" };

        var h = RequestBuilder.Build(r, null).Headers.Authorization!;

        Assert.Equal(("Bearer", "t0k"), (h.Scheme, h.Parameter));
    }

    [Fact]
    public void Basic_auth_base64_encodes_user_and_password()
    {
        var r = Req(); r.Auth = new() { Type = AuthType.Basic, User = "u", Pass = "p" };

        Assert.Equal("dTpw", RequestBuilder.Build(r, null).Headers.Authorization!.Parameter);
    }

    [Fact]
    public void ApiKey_goes_in_header_by_default_and_query_when_requested()
    {
        var r = Req(); r.Auth = new() { Type = AuthType.ApiKey, KeyName = "k", KeyValue = "v" };
        Assert.True(RequestBuilder.Build(r, null).Headers.Contains("k"));

        r.Auth.InQuery = true;
        var msg = RequestBuilder.Build(r, null);
        Assert.False(msg.Headers.Contains("k"));
        Assert.EndsWith("?k=v", msg.RequestUri!.AbsoluteUri);
    }

    [Theory]
    [InlineData("{\"a\":1}", "application/json")]
    [InlineData("[1]", "application/json")]
    [InlineData("hello", "text/plain")]
    public void Body_content_type_is_guessed_from_content(string body, string expected)
    {
        var r = Req(method: "POST"); r.Body = body;

        Assert.Equal(expected, RequestBuilder.Build(r, null).Content!.Headers.ContentType!.MediaType);
    }

    [Fact]
    public void Explicit_content_type_header_wins()
    {
        var r = Req(method: "POST"); r.Body = "{}";
        r.Headers.Add(new() { Key = "Content-Type", Value = "application/xml" });

        Assert.Equal("application/xml", RequestBuilder.Build(r, null).Content!.Headers.ContentType!.MediaType);
    }

    [Fact]
    public void Invalid_content_type_header_is_sent_as_typed()   // #31: used to throw FormatException
    {
        var r = Req(method: "POST"); r.Body = "plain text";
        r.Headers.Add(new() { Key = "Content-Type", Value = "not a media type" });

        var content = RequestBuilder.Build(r, null).Content!;

        Assert.Equal("not a media type", Assert.Single(content.Headers.NonValidated["Content-Type"]));
    }

    [Fact]   // #117 case A
    public async Task Typed_content_type_is_sent_with_an_empty_body()
    {
        var r = Req(method: "POST");
        r.Headers.Add(new() { Key = "Content-Type", Value = "application/json" });

        var content = RequestBuilder.Build(r, null).Content!;

        Assert.Equal("application/json", content.Headers.ContentType!.MediaType);
        Assert.Empty(await content.ReadAsByteArrayAsync());
    }

    [Fact]   // #117 case B
    public async Task Typed_content_type_wins_for_a_url_encoded_body()
    {
        var r = Req(method: "POST"); r.BodyType = BodyType.UrlEncoded;
        r.UrlEncodedFields.Add(new() { Key = "a", Value = "é" });
        r.Headers.Add(new() { Key = "Content-Type", Value = "application/x-www-form-urlencoded; charset=utf-8" });

        var content = RequestBuilder.Build(r, null).Content!;

        Assert.Equal("application/x-www-form-urlencoded; charset=utf-8", Assert.Single(content.Headers.NonValidated["Content-Type"]));
        Assert.Equal("a=%C3%A9", await content.ReadAsStringAsync());
    }

    [Fact]   // #117: a typed multipart type keeps the boundary the body is written with
    public async Task Typed_content_type_for_form_data_keeps_the_boundary()
    {
        var r = Req(method: "POST"); r.BodyType = BodyType.FormData;
        r.FormDataFields.Add(new() { Key = "a", Value = "1" });
        r.Headers.Add(new() { Key = "Content-Type", Value = "multipart/form-data" });

        var content = RequestBuilder.Build(r, null).Content!;
        var sent = content.Headers.ContentType!;
        var body = await content.ReadAsStringAsync();

        Assert.Equal("multipart/form-data", sent.MediaType);
        Assert.StartsWith("--" + sent.Parameters.Single(p => p.Name == "boundary").Value!.Trim('"'), body);
    }

    [Fact]
    public void Content_type_header_resolves_variables()
    {
        var r = Req(method: "POST"); r.Body = "<a/>";
        r.Headers.Add(new() { Key = "Content-Type", Value = "{{ct}}" });
        var env = new EnvironmentSet { Vars = [new() { Key = "ct", Value = "application/xml" }] };

        Assert.Equal("application/xml", RequestBuilder.Build(r, env).Content!.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Get_sends_its_body()   // #48, like Postman
    {
        var r = Req(); r.Body = "sent";

        Assert.Equal("sent", await RequestBuilder.Build(r, null).Content!.ReadAsStringAsync());
    }

    [Theory]   // #113
    [InlineData("localhost:8765/echo", "http://localhost:8765/echo")]
    [InlineData("127.0.0.1:8765/echo", "http://127.0.0.1:8765/echo")]
    [InlineData("  x.test/a?next=http://y.test ", "http://x.test/a?next=http://y.test")]
    [InlineData("HTTPS://x.test/a", "https://x.test/a")]
    public void Url_without_protocol_is_sent_over_http(string url, string expected) =>
        Assert.Equal(expected, RequestBuilder.Build(Req(url), null).RequestUri!.AbsoluteUri);

    [Theory]   // #113
    [InlineData("ftp://127.0.0.1/file.txt")]
    [InlineData("file:///c:/windows/win.ini")]
    public void Non_http_scheme_is_a_format_error(string url) =>
        Assert.Throws<FormatException>(() => RequestBuilder.Build(Req(url), null));

    [Theory]   // #114
    [InlineData("")]
    [InlineData("   ")]
    public void File_field_without_a_path_is_an_io_error(string path)
    {
        var r = Req(method: "POST");
        r.BodyType = BodyType.FormData;
        r.FormDataFields.Add(new FormField { Key = "file", Value = path, IsFile = true });

        var e = Assert.Throws<IOException>(() => RequestBuilder.Build(r, null));
        Assert.Contains("'file'", e.Message);
    }
}
