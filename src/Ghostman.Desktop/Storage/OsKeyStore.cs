using System.Security.Cryptography;
using Ghostman.Core.Storage;

namespace Ghostman.Desktop.Storage;

/// <summary>
/// A device key kept in the operating system's secret store (ADR 0063): looked up by name, created once if there is
/// none, read back before it is used. A store that cannot be read means "no key" (secrets for the session only), never
/// a new key: an existing key is not replaced, so the secrets it encrypted stay recoverable.
/// </summary>
public abstract class OsKeyStore(string keyPath) : IDeviceKeyStore
{
    /// <summary>What a lookup found.</summary>
    protected enum Found { Yes, No, Error }

    protected const string Service = "Ghostman";

    /// <summary>The item's name: the key file the Windows store would use, so each data file has its own key.</summary>
    protected string Account { get; } = Path.GetFullPath(keyPath);

    protected abstract (Found Found, string? Value) Lookup();

    protected abstract bool Store(string value);

    public byte[]? Key()
    {
        var (found, value) = Lookup();
        if (found == Found.Error) return null;
        if (found == Found.Yes) return Decode(value);

        var created = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        if (!Store(created)) return null;
        return Lookup() is (Found.Yes, var back) && back?.Trim() == created ? Decode(back) : null; // use only what the store gives back
    }

    static byte[]? Decode(string? value)
    {
        try { return Convert.FromBase64String(value?.Trim() ?? "") is { Length: 32 } key ? key : null; }
        catch (FormatException) { return null; }
    }
}
