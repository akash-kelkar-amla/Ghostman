using System.Net;
using System.Text;
using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

/// <summary>#38: the response charset is honoured and a byte order mark is dropped.</summary>
public class ResponseDecodingTests
{
    class StubHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(response);
    }

    static async Task<ResponseResult> Receive(byte[] body, string contentType)
    {
        var content = new ByteArrayContent(body);
        content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        var ex = new RequestExecutor(new HttpClient(new StubHandler(new(HttpStatusCode.OK) { Content = content })));
        return await ex.ExecuteAsync(new RequestDef { Url = "http://x.test" }, null);
    }

    [Fact]
    public async Task ExecuteAsync_Latin1Charset_DecodesAccents()
    {
        var body = Encoding.Latin1.GetBytes("{\"name\":\"José\"}");

        var r = await Receive(body, "application/json; charset=iso-8859-1");

        Assert.Equal("{\"name\":\"José\"}", r.Body);
        Assert.Equal(body.Length, r.SizeBytes);
    }

    [Fact]
    public async Task ExecuteAsync_Utf8Bom_IsStripped()
    {
        var r = await Receive([0xEF, 0xBB, 0xBF, .. "{\"a\":\"bom\"}"u8], "application/json");

        Assert.Equal("{\"a\":\"bom\"}", r.Body);
    }

    [Theory]
    [InlineData(null, "José")]                  // no charset: UTF-8
    [InlineData("utf-8", "José")]
    [InlineData("\"UTF-8\"", "José")]           // quoted charset
    [InlineData("no-such-charset", "José")]     // unknown: UTF-8 fallback, no exception
    public void Decode_Utf8BytesWithCharset_FallsBackToUtf8(string? charset, string expected)
    {
        Assert.Equal(expected, RequestExecutor.Decode("José"u8.ToArray(), charset));
    }

    [Fact]
    public void Decode_Windows1252_UsesCodePage()
    {
        Assert.Equal("€5", RequestExecutor.Decode([0x80, (byte)'5'], "windows-1252"));
    }

    [Fact]
    public void Decode_Utf16BomOverridesCharset()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("hi")).ToArray();

        Assert.Equal("hi", RequestExecutor.Decode(bytes, "iso-8859-1"));
    }
}
