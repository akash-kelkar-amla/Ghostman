using System.Diagnostics;
using System.Text;

namespace Ghostman.Core.Ai;

/// <summary>Result captured from invoking a local CLI coding agent.</summary>
public sealed record AiCliResult(int ExitCode, string StdOut, string StdErr);

/// <summary>
/// Abstraction for locating and safely executing local CLI AI agents (ADR 0093).
/// Uses <see cref="ProcessStartInfo.ArgumentList"/> with stdin/stdout redirection and never invokes a shell.
/// </summary>
public interface IAiCliRunner
{
    string? FindExecutable(string commandName);

    Task<AiCliResult> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        string stdinText,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}

/// <summary>Default <see cref="IAiCliRunner"/> backed by <see cref="System.Diagnostics.Process"/>.</summary>
public sealed class ProcessAiCliRunner : IAiCliRunner
{
    public static ProcessAiCliRunner Instance { get; } = new();

    public string? FindExecutable(string commandName)
    {
        if (string.IsNullOrWhiteSpace(commandName)) return null;

        var trimmed = commandName.Trim();
        if (Path.IsPathRooted(trimmed))
            return File.Exists(trimmed) ? trimmed : null;

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;

        var extensions = OperatingSystem.IsWindows()
            ? GetWindowsExtensions()
            : [""];

        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dir = rawDir.Trim('"');
            if (string.IsNullOrEmpty(dir)) continue;

            foreach (var ext in extensions)
            {
                var candidate = string.IsNullOrEmpty(ext) || trimmed.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                    ? Path.Combine(dir, trimmed)
                    : Path.Combine(dir, trimmed + ext);

                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    public async Task<AiCliResult> RunAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        string stdinText,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Executable path must not be empty.", nameof(executablePath));

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var arg in arguments)
            startInfo.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException($"Failed to start CLI agent '{executablePath}'.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeout > TimeSpan.Zero)
            timeoutCts.CancelAfter(timeout);

        try
        {
            var stdOutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stdErrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await process.StandardInput.WriteAsync(stdinText.AsMemory(), timeoutCts.Token);
            await process.StandardInput.FlushAsync(timeoutCts.Token);
            process.StandardInput.Close();

            await process.WaitForExitAsync(timeoutCts.Token);

            var stdOut = await stdOutTask;
            var stdErr = await stdErrTask;
            return new AiCliResult(process.ExitCode, stdOut, stdErr);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKillTree(process);
            throw new TimeoutException($"CLI agent '{Path.GetFileName(executablePath)}' timed out after {timeout.TotalSeconds:0}s.");
        }
        catch
        {
            TryKillTree(process);
            throw;
        }
    }

    static string[] GetWindowsExtensions()
    {
        var pathext = Environment.GetEnvironmentVariable("PATHEXT");
        if (string.IsNullOrWhiteSpace(pathext))
            return [".exe", ".cmd", ".bat", ""];

        var list = pathext.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        list.Add("");
        return [.. list];
    }

    static void TryKillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
        }
    }
}
