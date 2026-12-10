using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Security;

namespace Ghostman.Core.Ai;

/// <summary>Structured request definition produced by Gemini from a natural-language prompt.</summary>
public sealed record GeneratedRequest(
    string Name,
    string Method,
    string Url,
    IReadOnlyList<(string Key, string Value)> Headers,
    string Body,
    RawLanguage RawLanguage);

/// <summary>
/// Calls the Gemini Interactions API (v1) to explain HTTP responses, generate Ghostman post-response tests,
/// and build structured HTTP requests from natural-language prompts.
/// </summary>
public sealed class GeminiClient : IDisposable
{
    public const string DefaultModel = "gemini-4-hydrogen";
    public const string DefaultEndpoint = "https://generativelanguage.googleapis.com/v1/interactions";
    const int MaxBodyPreviewChars = 24_000;

    public static IReadOnlyList<string> SupportedModels { get; } =
    [
        "gemini-4-hydrogen",
        "gemini-4-argon",
        "gemini-4-neon",
        "gemini-4-carbon",
        "gemini-3.5-flash-lite",
    ];

    static readonly HashSet<string> SensitiveHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "X-Api-Key", "X-Goog-Api-Key", "Api-Key", "X-Auth-Token",
    };

    readonly HttpClient http;
    readonly bool ownsHttp;
    readonly string endpoint;

    public GeminiClient(HttpClient? httpClient = null, string endpoint = DefaultEndpoint)
    {
        ownsHttp = httpClient == null;
        http = httpClient ?? new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        this.endpoint = endpoint;
    }

    public void Dispose()
    {
        if (ownsHttp) http.Dispose();
    }

    /// <summary>Returns the configured API key from settings, or falls back to the GEMINI_API_KEY environment variable.</summary>
    public static string ResolveApiKey(RequestSettings? settings, Func<string, string?>? getEnv = null)
    {
        var configured = settings?.GeminiApiKey?.Trim();
        if (!string.IsNullOrEmpty(configured)) return configured;
        var env = (getEnv ?? Environment.GetEnvironmentVariable)("GEMINI_API_KEY")?.Trim();
        return env ?? "";
    }

    /// <summary>Explains an HTTP response (status, headers, body, errors) and optionally answers a specific question.</summary>
    public async Task<string> ExplainResponseAsync(
        RequestDef request,
        ResponseResult response,
        string? question,
        string apiKey,
        string model = DefaultModel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);

        var systemInstruction =
            "You are an expert API debugging assistant inside Ghostman (an HTTP client). " +
            "Explain the HTTP response clearly and concisely. If the status is 4xx/5xx or an error occurred, " +
            "identify the likely root cause and give concrete steps to fix the request. Keep formatting clean plain text or light markdown.";

        var prompt = new StringBuilder();
        prompt.AppendLine(FormatContext(request, response));
        if (!string.IsNullOrWhiteSpace(question))
        {
            prompt.AppendLine();
            prompt.Append("User question: ").AppendLine(question.Trim());
        }
        else
        {
            prompt.AppendLine();
            prompt.AppendLine("Explain this response, highlight any issues or notable headers/fields, and suggest next steps if anything failed.");
        }

        return await SendInteractionAsync(apiKey, model, systemInstruction, prompt.ToString(), responseFormat: null, cancellationToken);
    }

    /// <summary>Generates Ghostman Post-response JavaScript tests (gm.test / gm.expect) for the given response.</summary>
    public async Task<string> GenerateTestsAsync(
        RequestDef request,
        ResponseResult response,
        string apiKey,
        string model = DefaultModel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);

        var systemInstruction =
            "You are an API test generator for Ghostman. Generate concise, practical JavaScript post-response tests. " +
            "Use ONLY Ghostman's script API: gm.test(name, function () { ... }), gm.expect(actual).to.equal(expected), " +
            "gm.expect(actual).to.be.below(n), gm.expect(actual).to.include(sub), gm.expect(actual).to.have.property(key), " +
            "gm.response.status, gm.response.timeMs, gm.response.headers, gm.response.text(), gm.response.json(). " +
            "Output ONLY raw JavaScript code with no markdown fences and no surrounding prose.";

        var prompt = FormatContext(request, response) +
            "\n\nGenerate 3 to 5 meaningful gm.test(...) assertions covering status code, key response headers/structure, and important payload fields.";

        var raw = await SendInteractionAsync(apiKey, model, systemInstruction, prompt, responseFormat: null, cancellationToken);
        return StripCodeFences(raw);
    }

    /// <summary>Builds a structured HTTP request from a natural-language description or API doc snippet.</summary>
    public async Task<GeneratedRequest> BuildRequestFromPromptAsync(
        string prompt,
        string apiKey,
        string model = DefaultModel,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Describe the HTTP request you want to build.", nameof(prompt));

        var systemInstruction =
            "You convert natural-language descriptions or API documentation snippets into a concrete HTTP request. " +
            "Use realistic placeholder URLs or {{variable}} placeholders when details are omitted. " +
            "Set rawLanguage to Json when the body is JSON, Xml for XML, Html for HTML, JavaScript for JS, Text for plain text, or Auto otherwise.";

        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["name"] = new JsonObject { ["type"] = "string" },
                ["method"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray("GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS"),
                },
                ["url"] = new JsonObject { ["type"] = "string" },
                ["headers"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject
                        {
                            ["key"] = new JsonObject { ["type"] = "string" },
                            ["value"] = new JsonObject { ["type"] = "string" },
                        },
                        ["required"] = new JsonArray("key", "value"),
                    },
                },
                ["body"] = new JsonObject { ["type"] = "string" },
                ["rawLanguage"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray("Auto", "Text", "Json", "Xml", "Html", "JavaScript"),
                },
            },
            ["required"] = new JsonArray("method", "url"),
        };

        var json = await SendInteractionAsync(apiKey, model, systemInstruction, prompt.Trim(), schema, cancellationToken);
        return ParseGeneratedRequest(json);
    }

    async Task<string> SendInteractionAsync(
        string apiKey,
        string model,
        string systemInstruction,
        string input,
        JsonObject? responseFormat,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Gemini API key is not configured. Add it in Settings > General > Gemini AI, or set the GEMINI_API_KEY environment variable.");

        var effectiveModel = string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();

        var payload = new JsonObject
        {
            ["model"] = effectiveModel,
            ["system_instruction"] = systemInstruction,
            ["input"] = input,
            ["store"] = false,
        };
        if (responseFormat != null)
            payload["response_format"] = responseFormat;

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("x-goog-api-key", apiKey.Trim());
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var res = await http.SendAsync(req, cancellationToken);
        var rawBody = await res.Content.ReadAsStringAsync(cancellationToken);

        if (!res.IsSuccessStatusCode)
        {
            var detail = ExtractApiError(rawBody);
            throw new InvalidOperationException($"Gemini API error ({(int)res.StatusCode}): {detail}");
        }

        return ExtractOutputText(rawBody);
    }

    internal static string ExtractOutputText(string json)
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

    internal static GeneratedRequest ParseGeneratedRequest(string json)
    {
        var cleaned = StripCodeFences(json);
        using var doc = JsonDocument.Parse(cleaned);
        var root = doc.RootElement;

        var name = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? "" : "";
        var method = root.TryGetProperty("method", out var methodEl) ? methodEl.GetString()?.ToUpperInvariant() ?? "GET" : "GET";
        var url = root.TryGetProperty("url", out var urlEl) ? urlEl.GetString() ?? "" : "";
        var body = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? "" : "";

        var lang = RawLanguage.Auto;
        if (root.TryGetProperty("rawLanguage", out var langEl) && Enum.TryParse<RawLanguage>(langEl.GetString(), ignoreCase: true, out var parsedLang))
            lang = parsedLang;

        var headers = new List<(string Key, string Value)>();
        if (root.TryGetProperty("headers", out var headersEl) && headersEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in headersEl.EnumerateArray())
            {
                var key = item.TryGetProperty("key", out var k) ? k.GetString() ?? "" : "";
                var val = item.TryGetProperty("value", out var v) ? v.GetString() ?? "" : "";
                if (!string.IsNullOrWhiteSpace(key))
                    headers.Add((key.Trim(), val));
            }
        }

        return new GeneratedRequest(name, method, url, headers, body, lang);
    }

    static string FormatContext(RequestDef request, ResponseResult response)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== REQUEST ===");
        sb.Append(request.Method).Append(' ').AppendLine(request.Url);

        var enabledHeaders = request.Headers.Where(h => h.Enabled && !string.IsNullOrWhiteSpace(h.Key)).ToList();
        if (enabledHeaders.Count > 0)
        {
            sb.AppendLine("Request Headers:");
            foreach (var h in enabledHeaders)
            {
                var value = SensitiveHeaderNames.Contains(h.Key) ? "[redacted]" : h.Value;
                sb.Append("  ").Append(h.Key).Append(": ").AppendLine(value);
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Body))
        {
            sb.AppendLine("Request Body:");
            sb.AppendLine(Truncate(request.Body, MaxBodyPreviewChars));
        }

        sb.AppendLine();
        sb.AppendLine("=== RESPONSE ===");
        if (!string.IsNullOrEmpty(response.Error))
        {
            sb.Append("Transport Error: ").AppendLine(response.Error);
        }
        else
        {
            sb.Append("Status: ").Append(response.Status).Append(' ').Append(response.Reason)
              .Append(" (").Append(response.ElapsedMs).Append(" ms, ").Append(response.SizeBytes).AppendLine(" bytes)");
        }

        if (!string.IsNullOrWhiteSpace(response.Headers))
        {
            sb.AppendLine("Response Headers:");
            foreach (var line in response.Headers.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var colon = line.IndexOf(':');
                if (colon > 0)
                {
                    var key = line[..colon].Trim();
                    var value = SensitiveHeaderNames.Contains(key) ? "[redacted]" : line[(colon + 1)..].Trim();
                    sb.Append("  ").Append(key).Append(": ").AppendLine(value);
                }
                else
                {
                    sb.Append("  ").AppendLine(line);
                }
            }
        }

        if (!string.IsNullOrEmpty(response.Body))
        {
            sb.AppendLine("Response Body:");
            sb.AppendLine(Truncate(response.Body, MaxBodyPreviewChars));
        }

        // Tokens in the URL, bodies and other headers must not reach Google either (ADR 0083).
        return TokenScanner.Redact(sb.ToString());
    }

    static string ExtractApiError(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody)) return "Empty error response.";
        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            if (doc.RootElement.TryGetProperty("error", out var err) && err.TryGetProperty("message", out var msg))
                return msg.GetString() ?? rawBody;
        }
        catch (JsonException) { }
        return Truncate(rawBody, 400);
    }

    internal static string StripCodeFences(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal)) return trimmed;
        var firstNewline = trimmed.IndexOf('\n');
        if (firstNewline < 0) return trimmed;
        var withoutHeader = trimmed[(firstNewline + 1)..];
        var lastFence = withoutHeader.LastIndexOf("```", StringComparison.Ordinal);
        return lastFence >= 0 ? withoutHeader[..lastFence].Trim() : withoutHeader.Trim();
    }

    static string Truncate(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..maxChars] + "\n...[truncated]";
}
