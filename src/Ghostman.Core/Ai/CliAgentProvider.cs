using System.Text;
using Ghostman.Core.Models;

namespace Ghostman.Core.Ai;

/// <summary>
/// <see cref="IAiProvider"/> backed by a local CLI coding agent (Claude Code, Gemini CLI, Codex, or custom command).
/// Prompts are written to stdin with no shell interpolation (ADR 0093).
/// </summary>
public sealed class CliAgentProvider : IAiProvider
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);

    readonly IAiCliRunner runner;
    readonly string defaultCommand;
    readonly string? configuredExecutable;
    readonly string? defaultModel;
    readonly string? extraArgs;
    readonly TimeSpan timeout;

    public CliAgentProvider(
        AiProviderKind kind,
        string displayName,
        IAiCliRunner runner,
        string defaultCommand,
        string? configuredExecutable = null,
        string? defaultModel = null,
        string? extraArgs = null,
        TimeSpan? timeout = null)
    {
        Kind = kind;
        DisplayName = displayName;
        this.runner = runner ?? throw new ArgumentNullException(nameof(runner));
        this.defaultCommand = defaultCommand?.Trim() ?? "";
        this.configuredExecutable = configuredExecutable?.Trim();
        this.defaultModel = defaultModel?.Trim();
        this.extraArgs = extraArgs?.Trim();
        this.timeout = timeout ?? DefaultTimeout;
    }

    public AiProviderKind Kind { get; }
    public string DisplayName { get; }
    public bool RequiresApiKey => false;
    public IReadOnlyList<string> DefaultModels => [];

    public static string DefaultCommandFor(AiProviderKind kind) => kind switch
    {
        AiProviderKind.ClaudeCli => "claude",
        AiProviderKind.GeminiCli => "gemini",
        AiProviderKind.CodexCli => "codex",
        AiProviderKind.CustomCli => "",
        _ => "",
    };

    public string? ResolveExecutablePath()
    {
        if (!string.IsNullOrWhiteSpace(configuredExecutable))
            return runner.FindExecutable(configuredExecutable) ?? (File.Exists(configuredExecutable) ? configuredExecutable : null);

        if (string.IsNullOrWhiteSpace(defaultCommand))
            return null;

        return runner.FindExecutable(defaultCommand);
    }

    public async Task<string> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var executable = ResolveExecutablePath();
        if (string.IsNullOrWhiteSpace(executable))
        {
            var target = !string.IsNullOrWhiteSpace(configuredExecutable) ? configuredExecutable : defaultCommand;
            if (string.IsNullOrWhiteSpace(target))
                throw new InvalidOperationException($"{DisplayName} executable path is not configured. Set it in Settings > General > AI Provider.");
            throw new InvalidOperationException($"{DisplayName} ('{target}') was not found on PATH. Install it or set its path in Settings > General > AI Provider.");
        }

        var model = string.IsNullOrWhiteSpace(request.Model) ? defaultModel : request.Model.Trim();
        var args = BuildArguments(Kind, model, extraArgs);
        var stdin = FormatStdinPrompt(request);

        var result = await runner.RunAsync(executable, args, stdin, timeout, cancellationToken);
        if (result.ExitCode != 0)
        {
            var detail = !string.IsNullOrWhiteSpace(result.StdErr)
                ? result.StdErr.Trim()
                : !string.IsNullOrWhiteSpace(result.StdOut)
                    ? result.StdOut.Trim()
                    : "No error output.";
            throw new InvalidOperationException($"{DisplayName} exited with code {result.ExitCode}: {Truncate(detail, 500)}");
        }

        var output = result.StdOut.Trim();
        if (string.IsNullOrEmpty(output))
            throw new InvalidOperationException($"{DisplayName} returned an empty response.");

        return output;
    }

    internal static IReadOnlyList<string> BuildArguments(AiProviderKind kind, string? model, string? extraArgs)
    {
        var args = new List<string>();
        switch (kind)
        {
            case AiProviderKind.ClaudeCli:
                args.Add("-p");
                args.Add("--output-format");
                args.Add("text");
                // The user's plugins, hooks and MCP servers add about a minute per call and can write into the answer.
                args.Add("--safe-mode");
                if (!string.IsNullOrWhiteSpace(model))
                {
                    args.Add("--model");
                    args.Add(model.Trim());
                }
                break;

            case AiProviderKind.GeminiCli:
                args.Add("-p");
                args.Add("");
                if (!string.IsNullOrWhiteSpace(model))
                {
                    args.Add("-m");
                    args.Add(model.Trim());
                }
                break;

            case AiProviderKind.CodexCli:
                args.Add("exec");
                args.Add("-");
                if (!string.IsNullOrWhiteSpace(model))
                {
                    args.Add("-m");
                    args.Add(model.Trim());
                }
                break;

            case AiProviderKind.CustomCli:
                break;
        }

        if (!string.IsNullOrWhiteSpace(extraArgs))
            args.AddRange(SplitArguments(extraArgs));

        return args;
    }

    internal static string FormatStdinPrompt(AiCompletionRequest request)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(request.SystemInstruction))
        {
            sb.AppendLine(request.SystemInstruction.Trim());
            sb.AppendLine();
        }
        sb.Append(request.Prompt.Trim());
        return sb.ToString();
    }

    /// <summary>Splits a CLI argument string into individual tokens without invoking a shell.</summary>
    internal static IReadOnlyList<string> SplitArguments(string input)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        var inSingle = false;
        var inDouble = false;

        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c == '\\' && !inSingle && i + 1 < input.Length)
            {
                current.Append(input[++i]);
                continue;
            }
            if (c == '"' && !inSingle)
            {
                inDouble = !inDouble;
                continue;
            }
            if (c == '\'' && !inDouble)
            {
                inSingle = !inSingle;
                continue;
            }
            if (char.IsWhiteSpace(c) && !inSingle && !inDouble)
            {
                if (current.Length > 0)
                {
                    args.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(c);
        }

        if (current.Length > 0)
            args.Add(current.ToString());

        return args;
    }

    static string Truncate(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..maxChars] + "...";
}
