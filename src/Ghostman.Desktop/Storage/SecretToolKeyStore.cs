using System.ComponentModel;
using System.Diagnostics;

namespace Ghostman.Desktop.Storage;

/// <summary>
/// The Linux key store (ADR 0063): the Secret Service (GNOME Keyring, KWallet) through <c>secret-tool</c>
/// (libsecret-tools). The secret travels on stdin, never in the arguments. No tool, no session bus or a refusing keyring
/// answers "no key": secrets then live for the session only and the app says so.
/// </summary>
public sealed class SecretToolKeyStore(string keyPath, SecretToolKeyStore.Run? run = null) : OsKeyStore(keyPath)
{
    /// <summary>Runs secret-tool with these arguments and stdin; exit code, stdout and stderr. Replaceable in tests.</summary>
    public delegate (int Exit, string Out, string Error) Run(IReadOnlyList<string> args, string? stdin);

    readonly Run run = run ?? RunSecretTool;

    string[] Attributes => ["service", Service, "account", Account];

    protected override (Found Found, string? Value) Lookup()
    {
        var (exit, output, error) = run(["lookup", .. Attributes], null);
        return exit switch
        {
            0 when output.Length > 0 => (Found.Yes, output),
            1 when error.Trim().Length == 0 => (Found.No, null), // secret-tool says "not found" with exit 1 and nothing on stderr
            _ => (Found.Error, null),
        };
    }

    protected override bool Store(string value) =>
        run(["store", "--label=Ghostman device key", .. Attributes], value).Exit == 0;

    static (int, string, string) RunSecretTool(IReadOnlyList<string> args, string? stdin)
    {
        var start = new ProcessStartInfo("secret-tool")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (var a in args) start.ArgumentList.Add(a);
        return RunProcess(start, stdin);
    }

    internal static (int Exit, string Out, string Error) RunProcess(ProcessStartInfo start, string? stdin, int timeoutMs = 30_000, int streamDrainMs = 2_000)
    {
        try
        {
            using var process = Process.Start(start);
            if (process is null) return (-1, "", "process failed to start");
            if (stdin != null) process.StandardInput.Write(stdin);
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            // A locked keyring may prompt the user; past 30 s it counts as no key (ADR 0063).
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException) { }
                Task.WhenAll(output, error).Wait(streamDrainMs);
                return (-1, "", "timed out");
            }
            if (!Task.WhenAll(output, error).Wait(streamDrainMs))
                return (-1, "", "timed out reading output");
            return (process.ExitCode, output.Result, error.Result);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException) { return (-1, "", e.Message); }
    }
}
