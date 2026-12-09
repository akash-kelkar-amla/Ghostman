namespace Ghostman.Desktop.Storage;

/// <summary>
/// The HTML files "Open in browser" hands to the system browser (ADR 0075): each response is written to a new
/// <c>preview-&lt;guid&gt;.html</c> in a folder of this run's own under the profile's temp folder, and the folder is
/// deleted when the app exits. Folders an earlier run left behind (a crash) are deleted when the next one starts.
/// </summary>
public sealed class PreviewFiles : IDisposable
{
    const string Prefix = "preview-";
    readonly string folder;

    public PreviewFiles(string tempFolder)
    {
        DeleteFolders(tempFolder);
        folder = Path.Combine(tempFolder, Prefix + Guid.NewGuid().ToString("N"));
    }

    /// <summary>Writes the page to a new file and returns its full path.</summary>
    public string Write(string html)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{Prefix}{Guid.NewGuid():N}.html");
        File.WriteAllText(path, html);
        return path;
    }

    public void Dispose() => Delete(folder);

    static void DeleteFolders(string tempFolder)
    {
        if (!Directory.Exists(tempFolder)) return;
        foreach (var old in Directory.EnumerateDirectories(tempFolder, Prefix + "*")) Delete(old);
    }

    static void Delete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // a browser may still hold a file; the next start removes it
    }
}
