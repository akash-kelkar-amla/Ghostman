using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.Models;

namespace Ghostman.Core.Ai;

/// <summary>HTTP transport for Google's Gemini Interactions API (v1, ADR 0093).</summary>
public sealed class GeminiProvider : IAiProvider
{
    public const string DefaultModel = "gemini-4-hydrogen";
    public const string DefaultEndpoint = "https://generativelanguage.googleapis.com/v1/interactions";

    public static IReadOnlyList<string> SupportedModels { get; } =
    [
        "gemini-4-hydrogen",
        "gemini-4-argon",
        "gemini-4-neon",
        "gemini-4-carbon",
        "gemini-3.5-flash-lite",
    ];

    readonly HttpClient http;
    readonly string apiKey;
    readonly string defaultModel;
    readonly string endpoint;
    readonly Func<TimeSpan, CancellationToken, Task> delayAsync;

    public GeminiProvider(
        HttpClient httpClient,
        string apiKey,
        string? defaultModel = null,
        string endpoint = DefaultEndpoint,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.apiKey = apiKey?.Trim() ?? "";
        this.defaultModel = string.IsNullOrWhiteSpace(defaultModel) ? DefaultModel : defaultModel.Trim();
        this.endpoint = string.IsNullOrWhiteSpace(endpoint) ? DefaultEndpoint : endpoint.Trim();
        this.delayAsync = delayAsync ?? Task.Delay;
    }

    public AiProviderKind Kind => AiProviderKind.Gemini;
    public string DisplayName => "Google Gemini";
    public bool RequiresApiKey => true;
    public IReadOnlyList<string> DefaultModels => SupportedModels;

    public async Task<string> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Gemini API key is not configured. Add it in Settings > General > AI Provider, or set GEMINI_API_KEY.");

        var effectiveModel = string.IsNullOrWhiteSpace(request.Model) ? defaultModel : request.Model.Trim();
        var modelsToTry = new List<string> { effectiveModel };
        foreach (var candidate in SupportedModels)
        {
            if (!string.Equals(candidate, effectiveModel, StringComparison.OrdinalIgnoreCase))
                modelsToTry.Add(candidate);
        }

        for (var modelIndex = 0; modelIndex < modelsToTry.Count; modelIndex++)
        {
            var currentModel = modelsToTry[modelIndex];
            var maxAttempts = modelIndex == 0 ? 2 : 1;
            var payload = new JsonObject
            {
                ["model"] = currentModel,
                ["system_instruction"] = request.SystemInstruction,
                ["input"] = request.Prompt,
                ["store"] = false,
            };
            if (request.ResponseSchema != null)
                payload["response_format"] = request.ResponseSchema.DeepClone();
            var payloadJson = payload.ToJsonString();

            for (var attempt = 1; ; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(payloadJson, Encoding.UTF8, "application/json"),
                };
                req.Headers.Add("x-goog-api-key", apiKey);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

                using var res = await http.SendAsync(req, cancellationToken);
                var rawBody = await res.Content.ReadAsStringAsync(cancellationToken);

                if (res.IsSuccessStatusCode)
                    return ExtractOutputText(rawBody);

                var status = (int)res.StatusCode;
                if (status is 429 or 503 && attempt < maxAttempts)
                {
                    var delay = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromMilliseconds(300);
                    await delayAsync(delay, cancellationToken);
                    continue;
                }

                if (status is 429 or 503 && modelIndex < modelsToTry.Count - 1)
                    break;

                throw new InvalidOperationException($"Gemini API error ({status}): {AiPrompts.ExtractApiError(rawBody)}");
            }
        }

        throw new InvalidOperationException("Gemini API request failed across all fallback models.");
    }

    static string ExtractOutputText(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Gemini API returned an unexpected response without steps.");

        var sb = new StringBuilder();
        foreach (var step in steps.EnumerateArray())
        {
            if (!step.TryGetProperty("type", out var typeEl) || typeEl.GetString() != "model_output")
                continue;
            if (!step.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var part in content.EnumerateArray())
            {
                if (part.TryGetProperty("type", out var partType) && partType.GetString() == "text"
                    && part.TryGetProperty("text", out var textEl))
                {
                    var text = textEl.GetString();
                    if (!string.IsNullOrEmpty(text))
                    {
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(text);
                    }
                }
            }
        }

        var result = sb.ToString().Trim();
        if (string.IsNullOrEmpty(result))
            throw new InvalidOperationException("Gemini returned an empty response.");
        return result;
    }
}
