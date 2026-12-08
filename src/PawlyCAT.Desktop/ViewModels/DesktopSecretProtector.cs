using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace PawlyCAT.Desktop.ViewModels;

public interface IDesktopSecretProtector
{
    bool IsSupported { get; }
    bool TryProtect(string plaintext, out string? protectedValue, out string? failureReason);
    bool TryUnprotect(string protectedValue, out string? plaintext, out string? failureReason);
}

public sealed class WindowsDpapiSecretProtector : IDesktopSecretProtector
{
    internal const string Prefix = "dpapi-cu-v1:";
    private const string UnsupportedPlatformMessage =
        "Encrypted credential persistence requires Windows user DPAPI and is not supported on this platform.";

    private const string AgentApiKeyPurpose = "PawlyCAT.Desktop.AgentApiKey.v1";

    public static WindowsDpapiSecretProtector Instance { get; } = new();

    private readonly Func<bool> _isWindowsPlatform;
    private readonly byte[] _entropy;

    public WindowsDpapiSecretProtector()
        : this(OperatingSystem.IsWindows)
    {
    }

    internal WindowsDpapiSecretProtector(Func<bool> isWindowsPlatform)
        : this(AgentApiKeyPurpose, isWindowsPlatform)
    {
    }

    internal WindowsDpapiSecretProtector(string purpose)
        : this(purpose, OperatingSystem.IsWindows)
    {
    }

    private WindowsDpapiSecretProtector(string purpose, Func<bool> isWindowsPlatform)
    {
        _isWindowsPlatform = isWindowsPlatform ?? throw new ArgumentNullException(nameof(isWindowsPlatform));
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        _entropy = Encoding.UTF8.GetBytes(purpose);
    }

    public bool IsSupported => _isWindowsPlatform();

    public bool TryProtect(string plaintext, out string? protectedValue, out string? failureReason)
    {
        protectedValue = null;
        failureReason = null;

        if (string.IsNullOrEmpty(plaintext))
        {
            protectedValue = string.Empty;
            return true;
        }

        if (!IsSupported || !OperatingSystem.IsWindows())
        {
            failureReason = UnsupportedPlatformMessage;
            return false;
        }

        byte[]? plaintextBytes = null;
        try
        {
            plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
            var cipherBytes = ProtectWindowsCurrentUser(plaintextBytes);
            protectedValue = Prefix + Convert.ToBase64String(cipherBytes);
            return true;
        }
        catch (PlatformNotSupportedException)
        {
            failureReason = UnsupportedPlatformMessage;
            return false;
        }
        catch (CryptographicException)
        {
            failureReason = "Failed to encrypt credential using Windows user DPAPI.";
            return false;
        }
        catch (Exception)
        {
            failureReason = "Failed to encrypt credential due to an unexpected protection error.";
            return false;
        }
        finally
        {
            if (plaintextBytes is not null)
                CryptographicOperations.ZeroMemory(plaintextBytes);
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

        if (!IsSupported || !OperatingSystem.IsWindows())
        {
            failureReason = UnsupportedPlatformMessage;
            return false;
        }

        if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
        {
            failureReason = "Protected credential format is not recognized.";
            return false;
        }

        byte[]? plaintextBytes = null;
        try
        {
            var payload = protectedValue[Prefix.Length..];
            if (string.IsNullOrWhiteSpace(payload))
            {
                failureReason = "Protected credential payload is empty.";
                return false;
            }

            var cipherBytes = Convert.FromBase64String(payload);
            plaintextBytes = UnprotectWindowsCurrentUser(cipherBytes);
            plaintext = Encoding.UTF8.GetString(plaintextBytes);
            return true;
        }
        catch (FormatException)
        {
            failureReason = "Protected credential payload is malformed.";
            return false;
        }
        catch (PlatformNotSupportedException)
        {
            failureReason = UnsupportedPlatformMessage;
            return false;
        }
        catch (CryptographicException)
        {
            failureReason = "Failed to decrypt credential using Windows user DPAPI.";
            return false;
        }
        catch (Exception)
        {
            failureReason = "Failed to decrypt credential due to an unexpected protection error.";
            return false;
        }
        finally
        {
            if (plaintextBytes is not null)
                CryptographicOperations.ZeroMemory(plaintextBytes);
        }
    }

    [SupportedOSPlatform("windows")]
    private byte[] ProtectWindowsCurrentUser(byte[] plaintextBytes)
    {
        return ProtectedData.Protect(plaintextBytes, _entropy, DataProtectionScope.CurrentUser);
    }

    [SupportedOSPlatform("windows")]
    private byte[] UnprotectWindowsCurrentUser(byte[] cipherBytes)
    {
        return ProtectedData.Unprotect(cipherBytes, _entropy, DataProtectionScope.CurrentUser);
    }
}

internal static class SecretRedaction
{
    private const string RedactedPlaceholder = "[REDACTED]";
    private const int MinSecretLengthToRedact = 4;

    public static string Redact(string? text, string? secret)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(secret))
            return text ?? string.Empty;

        var trimmed = secret.Trim();
        if (trimmed.Length < MinSecretLengthToRedact)
            return text;

        var result = text.Replace(secret, RedactedPlaceholder, StringComparison.Ordinal);
        if (!string.Equals(trimmed, secret, StringComparison.Ordinal))
            result = result.Replace(trimmed, RedactedPlaceholder, StringComparison.Ordinal);

        return result;
    }
}
