using System.Text.Json;
using Ghostman.Core.Models;

namespace Ghostman.Core.Storage;

public class JsonAppDataStore(string path) : IAppDataStore
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Where the app keeps its data: %APPDATA%\Ghostman\data.json, or the file named by the GHOSTMAN_DATA environment variable (lets a test run use a throw-away file).</summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("GHOSTMAN_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ghostman", "data.json");

    public AppData Load()
    {
        try { return JsonSerializer.Deserialize<AppData>(File.ReadAllText(path)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); } // missing or corrupt -> start fresh
    }

    public void Save(AppData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(data, Options));
    }
}
