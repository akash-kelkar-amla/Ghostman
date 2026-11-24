using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Ghostman.Desktop.Storage;

/// <summary>
/// The macOS key store (ADR 0063): a generic password in the user's default Keychain, through Security.framework.
/// The SecKeychain* calls are deprecated in favour of SecItem* but still shipped; a move stays inside this class.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class MacKeychainKeyStore(string keyPath) : OsKeyStore(keyPath)
{
    const string Security = "/System/Library/Frameworks/Security.framework/Security";
    const int ErrSecItemNotFound = -25300;

    [DllImport(Security)]
    static extern int SecKeychainFindGenericPassword(IntPtr keychainOrArray, uint serviceNameLength, byte[] serviceName,
        uint accountNameLength, byte[] accountName, out uint passwordLength, out IntPtr passwordData, IntPtr itemRef);

    [DllImport(Security)]
    static extern int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceNameLength, byte[] serviceName,
        uint accountNameLength, byte[] accountName, uint passwordLength, byte[] passwordData, IntPtr itemRef);

    [DllImport(Security)]
    static extern int SecKeychainItemFreeContent(IntPtr attrList, IntPtr data);

    protected override (Found Found, string? Value) Lookup()
    {
        try
        {
            byte[] service = Encoding.UTF8.GetBytes(Service), account = Encoding.UTF8.GetBytes(Account);
            var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)service.Length, service, (uint)account.Length, account,
                out var length, out var data, IntPtr.Zero);
            if (status == ErrSecItemNotFound) return (Found.No, null);
            if (status != 0) return (Found.Error, null);
            try { return (Found.Yes, Marshal.PtrToStringUTF8(data, (int)length)); }
            finally { SecKeychainItemFreeContent(IntPtr.Zero, data); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return (Found.Error, null); }
    }

    protected override bool Store(string value)
    {
        try
        {
            byte[] service = Encoding.UTF8.GetBytes(Service), account = Encoding.UTF8.GetBytes(Account), password = Encoding.UTF8.GetBytes(value);
            return SecKeychainAddGenericPassword(IntPtr.Zero, (uint)service.Length, service, (uint)account.Length, account,
                (uint)password.Length, password, IntPtr.Zero) == 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }
}
