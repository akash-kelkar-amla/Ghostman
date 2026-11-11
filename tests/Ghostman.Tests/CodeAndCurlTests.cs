using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class CurlImporterTests
{
    [Fact]
    public void Parse_ChromeStyleBashCommand_ReadsMethodHeadersAndJsonBody()
    {
        var r = CurlImporter.Parse("""
            curl 'https://api.test/users?page=2' \
              -H 'accept: application/json' \
              -H 'content-type: application/json' \
              --data-raw $'{"name":"O\'Brien"}' \
              --compressed
            """)!;

        Assert.Equal("POST", r.Method);
        Assert.Equal("https://api.test/users?page=2", r.Url);
        Assert.Equal(["accept", "content-type"], r.Headers.Select(h => h.Key));
        Assert.Equal("application/json", r.Headers[1].Value);
        Assert.Equal("{\"name\":\"O'Brien\"}", r.Body);
        Assert.Equal(BodyType.Raw, r.BodyType);
    }

    [Fact]
    public void Parse_DataWithoutContentType_BecomesUrlEncodedFields()
    {
        var r = CurlImporter.Parse("curl -d 'a=1&b=hello%20world' http://x.test")!;

        Assert.Equal(BodyType.UrlEncoded, r.BodyType);
        Assert.Equal([("a", "1"), ("b", "hello world")], r.UrlEncodedFields.Select(f => (f.Key, f.Value)));
    }

    [Fact]
    public void Parse_NonFormDataWithoutContentType_KeepsCurlsContentType()
    {
        var r = CurlImporter.Parse("curl http://x.test -d '{\"a\":1}'")!;

        Assert.Equal("{\"a\":1}", r.Body);
        Assert.Equal("application/x-www-form-urlencoded", r.Headers.Single(h => h.Key == "Content-Type").Value);
    }

    [Fact]
    public void Parse_FormFilesUserAndAttachedMethod()
    {
        var r = CurlImporter.Parse("curl -XPUT -u 'bob:p:w' -F 'note=@not a file' -F 'doc=@\"C:/my files/a.pdf\";type=application/pdf' --form-string 'raw=@x' \"http://x.test/up\"")!;

        Assert.Equal("PUT", r.Method);
        Assert.Equal((AuthType.Basic, "bob", "p:w"), (r.Auth.Type, r.Auth.User, r.Auth.Pass));
        Assert.Equal(BodyType.FormData, r.BodyType);
        Assert.Equal([("note", "not a file", true), ("doc", "C:/my files/a.pdf", true), ("raw", "@x", false)],
            r.FormDataFields.Select(f => (f.Key, f.Value, f.IsFile)));
    }

    [Theory]
    [InlineData("curl -I http://x.test", "HEAD", "http://x.test")]
    [InlineData("curl -sSL http://x.test", "GET", "http://x.test")]
    [InlineData("curl -G -d q=1 -d n=2 http://x.test/s", "GET", "http://x.test/s?q=1&n=2")]
    [InlineData("curl.exe -o out.json --max-time 5 http://x.test", "GET", "http://x.test")]
    [InlineData("curl --url http://x.test ^\n -X delete", "DELETE", "http://x.test")]
    public void Parse_MethodAndUrl(string command, string method, string url)
    {
        var r = CurlImporter.Parse(command)!;

        Assert.Equal((method, url), (r.Method, r.Url));
    }

    [Theory]
    [InlineData("https://api.test/users")]
    [InlineData("curl")]
    [InlineData("curl -H 'a: b'")]
    [InlineData("")]
    public void Parse_NotACurlCommandWithUrl_ReturnsNull(string text) => Assert.Null(CurlImporter.Parse(text));

    [Fact]
    public void ImportCurl_KeepsTheTabsNameAndIdentity()
    {
        var editor = new RequestEditorViewModel();
        editor.Load(new RequestDef { Name = "Mine", Id = "abc", FolderId = "f1" });

        Assert.True(editor.ImportCurl("curl -X POST http://x.test -H 'X-A: 1'"));

        Assert.Equal(("Mine", "abc", "f1"), (editor.Name, editor.Request.Id, editor.Request.FolderId));
        Assert.Equal(("POST", "http://x.test", "X-A"), (editor.Method, editor.Url, editor.Headers.Single().Key));
        Assert.False(editor.ImportCurl("not curl"));
    }
}

public class CodeGeneratorTests
{
    static RequestDef JsonPost()
    {
        var r = new RequestDef { Method = "POST", Url = "{{base}}/users", Body = "{\"name\":\"it's\"}", RawLanguage = RawLanguage.Json };
        r.Headers.Add(new() { Key = "X-Trace", Value = "{{trace}}" });
        r.Params.Add(new() { Key = "q", Value = "a b" });
        r.Auth = new() { Type = AuthType.Bearer, Token = "t0k" };
        return r;
    }

    static readonly EnvironmentSet Env = new()
    {
        Name = "dev",
        Vars = [new() { Key = "base", Value = "https://api.test" }, new() { Key = "trace", Value = "42" }],
    };

    [Fact]
    public void Curl_FillsVariablesAndQuotesForBash()
    {
        var code = CodeGenerator.Generate("cURL", JsonPost(), Env);

        Assert.Equal("""
            curl --location 'https://api.test/users?q=a%20b' \
              --header 'X-Trace: 42' \
              --header 'Authorization: Bearer t0k' \
              --header 'Content-Type: application/json' \
              --data-raw '{"name":"it'\''s"}'
            """.ReplaceLineEndings("\n"), code);
    }

    [Fact]
    public void Curl_RoundTripsThroughTheImporter()
    {
        var back = CurlImporter.Parse(CodeGenerator.Generate("cURL", JsonPost(), Env))!;

        Assert.Equal(("POST", "https://api.test/users?q=a%20b", "{\"name\":\"it's\"}"), (back.Method, back.Url, back.Body));
        Assert.Contains(back.Headers, h => h.Key == "Authorization" && h.Value == "Bearer t0k");
    }

    [Fact]
    public void Curl_FormDataNamesFilesAndKeepsTextLiteral()
    {
        var r = new RequestDef { Method = "POST", Url = "http://x.test", BodyType = BodyType.FormData };
        r.FormDataFields.Add(new() { Key = "doc", Value = "C:/no such dir/a.pdf", IsFile = true });   // never opened
        r.FormDataFields.Add(new() { Key = "note", Value = "@home" });

        var code = CodeGenerator.Generate("cURL", r, null);

        Assert.Contains("--form 'doc=@\"C:/no such dir/a.pdf\"'", code);
        Assert.Contains("--form-string 'note=@home'", code);
        Assert.DoesNotContain("Content-Type", code);   // curl writes the multipart boundary itself
    }

    [Fact]
    public void PowerShell_PutsContentTypeInItsOwnParameter()
    {
        var code = CodeGenerator.Generate("PowerShell", JsonPost(), Env);

        Assert.Contains("-ContentType 'application/json'", code);
        Assert.Contains("'X-Trace' = '42'", code);
        Assert.Contains("$body = '{\"name\":\"it''s\"}'", code);
        Assert.DoesNotContain("'Content-Type' =", code);
    }

    [Fact]
    public void CSharp_AndFetch_UseEscapedStringLiterals()
    {
        var cs = CodeGenerator.Generate("C# HttpClient", JsonPost(), Env);
        var js = CodeGenerator.Generate("JavaScript fetch", JsonPost(), Env);

        Assert.Contains("request.Content = new StringContent(\"{\\\"name\\\":\\\"it's\\\"}\");", cs);
        Assert.Contains("request.Content.Headers.TryAddWithoutValidation(\"Content-Type\", \"application/json\");", cs);
        Assert.Contains("request.Headers.TryAddWithoutValidation(\"Authorization\", \"Bearer t0k\");", cs);
        Assert.Contains("fetch(\"https://api.test/users?q=a%20b\", { method: \"POST\", headers, body })", js);
    }

    [Fact]
    public void CodeViewModel_ReportsARequestThatCannotBeBuilt()
    {
        var r = new RequestDef { Url = "http://x.test" };
        r.Headers.Add(new() { Key = "Bad Name", Value = "1" });

        Assert.StartsWith("This request cannot be sent yet:", new CodeViewModel(r, null).Code);
    }

    [Fact]
    public void CodeViewModel_ReportsAnEmptyUrl()
    {
        Assert.Equal("This request cannot be sent yet: Enter a request URL.", new CodeViewModel(new RequestDef(), null).Code);
    }
}
