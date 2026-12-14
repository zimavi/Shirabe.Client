using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Shirabe.Client.Services;

/// <summary>
/// Secrets as "generic passwords" of the login keychain, under the service <c>ua.net.zimavi.Shirabe</c>. macOS asks
/// the user before it hands an item to an app other than the one that saved it, which may include a later build of
/// an ad hoc signed Shirabe; a refusal is a <see cref="SecretStoreException"/>.
/// </summary>
// shortcut: the SecKeychain calls are deprecated; move to SecItem* if macOS drops them.
[SupportedOSPlatform("macos")]
public sealed class MacSecretStore : ISecretStore
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const int NotFound = -25300; // errSecItemNotFound

    private static readonly byte[] Service = "ua.net.zimavi.Shirabe"u8.ToArray();

    public string? Read(string name)
    {
        var account = Encoding.UTF8.GetBytes(name);
        var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length,
            account, out var length, out var data, IntPtr.Zero);
        if (status == NotFound) return null;
        ThrowIfFailed("read", status);

        try
        {
            var secret = new byte[length];
            if (secret.Length > 0) Marshal.Copy(data, secret, 0, secret.Length);
            return Encoding.UTF8.GetString(secret);
        }
        finally
        {
            _ = SecKeychainItemFreeContent(IntPtr.Zero, data);
        }
    }

    public void Write(string name, string secret)
    {
        var account = Encoding.UTF8.GetBytes(name);
        var password = Encoding.UTF8.GetBytes(secret);
        var item = Find(account, "save");
        if (item == IntPtr.Zero)
        {
            ThrowIfFailed("save", SecKeychainAddGenericPassword(IntPtr.Zero, (uint)Service.Length, Service,
                (uint)account.Length, account, (uint)password.Length, password, IntPtr.Zero));
            return;
        }

        try
        {
            ThrowIfFailed("save",
                SecKeychainItemModifyAttributesAndData(item, IntPtr.Zero, (uint)password.Length, password));
        }
        finally
        {
            CFRelease(item);
        }
    }

    public void Delete(string name)
    {
        var item = Find(Encoding.UTF8.GetBytes(name), "delete");
        if (item == IntPtr.Zero) return;

        try
        {
            ThrowIfFailed("delete", SecKeychainItemDelete(item));
        }
        finally
        {
            CFRelease(item);
        }
    }

    // The item without its secret, so looking for it does not ask the user. Zero when there is none.
    private static IntPtr Find(byte[] account, string action)
    {
        var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)Service.Length, Service, (uint)account.Length,
            account, IntPtr.Zero, IntPtr.Zero, out var item);
        if (status == NotFound) return IntPtr.Zero;
        ThrowIfFailed(action, status);
        return item;
    }

    private static void ThrowIfFailed(string action, int status)
    {
        if (status != 0)
            throw new SecretStoreException($"The keychain could not {action} the secret (OSStatus {status}).");
    }

    [DllImport(Security)]
    private static extern int SecKeychainAddGenericPassword(IntPtr keychain, uint serviceLength, byte[] service,
        uint accountLength, byte[] account, uint passwordLength, byte[] password, IntPtr item);

    [DllImport(Security)]
    private static extern int SecKeychainFindGenericPassword(IntPtr keychain, uint serviceLength, byte[] service,
        uint accountLength, byte[] account, out uint passwordLength, out IntPtr password, IntPtr item);

    [DllImport(Security)]
    private static extern int SecKeychainFindGenericPassword(IntPtr keychain, uint serviceLength, byte[] service,
        uint accountLength, byte[] account, IntPtr passwordLength, IntPtr password, out IntPtr item);

    [DllImport(Security)]
    private static extern int SecKeychainItemModifyAttributesAndData(IntPtr item, IntPtr attributes, uint length,
        byte[] data);

    [DllImport(Security)]
    private static extern int SecKeychainItemFreeContent(IntPtr attributes, IntPtr data);

    [DllImport(Security)]
    private static extern int SecKeychainItemDelete(IntPtr item);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(IntPtr value);
}