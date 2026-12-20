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

/// <summary>Abstraction for Gemini AI operations so ViewModels and generators stay loosely coupled (ADR 0092).</summary>
public interface IGeminiClient
{
    Task<string> ExplainResponseAsync(
        RequestDef request,
        ResponseResult response,
        string? question,
        string apiKey,
        string model = GeminiClient.DefaultModel,
        CancellationToken cancellationToken = default);

    Task<string> GenerateTestsAsync(
        RequestDef request,
        ResponseResult response,
        string apiKey,
        string model = GeminiClient.DefaultModel,
        CancellationToken cancellationToken = default);

    Task<string> GenerateRequestTestsAsync(
        RequestDef request,
        ResponseResult? response,
        string? instructions,
        string apiKey,
        string model = GeminiClient.DefaultModel,
        CancellationToken cancellationToken = default,
        bool includeExistingTestsToAvoid = true);

    Task<string> GenerateRequestDocumentationAsync(
        RequestDef request,
        ResponseResult? response,
        string? instructions,
        string apiKey,
        string model = GeminiClient.DefaultModel,
        CancellationToken cancellationToken = default);

    Task<string> GenerateFolderOverviewAsync(
        Folder folder,
        IReadOnlyList<string> childSummaries,
        string? instructions,
        string apiKey,
        string model = GeminiClient.DefaultModel,
        CancellationToken cancellationToken = default);

    Task<string> GenerateCollectionOverviewAsync(
        Collection collection,
        IReadOnlyList<string> sectionSummaries,
        string? instructions,
        string apiKey,
        string model = GeminiClient.DefaultModel,
        CancellationToken cancellationToken = default);

    Task<GeneratedRequest> BuildRequestFromPromptAsync(
        string prompt,
        string apiKey,
        string model = GeminiClient.DefaultModel,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Calls the Gemini Interactions API (v1) to explain HTTP responses, generate Ghostman post-response tests,
/// and build structured HTTP requests from natural-language prompts.
/// </summary>
public sealed class GeminiClient : IGeminiClient, IDisposable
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
    readonly Func<TimeSpan, CancellationToken, Task> delayAsync;

    public GeminiClient(HttpClient? httpClient = null, string endpoint = DefaultEndpoint)
        : this(httpClient, endpoint, Task.Delay)
    {
    }

    public GeminiClient(HttpClient? httpClient, string endpoint, Func<TimeSpan, CancellationToken, Task> delayAsync)
    {
        ownsHttp = httpClient == null;
        http = httpClient ?? new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        this.endpoint = endpoint;
        this.delayAsync = delayAsync;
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
    public Task<string> GenerateTestsAsync(
        RequestDef request,
        ResponseResult response,
        string apiKey,
        string model = DefaultModel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(response);
        return GenerateRequestTestsAsync(request, response, instructions: null, apiKey, model, cancellationToken);
    }

    /// <summary>
    /// Generates Ghostman Post-response JavaScript tests (gm.test / gm.expect) for a request
    /// and an optional sample response, with optional user instructions.
    /// </summary>
    public async Task<string> GenerateRequestTestsAsync(
        RequestDef request,
        ResponseResult? response,
        string? instructions,
        string apiKey,
        string model = DefaultModel,
        CancellationToken cancellationToken = default,
        bool includeExistingTestsToAvoid = true)
    {
        ArgumentNullException.ThrowIfNull(request);

        var systemInstruction =
            "You are an API test generator for Ghostman. Generate concise, practical JavaScript post-response tests. " +
            "Use ONLY Ghostman's exact script API: " +
            "gm.test(name, function () { ... }), " +
            "gm.response.code (numeric HTTP status code, e.g. 200), " +
            "gm.response.status (status text string, e.g. \"OK\" — NEVER compare gm.response.status to a number, use gm.response.code or gm.response.to.have.status(200)), " +
            "gm.response.responseTime (elapsed ms — NEVER use timeMs), " +
            "gm.response.headers.get(name) (case-insensitive header lookup — NEVER use headers[\"...\"]), " +
            "gm.response.text(), gm.response.json(), " +
            "gm.response.to.have.status(code), gm.response.to.be.ok, gm.response.to.have.header(name), gm.response.to.have.jsonBody, " +
            "gm.expect(actual).to.equal(expected), gm.expect(actual).to.be.below(n), gm.expect(actual).to.include(sub), gm.expect(actual).to.have.property(key). " +
            "Output ONLY raw JavaScript code with no markdown fences and no surrounding prose.";

        var prompt = new StringBuilder();
        prompt.AppendLine(response != null
            ? FormatContext(request, response)
            : FormatRequestForDocumentation(request, response: null));

        if (includeExistingTestsToAvoid && !string.IsNullOrWhiteSpace(request.PostResponseScript))
        {
            prompt.AppendLine();
            prompt.AppendLine("=== EXISTING POST-RESPONSE TESTS (DO NOT DUPLICATE OR REPEAT) ===");
            prompt.AppendLine(TokenScanner.Redact(request.PostResponseScript.Trim()));
        }

        if (!string.IsNullOrWhiteSpace(instructions))
        {
            prompt.AppendLine();
            prompt.Append("Additional instructions: ").AppendLine(TokenScanner.Redact(instructions.Trim()));
        }

        prompt.AppendLine();
        if (includeExistingTestsToAvoid && !string.IsNullOrWhiteSpace(request.PostResponseScript))
        {
            prompt.AppendLine("Generate 2 to 4 NEW, distinct gm.test(...) assertions covering scenarios not already tested above. Do NOT repeat or copy existing tests.");
        }
        else
        {
            prompt.AppendLine(response != null
                ? "Generate 3 to 5 meaningful gm.test(...) assertions covering status code, key response headers/structure, and important payload fields."
                : "Generate 3 to 5 meaningful gm.test(...) assertions appropriate for this request (expected status code, response time, headers/content-type, and expected JSON/body structure).");
        }

        var raw = await SendInteractionAsync(apiKey, model, systemInstruction, prompt.ToString(), responseFormat: null, cancellationToken);
        return StripCodeFences(raw);
    }

    /// <summary>Generates clean Markdown documentation for a single HTTP request and optional response.</summary>
    public async Task<string> GenerateRequestDocumentationAsync(
        RequestDef request,
        ResponseResult? response,
        string? instructions,
        string apiKey,
        string model = DefaultModel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var systemInstruction =
            "You are an API documentation writer for Ghostman (an HTTP client). " +
            "Generate concise, accurate Markdown documentation for the given HTTP request. " +
            "Include: a brief summary of what the endpoint does, the method and URL, authentication requirements (if any), " +
            "query/path parameters and notable headers in compact Markdown tables when present, request body description/example when present, " +
            "and response expectations if a sample response is provided. " +
            "Keep {{variable}} placeholders intact and do not invent undocumented fields. Output Markdown only (no outer ```markdown fences).";

        var prompt = new StringBuilder();
        prompt.AppendLine(FormatRequestForDocumentation(request, response));
        if (!string.IsNullOrWhiteSpace(instructions))
        {
            prompt.AppendLine();
            prompt.Append("Additional instructions: ").AppendLine(TokenScanner.Redact(instructions.Trim()));
        }

        var raw = await SendInteractionAsync(apiKey, model, systemInstruction, prompt.ToString(), responseFormat: null, cancellationToken);
        return StripCodeFences(raw);
    }

    /// <summary>Generates a concise Markdown overview for a folder from its child requests and subfolders.</summary>
    public async Task<string> GenerateFolderOverviewAsync(
        Folder folder,
        IReadOnlyList<string> childSummaries,
        string? instructions,
        string apiKey,
        string model = DefaultModel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(childSummaries);

        var systemInstruction =
            "You are an API documentation writer for Ghostman. " +
            "Write a concise Markdown overview for this API folder describing its purpose, common patterns (such as authentication or base paths), " +
            "and how the endpoints inside relate to one another. Do not repeat full endpoint tables; those are rendered below the overview. " +
            "Output Markdown only (no outer ```markdown fences).";

        var sb = new StringBuilder();
        sb.Append("Folder: ").AppendLine(folder.Name);
        if (folder.Auth is { Type: not AuthType.None and not AuthType.Inherit })
            sb.Append("Folder Auth: ").AppendLine(folder.Auth.Type.ToString());
        if (childSummaries.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Contents:");
            foreach (var item in childSummaries)
                sb.AppendLine(Truncate(item, 2_000));
        }
        if (!string.IsNullOrWhiteSpace(instructions))
        {
            sb.AppendLine();
            sb.Append("Additional instructions: ").AppendLine(instructions.Trim());
        }

        var raw = await SendInteractionAsync(apiKey, model, systemInstruction, TokenScanner.Redact(sb.ToString()), responseFormat: null, cancellationToken);
        return StripCodeFences(raw);
    }

    /// <summary>Generates a concise Markdown overview for a collection from its folders, root requests, and variable names.</summary>
    public async Task<string> GenerateCollectionOverviewAsync(
        Collection collection,
        IReadOnlyList<string> sectionSummaries,
        string? instructions,
        string apiKey,
        string model = DefaultModel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(sectionSummaries);

        var systemInstruction =
            "You are an API documentation writer for Ghostman. " +
            "Write a clear, concise Markdown overview for this API collection describing its overall purpose, " +
            "authentication model, key environment/collection variable placeholders (without revealing any secret values), " +
            "and a high-level summary of its folders/modules. Do not duplicate detailed per-endpoint docs; they are rendered below. " +
            "Output Markdown only (no outer ```markdown fences).";

        var sb = new StringBuilder();
        sb.Append("Collection: ").AppendLine(collection.Name);
        if (collection.Auth is { Type: not AuthType.None and not AuthType.Inherit })
            sb.Append("Collection Auth: ").AppendLine(collection.Auth.Type.ToString());

        var varNames = collection.Variables.Where(v => v.Enabled && !string.IsNullOrWhiteSpace(v.Key)).Select(v => v.Key).ToList();
        if (varNames.Count > 0)
            sb.Append("Collection Variables: ").AppendLine(string.Join(", ", varNames.Select(v => $"{{{{{v}}}}}")));

        if (sectionSummaries.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Folders & Endpoints:");
            foreach (var item in sectionSummaries)
                sb.AppendLine(Truncate(item, 2_000));
        }
        if (!string.IsNullOrWhiteSpace(instructions))
        {
            sb.AppendLine();
            sb.Append("Additional instructions: ").AppendLine(instructions.Trim());
        }

        var raw = await SendInteractionAsync(apiKey, model, systemInstruction, TokenScanner.Redact(sb.ToString()), responseFormat: null, cancellationToken);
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
                ["system_instruction"] = systemInstruction,
                ["input"] = input,
                ["store"] = false,
            };
            if (responseFormat != null)
                payload["response_format"] = responseFormat;
            var payloadJson = payload.ToJsonString();

            for (var attempt = 1; ; attempt++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new StringContent(payloadJson, Encoding.UTF8, "application/json"),
                };
                req.Headers.Add("x-goog-api-key", apiKey.Trim());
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

                // If this model is overloaded (503) or rate-limited (429), fall back to the next supported model.
                if (status is 429 or 503 && modelIndex < modelsToTry.Count - 1)
                    break;

                var detail = ExtractApiError(rawBody);
                throw new InvalidOperationException($"Gemini API error ({status}): {detail}");
            }
        }

        throw new InvalidOperationException("Gemini API request failed across all fallback models.");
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

    static string FormatRequestForDocumentation(RequestDef request, ResponseResult? response)
    {
        var sb = new StringBuilder();
        sb.Append("Name: ").AppendLine(string.IsNullOrWhiteSpace(request.Name) ? "(unnamed)" : request.Name);
        sb.Append("Endpoint: ").Append(request.Method).Append(' ').AppendLine(request.Url);
        sb.Append("Auth Type: ").AppendLine(request.Auth.Type.ToString());

        AppendKeyValues(sb, "Path Variables", request.PathVariables);
        AppendKeyValues(sb, "Query Params", request.Params);

        var enabledHeaders = request.Headers.Where(h => h.Enabled && !string.IsNullOrWhiteSpace(h.Key)).ToList();
        if (enabledHeaders.Count > 0)
        {
            sb.AppendLine("Headers:");
            foreach (var h in enabledHeaders)
            {
                var value = SensitiveHeaderNames.Contains(h.Key) ? "[redacted]" : h.Value;
                sb.Append("  ").Append(h.Key).Append(": ").Append(value);
                if (!string.IsNullOrWhiteSpace(h.Description)) sb.Append(" // ").Append(h.Description);
                sb.AppendLine();
            }
        }

        if (request.BodyType == BodyType.GraphQL)
        {
            if (!string.IsNullOrWhiteSpace(request.GraphQLQuery))
            {
                sb.AppendLine("GraphQL Query:");
                sb.AppendLine(Truncate(request.GraphQLQuery, MaxBodyPreviewChars));
            }
            if (!string.IsNullOrWhiteSpace(request.GraphQLVariables))
            {
                sb.AppendLine("GraphQL Variables:");
                sb.AppendLine(Truncate(request.GraphQLVariables, MaxBodyPreviewChars));
            }
        }
        else if (request.BodyType == BodyType.UrlEncoded)
        {
            AppendKeyValues(sb, "Form UrlEncoded Fields", request.UrlEncodedFields);
        }
        else if (request.BodyType == BodyType.FormData)
        {
            var fields = request.FormDataFields.Where(f => f.Enabled && !string.IsNullOrWhiteSpace(f.Key)).ToList();
            if (fields.Count > 0)
            {
                sb.AppendLine("Form-Data Fields:");
                foreach (var f in fields)
                    sb.Append("  ").Append(f.Key).Append(": ").AppendLine(f.IsFile ? "<file>" : f.Value);
            }
        }
        else if (!string.IsNullOrWhiteSpace(request.Body))
        {
            sb.Append("Request Body (").Append(request.RawLanguage).AppendLine("):");
            sb.AppendLine(Truncate(request.Body, MaxBodyPreviewChars));
        }

        if (!string.IsNullOrWhiteSpace(request.PreRequestScript))
            sb.AppendLine("Has Pre-Request Script: yes");
        if (!string.IsNullOrWhiteSpace(request.PostResponseScript))
            sb.AppendLine("Has Post-Response Script: yes");

        if (response != null)
        {
            sb.AppendLine();
            sb.AppendLine("=== SAMPLE RESPONSE ===");
            if (!string.IsNullOrEmpty(response.Error))
                sb.Append("Transport Error: ").AppendLine(response.Error);
            else
                sb.Append("Status: ").Append(response.Status).Append(' ').AppendLine(response.Reason);

            if (!string.IsNullOrEmpty(response.Body))
            {
                sb.AppendLine("Response Body:");
                sb.AppendLine(Truncate(response.Body, MaxBodyPreviewChars));
            }
        }

        return TokenScanner.Redact(sb.ToString());
    }

    static void AppendKeyValues(StringBuilder sb, string label, IEnumerable<KeyValue> items)
    {
        var enabled = items.Where(i => i.Enabled && !string.IsNullOrWhiteSpace(i.Key)).ToList();
        if (enabled.Count == 0) return;
        sb.Append(label).AppendLine(":");
        foreach (var item in enabled)
        {
            sb.Append("  ").Append(item.Key).Append('=').Append(item.Value);
            if (!string.IsNullOrWhiteSpace(item.Description)) sb.Append(" // ").Append(item.Description);
            sb.AppendLine();
        }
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
