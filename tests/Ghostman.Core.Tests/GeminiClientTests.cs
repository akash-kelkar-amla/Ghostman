using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.Ai;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;

namespace Ghostman.Core.Tests;

public class GeminiClientTests
{
    sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public string LastBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
            return respond(request, LastBody);
        }
    }

    static string InteractionJson(string text) => JsonSerializer.Serialize(new
    {
        id = "v1_test",
        status = "completed",
        steps = new[]
        {
            new
            {
                type = "model_output",
                content = new[] { new { type = "text", text } },
            },
        },
    });

    [Fact]
    public void ResolveApiKey_prefers_settings_and_falls_back_to_env()
    {
        var settings = new RequestSettings { GeminiApiKey = "  from-settings  " };
        Assert.Equal("from-settings", GeminiClient.ResolveApiKey(settings, _ => "from-env"));

        settings.GeminiApiKey = "  ";
        Assert.Equal("from-env", GeminiClient.ResolveApiKey(settings, name => name == "GEMINI_API_KEY" ? " from-env " : null));
    }

    [Fact]
    public async Task ExplainResponseAsync_sends_v1_interaction_and_redacts_sensitive_headers()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(InteractionJson("401 means your token expired."), Encoding.UTF8, "application/json"),
        });
        var client = new GeminiClient(new HttpClient(handler));
        var req = new RequestDef
        {
            Method = "GET",
            Url = "https://api.example.com/me",
            Headers = [new KeyValue { Key = "Authorization", Value = "Bearer super-secret-token", Enabled = true }],
        };
        var res = new ResponseResult(401, "Unauthorized", 42, 25, "Content-Type: application/json", "{\"error\":\"expired\"}", null);

        var explanation = await client.ExplainResponseAsync(req, res, "Why did this fail?", "test-key");

        Assert.Equal("401 means your token expired.", explanation);
        Assert.NotNull(handler.LastRequest);
        Assert.Equal(GeminiClient.DefaultEndpoint, handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal("test-key", handler.LastRequest.Headers.GetValues("x-goog-api-key").Single());
        Assert.DoesNotContain("super-secret-token", handler.LastBody);
        Assert.Contains("[redacted]", handler.LastBody);
        Assert.Contains("Why did this fail?", handler.LastBody);
    }

    [Fact]
    public async Task ExplainResponseAsync_redacts_tokens_in_url_bodies_and_other_headers()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(InteractionJson("ok"), Encoding.UTF8, "application/json"),
        });
        var client = new GeminiClient(new HttpClient(handler));
        var req = new RequestDef
        {
            Method = "POST",
            Url = "https://api.example.com/login?api_key=query-secret-123",
            Headers = [new KeyValue { Key = "X-Custom", Value = "Bearer custom-header-secret", Enabled = true }],
            Body = "{\"username\":\"ada\",\"password\":\"body-password-123\"}",
        };
        var res = new ResponseResult(200, "OK", 42, 25,
            "Content-Type: application/json\nX-Session: sid=response-header-secret",
            "{\"access_token\":\"response-token-123\",\"user\":\"ada\"}", null);

        await client.ExplainResponseAsync(req, res, null, "test-key");
        await client.GenerateTestsAsync(req, res, "test-key");

        foreach (var secret in new[] { "query-secret-123", "custom-header-secret", "body-password-123", "response-header-secret", "response-token-123" })
            Assert.DoesNotContain(secret, handler.LastBody);
        Assert.Contains("api.example.com/login", handler.LastBody);
        Assert.Contains("ada", handler.LastBody);
    }

    [Fact]
    public async Task GenerateTestsAsync_strips_markdown_fences()
    {
        var fenced = "```javascript\ngm.test('status 200', function () {\n  gm.expect(gm.response.status).to.equal(200);\n});\n```";
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(InteractionJson(fenced), Encoding.UTF8, "application/json"),
        });
        var client = new GeminiClient(new HttpClient(handler));
        var req = new RequestDef { Method = "GET", Url = "https://api.example.com/ok" };
        var res = new ResponseResult(200, "OK", 15, 2, "", "{}", null);

        var code = await client.GenerateTestsAsync(req, res, "test-key");

        Assert.StartsWith("gm.test(", code);
        Assert.DoesNotContain("```", code);
    }

    [Fact]
    public async Task BuildRequestFromPromptAsync_sends_response_format_and_parses_request()
    {
        var structured = JsonSerializer.Serialize(new
        {
            name = "Create user",
            method = "post",
            url = "https://api.example.com/users",
            headers = new[] { new { key = "Content-Type", value = "application/json" } },
            body = "{\"name\":\"Ada\"}",
            rawLanguage = "Json",
        });
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(InteractionJson(structured), Encoding.UTF8, "application/json"),
        });
        var client = new GeminiClient(new HttpClient(handler));

        var built = await client.BuildRequestFromPromptAsync("Create a user named Ada", "test-key");

        Assert.Equal("Create user", built.Name);
        Assert.Equal("POST", built.Method);
        Assert.Equal("https://api.example.com/users", built.Url);
        Assert.Single(built.Headers);
        Assert.Equal(("Content-Type", "application/json"), built.Headers[0]);
        Assert.Equal("{\"name\":\"Ada\"}", built.Body);
        Assert.Equal(RawLanguage.Json, built.RawLanguage);

        var sent = JsonNode.Parse(handler.LastBody)!.AsObject();
        Assert.NotNull(sent["response_format"]);
        Assert.False(sent["store"]!.GetValue<bool>());
    }

    [Fact]
    public async Task SendInteractionAsync_surfaces_api_error_message()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("{\"error\":{\"message\":\"API key not valid.\"}}", Encoding.UTF8, "application/json"),
        });
        var client = new GeminiClient(new HttpClient(handler));
        var req = new RequestDef { Method = "GET", Url = "https://api.example.com" };
        var res = new ResponseResult(200, "OK", 10, 2, "", "{}", null);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ExplainResponseAsync(req, res, null, "bad-key"));

        Assert.Contains("400", ex.Message);
        Assert.Contains("API key not valid.", ex.Message);
    }

    [Fact]
    public void Secrets_encrypts_and_decrypts_gemini_api_key()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var cipher = new SecretCipher(key);
        var root = JsonNode.Parse("""{"Settings":{"GeminiApiKey":"AIza-test-secret"}}""")!.AsObject();

        var encryptedCount = Secrets.Transform(root, cipher.Protect);
        Assert.Equal(1, encryptedCount);
        var protectedVal = root["Settings"]!["GeminiApiKey"]!.GetValue<string>();
        Assert.StartsWith("v1:", protectedVal);

        Secrets.Transform(root, v => cipher.Unprotect(v) ?? "");
        Assert.Equal("AIza-test-secret", root["Settings"]!["GeminiApiKey"]!.GetValue<string>());
    }

    sealed class TrackingHandler : HttpMessageHandler
    {
        public bool Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void Dispose_does_not_dispose_injected_httpClient()
    {
        using var handler = new TrackingHandler();
        using var sharedHttp = new HttpClient(handler);
        var client = new GeminiClient(sharedHttp);

        client.Dispose();

        Assert.False(handler.Disposed);
    }

    [Fact]
    public async Task Dispose_disposes_owned_httpClient_when_none_injected()
    {
        var client = new GeminiClient();
        client.Dispose();

        var req = new RequestDef { Method = "GET", Url = "https://api.example.com" };
        var res = new ResponseResult(200, "OK", 10, 2, "", "{}", null);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.ExplainResponseAsync(req, res, null, "test-key"));
    }
}
