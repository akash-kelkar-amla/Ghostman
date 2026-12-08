using Ghostman.Desktop;
using Ghostman.Desktop.Storage;

namespace Ghostman.Desktop.Tests;

/// <summary>
/// The macOS / Linux key stores (ADR 0063) on any OS: the shared create-once logic with an in-memory store, and the
/// secret-tool arguments and stdin with a fake runner. The real Keychain and Secret Service need a macOS / Linux run.
/// </summary>
public class OsKeyStoreTests
{
    const string KeyPath = "/home/ann/.config/Ghostman/data.json.key";

    /// <summary>A secret store in memory: what was stored, whether lookups fail, whether storing works.</summary>
    sealed class MemoryStore(string? existing = null) : OsKeyStore(KeyPath)
    {
        public string? Value = existing;
        public bool Broken, Refuses, Garbles;
        public int Stores;
        protected override (Found Found, string? Value) Lookup() =>
            Broken ? (Found.Error, null) : Value == null ? (Found.No, null) : (Found.Yes, Garbles ? "x" + Value : Value + "\n");
        protected override bool Store(string value) { Stores++; if (Refuses) return false; Value = value; return true; }
    }

    [Fact]
    public void First_use_creates_a_32_byte_key_once_and_every_later_use_reads_the_same()
    {
        var store = new MemoryStore();
        var first = store.Key();
        var again = store.Key();

        Assert.Equal(32, first!.Length);
        Assert.Equal(first, again);
        Assert.Equal(1, store.Stores);
        Assert.Equal(first, new MemoryStore(store.Value).Key()); // another start of the app
    }

    [Fact]
    public void An_unreadable_store_or_a_value_that_is_not_a_key_gives_no_key_and_never_replaces_it()
    {
        Assert.Null(new MemoryStore { Broken = true }.Key());

        var notAKey = new MemoryStore("not base64!");
        Assert.Null(notAKey.Key());
        Assert.Equal(0, notAKey.Stores);
        Assert.Equal("not base64!", notAKey.Value);

        var shortKey = new MemoryStore(Convert.ToBase64String(new byte[16]));
        Assert.Null(shortKey.Key());
        Assert.Equal(0, shortKey.Stores);
    }

    [Fact]
    public void A_key_the_store_refuses_or_gives_back_changed_is_not_used()
    {
        Assert.Null(new MemoryStore { Refuses = true }.Key());
        Assert.Null(new MemoryStore { Garbles = true }.Key());
    }

    [Fact]
    public void Secret_tool_is_asked_by_service_and_account_and_gets_the_new_key_on_stdin_only()
    {
        var calls = new List<(IReadOnlyList<string> Args, string? Stdin)>();
        string? kept = null;
        var store = new SecretToolKeyStore(KeyPath, (args, stdin) =>
        {
            calls.Add((args, stdin));
            if (args[0] == "store") { kept = stdin; return (0, "", ""); }
            return kept == null ? (1, "", "") : (0, kept, "");
        });

        var key = store.Key();

        Assert.Equal(32, key!.Length);
        var account = Path.GetFullPath(KeyPath);
        Assert.Equal(["lookup", "service", "Ghostman", "account", account], calls[0].Args);
        Assert.Equal(["store", "--label=Ghostman device key", "service", "Ghostman", "account", account], calls[1].Args);
        Assert.Equal(Convert.ToBase64String(key), calls[1].Stdin);
        Assert.DoesNotContain(calls, c => c.Args.Any(a => a.Contains(calls[1].Stdin!)));
        Assert.Equal(3, calls.Count); // lookup, store, read back
    }

    [Fact]
    public void Secret_tool_missing_or_without_a_session_bus_gives_no_key_and_stores_nothing()
    {
        foreach (var failure in new[] { (-1, "", "No such file or directory"), (1, "", "Cannot autolaunch D-Bus without X11 $DISPLAY") })
        {
            var stores = 0;
            var store = new SecretToolKeyStore(KeyPath, (args, _) => { if (args[0] == "store") stores++; return failure; });
            Assert.Null(store.Key());
            Assert.Equal(0, stores);
        }
    }

    [Fact]
    public void On_Windows_the_shell_sends_bot_checked_hosts_through_the_Edge_engine_and_elsewhere_directly()
    {
        var executor = Shell.NewExecutor(Path.Combine(Path.GetTempPath(), "ghostman-desktop-tests", "data.json"));
        if (OperatingSystem.IsWindows()) Assert.IsType<Ghostman.Desktop.Http.BrowserEngineHandler>(executor.Browser);
        else Assert.Null(executor.Browser);
    }

    [Fact]
    public void The_shell_picks_the_store_of_this_operating_system()
    {
        var keys = Shell.KeysFor(KeyPath);
        if (OperatingSystem.IsWindows()) Assert.IsType<DpapiKeyStore>(keys);
        else if (OperatingSystem.IsMacOS()) Assert.IsType<MacKeychainKeyStore>(keys);
        else if (OperatingSystem.IsLinux()) Assert.IsType<SecretToolKeyStore>(keys);
    }

    [Fact]
    public void RunProcess_drains_output_and_handles_timeouts_cleanly()
    {
        var okStart = new System.Diagnostics.ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        okStart.ArgumentList.Add("--version");
        var (okExit, okOut, _) = SecretToolKeyStore.RunProcess(okStart, null);
        Assert.Equal(0, okExit);
        Assert.False(string.IsNullOrWhiteSpace(okOut));

        var slowStart = new System.Diagnostics.ProcessStartInfo(OperatingSystem.IsWindows() ? "cmd" : "sh")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (OperatingSystem.IsWindows())
        {
            slowStart.ArgumentList.Add("/c");
            slowStart.ArgumentList.Add("ping -n 6 127.0.0.1 >nul");
        }
        else
        {
            slowStart.ArgumentList.Add("-c");
            slowStart.ArgumentList.Add("sleep 5");
        }

        var (slowExit, _, slowErr) = SecretToolKeyStore.RunProcess(slowStart, null, timeoutMs: 100, streamDrainMs: 500);
        Assert.Equal(-1, slowExit);
        Assert.Equal("timed out", slowErr);
    }
}
