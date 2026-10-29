using System.Text;
using System.Text.Json;
using Ghostman.Core.Models;

namespace Ghostman.Core.Storage;

public class JsonAppDataStore(string path) : IAppDataStore
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    string? lastSaved;   // the JSON last written, so an unchanged autosave does no I/O
    bool readOnly;       // an unreadable file could not be set aside: never overwrite it

    /// <summary>Where the app keeps its data: %APPDATA%\Ghostman\data.json, or the file named by the GHOSTMAN_DATA environment variable (lets a test run use a throw-away file).</summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("GHOSTMAN_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ghostman", "data.json");

    public string? Warning { get; private set; }

    public AppData Load()
    {
        try { return JsonSerializer.Deserialize<AppData>(File.ReadAllText(path)) ?? new(); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new(); } // first start
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Keep the unreadable file: it may still be recoverable by hand. Start empty either way.
            var backup = $"{path}.{DateTime.Now:yyyyMMdd-HHmmss}.corrupt";
            try
            {
                File.Move(path, backup);
                Warning = $"Your data file could not be read ({e.Message}). It was kept as\n{backup}\nand Ghostman started with empty data.";
            }
            catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException)
            {
                readOnly = true;
                Warning = $"Your data file {path} could not be read ({e.Message}) and could not be set aside ({moveError.Message}). Ghostman started with empty data and will not save, so the file is left as it is.";
            }
            return new();
        }
    }

    /// <summary>Writes atomically (temp file, then replace): a failed or interrupted save leaves the old file intact. Throws IOException/UnauthorizedAccessException on failure.</summary>
    public void Save(AppData data)
    {
        if (readOnly) throw new IOException($"Not saving: {path} could not be read at start-up and is kept as it is.");
        var json = JsonSerializer.Serialize(data, Options);
        if (json == lastSaved) return;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        try
        {
            using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                file.Write(Encoding.UTF8.GetBytes(json));
                file.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch (UnauthorizedAccessException e) { throw new UnauthorizedAccessException($"Access to {path} is denied (is the file read-only?).", e); }
        finally { try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        lastSaved = json;
    }
}
