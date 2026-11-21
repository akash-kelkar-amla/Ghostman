namespace Ghostman.Core.Storage;

/// <summary>The last step of an atomic save: moves the finished temp file over the real one.</summary>
public static class SafeMove
{
    /// <summary>
    /// Like <see cref="File.Move(string, string, bool)"/> with overwrite, but retries for about half a second: on Windows an
    /// antivirus or indexer briefly opens a just-written file, and the move then fails with "access denied" or a sharing
    /// violation. A failure that lasts (a read-only file) is thrown as before.
    /// </summary>
    public static void Over(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { File.Move(from, to, overwrite: true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 10) { Thread.Sleep(50); }
        }
    }

    /// <summary>
    /// Like <see cref="Directory.Move(string, string)"/>, but retries on Windows when an antivirus or indexer briefly locks the folder.
    /// </summary>
    public static void Folder(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { Directory.Move(from, to); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 10) { Thread.Sleep(50); }
        }
    }
}
