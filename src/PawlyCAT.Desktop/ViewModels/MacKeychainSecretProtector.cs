using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PawlyCAT.Desktop.ViewModels;

internal static class DesktopSecretProtectors
{
    public static IDesktopSecretProtector AgentApiKey { get; } = OperatingSystem.IsMacOS()
        ? new MacKeychainSecretProtector("PawlyCAT.Desktop.AgentApiKey.v1")
        : WindowsDpapiSecretProtector.Instance;

    public static IDesktopSecretProtector AccountSession { get; } = OperatingSystem.IsMacOS()
        ? new MacKeychainSecretProtector("PawlyCAT.Desktop.AccountSession.v1")
        : new WindowsDpapiSecretProtector("PawlyCAT.Desktop.AccountSession.v1");
}

internal sealed class MacKeychainSecretProtector(string purpose) : IDesktopSecretProtector
{
    internal const string Prefix = "keychain-gcm-v1:";
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int HeaderLength = NonceLength + TagLength;
    private readonly byte[] _purpose = Encoding.UTF8.GetBytes(purpose);

    public bool IsSupported => OperatingSystem.IsMacOS() && AesGcm.IsSupported;

    public bool TryProtect(string plaintext, out string? protectedValue, out string? failureReason)
    {
        protectedValue = null;
        failureReason = null;
        if (string.IsNullOrEmpty(plaintext))
        {
            protectedValue = string.Empty;
            return true;
        }
        if (!IsSupported)
        {
            failureReason = "macOS Keychain credential storage is unavailable.";
            return false;
        }

        byte[]? key = null;
        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            key = MacKeychainMasterKey.Read(createIfMissing: true);
            var envelope = new byte[checked(HeaderLength + plaintextBytes.Length)];
            var nonce = envelope.AsSpan(0, NonceLength);
            RandomNumberGenerator.Fill(nonce);
            using var cipher = new AesGcm(key, TagLength);
            cipher.Encrypt(nonce, plaintextBytes, envelope.AsSpan(HeaderLength),
                envelope.AsSpan(NonceLength, TagLength), _purpose);
            protectedValue = Prefix + Convert.ToBase64String(envelope);
            return true;
        }
        catch (Exception exception) when (IsProtectionFailure(exception))
        {
            failureReason = "The credential could not be encrypted using macOS Keychain.";
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
            if (key is not null)
                CryptographicOperations.ZeroMemory(key);
        }
    }

    public bool TryUnprotect(string protectedValue, out string? plaintext, out string? failureReason)
    {
        plaintext = null;
        failureReason = null;
        if (string.IsNullOrEmpty(protectedValue))
        {
            plaintext = string.Empty;
            return true;
        }
        if (!IsSupported)
        {
            failureReason = "macOS Keychain credential storage is unavailable.";
            return false;
        }
        if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
        {
            failureReason = "Protected credential format is not recognized.";
            return false;
        }

        byte[]? key = null;
        byte[]? plaintextBytes = null;
        try
        {
            var envelope = Convert.FromBase64String(protectedValue[Prefix.Length..]);
            if (envelope.Length <= HeaderLength)
            {
                failureReason = "Protected credential payload is malformed.";
                return false;
            }

            key = MacKeychainMasterKey.Read(createIfMissing: false);
            plaintextBytes = new byte[envelope.Length - HeaderLength];
            using var cipher = new AesGcm(key, TagLength);
            cipher.Decrypt(envelope.AsSpan(0, NonceLength), envelope.AsSpan(HeaderLength),
                envelope.AsSpan(NonceLength, TagLength), plaintextBytes, _purpose);
            plaintext = Encoding.UTF8.GetString(plaintextBytes);
            return true;
        }
        catch (Exception exception) when (IsProtectionFailure(exception) || exception is FormatException)
        {
            failureReason = "The credential could not be decrypted using macOS Keychain.";
            return false;
        }
        finally
        {
            if (plaintextBytes is not null)
                CryptographicOperations.ZeroMemory(plaintextBytes);
            if (key is not null)
                CryptographicOperations.ZeroMemory(key);
        }
    }

    private static bool IsProtectionFailure(Exception exception) =>
        exception is CryptographicException or DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException;
}

internal static class MacKeychainMasterKey
{
    private const string SecurityFramework = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string Service = "top.pawlycat.desktop";
    private const string Account = "local-credential-key-v1";
    private const int KeyLength = 32;
    private const int ItemNotFound = -25300;
    private const int DuplicateItem = -25299;

    public static byte[] Read(bool createIfMissing)
    {
        // The user's file-based Keychain works for ad-hoc-signed previews without
        // a provisioning profile. Keep its default application access controls.
        var status = SecKeychainCopyDefault(out var keychain);
        if (status != 0 || keychain == 0)
            throw new CryptographicException("The default macOS Keychain could not be opened.");
        try
        {
            var key = Find(keychain, out status);
            if (key is not null)
                return key;
            if (status != ItemNotFound || !createIfMissing)
                throw new CryptographicException("The macOS Keychain credential key could not be read.");

            var generated = RandomNumberGenerator.GetBytes(KeyLength);
            try
            {
                status = SecKeychainAddGenericPassword(keychain, Service.Length, Service, Account.Length, Account,
                    generated.Length, generated, 0);
                if (status == 0)
                    return generated.ToArray();
                if (status == DuplicateItem && Find(keychain, out _) is { } existing)
                    return existing;

                throw new CryptographicException("The macOS Keychain credential key could not be created.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(generated);
            }
        }
        finally
        {
            CFRelease(keychain);
        }
    }

    private static byte[]? Find(nint keychain, out int status)
    {
        status = SecKeychainFindGenericPassword(keychain, Service.Length, Service, Account.Length, Account,
            out var length, out var data, 0);
        try
        {
            if (status != 0)
                return null;
            if (length != KeyLength || data == 0)
                throw new CryptographicException("The macOS Keychain credential key is invalid.");

            var key = new byte[KeyLength];
            Marshal.Copy(data, key, 0, key.Length);
            return key;
        }
        finally
        {
            if (data != 0)
                _ = SecKeychainItemFreeContent(0, data);
        }
    }

    [DllImport(SecurityFramework)]
    private static extern int SecKeychainCopyDefault(out nint keychain);

    [DllImport(SecurityFramework)]
    private static extern int SecKeychainFindGenericPassword(nint keychain, int serviceLength,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string service, int accountLength,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string account, out int passwordLength, out nint password, nint item);

    [DllImport(SecurityFramework)]
    private static extern int SecKeychainAddGenericPassword(nint keychain, int serviceLength,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string service, int accountLength,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string account, int passwordLength, byte[] password, nint item);

    [DllImport(SecurityFramework)]
    private static extern int SecKeychainItemFreeContent(nint attributes, nint data);

    [DllImport(CoreFoundation)]
    private static extern void CFRelease(nint value);
}
