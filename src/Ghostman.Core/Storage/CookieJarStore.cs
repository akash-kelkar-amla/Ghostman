using System.Net;
using System.Text.Json;

namespace Ghostman.Core.Storage;

/// <summary>
/// Keeps the cookie jar between runs (ADR 0077): cookies.json beside data.json, encrypted as a whole with the device
/// key. Never synced or exported. A file that cannot be read is set aside as cookies.bad.json and the jar starts empty.
/// </summary>
public sealed class CookieJarStore(string path, IDeviceKeyStore keys)
{
    record Saved(string Name, string Value, string Domain, string Path, DateTime Expires, bool Secure, bool HttpOnly, bool HostOnly);

    const string Unread = "\0";
    string? written = Unread;   // what the file holds now (null: no file); a save that would write the same is skipped
    SecretCipher? cipher;
    bool cipherAsked;

    /// <summary>The cookies file of the data file at <paramref name="dataPath"/>.</summary>
    public static string PathFor(string dataPath) => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(dataPath))!, "cookies.json");

    SecretCipher? Cipher()
    {
        if (cipherAsked) return cipher;
        cipherAsked = true;
        return cipher = keys.Key() is { Length: 32 } key ? new(key) : null;
    }

    /// <summary>Adds the saved cookies that have not expired to <paramref name="jar"/>.</summary>
    public void Load(CookieContainer jar)
    {
        written = null;
        if (!File.Exists(path)) return;
        try
        {
            var plain = Cipher()?.Unprotect(File.ReadAllText(path)) ?? throw new InvalidDataException("not written with this device's key");
            foreach (var s in JsonSerializer.Deserialize<List<Saved>>(plain) ?? [])
            {
                // A host-only cookie (set without a Domain attribute) is added for its host, so it never reaches subdomains.
                var cookie = s.HostOnly ? new Cookie(s.Name, s.Value, s.Path) : new Cookie(s.Name, s.Value, s.Path, s.Domain);
                (cookie.Expires, cookie.Secure, cookie.HttpOnly) = (s.Expires, s.Secure, s.HttpOnly);
                if (cookie.Expired) continue;
                if (s.HostOnly) jar.Add(new Uri($"https://{s.Domain}{(s.Path.StartsWith('/') ? s.Path : "/")}"), cookie);
                else jar.Add(cookie);
            }
            written = plain;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or CookieException or UriFormatException)
        {
            try { File.Move(path, System.IO.Path.ChangeExtension(path, ".bad.json"), overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Writes the jar's cookies that have not expired; with none, or with <paramref name="keep"/> false, or without a
    /// device key (cookies are never written in clear text), the file is deleted. Skips the write when nothing changed.
    /// </summary>
    public void Save(CookieContainer jar, bool keep = true)
    {
        var plain = keep && Cipher() != null ? Snapshot(jar) : null;
        if (plain == written) return;
        if (plain == null) { if (File.Exists(path)) File.Delete(path); }
        else
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, Cipher()!.Protect(plain));
            File.Move(temp, path, overwrite: true);
        }
        written = plain;
    }

    static string? Snapshot(CookieContainer jar)
    {
        var cookies = jar.GetAllCookies().Where(c => !c.Expired).OrderBy(c => c.Domain).ThenBy(c => c.Path).ThenBy(c => c.Name)
            .Select(c => new Saved(c.Name, c.Value, c.Domain, c.Path, c.Expires, c.Secure, c.HttpOnly, HostOnly(jar, c))).ToList();
        return cookies.Count == 0 ? null : JsonSerializer.Serialize(cookies);
    }

    // Cookie shows a host-only cookie's domain just like a domain cookie's ("app.test" for both); only whether the jar
    // would also send it to a subdomain tells them apart.
    static bool HostOnly(CookieContainer jar, Cookie c)
    {
        if (!Uri.TryCreate($"https://ghostman-probe.{c.Domain.TrimStart('.')}{(c.Path.StartsWith('/') ? c.Path : "/")}", UriKind.Absolute, out var probe)) return true;
        return !jar.GetCookies(probe).Any(o => o.Name == c.Name && o.Path == c.Path && o.Value == c.Value);
    }
}
