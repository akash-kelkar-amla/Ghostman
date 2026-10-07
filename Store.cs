using System.IO;
using System.Text.Json;

namespace Ghostman;

public static class Store
{
    static readonly string Path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ghostman", "data.json");

    public static AppData Load()
    {
        try { return JsonSerializer.Deserialize<AppData>(File.ReadAllText(Path)) ?? new(); }
        catch { return new(); } // missing or corrupt file -> start fresh
    }

    public static void Save(AppData d)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.WriteAllText(Path, JsonSerializer.Serialize(d, new JsonSerializerOptions { WriteIndented = true }));
    }
}
