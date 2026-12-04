using Ghostman.Core.Storage;

namespace Ghostman.Tests;

public class SafeMoveTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("ghostman-move-").FullName;

    public void Dispose() => Directory.Delete(dir, true);

    [Fact]   // what an antivirus scan of the just-written file does to the save
    public async Task Waits_for_a_brief_lock_on_the_target_to_go_away()
    {
        var (tmp, target) = (Path.Combine(dir, "a.tmp"), Path.Combine(dir, "a.json"));
        File.WriteAllText(tmp, "new");
        File.WriteAllText(target, "old");
        var held = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Delay(150).ContinueWith(_ => held.Dispose());

        SafeMove.Over(tmp, target);

        await release;
        Assert.Equal("new", File.ReadAllText(target));
        Assert.False(File.Exists(tmp));
    }

    [Fact]
    public void A_lock_that_stays_still_fails()
    {
        if (!OperatingSystem.IsWindows()) return; // POSIX rename replaces an open target without locking
        var (tmp, target) = (Path.Combine(dir, "b.tmp"), Path.Combine(dir, "b.json"));
        File.WriteAllText(tmp, "new");
        File.WriteAllText(target, "old");
        using var held = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.ThrowsAny<Exception>(() => SafeMove.Over(tmp, target));
        Assert.True(File.Exists(tmp));
    }
}
