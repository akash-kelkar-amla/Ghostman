using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>cURL paste and Show as code fixes from QA (#118, #119).</summary>
public class CurlQaTests
{
    [Fact]   // #118
    public void Generate_Curl_EncodesASpaceInTheUrl()
    {
        var code = CodeGenerator.Generate("cURL", new RequestDef { Url = "http://127.0.0.1:8765/echo?x=a b&p=1%262" }, null);

        Assert.StartsWith("curl --location 'http://127.0.0.1:8765/echo?x=a%20b&p=1%262'", code);
    }

    [Theory]   // #119
    [InlineData("curl http://x.test/echo --json '{\"a\":1}'")]
    [InlineData("curl --json '{\"a\":1}' http://x.test/echo")]
    public void Parse_Json_PostsTheBodyWithJsonHeaders(string command)
    {
        var r = CurlImporter.Parse(command)!;

        Assert.Equal(("POST", "http://x.test/echo", "{\"a\":1}", RawLanguage.Json), (r.Method, r.Url, r.Body, r.RawLanguage));
        Assert.Equal([("Content-Type", "application/json"), ("Accept", "application/json")], r.Headers.Select(h => (h.Key, h.Value)));
    }

    [Fact]   // #119
    public void Parse_Json_KeepsTheCommandsOwnHeaders()
    {
        var r = CurlImporter.Parse("curl --json '[1]' -H 'Accept: text/plain' -X PATCH http://x.test")!;

        Assert.Equal("PATCH", r.Method);
        Assert.Equal([("Accept", "text/plain"), ("Content-Type", "application/json")], r.Headers.Select(h => (h.Key, h.Value)));
    }

    [Fact]   // #119
    public void Parse_OAuth2Bearer_SetsBearerAuth()
    {
        var r = CurlImporter.Parse("curl --oauth2-bearer tok http://x.test/echo")!;

        Assert.Equal(("GET", "http://x.test/echo", AuthType.Bearer, "tok"), (r.Method, r.Url, r.Auth.Type, r.Auth.Token));
    }

    [Theory]   // #119: curl -T uploads the file with PUT
    [InlineData("curl -T file.txt http://x.test/echo")]
    [InlineData("curl --upload-file file.txt http://x.test/echo")]
    [InlineData("curl -sT file.txt http://x.test/echo")]
    public void Parse_UploadFile_IsAPutToTheUrl(string command)
    {
        var r = CurlImporter.Parse(command)!;

        Assert.Equal(("PUT", "http://x.test/echo"), (r.Method, r.Url));
    }

    [Theory]   // #119: a value-taking option's value never becomes the URL
    [InlineData("curl --unix-socket /tmp/s.sock http://x.test/echo")]
    [InlineData("curl -D headers.txt http://x.test/echo")]
    [InlineData("curl -sSo out.json http://x.test/echo")]
    [InlineData("curl -oout.json http://x.test/echo")]
    public void Parse_OptionsWithAValue_SkipTheValue(string command)
    {
        Assert.Equal("http://x.test/echo", CurlImporter.Parse(command)!.Url);
    }
}
