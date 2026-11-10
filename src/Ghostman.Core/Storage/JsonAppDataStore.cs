using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.Models;

namespace Ghostman.Core.Storage;

/// <param name="path">The data file.</param>
/// <param name="now">The clock used to name backups; the system clock unless a test supplies one.</param>
public class JsonAppDataStore(string path, Func<DateTime>? now = null) : IAppDataStore
{
    const int BackupsKept = 5;
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    string? lastSaved;   // the JSON last written, so an unchanged autosave does no I/O
    /// <summary>The file must not be overwritten: unreadable and not set aside, newer than this build, or not backed up. <see cref="Warning"/> says which.</summary>
    public bool ReadOnly { get; private set; }
    bool pruneBackups;   // a backup was made by this load: thin out old ones once the migrated data is safely saved

    /// <summary>Where the app keeps its data: %APPDATA%\Ghostman\data.json, or the file named by the GHOSTMAN_DATA environment variable (lets a test run use a throw-away file).</summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("GHOSTMAN_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ghostman", "data.json");

    public string? Warning { get; private set; }

    public AppData Load()
    {
        try
        {
            // JsonObject refuses a repeated property name with ArgumentException; that file is as unreadable as any other bad JSON.
            JsonNode? node;
            try { node = JsonNode.Parse(File.ReadAllText(path)); }
            catch (ArgumentException e) { throw new JsonException(e.Message, e); }
            if (node is null) return new();
            if (node is not JsonObject root) throw new JsonException("The file does not hold a JSON object.");

            int version;
            try { version = DataMigrations.VersionOf(root); }
            catch (ArgumentException e) { throw new JsonException(e.Message, e); }

            if (version > DataMigrations.Current)
            {
                // Reading it would drop whatever this build does not know at the next save (ADR 0028): leave it alone.
                ReadOnly = true;
                var back = Backups().LastOrDefault() is { } bak ? $"\nTo keep using this version, close Ghostman and restore the backup\n{bak}" : "";
                Warning = $"{path} was written by a newer version of Ghostman (data version {version}; this version reads up to {DataMigrations.Current}). " +
                          $"Update Ghostman to open it. Ghostman started with empty data and will not save, so the file is left as it is.{back}";
                return new();
            }

            if (version < DataMigrations.Current)
            {
                DataMigrations.Run(root, version);
                try
                {
                    File.Copy(path, $"{path}.v{version}.{(now ?? (() => DateTime.Now))():yyyyMMdd-HHmmss}.bak", overwrite: true);
                    pruneBackups = true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    ReadOnly = true;
                    Warning = $"{path} is from an older version of Ghostman and could not be backed up before upgrading it ({e.Message}). " +
                              "Your data is shown, but Ghostman will not save, so the file is left as it is.";
                }
            }

            try { return root.Deserialize<AppData>() ?? new(); }
            catch (ArgumentException e) { throw new JsonException(e.Message, e); }
        }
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
                ReadOnly = true;
                Warning = $"Your data file {path} could not be read ({e.Message}) and could not be set aside ({moveError.Message}). Ghostman started with empty data and will not save, so the file is left as it is.";
            }
            return new();
        }
    }

    /// <summary>Writes atomically (temp file, then replace): a failed or interrupted save leaves the old file intact. Throws IOException/UnauthorizedAccessException on failure.</summary>
    public void Save(AppData data)
    {
        if (ReadOnly) throw new IOException($"Not saving: {path} is kept as it was at start-up.");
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

        if (!pruneBackups) return;
        pruneBackups = false;
        foreach (var old in Backups().SkipLast(BackupsKept))
            try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // an extra backup is harmless
    }

    /// <summary>The backups made before upgrades of this file, oldest first (by the time in their name).</summary>
    List<string> Backups()
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full)!;
        if (!Directory.Exists(dir)) return new();
        return Directory.GetFiles(dir, Path.GetFileName(full) + ".v*.bak")
            .OrderBy(f => f.Split('.')[^2], StringComparer.Ordinal).ToList();
    }
}
