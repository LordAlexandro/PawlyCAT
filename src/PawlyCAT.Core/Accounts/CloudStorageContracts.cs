using PawlyCAT.Core.Analytics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PawlyCAT.Core.Accounts;

public sealed record CloudStorageStatus(long QuotaBytes, long UsedBytes, CloudWorkloadSnapshot? Workload, bool HasApiVault,
    string? WorkloadVersion, string? ApiVaultVersion, int MaxDocumentBytes = 20_000_000, string? SettingsVersion = null,
    long DocumentsUsedBytes = 0, int DocumentCount = 0, int ProjectCount = 0, string? ProjectsVersion = null);
public sealed record CloudWorkloadSnapshot(DateTimeOffset CapturedAt, long WordCount, long SegmentCount,
    IReadOnlyList<TranslationActivityDailyCount>? Days = null);

public sealed record LlmApiConfiguration(string Endpoint, string Model, string ApiKey)
{
    public override string ToString() => nameof(LlmApiConfiguration);

    public bool IsValid => Endpoint is { Length: > 0 and <= 2048 } && Model is { Length: > 0 and <= 512 } &&
        ApiKey is { Length: > 0 and <= 2048 } && !string.IsNullOrWhiteSpace(ApiKey) &&
        !string.IsNullOrWhiteSpace(Model) && !Model.Any(char.IsControl) && !ApiKey.Any(char.IsControl) &&
        Uri.TryCreate(Endpoint, UriKind.Absolute, out var endpoint) && endpoint.UserInfo.Length == 0 &&
        endpoint.Query.Length == 0 && endpoint.Fragment.Length == 0 &&
        (endpoint.Scheme == Uri.UriSchemeHttps || (endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback));
}

public static class CloudApiVault
{
    private static ReadOnlySpan<byte> Magic => "PCV1"u8;
    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = 4 + SaltSize + NonceSize + TagSize;
    private const int Iterations = 600_000;
    public const int MaximumEnvelopeSize = HeaderSize + 32_768;

    public static byte[] Encrypt(LlmApiConfiguration configuration, string passphrase, string accountId)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (!configuration.IsValid)
            throw new InvalidDataException("The LLM API configuration is incomplete or invalid.");
        var aad = AssociatedData(passphrase, accountId);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(new VaultData(configuration.Endpoint, configuration.Model, configuration.ApiKey));
        Span<byte> key = stackalloc byte[32];
        try
        {
            if (plaintext.Length > MaximumEnvelopeSize - HeaderSize)
                throw new InvalidDataException("The LLM API configuration is too large.");
            var output = new byte[HeaderSize + plaintext.Length];
            Magic.CopyTo(output);
            var salt = output.AsSpan(Magic.Length, SaltSize);
            var nonce = output.AsSpan(Magic.Length + SaltSize, NonceSize);
            var tag = output.AsSpan(Magic.Length + SaltSize + NonceSize, TagSize);
            RandomNumberGenerator.Fill(salt);
            RandomNumberGenerator.Fill(nonce);
            Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, key, Iterations, HashAlgorithmName.SHA256);
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, output.AsSpan(HeaderSize), tag, aad);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static LlmApiConfiguration Decrypt(ReadOnlySpan<byte> envelope, string passphrase, string accountId)
    {
        if (envelope.Length is <= HeaderSize or > MaximumEnvelopeSize || !envelope.StartsWith(Magic))
            throw new InvalidDataException("The LLM API vault format is not supported.");
        var aad = AssociatedData(passphrase, accountId);
        var plaintext = new byte[envelope.Length - HeaderSize];
        Span<byte> key = stackalloc byte[32];
        try
        {
            var salt = envelope.Slice(Magic.Length, SaltSize);
            var nonce = envelope.Slice(Magic.Length + SaltSize, NonceSize);
            var tag = envelope.Slice(Magic.Length + SaltSize + NonceSize, TagSize);
            Rfc2898DeriveBytes.Pbkdf2(passphrase, salt, key, Iterations, HashAlgorithmName.SHA256);
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, envelope[HeaderSize..], tag, plaintext, aad);
            var decoded = JsonSerializer.Deserialize<VaultData>(plaintext);
            var configuration = decoded is null ? null : new LlmApiConfiguration(decoded.Endpoint, decoded.Model, decoded.ApiKey);
            return configuration is { IsValid: true } ? configuration :
                throw new InvalidDataException("The LLM API vault contents are invalid.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static bool IsValidPassphrase(string? passphrase) => passphrase is { Length: <= 512 } &&
        !string.IsNullOrWhiteSpace(passphrase) && passphrase.EnumerateRunes().Count() is >= 16 and <= 256;

    private static byte[] AssociatedData(string passphrase, string accountId)
    {
        if (!IsValidPassphrase(passphrase))
            throw new ArgumentException("A valid vault passphrase is required.", nameof(passphrase));
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        return Encoding.UTF8.GetBytes($"PawlyCAT API vault v1\0{accountId}");
    }

    private sealed record VaultData(string Endpoint, string Model, string ApiKey);
}
