namespace Ghostman.Core.Storage;

/// <summary>File moves and deletes that get past a brief lock; <see cref="Over"/> is the last step of an atomic save.</summary>
public static class SafeMove
{
    /// <summary>Like <see cref="File.Move(string, string, bool)"/> with overwrite, but retries: moves the finished temp file over the real one.</summary>
    public static void Over(string from, string to) => Retry(() => File.Move(from, to, overwrite: true));

    /// <summary>Like <see cref="Directory.Move(string, string)"/>, but retries.</summary>
    public static void Folder(string from, string to) => Retry(() => Directory.Move(from, to));

    /// <summary>
    /// Tries for about half a second: on Windows an antivirus or indexer briefly opens a just-written file, and the action
    /// then fails with "access denied" or a sharing violation. A failure that lasts (a read-only file) is thrown as before.
    /// </summary>
    public static void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { action(); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 10) { Thread.Sleep(50); }
        }
    }
}
