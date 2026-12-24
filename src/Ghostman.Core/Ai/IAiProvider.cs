using System.Text.Json.Nodes;
using Ghostman.Core.Models;

namespace Ghostman.Core.Ai;

/// <summary>Normalized completion request sent to any <see cref="IAiProvider"/> (HTTP API or local CLI agent).</summary>
public sealed record AiCompletionRequest(
    string SystemInstruction,
    string Prompt,
    JsonObject? ResponseSchema = null,
    string? Model = null);

/// <summary>Transport-level abstraction for an AI backend (ADR 0093).</summary>
public interface IAiProvider
{
    AiProviderKind Kind { get; }
    string DisplayName { get; }
    bool RequiresApiKey { get; }
    IReadOnlyList<string> DefaultModels { get; }
    Task<string> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Static metadata describing a supported AI provider for UI pickers and validation.</summary>
public sealed record AiProviderDescriptor(
    AiProviderKind Kind,
    string DisplayName,
    bool IsCliAgent = false,
    bool RequiresApiKey = false,
    bool SupportsBaseUrl = false,
    string DefaultBaseUrl = "",
    string ApiKeyEnvVar = "",
    IReadOnlyList<string>? DefaultModels = null)
{
    public IReadOnlyList<string> DefaultModels { get; } = DefaultModels ?? [];
    public string DefaultModel => DefaultModels.FirstOrDefault() ?? "";
}

/// <summary>Resolves an <see cref="IAiProvider"/> from <see cref="RequestSettings"/> without exposing concrete HTTP/CLI types.</summary>
public interface IAiProviderFactory
{
    IReadOnlyList<AiProviderDescriptor> SupportedProviders { get; }
    IAiProvider Create(AiProviderKind kind, RequestSettings settings);
    string ResolveApiKey(AiProviderKind kind, RequestSettings settings, Func<string, string?>? getEnv = null);
}
