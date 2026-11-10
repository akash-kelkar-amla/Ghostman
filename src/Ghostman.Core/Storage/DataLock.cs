namespace Ghostman.Core.Storage;

/// <summary>
/// Makes sure one process at a time works on a data file (ADR 0030, fixes #35): two processes would each write the
/// whole file and the last one would silently remove what the other added. The lock is a file next to the data
/// file, held open without sharing for as long as this object lives. The operating system lets go of it when the
/// process ends, however it ends, so a crash never leaves the data locked.
/// </summary>
public sealed class DataLock : IDisposable
{
    readonly FileStream held;

    DataLock(FileStream held) => this.held = held;

    /// <summary>
    /// Takes the lock for <paramref name="dataPath"/>. Null when another process holds it, or when it cannot be taken
    /// for any other reason (a folder that cannot be written): when in doubt, there are never two writers.
    /// Keep the result referenced until the process ends.
    /// </summary>
    public static DataLock? TryAcquire(string dataPath)
    {
        try
        {
            var path = Path.GetFullPath(dataPath) + ".lock";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return new(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Dispose() => held.Dispose();
}
