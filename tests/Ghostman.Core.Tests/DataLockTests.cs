using System.Diagnostics;
using Ghostman.Core.Storage;

namespace Ghostman.Tests;

/// <summary>
/// One process per data file (ADR 0030, plan step 1.4, issue #35). The second-process tests start this test
/// assembly again as a small program (see <see cref="Program"/>), so they prove the lock between real processes
/// on every operating system CI runs on.
/// </summary>
public class DataLockTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), $"ghostman-lock-{Guid.NewGuid():N}");
    readonly string path;
    readonly List<Process> children = new();

    public DataLockTests()
    {
        Directory.CreateDirectory(dir);
        path = Path.Combine(dir, "data.json");
    }

    public void Dispose()
    {
        foreach (var child in children)
        {
            if (!child.HasExited) { child.Kill(); child.WaitForExit(); }
            child.Dispose();
        }
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    /// <summary>Starts a second process that tries to take the lock; returns it and what it reported ("held" or "refused").</summary>
    (Process Process, string Answer) SecondProcess(string dataPath)
    {
        var host = Environment.ProcessPath is { } p && Path.GetFileNameWithoutExtension(p) == "dotnet" ? p : "dotnet";
        var child = Process.Start(new ProcessStartInfo(host)
        {
            ArgumentList = { typeof(DataLockTests).Assembly.Location, Program.HoldLock, dataPath },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!;
        children.Add(child);
        return (child, child.StandardOutput.ReadLine() ?? "the second process said nothing");
    }

    /// <summary>The lock, waiting up to ten seconds for another process's handle to be gone.</summary>
    DataLock? AcquireSoon()
    {
        for (var tries = 0; ; tries++)
        {
            var taken = DataLock.TryAcquire(path);
            if (taken != null || tries == 100) return taken;
            Thread.Sleep(100);
        }
    }

    [Fact]
    public void TryAcquire_FreeFile_IsGrantedAndLeavesTheDataFileAlone()
    {
        File.WriteAllText(path, "{}");

        using var held = DataLock.TryAcquire(path);

        Assert.NotNull(held);
        Assert.Equal("{}", File.ReadAllText(path));
        Assert.True(File.Exists(path + ".lock"));
    }

    [Fact]
    public void TryAcquire_WhileHeld_IsRefused()
    {
        using var first = DataLock.TryAcquire(path);

        Assert.Null(DataLock.TryAcquire(path));
    }

    [Fact]
    public void TryAcquire_AfterRelease_IsGrantedAgain()
    {
        DataLock.TryAcquire(path)!.Dispose();

        using var again = DataLock.TryAcquire(path);

        Assert.NotNull(again);
    }

    [Fact]
    public void TryAcquire_AnotherDataFile_IsNotAffected()
    {
        using var first = DataLock.TryAcquire(path);

        using var other = DataLock.TryAcquire(Path.Combine(dir, "other.json"));

        Assert.NotNull(other);
    }

    [Fact]
    public void TryAcquire_SameFileSpelledAnotherWay_IsRefused()
    {
        using var first = DataLock.TryAcquire(path);

        Assert.Null(DataLock.TryAcquire(Path.Combine(dir, "sub", "..", "data.json")));
    }

    [Fact]
    public void TryAcquire_FolderThatDoesNotExistYet_CreatesItAsAFirstStartNeeds()
    {
        using var held = DataLock.TryAcquire(Path.Combine(dir, "new", "data.json"));

        Assert.NotNull(held);
    }

    [Fact]
    public void TryAcquire_WhereTheLockCannotBeCreated_IsRefusedInsteadOfThrowing()
    {
        Directory.CreateDirectory(path + ".lock"); // a folder sits where the lock file must go

        Assert.Null(DataLock.TryAcquire(path));
    }

    [Fact]
    public void TryAcquire_HeldByAnotherProcess_IsRefused()
    {
        var (_, answer) = SecondProcess(path);
        Assert.Equal("held", answer);

        Assert.Null(DataLock.TryAcquire(path));
    }

    [Fact]
    public void TryAcquire_InAnotherProcessWhileHeldHere_IsRefused()
    {
        using var mine = DataLock.TryAcquire(path);

        var (_, answer) = SecondProcess(path);

        Assert.Equal("refused", answer);
    }

    [Fact]
    public void TryAcquire_AfterTheHoldingProcessWasKilled_IsGranted()
    {
        var (child, answer) = SecondProcess(path);
        Assert.Equal("held", answer);

        child.Kill();
        child.WaitForExit();

        using var mine = AcquireSoon();
        Assert.NotNull(mine);
    }
}

/// <summary>
/// Entry point of the test assembly. The test runner never calls it; <see cref="DataLockTests"/> starts the
/// assembly as a second process that takes a data lock, says whether it got it, and holds it until its input closes.
/// </summary>
public static class Program
{
    public const string HoldLock = "hold-lock";

    public static int Main(string[] args)
    {
        if (args is not [HoldLock, var dataPath]) return 0;
        using var held = DataLock.TryAcquire(dataPath);
        Console.WriteLine(held == null ? "refused" : "held");
        if (held != null) Console.In.ReadLine();
        return 0;
    }
}
