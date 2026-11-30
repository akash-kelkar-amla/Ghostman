using System.Net;
using System.Net.Sockets;
using System.Text;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Postman;

namespace Ghostman.Tests;

/// <summary>Failures are told in plain words, with the framework's text kept aside (#59).</summary>
public class ErrorMessageTests
{
    [Fact]
    public async Task Https_to_a_plain_http_server_names_the_cause_and_keeps_the_framework_text()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            _ = await stream.ReadAsync(new byte[4096]);   // the TLS hello, whatever arrived of it
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
        });

        var r = await new RequestExecutor().ExecuteAsync(new RequestDef { Url = $"https://127.0.0.1:{port}/echo" }, null,
            new RequestSettings { TimeoutSeconds = 10 });
        await server;

        Assert.Equal("Could not make a secure (HTTPS) connection: the server may not speak TLS on this port. Try http:// instead.", r.Error);
        Assert.NotNull(r.ErrorDetail);
        Assert.Contains("SSL", r.ErrorDetail);   // the framework's own text, for the tooltip
    }

    [Fact]
    public async Task Other_failures_keep_their_readable_text()
    {
        var ex = new RequestExecutor(new HttpClient(new Throwing(new HttpRequestException("No such host is known."))));

        var r = await ex.ExecuteAsync(new RequestDef { Url = "http://x.test" }, null);

        Assert.Equal("No such host is known.", r.Error);
    }

    [Fact]
    public async Task A_certificate_failure_keeps_its_own_readable_text()
    {
        var cert = new System.Security.Authentication.AuthenticationException("The remote certificate is invalid because of errors in the certificate chain: UntrustedRoot");
        var ex = new RequestExecutor(new HttpClient(new Throwing(new HttpRequestException(HttpRequestError.SecureConnectionError, "The SSL connection could not be established, see inner exception.", cert))));

        var r = await ex.ExecuteAsync(new RequestDef { Url = "https://x.test" }, null);

        Assert.Equal(cert.Message, r.Error);
    }

    [Theory]
    [InlineData("collection")]
    [InlineData("environment")]
    public void Truncated_json_import_says_so_without_parser_internals(string kind)
    {
        var json = "{\n  \"info\": { \"name\": \"Cut\" },\n  \"item\": [";

        var e = Assert.Throws<PostmanFormatException>(() =>
        {
            if (kind == "collection") PostmanImporter.Import(json); else PostmanEnvironment.Import(json);
        });

        Assert.StartsWith("The file is not valid JSON (near line 3)", e.Message);
        Assert.Contains("cut off", e.Message);
        Assert.DoesNotContain("BytePosition", e.Message);
        Assert.IsAssignableFrom<System.Text.Json.JsonException>(e.InnerException);
    }

    class Throwing(Exception e) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => throw e;
    }
}
