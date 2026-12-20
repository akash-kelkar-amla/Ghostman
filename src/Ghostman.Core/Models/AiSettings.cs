using System.Text.Json.Serialization;

namespace Ghostman.Core.Models;

/// <summary>Supported AI backends (HTTP API providers and local CLI coding agents, ADR 0093).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AiProviderKind
{
    Gemini,
    OpenAi,
    Anthropic,
    Ollama,
    OpenAiCompatible,
    ClaudeCli,
    GeminiCli,
    CodexCli,
    CustomCli,
}

/// <summary>Per-provider configuration stored inside <see cref="AiSettings"/>.</summary>
public class AiProviderConfig
{
    /// <summary>API key for HTTP providers; encrypted at rest by <c>Secrets.Transform</c>.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>Optional model override; empty uses the provider's default model.</summary>
    public string Model { get; set; } = "";

    /// <summary>Optional endpoint / base URL override (required for OpenAiCompatible, optional for Ollama/others).</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>Optional CLI executable path override (for local CLI agent providers).</summary>
    public string ExecutablePath { get; set; } = "";

    /// <summary>Optional extra CLI arguments template (for local CLI agent providers).</summary>
    public string ExtraArgs { get; set; } = "";
}

/// <summary>Multi-provider AI configuration stored on <see cref="RequestSettings"/> (ADR 0093).</summary>
public class AiSettings
{
    /// <summary>Currently active AI backend.</summary>
    public AiProviderKind ActiveProvider { get; set; } = AiProviderKind.Gemini;

    /// <summary>Per-provider settings keyed by <see cref="AiProviderKind"/> name.</summary>
    public Dictionary<string, AiProviderConfig> Providers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns the config for <paramref name="kind"/>, creating an empty entry when missing.</summary>
    public AiProviderConfig GetOrCreate(AiProviderKind kind)
    {
        var key = kind.ToString();
        if (!Providers.TryGetValue(key, out var config) || config == null)
        {
            config = new AiProviderConfig();
            Providers[key] = config;
        }
        return config;
    }

    /// <summary>Returns the config for <paramref name="kind"/> if configured, else null.</summary>
    public AiProviderConfig? Get(AiProviderKind kind) =>
        Providers.TryGetValue(kind.ToString(), out var config) ? config : null;

    /// <summary>Copies legacy <see cref="RequestSettings.GeminiApiKey"/> / <see cref="RequestSettings.GeminiModel"/> into Gemini's entry if not already set.</summary>
    public void MigrateFromLegacyGemini(RequestSettings settings)
    {
        if (settings == null) return;
        var hasLegacyKey = !string.IsNullOrWhiteSpace(settings.GeminiApiKey);
        var hasLegacyModel = !string.IsNullOrWhiteSpace(settings.GeminiModel);
        if (!hasLegacyKey && !hasLegacyModel) return;

        var gemini = GetOrCreate(AiProviderKind.Gemini);
        if (hasLegacyKey && string.IsNullOrWhiteSpace(gemini.ApiKey))
            gemini.ApiKey = settings.GeminiApiKey.Trim();
        if (hasLegacyModel && string.IsNullOrWhiteSpace(gemini.Model))
            gemini.Model = settings.GeminiModel.Trim();
    }
}
