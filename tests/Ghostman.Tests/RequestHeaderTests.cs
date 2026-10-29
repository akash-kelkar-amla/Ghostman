using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>Header validation and bearer auth in RequestBuilder (#39, #40, #41, #49).</summary>
public class RequestHeaderTests
{
    static RequestDef Req(string method = "GET") => new() { Url = "http://x.test/a", Method = method };

    static RequestDef WithHeader(string key, string value, string method = "GET")
    {
        var r = Req(method);
        r.Headers.Add(new() { Key = key, Value = value });
        return r;
    }

    [Theory]
    [InlineData("X-Inj", "a\r\nX-Evil: 1", "line break")]
    [InlineData("X-Inj", "a\nb", "line break")]
    [InlineData("X-Inj", "a\rb", "line break")]
    [InlineData("X-Uni", "é日本", "non-ASCII")]
    [InlineData("Bad Name", "v", "not a valid header name")]
    [InlineData("  X-Pad  ", "v", "not a valid header name")]
    [InlineData("X:Colon", "v", "not a valid header name")]
    [InlineData("Content-Language", "en", "only be sent with a body")]
    public void Build_InvalidHeader_ThrowsFormatExceptionNamingHeader(string key, string value, string reason)
    {
        var e = Assert.Throws<FormatException>(() => RequestBuilder.Build(WithHeader(key, value), null));

        Assert.Contains($"\"{key}\"", e.Message);
        Assert.Contains(reason, e.Message);
    }

    [Fact]
    public void Build_LineBreakFromVariable_Throws()
    {
        var env = new EnvironmentSet { Vars = { new() { Key = "v", Value = "a\r\nX-Evil: 1" } } };

        Assert.Throws<FormatException>(() => RequestBuilder.Build(WithHeader("X-Inj", "{{v}}"), env));
    }

    [Theory]
    [InlineData("a\r\nX-Evil: 1")]
    [InlineData("text/plain; charset=é")]
    public void Build_InvalidExplicitContentType_Throws(string contentType)
    {
        var r = WithHeader("Content-Type", contentType, "POST");
        r.Body = "x";

        Assert.Throws<FormatException>(() => RequestBuilder.Build(r, null));
    }

    [Fact]
    public void Build_ContentHeaderWithBody_GoesOnContent()
    {
        var r = WithHeader("Content-Language", "en", "POST");
        r.Body = "x";

        Assert.Equal("en", RequestBuilder.Build(r, null).Content!.Headers.ContentLanguage.Single());
    }

    [Fact]
    public void Build_ValidHeaders_AllSentInOrderWithoutError()
    {
        var r = WithHeader("X-One", "1 ; tab\there");
        r.Headers.Add(new() { Key = "X-After", Value = "ok" });

        var msg = RequestBuilder.Build(r, null);

        Assert.Equal("1 ; tab\there", msg.Headers.GetValues("X-One").Single());
        Assert.Equal("ok", msg.Headers.GetValues("X-After").Single());
    }

    [Theory]
    [InlineData("Bad Name", "v")]
    [InlineData("X-Key", "a\r\nX-Evil: 1")]
    [InlineData("X-Key", "日本")]
    public void Build_InvalidApiKeyHeader_Throws(string name, string value)
    {
        var r = Req(); r.Auth = new() { Type = AuthType.ApiKey, KeyName = name, KeyValue = value };

        Assert.Throws<FormatException>(() => RequestBuilder.Build(r, null));
    }

    [Theory]
    [InlineData("secret", "Bearer secret")]
    [InlineData("Bearer secret", "Bearer secret")]
    [InlineData("bearer secret", "Bearer secret")]
    [InlineData("  Bearer   secret  ", "Bearer secret")]
    public void Build_BearerToken_SendsSinglePrefix(string token, string expected)
    {
        var r = Req(); r.Auth = new() { Type = AuthType.Bearer, Token = token };

        Assert.Equal(expected, RequestBuilder.Build(r, null).Headers.GetValues("Authorization").Single());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Bearer ")]
    public void Build_EmptyBearerToken_SendsNoAuthorization(string token)
    {
        var r = Req(); r.Auth = new() { Type = AuthType.Bearer, Token = token };

        Assert.False(RequestBuilder.Build(r, null).Headers.Contains("Authorization"));
    }

    [Fact]
    public void Build_BearerAuth_ReplacesAuthorizationFromHeadersTab()
    {
        var r = WithHeader("Authorization", "Basic xyz"); r.Auth = new() { Type = AuthType.Bearer, Token = "t" };

        Assert.Equal("Bearer t", RequestBuilder.Build(r, null).Headers.GetValues("Authorization").Single());
    }

    [Fact]
    public void Build_BearerTokenWithLineBreak_Throws()
    {
        var r = Req(); r.Auth = new() { Type = AuthType.Bearer, Token = "t\r\nX-Evil: 1" };

        Assert.Throws<FormatException>(() => RequestBuilder.Build(r, null));
    }
}
