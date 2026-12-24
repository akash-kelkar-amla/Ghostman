using System.Net;
using System.Text;
using System.Text.Json;
using Ghostman.Core.Ai;
using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Core.Tests;

public class AiTestGeneratorTests
{
    sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
            Bodies.Add(body);
            return respond(request, body);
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
    public async Task GenerateRequestTestsAsync_without_response_redacts_sensitive_headers_and_tokens()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(InteractionJson("```javascript\ngm.test('status 200', function () { gm.expect(gm.response.status).to.equal(200); });\n```"), Encoding.UTF8, "application/json"),
        });
        var client = new AiClient(new AiProviderFactory(new HttpClient(handler)));

        var req = new RequestDef
        {
            Name = "Get Profile",
            Method = "GET",
            Url = "https://api.example.com/profile",
            Headers =
            [
                new KeyValue("Authorization", "Bearer super-secret-jwt-token"),
                new KeyValue("Accept", "application/json"),
            ],
            Body = "{\"token\":\"ghp_1234567890abcdefghijklmnopqrstuvwxyz\"}",
        };

        var result = await client.GenerateRequestTestsAsync(req, response: null, "Check status 200", new RequestSettings { GeminiApiKey = "api-key" });

        Assert.Equal("gm.test('status 200', function () { gm.expect(gm.response.status).to.equal(200); });", result);
        var sentBody = Assert.Single(handler.Bodies);
        Assert.DoesNotContain("super-secret-jwt-token", sentBody);
        Assert.DoesNotContain("ghp_1234567890abcdefghijklmnopqrstuvwxyz", sentBody);
        Assert.Contains("[redacted]", sentBody);
        Assert.Contains("Check status 200", sentBody);
        Assert.Contains("gm.response.code", sentBody);
        Assert.Contains("gm.response.responseTime", sentBody);
        Assert.Contains("gm.response.headers.get", sentBody);
    }

    [Fact]
    public async Task GenerateRequestTestsAsync_with_saved_response_includes_response_context()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(InteractionJson("gm.test('has id', function () { gm.expect(gm.response.json()).to.have.property('id'); });"), Encoding.UTF8, "application/json"),
        });
        var client = new AiClient(new AiProviderFactory(new HttpClient(handler)));
        var req = new RequestDef { Name = "Get User", Method = "GET", Url = "https://api.example.com/users/1" };
        var res = new ResponseResult(200, "OK", 42, 18, "Content-Type: application/json", "{\"id\":1}", null);

        var script = await client.GenerateRequestTestsAsync(req, res, "Assert id field", new RequestSettings { GeminiApiKey = "api-key" });

        Assert.Contains("gm.test('has id'", script);
        var sentBody = Assert.Single(handler.Bodies);
        Assert.Contains("200 OK", sentBody);
        Assert.Contains("Assert id field", sentBody);
    }

    [Fact]
    public async Task TestSuiteGenerator_MissingOnly_skips_existing_and_generates_missing()
    {
        var calls = 0;
        var handler = new StubHandler((_, _) =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(InteractionJson($"gm.test('t{calls}', function () {{}});"), Encoding.UTF8, "application/json"),
            };
        });
        var generator = new TestSuiteGenerator(new AiClient(new AiProviderFactory(new HttpClient(handler))));

        var col = new Collection { Name = "Users" };
        var r1 = new RequestDef { Name = "Existing", Method = "GET", Url = "/existing", PostResponseScript = "gm.test('keep', function () {});" };
        var r2 = new RequestDef { Name = "Missing", Method = "POST", Url = "/missing" };
        col.Requests.Add(r1);
        col.Requests.Add(r2);

        var reported = new List<TestGenerationProgress>();
        var progress = new Progress<TestGenerationProgress>(p => reported.Add(p));

        var result = await generator.GenerateForCollectionAsync(col, TestGenerationMode.MissingOnly, null, new RequestSettings { GeminiApiKey = "api-key" }, progress: progress);

        Assert.Equal(1, result.GeneratedCount);
        Assert.Equal(1, result.SkippedCount);
        Assert.Empty(result.Errors);
        Assert.Equal("gm.test('keep', function () {});", r1.PostResponseScript);
        Assert.Equal("gm.test('t1', function () {});", r2.PostResponseScript);
    }

    [Fact]
    public async Task TestSuiteGenerator_AppendToExisting_appends_without_overwriting()
    {
        var handler = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(InteractionJson("gm.test('new', function () {});"), Encoding.UTF8, "application/json"),
        });
        var generator = new TestSuiteGenerator(new AiClient(new AiProviderFactory(new HttpClient(handler))));

        var req = new RequestDef { Name = "R1", Method = "GET", Url = "/r1", PostResponseScript = "gm.test('old', function () {});" };
        var result = await generator.GenerateForRequestsAsync([req], TestGenerationMode.AppendToExisting, null, new RequestSettings { GeminiApiKey = "api-key" });

        Assert.Equal(1, result.GeneratedCount);
        Assert.Contains("gm.test('old'", req.PostResponseScript);
        Assert.Contains("gm.test('new'", req.PostResponseScript);
    }

    [Fact]
    public async Task TestSuiteGenerator_RegenerateAll_retains_partial_success_on_error()
    {
        var calls = 0;
        var handler = new StubHandler((_, _) =>
        {
            calls++;
            if (calls == 2)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("{\"error\":{\"message\":\"Bad request\"}}", Encoding.UTF8, "application/json"),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(InteractionJson($"gm.test('ok{calls}', function () {{}});"), Encoding.UTF8, "application/json"),
            };
        });
        var generator = new TestSuiteGenerator(new AiClient(new AiProviderFactory(new HttpClient(handler))));

        var col = new Collection { Name = "API" };
        var folder = col.AddFolder("V1");
        var r1 = new RequestDef { Name = "First", FolderId = folder.Id, Method = "GET", Url = "/1", PostResponseScript = "old" };
        var r2 = new RequestDef { Name = "Second", FolderId = folder.Id, Method = "GET", Url = "/2", PostResponseScript = "keep-on-error" };
        col.Requests.Add(r1);
        col.Requests.Add(r2);

        var result = await generator.GenerateForFolderAsync(col, folder, TestGenerationMode.RegenerateAll, null, new RequestSettings { GeminiApiKey = "api-key" });

        Assert.Equal(1, result.GeneratedCount);
        Assert.Equal(0, result.SkippedCount);
        Assert.Single(result.Errors);
        Assert.Equal("gm.test('ok1', function () {});", r1.PostResponseScript);
        Assert.Equal("keep-on-error", r2.PostResponseScript);
    }

    [Fact]
    public async Task TestSuiteGenerator_propagates_cancellation()
    {
        var cts = new CancellationTokenSource();
        cts.Cancel();
        var generator = new TestSuiteGenerator(new AiClient(new AiProviderFactory(new HttpClient(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK))))));
        var req = new RequestDef { Name = "R1", Method = "GET", Url = "/r1" };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            generator.GenerateForRequestsAsync([req], TestGenerationMode.RegenerateAll, null, new RequestSettings { GeminiApiKey = "api-key" }, cancellationToken: cts.Token));
    }
}
