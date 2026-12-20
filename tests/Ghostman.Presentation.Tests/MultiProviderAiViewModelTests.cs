using Ghostman.Core.Ai;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

public class MultiProviderAiViewModelTests
{
    sealed class FakeAiClient(Func<AiProviderKind, RequestSettings, string>? testConnection = null) : IAiClient
    {
        public Task<string> ExplainResponseAsync(RequestDef request, ResponseResult response, string? question, RequestSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult("explained");

        public Task<string> GenerateTestsAsync(RequestDef request, ResponseResult response, RequestSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult("gm.test('ok', () => {});");

        public Task<string> GenerateRequestTestsAsync(RequestDef request, ResponseResult? response, string? instructions, RequestSettings settings, CancellationToken cancellationToken = default, bool includeExistingTestsToAvoid = true) =>
            Task.FromResult("gm.test('ok', () => {});");

        public Task<string> GenerateRequestDocumentationAsync(RequestDef request, ResponseResult? response, string? instructions, RequestSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult("# Doc");

        public Task<string> GenerateFolderOverviewAsync(Folder folder, IReadOnlyList<string> childSummaries, string? instructions, RequestSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult("# Folder");

        public Task<string> GenerateCollectionOverviewAsync(Collection collection, IReadOnlyList<string> sectionSummaries, string? instructions, RequestSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult("# Collection");

        public Task<GeneratedRequest> BuildRequestFromPromptAsync(string prompt, RequestSettings settings, CancellationToken cancellationToken = default) =>
            Task.FromResult(new GeneratedRequest("Demo", "GET", "https://example.com", [], "", RawLanguage.Auto));

        public Task<string> TestConnectionAsync(AiProviderKind kind, RequestSettings settings, CancellationToken cancellationToken = default)
        {
            if (testConnection != null) return Task.FromResult(testConnection(kind, settings));
            return Task.FromResult("OK");
        }
    }

    sealed class FakeCliRunner(Dictionary<string, string> binaries) : IAiCliRunner
    {
        public string? FindExecutable(string commandName) =>
            binaries.TryGetValue(commandName, out var full) ? full : null;

        public Task<AiCliResult> RunAsync(string executablePath, IReadOnlyList<string> arguments, string stdinText, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiCliResult(0, "OK", ""));
    }

    static GeminiViewModel CreateVm(RequestSettings? settings = null, IAiClient? aiClient = null, IAiCliRunner? cliRunner = null)
    {
        var s = settings ?? new RequestSettings();
        return new GeminiViewModel(
            s,
            () => throw new InvalidOperationException("Not needed for this test"),
            aiClient: aiClient ?? new FakeAiClient(),
            cliRunner: cliRunner ?? new FakeCliRunner(new()));
    }

    [Fact]
    public void SwitchingProvider_UpdatesDisplayNameStatusAndCapabilities()
    {
        var vm = CreateVm();
        Assert.Equal("Google Gemini", vm.ProviderDisplayName);
        Assert.Contains("Google Gemini", vm.StatusText);
        Assert.True(vm.IsApiProvider);
        Assert.False(vm.IsCliProvider);
        Assert.False(vm.SupportsBaseUrl);

        vm.SelectedProvider = AiProviderKind.OpenAi;
        Assert.Equal("OpenAI", vm.ProviderDisplayName);
        Assert.Contains("OpenAI", vm.StatusText);
        Assert.True(vm.SupportsBaseUrl);
        Assert.Contains("OPENAI_API_KEY", vm.ApiKeyHelpText);
        Assert.True(vm.HasPresetModels);

        vm.SelectedProvider = AiProviderKind.ClaudeCli;
        Assert.Equal("Claude Code (CLI)", vm.ProviderDisplayName);
        Assert.Contains("Claude Code (CLI)", vm.StatusText);
        Assert.True(vm.IsCliProvider);
        Assert.False(vm.IsApiProvider);
        Assert.False(vm.HasPresetModels);
    }

    [Fact]
    public void ApiKeyAndModel_AreStoredPerProviderAndSyncLegacyGemini()
    {
        var settings = new RequestSettings();
        var vm = CreateVm(settings);

        vm.ApiKey = "gem-1";
        vm.SelectedModel = "gemini-4-argon";
        Assert.Equal("gem-1", settings.GeminiApiKey);
        Assert.Equal("gemini-4-argon", settings.GeminiModel);

        vm.SelectedProvider = AiProviderKind.Anthropic;
        vm.ApiKey = "ant-1";
        vm.SelectedModel = "claude-3-5-haiku-20241022";

        Assert.Equal("gem-1", settings.GeminiApiKey);
        Assert.Equal("ant-1", settings.Ai.Get(AiProviderKind.Anthropic)!.ApiKey);
        Assert.Equal("claude-3-5-haiku-20241022", settings.Ai.Get(AiProviderKind.Anthropic)!.Model);

        vm.SelectedProvider = AiProviderKind.Gemini;
        Assert.Equal("gem-1", vm.ApiKey);
        Assert.Equal("gemini-4-argon", vm.SelectedModel);
    }

    [Fact]
    public void CliDetectionStatus_ReflectsRunnerAndOverridePath()
    {
        var runner = new FakeCliRunner(new()
        {
            ["claude"] = "/usr/local/bin/claude",
            ["custom-ai"] = "/opt/custom-ai",
        });
        var vm = CreateVm(cliRunner: runner);

        vm.SelectedProvider = AiProviderKind.ClaudeCli;
        Assert.True(vm.IsCliFound);
        Assert.Contains("/usr/local/bin/claude", vm.CliDetectionStatus);

        vm.SelectedProvider = AiProviderKind.CodexCli;
        Assert.False(vm.IsCliFound);
        Assert.Contains("Not found on PATH", vm.CliDetectionStatus);

        vm.ExecutablePath = "custom-ai";
        Assert.True(vm.IsCliFound);
        Assert.Contains("/opt/custom-ai", vm.CliDetectionStatus);
    }

    [Fact]
    public async Task TestConnectionCommand_UpdatesSuccessAndFailureStates()
    {
        var okVm = CreateVm(aiClient: new FakeAiClient((_, _) => "OK"));
        okVm.SelectedProvider = AiProviderKind.Ollama;
        await okVm.TestConnectionCommand.ExecuteAsync(null);
        Assert.True(okVm.TestSucceeded);
        Assert.False(okVm.TestFailed);
        Assert.Contains("Connected to Ollama (Local)", okVm.TestStatusText);

        var failVm = CreateVm(aiClient: new FakeAiClient((_, _) => throw new InvalidOperationException("connection refused")));
        failVm.SelectedProvider = AiProviderKind.Ollama;
        await failVm.TestConnectionCommand.ExecuteAsync(null);
        Assert.False(failVm.TestSucceeded);
        Assert.True(failVm.TestFailed);
        Assert.Contains("connection refused", failVm.TestStatusText);
    }
}
