using Ghostman.Core.Models;

namespace Ghostman.Core.Ai;

/// <summary>
/// Default <see cref="IAiProviderFactory"/> creating HTTP API providers (Phase 1) and descriptors for all planned
/// HTTP + local CLI agent providers (ADR 0093).
/// </summary>
public sealed class AiProviderFactory : IAiProviderFactory
{
    readonly HttpClient http;
    readonly IAiCliRunner cliRunner;
    readonly Func<string, string?> getEnv;

    public static IReadOnlyList<AiProviderDescriptor> Catalog { get; } =
    [
        new(
            AiProviderKind.Gemini,
            "Google Gemini",
            IsCliAgent: false,
            RequiresApiKey: true,
            SupportsBaseUrl: false,
            DefaultBaseUrl: GeminiProvider.DefaultEndpoint,
            ApiKeyEnvVar: "GEMINI_API_KEY",
            DefaultModel: GeminiProvider.DefaultModel,
            DefaultModels: GeminiProvider.SupportedModels),
        new(
            AiProviderKind.OpenAi,
            "OpenAI",
            IsCliAgent: false,
            RequiresApiKey: true,
            SupportsBaseUrl: true,
            DefaultBaseUrl: OpenAiCompatibleProvider.DefaultOpenAiBaseUrl,
            ApiKeyEnvVar: "OPENAI_API_KEY",
            DefaultModel: OpenAiCompatibleProvider.DefaultOpenAiModel,
            DefaultModels: OpenAiCompatibleProvider.DefaultOpenAiModels),
        new(
            AiProviderKind.Anthropic,
            "Anthropic Claude",
            IsCliAgent: false,
            RequiresApiKey: true,
            SupportsBaseUrl: false,
            DefaultBaseUrl: AnthropicProvider.DefaultEndpoint,
            ApiKeyEnvVar: "ANTHROPIC_API_KEY",
            DefaultModel: AnthropicProvider.DefaultModel,
            DefaultModels: AnthropicProvider.SupportedModels),
        new(
            AiProviderKind.Ollama,
            "Ollama (Local)",
            IsCliAgent: false,
            RequiresApiKey: false,
            SupportsBaseUrl: true,
            DefaultBaseUrl: OpenAiCompatibleProvider.DefaultOllamaBaseUrl,
            ApiKeyEnvVar: "",
            DefaultModel: OpenAiCompatibleProvider.DefaultOllamaModel,
            DefaultModels: OpenAiCompatibleProvider.DefaultOllamaModels),
        new(
            AiProviderKind.OpenAiCompatible,
            "OpenAI-Compatible (Custom URL)",
            IsCliAgent: false,
            RequiresApiKey: false,
            SupportsBaseUrl: true,
            DefaultBaseUrl: "",
            ApiKeyEnvVar: "",
            DefaultModel: "",
            DefaultModels: []),
        new(
            AiProviderKind.ClaudeCli,
            "Claude Code (CLI)",
            IsCliAgent: true,
            RequiresApiKey: false,
            SupportsBaseUrl: false,
            DefaultBaseUrl: "",
            ApiKeyEnvVar: "",
            DefaultModel: "",
            DefaultModels: []),
        new(
            AiProviderKind.GeminiCli,
            "Gemini CLI",
            IsCliAgent: true,
            RequiresApiKey: false,
            SupportsBaseUrl: false,
            DefaultBaseUrl: "",
            ApiKeyEnvVar: "",
            DefaultModel: "",
            DefaultModels: []),
        new(
            AiProviderKind.CodexCli,
            "Codex (CLI)",
            IsCliAgent: true,
            RequiresApiKey: false,
            SupportsBaseUrl: false,
            DefaultBaseUrl: "",
            ApiKeyEnvVar: "",
            DefaultModel: "",
            DefaultModels: []),
        new(
            AiProviderKind.CustomCli,
            "Custom CLI Agent",
            IsCliAgent: true,
            RequiresApiKey: false,
            SupportsBaseUrl: false,
            DefaultBaseUrl: "",
            ApiKeyEnvVar: "",
            DefaultModel: "",
            DefaultModels: []),
    ];

    public AiProviderFactory(HttpClient httpClient, Func<string, string?>? getEnv = null, IAiCliRunner? cliRunner = null)
    {
        http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        this.getEnv = getEnv ?? Environment.GetEnvironmentVariable;
        this.cliRunner = cliRunner ?? ProcessAiCliRunner.Instance;
    }

    public IReadOnlyList<AiProviderDescriptor> SupportedProviders => Catalog;

    public static AiProviderDescriptor Describe(AiProviderKind kind) =>
        Catalog.FirstOrDefault(p => p.Kind == kind)
        ?? throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown AI provider.");

    public string ResolveApiKey(AiProviderKind kind, RequestSettings settings, Func<string, string?>? getEnv = null) =>
        FindApiKey(kind, settings, getEnv ?? this.getEnv);

    /// <summary>The saved key, else the provider's environment variable, else "".</summary>
    public static string FindApiKey(AiProviderKind kind, RequestSettings settings, Func<string, string?>? getEnv = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var configured = settings.Ai?.Get(kind)?.ApiKey?.Trim();
        if (string.IsNullOrEmpty(configured) && kind == AiProviderKind.Gemini)
            configured = settings.GeminiApiKey?.Trim(); // saved before ADR 0093
        if (!string.IsNullOrEmpty(configured)) return configured;

        var envVar = Describe(kind).ApiKeyEnvVar;
        return string.IsNullOrEmpty(envVar) ? "" : (getEnv ?? Environment.GetEnvironmentVariable)(envVar)?.Trim() ?? "";
    }

    /// <summary>What to tell the user when the selected provider needs a key and has none; null when it can be used. Lets a batch stop before its first request.</summary>
    public static string? MissingKeyMessage(RequestSettings settings)
    {
        var provider = Describe(settings.Ai?.ActiveProvider ?? AiProviderKind.Gemini);
        return provider.RequiresApiKey && FindApiKey(provider.Kind, settings).Length == 0
            ? $"{provider.DisplayName} API key is not configured. Add it in Settings > General > AI Provider, or set {provider.ApiKeyEnvVar}."
            : null;
    }

    public IAiProvider Create(AiProviderKind kind, RequestSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var descriptor = Describe(kind);
        var config = settings.Ai?.Get(kind);
        var apiKey = ResolveApiKey(kind, settings);
        var model = !string.IsNullOrWhiteSpace(config?.Model)
            ? config.Model.Trim()
            : kind == AiProviderKind.Gemini && !string.IsNullOrWhiteSpace(settings.GeminiModel)
                ? settings.GeminiModel.Trim()
                : descriptor.DefaultModel;

        return kind switch
        {
            AiProviderKind.Gemini => new GeminiProvider(
                http,
                apiKey,
                model,
                string.IsNullOrWhiteSpace(config?.BaseUrl) ? GeminiProvider.DefaultEndpoint : config.BaseUrl),
            AiProviderKind.OpenAi => new OpenAiCompatibleProvider(
                kind,
                descriptor.DisplayName,
                http,
                apiKey,
                string.IsNullOrWhiteSpace(config?.BaseUrl) ? OpenAiCompatibleProvider.DefaultOpenAiBaseUrl : config.BaseUrl,
                model,
                requiresApiKey: true,
                descriptor.DefaultModels),
            AiProviderKind.Anthropic => new AnthropicProvider(
                http,
                apiKey,
                model,
                string.IsNullOrWhiteSpace(config?.BaseUrl) ? AnthropicProvider.DefaultEndpoint : config.BaseUrl),
            AiProviderKind.Ollama => new OpenAiCompatibleProvider(
                kind,
                descriptor.DisplayName,
                http,
                apiKey,
                string.IsNullOrWhiteSpace(config?.BaseUrl) ? OpenAiCompatibleProvider.DefaultOllamaBaseUrl : config.BaseUrl,
                model,
                requiresApiKey: false,
                descriptor.DefaultModels),
            AiProviderKind.OpenAiCompatible => new OpenAiCompatibleProvider(
                kind,
                descriptor.DisplayName,
                http,
                apiKey,
                config?.BaseUrl,
                model,
                requiresApiKey: false,
                descriptor.DefaultModels),
            AiProviderKind.ClaudeCli or AiProviderKind.GeminiCli or AiProviderKind.CodexCli or AiProviderKind.CustomCli =>
                new CliAgentProvider(
                    kind,
                    descriptor.DisplayName,
                    cliRunner,
                    CliAgentProvider.DefaultCommandFor(kind),
                    config?.ExecutablePath,
                    model,
                    config?.ExtraArgs),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported AI provider."),
        };
    }
}
