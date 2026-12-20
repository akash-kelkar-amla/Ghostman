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

    /// <param name="Remove">Account folders signed out with "remove", deleted by the next process before it opens anything (ADR 0034, point 9).</param>
    record Listing(string? Open, List<Entry>? Accounts, List<string>? Remove = null);

    /// <summary><c>%APPDATA%\Ghostman</c>, or the folder named by GHOSTMAN_HOME (ADR 0034, amendment point 4).</summary>
    public static string DefaultRoot =>
        Environment.GetEnvironmentVariable("GHOSTMAN_HOME") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ghostman");

    /// <summary>The account's folder name: never changes for one issuer and subject (ADR 0034, amendment point 1).</summary>
    public static string Key(string issuer, string subject) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(issuer + "\n" + subject)))[..32];

    string ListPath => Path.Combine(root, "accounts.json");

    string Folder(string key) => Path.Combine(root, "accounts", key);

    /// <summary>The profile's data file; <paramref name="key"/> null is the local profile.</summary>
    public string DataPath(string? key) => key == null ? Path.Combine(root, "data.json") : Path.Combine(Folder(key), "data.json");

    /// <summary>Where a profile's sign-in is remembered, next to its data.</summary>
    public string SessionPath(string? key) => Path.Combine(Path.GetDirectoryName(DataPath(key))!, "session.json");

    public IReadOnlyList<Entry> Accounts => Read().Accounts ?? [];

    /// <summary>The account to open at start; null (the local profile) when none is named, the file is damaged or the folder is gone.</summary>
    public string? Open => Read().Open is { } key && Accounts.Any(a => a.Key == key) && Exists(key) ? key : null;

    /// <summary>True when this account has a folder on this device that is not waiting to be removed.</summary>
    public bool Exists(string key) => Directory.Exists(Folder(key)) && !(Read().Remove ?? []).Contains(key);

    /// <summary>True when the account's folder remembers a sign-in; a signed-out account opens only by signing in again.</summary>
    public bool IsSignedIn(string key) => File.Exists(SessionPath(key));

    /// <summary>
    /// Creates the account's folder if it is new, filled with a copy of the local data and its key when
    /// <paramref name="copyLocal"/> (ADR 0034, point 8; the session is never copied), and lists it as the one to open.
    /// The local profile is not changed.
    /// </summary>
    public void Enter(Entry account, bool copyLocal)
    {
        var listing = Read();
        var remove = listing.Remove ?? [];
        if (remove.Contains(account.Key))
        {
            // Signed out with "remove" and back before the next start got to it: the old data goes now, as promised.
            if (!Purge(account.Key)) throw new IOException("The data this account left on this computer is still in use and cannot be removed yet.");
            remove.Remove(account.Key);
        }
        var folder = Folder(account.Key);
        if (!Directory.Exists(folder))
        {
            // Filled in a side folder and renamed into place, so a crash never leaves a half-copied account.
            var building = folder + ".new";
            if (Directory.Exists(building)) Directory.Delete(building, recursive: true);
            Directory.CreateDirectory(building);
            var local = DataPath(null);
            if (copyLocal)
                foreach (var file in new[] { local, local + ".key" })
                    if (File.Exists(file)) File.Copy(file, Path.Combine(building, Path.GetFileName(file)));
            SafeMove.Folder(building, folder);
        }
        var accounts = (listing.Accounts ?? []).Where(a => a.Key != account.Key).Append(account).ToList();
        Write(new(account.Key, accounts, remove));
    }

    /// <summary>The profile to open at the next start: an account's key, or null for the local profile.</summary>
    public void Select(string? key)
    {
        var listing = Read();
        Write(listing with { Open = key });
    }

    /// <summary>
    /// After signing out of an account (ADR 0034, point 9): the next start opens the local profile. Keep leaves the
    /// folder listed as signed out; remove takes it off the list and marks it for the next start to delete, because
    /// this process still holds its lock.
    /// </summary>
    public void Leave(string key, bool remove)
    {
        var listing = Read();
        var accounts = listing.Accounts ?? [];
        var marked = listing.Remove ?? [];
        if (remove)
        {
            accounts = accounts.Where(a => a.Key != key).ToList();
            if (!marked.Contains(key)) marked.Add(key);
        }
        Write(new(null, accounts, marked));
    }

    /// <summary>
    /// Removes an account that is not open in this process from the list and deletes its folder. If another process
    /// still holds the folder's lock, it stays marked and is deleted at the next start.
    /// </summary>
    public void Remove(string key)
    {
        var listing = Read();
        var accounts = (listing.Accounts ?? []).Where(a => a.Key != key).ToList();
        var marked = listing.Remove ?? [];
        var open = listing.Open == key ? null : listing.Open;
        if (Purge(key)) marked.Remove(key);
        else if (!marked.Contains(key)) marked.Add(key);
        Write(new(open, accounts, marked));
    }

    /// <summary>
    /// Deletes the folders signed out with "remove". Runs at start before any profile is opened; a folder another
    /// process still has open stays marked and is tried again next time.
    /// </summary>
    public void RemoveMarked()
    {
        var listing = Read();
        if (listing.Remove is not { Count: > 0 } marked) return;
        var left = marked.Where(key => !Purge(key)).ToList();
        Write(listing with { Remove = left });
    }

    // Deletes an account folder under its own lock, so a process working on it is never pulled from under.
    bool Purge(string key)
    {
        var folder = Folder(key);
        if (!Directory.Exists(folder)) return true;
        var data = DataPath(key);
        try
        {
            using (var held = DataLock.TryAcquire(data))
            {
                if (held == null) return false;
                foreach (var dir in Directory.GetDirectories(folder)) Directory.Delete(dir, recursive: true);
                // By name: a full path may be spelled with short (8.3) names on one side and long ones on the other.
                foreach (var file in Directory.GetFiles(folder))
                    if (!Path.GetFileName(file).Equals(Path.GetFileName(data) + ".lock", StringComparison.OrdinalIgnoreCase)) File.Delete(file);
            }
            // As in SafeMove: an antivirus or indexer briefly opens the lock file just let go of; a few retries get past it.
            for (var attempt = 1; ; attempt++)
            {
                try { Directory.Delete(folder, recursive: true); return true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 10) { Thread.Sleep(50); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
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
