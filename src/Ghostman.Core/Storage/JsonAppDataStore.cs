using System.Text.Json;
using System.Text.Json.Nodes;
using Ghostman.Core.Models;

namespace Ghostman.Core.Storage;

/// <param name="path">The data file.</param>
/// <param name="keys">Where the key that encrypts secret values comes from (ADR 0031).</param>
/// <param name="now">The clock used to name backups; the system clock unless a test supplies one.</param>
public class JsonAppDataStore(string path, IDeviceKeyStore keys, Func<DateTime>? now = null) : IAppDataStore
{
    const int BackupsKept = 5;
    const int SecretsEncryptedFrom = 4; // from this data version on, a non-empty secret value in the file is always cipher text (ADR 0031)
    const int HeadersEncryptedFrom = 20; // from this data version on, so is a credential header's value (ADR 0083)

    string? lastSaved;   // the data last written, before its secrets were encrypted, so an unchanged autosave does no I/O
    /// <summary>The file must not be overwritten: unreadable and not set aside, newer than this build, or not backed up. <see cref="Warning"/> says which.</summary>
    public bool ReadOnly { get; private set; }
    bool pruneBackups;   // a backup was made by this load: thin out old ones once the changed data is safely saved
    bool backupsScrubbed; // older backups were checked for plain-text secrets after the first save (ADR 0083)

    /// <summary>Where the app keeps its data: %APPDATA%\Ghostman\data.json, or the file named by the GHOSTMAN_DATA environment variable (lets a test run use a throw-away file).</summary>
    public static string DefaultPath =>
        Environment.GetEnvironmentVariable("GHOSTMAN_DATA") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ghostman", "data.json");

    public string? Warning { get; private set; }
    public string? WarningDetails { get; private set; }
    public bool IsNewerVersion { get; private set; }
    public string? BackupToRestore { get; private set; }
    public string? Notice { get; private set; }

    SecretCipher? cipher;
    bool cipherAsked;

    /// <summary>What encrypts secret values; null when this system gives no key, and then a secret is never written.</summary>
    SecretCipher? Cipher()
    {
        if (cipherAsked) return cipher;
        cipherAsked = true;
        return cipher = keys.Key() is { Length: 32 } key ? new(key) : null;
    }

    void Warn(string text) => Warning = Warning == null ? text : $"{Warning}\n\n{text}";
    void AddDetails(string text) => WarningDetails = WarningDetails == null ? text : $"{WarningDetails}\n\n{text}";

    public AppData Load()
    {
        if (Cipher() == null)
            Warn("This system gives Ghostman no way to protect secret values (passwords, tokens, API keys and secret variables). " +
                 "They are kept until Ghostman closes and are not saved.");
        try
        {
            // JsonObject refuses a repeated property name with ArgumentException; that file is as unreadable as any other bad JSON.
            JsonNode? node;
            var text = File.ReadAllText(path);
            try { node = JsonNode.Parse(text); }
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
                IsNewerVersion = true;
                BackupToRestore = Backups().LastOrDefault();
                Warn("This data was saved by a newer version of Ghostman. Update Ghostman to open it. " +
                     "Your data is safe and hasn't been changed.");
                var details = $"File: {path}\nData version: {version} (this version supports up to {DataMigrations.Current})";
                if (BackupToRestore is { } bak) details += $"\nPrevious backup: {bak}";
                AddDetails(details);
                return new();
            }

            var upgrade = version < DataMigrations.Current;
            if (upgrade) DataMigrations.Run(root, version);

            // Secrets: cipher text from version 4 on, plain text in anything older (which the next save encrypts).
            int plainSecrets = 0, unreadable = 0;
            if (version < SecretsEncryptedFrom) plainSecrets = Secrets.Transform(root, plain => plain);
            else
                Secrets.Transform(root, stored =>
                {
                    var plain = Cipher()?.Unprotect(stored);
                    if (plain == null) unreadable++;
                    return plain ?? "";
                }, headers: version >= HeadersEncryptedFrom); // an older file's credential headers are plain text and load as they are

            // The next save replaces the file with something an older build, or a returning key, could no longer use: keep the original.
            if (upgrade || unreadable > 0)
            {
                var backup = $"{path}.v{version}.{(now ?? (() => DateTime.Now))():yyyyMMdd-HHmmss}.bak";
                try
                {
                    // A backup never holds a secret in plain text (ADR 0083): those are left out, cipher text is kept.
                    var copy = JsonNode.Parse(text)!.AsObject();
                    if (version < HeadersEncryptedFrom && ScrubPlainSecrets(copy, version)) WriteJson(backup, copy);
                    else File.Copy(path, backup, overwrite: true);
                    pruneBackups = true;
                    if (unreadable > 0)
                        Warn($"{unreadable} secret value(s) in {path} could not be read on this device and show as empty; enter them again. " +
                             "This happens when the data was copied from another device or user, or its key was lost. " +
                             $"The file as it was is kept as\n{backup}");
                    else if (plainSecrets > 0 && Cipher() != null && version < SecretsEncryptedFrom)
                        Notice = "Passwords, tokens, API keys and secret variables are now saved encrypted. " +
                                 $"The backup made before this upgrade leaves them out, so an older Ghostman opened on it asks for them again:\n{backup}";
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    ReadOnly = true;
                    Warn(upgrade
                        ? $"{path} is from an older version of Ghostman and could not be backed up before upgrading it ({e.Message}). " +
                          "Your data is shown, but Ghostman will not save, so the file is left as it is."
                        : $"{unreadable} secret value(s) in {path} could not be read on this device, and the file could not be backed up ({e.Message}). " +
                          "Your data is shown without them, but Ghostman will not save, so the file is left as it is.");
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
                Warn($"Your data file could not be read ({e.Message}). It was kept as\n{backup}\nand Ghostman started with empty data.");
            }
            catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException)
            {
                ReadOnly = true;
                Warn($"Your data file {path} could not be read ({e.Message}) and could not be set aside ({moveError.Message}). Ghostman started with empty data and will not save, so the file is left as it is.");
            }
            return new();
        }
    }

    /// <summary>
    /// Writes atomically (temp file, then replace): a failed or interrupted save leaves the old file intact. Secret values are
    /// written encrypted, or empty when this system gives no key (ADR 0031). Throws IOException/UnauthorizedAccessException on failure.
    /// </summary>
    public void Save(AppData data)
    {
        if (ReadOnly) throw new IOException($"Not saving: {path} is kept as it was at start-up.");
        var root = JsonSerializer.SerializeToNode(data)!.AsObject();
        var plain = root.ToJsonString(); // compared before encrypting: cipher text differs on every save
        if (plain == lastSaved) return;
        Secrets.Transform(root, value => Cipher()?.Protect(value) ?? "");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        try
        {
            WriteJson(tmp, root);
            SafeMove.Over(tmp, path);
        }
        catch (UnauthorizedAccessException e) { throw new UnauthorizedAccessException($"Access to {path} is denied (is the file read-only?).", e); }
        finally { try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        lastSaved = plain;

        if (!backupsScrubbed)
        {
            // Backups written by builds before ADR 0083 may hold plain-text secrets: once the data is safely saved, blank them.
            backupsScrubbed = true;
            foreach (var old in Backups())
                try
                {
                    if (!int.TryParse(Path.GetFileName(old).Split('.')[^3].TrimStart('v'), out var version) || version >= HeadersEncryptedFrom) continue;
                    if (JsonNode.Parse(File.ReadAllText(old)) is JsonObject backup && ScrubPlainSecrets(backup, version)) WriteJson(old, backup);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { } // left as it is
        }

        if (!pruneBackups) return;
        pruneBackups = false;
        foreach (var old in Backups().SkipLast(BackupsKept))
            try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // an extra backup is harmless
    }

    /// <summary>Blanks every secret of a file of <paramref name="version"/> that is not cipher text. True when there was one.</summary>
    static bool ScrubPlainSecrets(JsonObject root, int version)
    {
        var plain = 0;
        Secrets.Transform(root, value =>
        {
            if (version >= SecretsEncryptedFrom && value.StartsWith("v1:", StringComparison.Ordinal)) return value;
            plain++;
            return "";
        });
        return plain > 0;
    }

    static void WriteJson(string file, JsonObject root)
    {
        using var stream = new FileStream(file, FileMode.Create, FileAccess.Write);
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            root.WriteTo(writer);
            writer.Flush();
        }
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Creates an on-demand backup of the data file before sync or migration operations (ADR 0056).</summary>
    public string? Backup(string? reason = null)
    {
        if (!File.Exists(path)) return null;
        var tag = string.IsNullOrWhiteSpace(reason) ? "manual" : reason.Trim();
        var timestamp = (now ?? (() => DateTime.Now))().ToString("yyyyMMdd-HHmmss");
        var backupPath = $"{path}.{tag}.{timestamp}.bak";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.Copy(path, backupPath, overwrite: true);
            return backupPath;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Restores <see cref="BackupToRestore"/> over the data file, keeping a copy of the newer file first.</summary>
    public void RestoreBackup()
    {
        if (BackupToRestore is not { } bak || !File.Exists(bak))
            throw new FileNotFoundException("No backup file is available to restore.", BackupToRestore);
        var timestamp = (now ?? (() => DateTime.Now))().ToString("yyyyMMdd-HHmmss");
        var keptNewer = $"{path}.newer.{timestamp}.bak";
        if (File.Exists(path)) File.Copy(path, keptNewer, overwrite: true);
        File.Copy(bak, path, overwrite: true);
        ReadOnly = false;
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
