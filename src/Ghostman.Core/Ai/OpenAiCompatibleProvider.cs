using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.Models;

namespace Ghostman.Core.Ai;

/// <summary>
/// HTTP transport for OpenAI Chat Completions compatible endpoints (/v1/chat/completions):
/// covers OpenAI, Ollama, OpenRouter, Groq, DeepSeek, LM Studio, and vLLM (ADR 0093).
/// </summary>
public sealed class OpenAiCompatibleProvider : IAiProvider
{
    public const string DefaultOpenAiBaseUrl = "https://api.openai.com/v1";
    public const string DefaultOllamaBaseUrl = "http://localhost:11434/v1";
    public const string DefaultOpenAiModel = "gpt-4o-mini";
    public const string DefaultOllamaModel = "llama3.2";

    public static IReadOnlyList<string> DefaultOpenAiModels { get; } =
    [
        "gpt-4o-mini",
        "gpt-4o",
        "gpt-4.1-mini",
        "gpt-4.1",
        "o4-mini",
    ];

    public static IReadOnlyList<string> DefaultOllamaModels { get; } =
    [
        "llama3.2",
        "qwen2.5-coder",
        "mistral",
        "codellama",
        "deepseek-coder-v2",
    ];

    readonly HttpClient http;
    readonly string apiKey;
    readonly string defaultModel;
    readonly string endpoint;

    public OpenAiCompatibleProvider(
        AiProviderKind kind,
        string displayName,
        HttpClient httpClient,
        string apiKey,
        string? baseUrl,
        string? defaultModel,
        bool requiresApiKey,
        IReadOnlyList<string> defaultModels)
    {
        Kind = kind;
        DisplayName = displayName;
        RequiresApiKey = requiresApiKey;
        DefaultModels = defaultModels;
        http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.apiKey = apiKey?.Trim() ?? "";
        this.defaultModel = string.IsNullOrWhiteSpace(defaultModel) ? (defaultModels.FirstOrDefault() ?? "") : defaultModel.Trim();
        endpoint = NormalizeEndpoint(baseUrl);
    }

    public AiProviderKind Kind { get; }
    public string DisplayName { get; }
    public bool RequiresApiKey { get; }
    public IReadOnlyList<string> DefaultModels { get; }

    public async Task<string> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (RequiresApiKey && string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException($"{DisplayName} API key is not configured. Add it in Settings > General > AI Provider.");
        if (string.IsNullOrWhiteSpace(endpoint))
            throw new InvalidOperationException($"{DisplayName} base URL is not configured. Set it in Settings > General > AI Provider.");

        var model = string.IsNullOrWhiteSpace(request.Model) ? defaultModel : request.Model.Trim();
        if (string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException($"{DisplayName} model is not configured. Set a model name in Settings > General > AI Provider.");

        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = request.SystemInstruction },
                new JsonObject { ["role"] = "user", ["content"] = request.Prompt }),
        };

        if (request.ResponseSchema != null)
        {
            payload["response_format"] = new JsonObject
            {
                ["type"] = "json_object",
            };
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var res = await http.SendAsync(req, cancellationToken);
        var rawBody = await res.Content.ReadAsStringAsync(cancellationToken);

        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException($"{DisplayName} API error ({(int)res.StatusCode}): {AiPrompts.ExtractApiError(rawBody)}");

        return ExtractOutputText(rawBody, DisplayName);
    }

    internal static string NormalizeEndpoint(string? baseUrl)
    {
        var trimmed = baseUrl?.Trim().TrimEnd('/') ?? "";
        if (string.IsNullOrEmpty(trimmed)) return "";
        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            return trimmed;
        return $"{trimmed}/chat/completions";
    }

    internal static string ExtractOutputText(string json, string displayName)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            throw new InvalidOperationException($"{displayName} returned an unexpected response without choices.");

        var first = choices[0];
        if (!first.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content))
            throw new InvalidOperationException($"{displayName} returned a choice without message content.");

        var text = content.GetString()?.Trim();
        if (string.IsNullOrEmpty(text))
            throw new InvalidOperationException($"{displayName} returned an empty response.");
        return text;
    }
}
