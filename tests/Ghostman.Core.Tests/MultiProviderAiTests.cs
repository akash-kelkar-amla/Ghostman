using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.Ai;
using Ghostman.Core.Models;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

public class MultiProviderAiTests
{
    sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string> RequestBodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (request.Content != null)
                RequestBodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
            else
                RequestBodies.Add("");
            return await handler(request);
        }
    }

    static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public void AiSettings_MigrateFromLegacyGemini_CopiesKeyAndModelWithoutOverwriting()
    {
        var settings = new RequestSettings
        {
            GeminiApiKey = "legacy-key",
            GeminiModel = "gemini-4-argon",
        };

        settings.Ai.MigrateFromLegacyGemini(settings);
        var gemini = settings.Ai.Get(AiProviderKind.Gemini);
        Assert.NotNull(gemini);
        Assert.Equal("legacy-key", gemini!.ApiKey);
        Assert.Equal("gemini-4-argon", gemini.Model);

        // Does not overwrite newer explicit values
        gemini.ApiKey = "new-key";
        settings.Ai.MigrateFromLegacyGemini(settings);
        Assert.Equal("new-key", gemini.ApiKey);
    }

    [Fact]
    public void Secrets_Transform_EncryptsProviderApiKeys()
    {
        var root = JsonNode.Parse("""
        {
          "Settings": {
            "GeminiApiKey": "legacy-gemini",
            "Ai": {
              "ActiveProvider": "OpenAi",
              "Providers": {
                "OpenAi": { "ApiKey": "sk-openai-123" },
                "Anthropic": { "ApiKey": "sk-ant-456" },
                "Ollama": { "ApiKey": "" }
              }
            }
          }
        }
        """)!.AsObject();

        var count = Secrets.Transform(root, v => $"enc:{v}");

        Assert.Equal(3, count);
        Assert.Equal("enc:legacy-gemini", root["Settings"]!["GeminiApiKey"]!.GetValue<string>());
        Assert.Equal("enc:sk-openai-123", root["Settings"]!["Ai"]!["Providers"]!["OpenAi"]!["ApiKey"]!.GetValue<string>());
        Assert.Equal("enc:sk-ant-456", root["Settings"]!["Ai"]!["Providers"]!["Anthropic"]!["ApiKey"]!.GetValue<string>());
        Assert.Equal("", root["Settings"]!["Ai"]!["Providers"]!["Ollama"]!["ApiKey"]!.GetValue<string>());
    }

    [Fact]
    public async Task OpenAiCompatibleProvider_SendsChatCompletionAndExtractsText()
    {
        var handler = new StubHandler(_ => Task.FromResult(JsonResponse(
            HttpStatusCode.OK,
            """{"choices":[{"message":{"content":"Hello from OpenAI"}}]}""")));
        using var http = new HttpClient(handler);
        var provider = new OpenAiCompatibleProvider(
            AiProviderKind.OpenAi,
            "OpenAI",
            http,
            "sk-test",
            "https://api.openai.com/v1/",
            "gpt-4o-mini",
            requiresApiKey: true,
            OpenAiCompatibleProvider.DefaultOpenAiModels);

        var result = await provider.CompleteAsync(new AiCompletionRequest("sys", "user prompt"));

        Assert.Equal("Hello from OpenAI", result);
        Assert.Single(handler.Requests);
        Assert.Equal("https://api.openai.com/v1/chat/completions", handler.Requests[0].RequestUri!.ToString());
        Assert.Equal("Bearer", handler.Requests[0].Headers.Authorization?.Scheme);
        Assert.Equal("sk-test", handler.Requests[0].Headers.Authorization?.Parameter);

        using var doc = JsonDocument.Parse(handler.RequestBodies[0]);
        Assert.Equal("gpt-4o-mini", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("messages").GetArrayLength());
    }

    [Fact]
    public async Task OpenAiCompatibleProvider_OllamaWorksWithoutApiKey()
    {
        var handler = new StubHandler(_ => Task.FromResult(JsonResponse(
            HttpStatusCode.OK,
            """{"choices":[{"message":{"content":"Local response"}}]}""")));
        using var http = new HttpClient(handler);
        var settings = new RequestSettings();
        settings.Ai.ActiveProvider = AiProviderKind.Ollama;
        var factory = new AiProviderFactory(http);
        var provider = factory.Create(AiProviderKind.Ollama, settings);

        var result = await provider.CompleteAsync(new AiCompletionRequest("sys", "hi"));

        Assert.Equal("Local response", result);
        Assert.Null(handler.Requests[0].Headers.Authorization);
        Assert.Equal("http://localhost:11434/v1/chat/completions", handler.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task AnthropicProvider_SendsMessagesPayloadWithRequiredHeaders()
    {
        var handler = new StubHandler(_ => Task.FromResult(JsonResponse(
            HttpStatusCode.OK,
            """{"content":[{"type":"text","text":"First line"},{"type":"text","text":"Second line"}]}""")));
        using var http = new HttpClient(handler);
        var provider = new AnthropicProvider(http, "sk-ant-key");

        var result = await provider.CompleteAsync(new AiCompletionRequest("system rules", "explain"));

        Assert.Equal("First line" + Environment.NewLine + "Second line", result);
        Assert.Equal(AnthropicProvider.DefaultEndpoint, handler.Requests[0].RequestUri!.ToString());
        Assert.Equal("sk-ant-key", handler.Requests[0].Headers.GetValues("x-api-key").Single());
        Assert.Equal(AnthropicProvider.ApiVersion, handler.Requests[0].Headers.GetValues("anthropic-version").Single());

        using var doc = JsonDocument.Parse(handler.RequestBodies[0]);
        Assert.Equal("system rules", doc.RootElement.GetProperty("system").GetString());
        Assert.Equal(AnthropicProvider.DefaultModel, doc.RootElement.GetProperty("model").GetString());
    }

    [Fact]
    public async Task GeminiProvider_FallsBackToNextModelOnRateLimit()
    {
        var attempt = 0;
        var handler = new StubHandler(_ =>
        {
            attempt++;
            if (attempt <= 2)
                return Task.FromResult(JsonResponse(HttpStatusCode.TooManyRequests, """{"error":{"message":"rate limited"}}"""));
            return Task.FromResult(JsonResponse(
                HttpStatusCode.OK,
                """{"steps":[{"type":"model_output","content":[{"type":"text","text":"Fallback OK"}]}]}"""));
        });
        using var http = new HttpClient(handler);
        var provider = new GeminiProvider(http, "gem-key", delayAsync: (_, _) => Task.CompletedTask);

        var result = await provider.CompleteAsync(new AiCompletionRequest("sys", "hi"));

        Assert.Equal("Fallback OK", result);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public void AiProviderFactory_ResolvesKeysFromSettingsLegacyAndEnv()
    {
        using var http = new HttpClient();
        var env = new Dictionary<string, string?>
        {
            ["GEMINI_API_KEY"] = "env-gem",
            ["OPENAI_API_KEY"] = "env-oai",
            ["ANTHROPIC_API_KEY"] = "env-ant",
        };
        var factory = new AiProviderFactory(http, name => env.GetValueOrDefault(name));

        var settings = new RequestSettings { GeminiApiKey = "legacy-gem" };
        Assert.Equal("legacy-gem", factory.ResolveApiKey(AiProviderKind.Gemini, settings));
        Assert.Equal("env-oai", factory.ResolveApiKey(AiProviderKind.OpenAi, settings));
        Assert.Equal("env-ant", factory.ResolveApiKey(AiProviderKind.Anthropic, settings));

        settings.Ai.GetOrCreate(AiProviderKind.OpenAi).ApiKey = "cfg-oai";
        Assert.Equal("cfg-oai", factory.ResolveApiKey(AiProviderKind.OpenAi, settings));
    }

    [Fact]
    public async Task AiClient_BuildRequestFromPrompt_ParsesFencedJson()
    {
        var handler = new StubHandler(_ => Task.FromResult(JsonResponse(
            HttpStatusCode.OK,
            """{"choices":[{"message":{"content":"```json\n{\"name\":\"Get User\",\"method\":\"get\",\"url\":\"https://api.example.com/users/1\",\"headers\":[{\"key\":\"Accept\",\"value\":\"application/json\"}],\"body\":\"\",\"rawLanguage\":\"Auto\"}\n```"}}]}""")));
        using var http = new HttpClient(handler);
        var factory = new AiProviderFactory(http);
        var client = new AiClient(factory);
        var settings = new RequestSettings();
        settings.Ai.ActiveProvider = AiProviderKind.OpenAi;
        settings.Ai.GetOrCreate(AiProviderKind.OpenAi).ApiKey = "sk-test";

        var req = await client.BuildRequestFromPromptAsync("fetch user 1", settings);

        Assert.Equal("Get User", req.Name);
        Assert.Equal("GET", req.Method);
        Assert.Equal("https://api.example.com/users/1", req.Url);
        Assert.Single(req.Headers);
        Assert.Equal(("Accept", "application/json"), req.Headers[0]);
    }
}
