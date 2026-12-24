using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Security;

namespace Ghostman.Core.Ai;

/// <summary>Structured request definition produced by an AI provider from a natural-language prompt.</summary>
public sealed record GeneratedRequest(
    string Name,
    string Method,
    string Url,
    IReadOnlyList<(string Key, string Value)> Headers,
    string Body,
    RawLanguage RawLanguage);

/// <summary>
/// Shared prompt builders, sensitive-header redaction, JSON schema, and response parsers reused across all AI providers (ADR 0093).
/// </summary>
public static class AiPrompts
{
    const int MaxBodyPreviewChars = 24_000;

    static readonly HashSet<string> SensitiveHeaderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "X-Api-Key", "X-Goog-Api-Key", "Api-Key", "X-Auth-Token",
    };

    public static AiCompletionRequest BuildExplainResponse(RequestDef request, ResponseResult response, string? question, string? model = null)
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

        return new AiCompletionRequest(systemInstruction, prompt.ToString(), ResponseSchema: null, Model: model);
    }

    public static AiCompletionRequest BuildRequestTests(
        RequestDef request,
        ResponseResult? response,
        string? instructions,
        string? model = null,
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

        return new AiCompletionRequest(systemInstruction, prompt.ToString(), ResponseSchema: null, Model: model);
    }

    public static AiCompletionRequest BuildRequestDocumentation(
        RequestDef request,
        ResponseResult? response,
        string? instructions,
        string? model = null)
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

        return new AiCompletionRequest(systemInstruction, prompt.ToString(), ResponseSchema: null, Model: model);
    }

    public static AiCompletionRequest BuildFolderOverview(
        Folder folder,
        IReadOnlyList<string> childSummaries,
        string? instructions,
        string? model = null)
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

        return new AiCompletionRequest(systemInstruction, TokenScanner.Redact(sb.ToString()), ResponseSchema: null, Model: model);
    }

    public static AiCompletionRequest BuildCollectionOverview(
        Collection collection,
        IReadOnlyList<string> sectionSummaries,
        string? instructions,
        string? model = null)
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

        return new AiCompletionRequest(systemInstruction, TokenScanner.Redact(sb.ToString()), ResponseSchema: null, Model: model);
    }

    public static AiCompletionRequest BuildRequestFromPrompt(string prompt, string? model = null)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Describe the HTTP request you want to build.", nameof(prompt));

        var systemInstruction =
            "You convert natural-language descriptions or API documentation snippets into a concrete HTTP request. " +
            "Use realistic placeholder URLs or {{variable}} placeholders when details are omitted. " +
            "Set rawLanguage to Json when the body is JSON, Xml for XML, Html for HTML, JavaScript for JS, Text for plain text, or Auto otherwise. " +
            "Output ONLY a valid JSON object matching the schema with properties: name, method, url, headers (array of {key,value}), body, rawLanguage.";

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

        return new AiCompletionRequest(systemInstruction, prompt.Trim(), schema, model);
    }

    public static GeneratedRequest ParseGeneratedRequest(string json)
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

    public static string StripCodeFences(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal)) return trimmed;
        var firstNewline = trimmed.IndexOf('\n');
        if (firstNewline < 0) return trimmed;
        var withoutHeader = trimmed[(firstNewline + 1)..];
        var lastFence = withoutHeader.LastIndexOf("```", StringComparison.Ordinal);
        return lastFence >= 0 ? withoutHeader[..lastFence].Trim() : withoutHeader.Trim();
    }

    internal static void AppendGraphQL(StringBuilder sb, RequestDef request)
    {
        void Part(string title, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            sb.Append(title).AppendLine(":");
            sb.AppendLine(Truncate(text, MaxBodyPreviewChars));
        }
        if (request.GraphQLOperation != null) sb.Append("GraphQL Operation to run: ").AppendLine(request.GraphQLOperation);
        Part("GraphQL Query", request.GraphQLQuery);
        Part("GraphQL Variables", request.GraphQLVariables);
        Part("GraphQL schema types the query uses", request.GraphQLTypes);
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

        if (request.BodyType == BodyType.GraphQL) AppendGraphQL(sb, request);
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

        return TokenScanner.Redact(sb.ToString());
    }

    internal static string ExtractApiError(string rawBody)
    {
        if (string.IsNullOrWhiteSpace(rawBody)) return "Empty error response.";
        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.String) return err.GetString() ?? rawBody;
                if (err.TryGetProperty("message", out var msg)) return msg.GetString() ?? rawBody;
            }
            if (doc.RootElement.TryGetProperty("message", out var topMsg))
                return topMsg.GetString() ?? rawBody;
        }
        catch (JsonException) { }
        return Truncate(rawBody, 400);
    }

    static string Truncate(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..maxChars] + "\n...[truncated]";
}
