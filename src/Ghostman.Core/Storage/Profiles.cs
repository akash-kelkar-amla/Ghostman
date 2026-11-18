using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Ghostman.Core.Storage;

/// <summary>
/// The profiles on this device (ADRs 0030 and 0034): the local profile in the root folder, and one folder per
/// account under <c>accounts\</c>. <c>accounts.json</c> in the root lists the accounts and names the one to open
/// at start. A process works on exactly one profile; moving to another one is a restart.
/// </summary>
public sealed class Profiles(string root)
{
    /// <summary>One account profile as listed in <c>accounts.json</c>. Nothing secret.</summary>
    public record Entry(string Key, string Issuer, string Account);

    record Listing(string? Open, List<Entry>? Accounts);

    /// <summary><c>%APPDATA%\Ghostman</c>, or the folder named by GHOSTMAN_HOME (ADR 0034, amendment point 4).</summary>
    public static string DefaultRoot =>
        Environment.GetEnvironmentVariable("GHOSTMAN_HOME") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ghostman");

    /// <summary>The account's folder name: never changes for one issuer and subject (ADR 0034, amendment point 1).</summary>
    public static string Key(string issuer, string subject) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(issuer + "\n" + subject)))[..32];

    string ListPath => Path.Combine(root, "accounts.json");

    /// <summary>The profile's data file; <paramref name="key"/> null is the local profile.</summary>
    public string DataPath(string? key) =>
        key == null ? Path.Combine(root, "data.json") : Path.Combine(root, "accounts", key, "data.json");

    /// <summary>Where a profile's sign-in is remembered, next to its data.</summary>
    public string SessionPath(string? key) => Path.Combine(Path.GetDirectoryName(DataPath(key))!, "session.json");

    public IReadOnlyList<Entry> Accounts => Read().Accounts ?? [];

    /// <summary>The account to open at start; null (the local profile) when none is named, the file is damaged or the folder is gone.</summary>
    public string? Open => Read().Open is { } key && Accounts.Any(a => a.Key == key) && Directory.Exists(Path.GetDirectoryName(DataPath(key))) ? key : null;

    /// <summary>True when this account already has a folder on this device.</summary>
    public bool Exists(string key) => Directory.Exists(Path.GetDirectoryName(DataPath(key)));

    /// <summary>
    /// Creates the account's folder if it is new, filled with a copy of the local data and its key when
    /// <paramref name="copyLocal"/> (ADR 0034, point 8; the session is never copied), and lists it as the one to open.
    /// The local profile is not changed.
    /// </summary>
    public void Enter(Entry account, bool copyLocal)
    {
        var data = DataPath(account.Key);
        if (!Exists(account.Key))
        {
            // Filled in a side folder and renamed into place, so a crash never leaves a half-copied account.
            var folder = Path.GetDirectoryName(data)!;
            var building = folder + ".new";
            if (Directory.Exists(building)) Directory.Delete(building, recursive: true);
            Directory.CreateDirectory(building);
            var local = DataPath(null);
            if (copyLocal)
                foreach (var file in new[] { local, local + ".key" })
                    if (File.Exists(file)) File.Copy(file, Path.Combine(building, Path.GetFileName(file)));
            Directory.Move(building, folder);
        }
        var accounts = Accounts.Where(a => a.Key != account.Key).Append(account).ToList();
        Write(new(account.Key, accounts));
    }

    Listing Read()
    {
        try { return JsonSerializer.Deserialize<Listing>(File.ReadAllText(ListPath)) ?? new(null, null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(null, null); }
    }

    void Write(Listing listing)
    {
        Directory.CreateDirectory(root);
        var tmp = ListPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(listing, new JsonSerializerOptions { WriteIndented = true }));
        SafeMove.Over(tmp, ListPath);
    }
}
