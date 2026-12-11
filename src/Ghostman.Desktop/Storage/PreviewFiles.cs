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

    /// <summary>
    /// The policy put at the top of every file (#235): no scripts, no requests but https images and styles, so a hostile
    /// page cannot run in the browser or probe local services. A policy of the page's own can only narrow it further.
    /// </summary>
    internal const string Policy = "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src data: https:; style-src 'unsafe-inline' https:\">";

    /// <summary>Writes the page, behind <see cref="Policy"/>, to a new file and returns its full path.</summary>
    public string Write(string html)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{Prefix}{Guid.NewGuid():N}.html");
        File.WriteAllText(path, WithPolicy(html));
        return path;
    }

    /// <summary>The policy goes after a leading doctype (the page keeps standards mode), else first; both put it in the head before any script.</summary>
    internal static string WithPolicy(string html)
    {
        var start = html.Length - html.TrimStart().Length;
        if (string.Compare(html, start, "<!DOCTYPE", 0, 9, StringComparison.OrdinalIgnoreCase) == 0 && html.IndexOf('>', start) is var end and >= 0)
            return html[..(end + 1)] + Policy + html[(end + 1)..];
        return Policy + html;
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
