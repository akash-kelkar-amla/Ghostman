using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Ghostman.Core.Models;

namespace Ghostman.Core.Ai;

/// <summary>HTTP transport for Google's Gemini Interactions API (v1, ADR 0093).</summary>
public sealed class GeminiProvider : IAiProvider
{
    readonly HttpClient http;
    readonly string apiKey;
    readonly string defaultModel;
    readonly string endpoint;
    readonly Func<TimeSpan, CancellationToken, Task> delayAsync;

    public GeminiProvider(
        HttpClient httpClient,
        string apiKey,
        string? defaultModel = null,
        string endpoint = GeminiClient.DefaultEndpoint,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.apiKey = apiKey?.Trim() ?? "";
        this.defaultModel = string.IsNullOrWhiteSpace(defaultModel) ? GeminiClient.DefaultModel : defaultModel.Trim();
        this.endpoint = string.IsNullOrWhiteSpace(endpoint) ? GeminiClient.DefaultEndpoint : endpoint.Trim();
        this.delayAsync = delayAsync ?? Task.Delay;
    }

    public AiProviderKind Kind => AiProviderKind.Gemini;
    public string DisplayName => "Google Gemini";
    public bool RequiresApiKey => true;
    public IReadOnlyList<string> DefaultModels => GeminiClient.SupportedModels;

    public async Task<string> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Gemini API key is not configured. Add it in Settings > General > AI Provider, or set GEMINI_API_KEY.");

        var effectiveModel = string.IsNullOrWhiteSpace(request.Model) ? defaultModel : request.Model.Trim();
        var modelsToTry = new List<string> { effectiveModel };
        foreach (var candidate in GeminiClient.SupportedModels)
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
                    return GeminiClient.ExtractOutputText(rawBody);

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
}
