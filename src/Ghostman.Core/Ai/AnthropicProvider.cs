using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.Models;

namespace Ghostman.Core.Ai;

/// <summary>HTTP transport for Anthropic's Messages API (/v1/messages, ADR 0093).</summary>
public sealed class AnthropicProvider : IAiProvider
{
    public const string DefaultEndpoint = "https://api.anthropic.com/v1/messages";
    public const string DefaultModel = "claude-sonnet-4-20250514";
    public const string ApiVersion = "2023-06-01";
    const int DefaultMaxTokens = 4096;

    public static IReadOnlyList<string> SupportedModels { get; } =
    [
        "claude-sonnet-4-20250514",
        "claude-3-5-sonnet-20241022",
        "claude-3-5-haiku-20241022",
        "claude-opus-4-20250514",
    ];

    readonly HttpClient http;
    readonly string apiKey;
    readonly string defaultModel;
    readonly string endpoint;

    public AnthropicProvider(
        HttpClient httpClient,
        string apiKey,
        string? defaultModel = null,
        string? endpoint = null)
    {
        http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.apiKey = apiKey?.Trim() ?? "";
        this.defaultModel = string.IsNullOrWhiteSpace(defaultModel) ? DefaultModel : defaultModel.Trim();
        this.endpoint = string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint.Trim();
    }

    public AiProviderKind Kind => AiProviderKind.Anthropic;
    public string DisplayName => "Anthropic Claude";
    public bool RequiresApiKey => true;
    public IReadOnlyList<string> DefaultModels => SupportedModels;

    public async Task<string> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Anthropic API key is not configured. Add it in Settings > General > AI Provider, or set ANTHROPIC_API_KEY.");

        var model = string.IsNullOrWhiteSpace(request.Model) ? defaultModel : request.Model.Trim();
        var payload = new JsonObject
        {
            ["model"] = model,
            ["max_tokens"] = DefaultMaxTokens,
            ["system"] = request.SystemInstruction,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "user", ["content"] = request.Prompt }),
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.Add("anthropic-version", ApiVersion);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var res = await http.SendAsync(req, cancellationToken);
        var rawBody = await res.Content.ReadAsStringAsync(cancellationToken);

        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException($"Anthropic API error ({(int)res.StatusCode}): {AiPrompts.ExtractApiError(rawBody)}");

        return ExtractOutputText(rawBody);
    }

    internal static string ExtractOutputText(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Anthropic returned an unexpected response without content.");

        var sb = new StringBuilder();
        foreach (var block in content.EnumerateArray())
        {
            if (block.TryGetProperty("type", out var typeEl) && typeEl.GetString() == "text"
                && block.TryGetProperty("text", out var textEl))
            {
                var text = textEl.GetString();
                if (!string.IsNullOrEmpty(text))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(text);
                }
            }
        }

        var result = sb.ToString().Trim();
        if (string.IsNullOrEmpty(result))
            throw new InvalidOperationException("Anthropic returned an empty response.");
        return result;
    }
}
