using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.Core.Ai;

/// <summary>Provider-agnostic abstraction for Ghostman's AI tasks (ADR 0093).</summary>
public interface IAiClient
{
    Task<string> ExplainResponseAsync(
        RequestDef request,
        ResponseResult response,
        string? question,
        RequestSettings settings,
        CancellationToken cancellationToken = default);

    Task<string> GenerateTestsAsync(
        RequestDef request,
        ResponseResult response,
        RequestSettings settings,
        CancellationToken cancellationToken = default);

    Task<string> GenerateRequestTestsAsync(
        RequestDef request,
        ResponseResult? response,
        string? instructions,
        RequestSettings settings,
        CancellationToken cancellationToken = default,
        bool includeExistingTestsToAvoid = true);

    Task<string> GenerateRequestDocumentationAsync(
        RequestDef request,
        ResponseResult? response,
        string? instructions,
        RequestSettings settings,
        CancellationToken cancellationToken = default);

    Task<string> GenerateFolderOverviewAsync(
        Folder folder,
        IReadOnlyList<string> childSummaries,
        string? instructions,
        RequestSettings settings,
        CancellationToken cancellationToken = default);

    Task<string> GenerateCollectionOverviewAsync(
        Collection collection,
        IReadOnlyList<string> sectionSummaries,
        string? instructions,
        RequestSettings settings,
        CancellationToken cancellationToken = default);

    Task<GeneratedRequest> BuildRequestFromPromptAsync(
        string prompt,
        RequestSettings settings,
        CancellationToken cancellationToken = default);

    Task<string> TestConnectionAsync(
        AiProviderKind kind,
        RequestSettings settings,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Orchestrates AI prompts and dispatches them to whichever <see cref="IAiProvider"/> is active in <see cref="RequestSettings.Ai"/>.
/// </summary>
public sealed class AiClient : IAiClient
{
    /// <summary>For a view model built without a client; shared, so it holds one <see cref="HttpClient"/> for the process. The app injects its own.</summary>
    public static AiClient Default { get; } = new(new AiProviderFactory(new HttpClient { Timeout = TimeSpan.FromSeconds(60) }));

    readonly IAiProviderFactory providerFactory;

    public AiClient(IAiProviderFactory providerFactory)
    {
        this.providerFactory = providerFactory ?? throw new ArgumentNullException(nameof(providerFactory));
    }

    public Task<string> ExplainResponseAsync(
        RequestDef request,
        ResponseResult response,
        string? question,
        RequestSettings settings,
        CancellationToken cancellationToken = default) =>
        SendAsync(settings, AiPrompts.BuildExplainResponse(request, response, question), cancellationToken);

    public Task<string> GenerateTestsAsync(
        RequestDef request,
        ResponseResult response,
        RequestSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(response);
        return GenerateRequestTestsAsync(request, response, instructions: null, settings, cancellationToken);
    }

    public async Task<string> GenerateRequestTestsAsync(
        RequestDef request,
        ResponseResult? response,
        string? instructions,
        RequestSettings settings,
        CancellationToken cancellationToken = default,
        bool includeExistingTestsToAvoid = true)
    {
        var raw = await SendAsync(
            settings,
            AiPrompts.BuildRequestTests(request, response, instructions, model: null, includeExistingTestsToAvoid),
            cancellationToken);
        return AiPrompts.StripCodeFences(raw);
    }

    public async Task<string> GenerateRequestDocumentationAsync(
        RequestDef request,
        ResponseResult? response,
        string? instructions,
        RequestSettings settings,
        CancellationToken cancellationToken = default)
    {
        var raw = await SendAsync(
            settings,
            AiPrompts.BuildRequestDocumentation(request, response, instructions),
            cancellationToken);
        return AiPrompts.StripCodeFences(raw);
    }

    public async Task<string> GenerateFolderOverviewAsync(
        Folder folder,
        IReadOnlyList<string> childSummaries,
        string? instructions,
        RequestSettings settings,
        CancellationToken cancellationToken = default)
    {
        var raw = await SendAsync(
            settings,
            AiPrompts.BuildFolderOverview(folder, childSummaries, instructions),
            cancellationToken);
        return AiPrompts.StripCodeFences(raw);
    }

    public async Task<string> GenerateCollectionOverviewAsync(
        Collection collection,
        IReadOnlyList<string> sectionSummaries,
        string? instructions,
        RequestSettings settings,
        CancellationToken cancellationToken = default)
    {
        var raw = await SendAsync(
            settings,
            AiPrompts.BuildCollectionOverview(collection, sectionSummaries, instructions),
            cancellationToken);
        return AiPrompts.StripCodeFences(raw);
    }

    public async Task<GeneratedRequest> BuildRequestFromPromptAsync(
        string prompt,
        RequestSettings settings,
        CancellationToken cancellationToken = default)
    {
        var json = await SendAsync(settings, AiPrompts.BuildRequestFromPrompt(prompt), cancellationToken);
        return AiPrompts.ParseGeneratedRequest(json);
    }

    public Task<string> TestConnectionAsync(
        AiProviderKind kind,
        RequestSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var provider = providerFactory.Create(kind, settings);
        var ping = new AiCompletionRequest(
            "You are a connectivity test. Reply concisely.",
            "Reply with exactly: OK");
        return provider.CompleteAsync(ping, cancellationToken);
    }

    Task<string> SendAsync(RequestSettings settings, AiCompletionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var kind = settings.Ai?.ActiveProvider ?? AiProviderKind.Gemini;
        var provider = providerFactory.Create(kind, settings);
        return provider.CompleteAsync(request, cancellationToken);
    }
}
