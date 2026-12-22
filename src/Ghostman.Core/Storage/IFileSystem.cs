namespace Ghostman.Core.Storage;

/// <summary>Minimal filesystem boundary for import/export flows so ViewModels stay testable without disk I/O (ADR 0092).</summary>
public interface IFileSystem
{
    string ReadAllText(string path);
    byte[] ReadAllBytes(string path);
    void WriteAllText(string path, string contents);
    Task WriteAllTextAsync(string path, string contents, CancellationToken ct = default);
    Stream Create(string path);
}

/// <summary>Default <see cref="IFileSystem"/> backed by <see cref="File"/>.</summary>
public sealed class PhysicalFileSystem : IFileSystem
{
    public static readonly PhysicalFileSystem Instance = new();

    public string ReadAllText(string path) => File.ReadAllText(path);

    public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);

    public void WriteAllText(string path, string contents) => File.WriteAllText(path, contents);

    public Task WriteAllTextAsync(string path, string contents, CancellationToken ct = default) =>
        File.WriteAllTextAsync(path, contents, ct);

    public Stream Create(string path) => File.Create(path);
}
