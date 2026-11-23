using System.IO;
using System.Security.Cryptography;
using Ghostman.Core.Storage;

namespace Ghostman.Desktop.Storage;

/// <summary>
/// The Windows key store (ADR 0031), a copy of Ghostman.App's until WPF is retired (ADR 0059); the two must stay byte-compatible: the device key lives in a file next to the data, protected with DPAPI so only
/// this Windows user on this machine can read it. An existing key file is never replaced: a key that cannot be
/// read means "no key", and the secrets it encrypted stay recoverable if the cause goes away.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class DpapiKeyStore(string keyPath) : IDeviceKeyStore
{
    public byte[]? Key()
    {
        try
        {
            if (File.Exists(keyPath))
                return ProtectedData.Unprotect(File.ReadAllBytes(keyPath), null, DataProtectionScope.CurrentUser);

            var key = RandomNumberGenerator.GetBytes(32);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(keyPath))!);
            using (var file = new FileStream(keyPath, FileMode.CreateNew, FileAccess.Write))
            {
                file.Write(ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser));
                file.Flush(flushToDisk: true);
            }
            return key;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return null;
        }
    }
}
