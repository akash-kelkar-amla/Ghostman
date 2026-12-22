using Ghostman.Core.Ai;
using Ghostman.Core.Models;

namespace Ghostman.Tests;

public class CliAgentProviderTests
{
    sealed class FakeCliRunner(Func<string, IReadOnlyList<string>, string, AiCliResult> run, Dictionary<string, string>? executables = null) : IAiCliRunner
    {
        public string? LastExecutable { get; private set; }
        public IReadOnlyList<string>? LastArgs { get; private set; }
        public string? LastStdin { get; private set; }

        public string? FindExecutable(string commandName) =>
            executables != null && executables.TryGetValue(commandName, out var full) ? full : null;

        public Task<AiCliResult> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            string stdinText,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            LastExecutable = executablePath;
            LastArgs = arguments;
            LastStdin = stdinText;
            return Task.FromResult(run(executablePath, arguments, stdinText));
        }
    }

    [Fact]
    public async Task ClaudeCli_BuildsExpectedArgsAndSendsCombinedPromptOnStdin()
    {
        var runner = new FakeCliRunner(
            (_, _, _) => new AiCliResult(0, "Claude output\n", ""),
            new() { ["claude"] = "/usr/local/bin/claude" });
        using var http = new HttpClient();
        var factory = new AiProviderFactory(http, cliRunner: runner);
        var settings = new RequestSettings();
        settings.Ai.GetOrCreate(AiProviderKind.ClaudeCli).Model = "sonnet";

        var provider = factory.Create(AiProviderKind.ClaudeCli, settings);
        var result = await provider.CompleteAsync(new AiCompletionRequest("sys prompt", "user prompt"));

        Assert.Equal("Claude output", result);
        Assert.Equal("/usr/local/bin/claude", runner.LastExecutable);
        Assert.Equal(["-p", "--output-format", "text", "--safe-mode", "--model", "sonnet"], runner.LastArgs);
        Assert.Contains("sys prompt", runner.LastStdin);
        Assert.Contains("user prompt", runner.LastStdin);
    }

    [Fact]
    public async Task GeminiCli_AndCodexCli_BuildExpectedArgs()
    {
        var runner = new FakeCliRunner(
            (_, _, _) => new AiCliResult(0, "ok", ""),
            new() { ["gemini"] = "/bin/gemini", ["codex"] = "/bin/codex" });
        using var http = new HttpClient();
        var factory = new AiProviderFactory(http, cliRunner: runner);
        var settings = new RequestSettings();

        await factory.Create(AiProviderKind.GeminiCli, settings).CompleteAsync(new AiCompletionRequest("s", "p"));
        Assert.Equal(["-p", ""], runner.LastArgs);

        settings.Ai.GetOrCreate(AiProviderKind.CodexCli).Model = "o4-mini";
        await factory.Create(AiProviderKind.CodexCli, settings).CompleteAsync(new AiCompletionRequest("s", "p"));
        Assert.Equal(["exec", "-", "-m", "o4-mini"], runner.LastArgs);
    }

    [Fact]
    public async Task CustomCli_ParsesQuotedExtraArgsWithoutShell()
    {
        var runner = new FakeCliRunner(
            (_, _, _) => new AiCliResult(0, "custom ok", ""),
            new() { ["my-agent"] = "C:\\tools\\my-agent.exe" });
        using var http = new HttpClient();
        var factory = new AiProviderFactory(http, cliRunner: runner);
        var settings = new RequestSettings();
        var cfg = settings.Ai.GetOrCreate(AiProviderKind.CustomCli);
        cfg.ExecutablePath = "my-agent";
        cfg.ExtraArgs = "--mode fast --tag \"api helper\" --note 'single quoted'";

        var result = await factory.Create(AiProviderKind.CustomCli, settings)
            .CompleteAsync(new AiCompletionRequest("s", "p"));

        Assert.Equal("custom ok", result);
        Assert.Equal(["--mode", "fast", "--tag", "api helper", "--note", "single quoted"], runner.LastArgs);
    }

    [Fact]
    public async Task MissingExecutable_ThrowsClearMessage()
    {
        var runner = new FakeCliRunner((_, _, _) => new AiCliResult(0, "unused", ""));
        using var http = new HttpClient();
        var factory = new AiProviderFactory(http, cliRunner: runner);
        var settings = new RequestSettings();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            factory.Create(AiProviderKind.ClaudeCli, settings).CompleteAsync(new AiCompletionRequest("s", "p")));
        Assert.Contains("not found on PATH", ex.Message);

        var customEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            factory.Create(AiProviderKind.CustomCli, settings).CompleteAsync(new AiCompletionRequest("s", "p")));
        Assert.Contains("executable path is not configured", customEx.Message);
    }

    [Fact]
    public async Task NonZeroExitCode_AndEmptyOutput_ThrowHelpfulErrors()
    {
        var failRunner = new FakeCliRunner(
            (_, _, _) => new AiCliResult(2, "", "auth required"),
            new() { ["claude"] = "/bin/claude" });
        var failProvider = new CliAgentProvider(AiProviderKind.ClaudeCli, "Claude Code (CLI)", failRunner, "claude");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            failProvider.CompleteAsync(new AiCompletionRequest("s", "p")));
        Assert.Contains("exited with code 2", ex.Message);
        Assert.Contains("auth required", ex.Message);

        var emptyRunner = new FakeCliRunner(
            (_, _, _) => new AiCliResult(0, "   \n", ""),
            new() { ["claude"] = "/bin/claude" });
        var emptyProvider = new CliAgentProvider(AiProviderKind.ClaudeCli, "Claude Code (CLI)", emptyRunner, "claude");
        var emptyEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            emptyProvider.CompleteAsync(new AiCompletionRequest("s", "p")));
        Assert.Contains("empty response", emptyEx.Message);
    }
}
