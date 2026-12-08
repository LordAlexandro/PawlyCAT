using System.Security.Cryptography;
using System.Text;
using PawlyCAT.Core.Accounts;

namespace PawlyCAT.Tests.Accounts;

public sealed class CloudApiVaultTests
{
    private const string Account = "account-original";
    private const string Password = "独立的 vault test passphrase 2026";
    private static readonly LlmApiConfiguration Configuration = new("https://service.example/v1", "example-model", "sample-private-key");

    [Fact]
    public void VaultRoundTripsWithoutPlaintextAndUsesFreshSaltAndNonce()
    {
        var first = CloudApiVault.Encrypt(Configuration, Password, Account);
        var second = CloudApiVault.Encrypt(Configuration, Password, Account);

        Assert.True(first.AsSpan().StartsWith("PCV1"u8));
        Assert.False(first.AsSpan(4, 16).SequenceEqual(second.AsSpan(4, 16)));
        Assert.False(first.AsSpan(20, 12).SequenceEqual(second.AsSpan(20, 12)));
        var raw = Encoding.UTF8.GetString(first);
        Assert.DoesNotContain(Configuration.ApiKey, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(Configuration.Endpoint, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(Configuration.ApiKey, Configuration.ToString(), StringComparison.Ordinal);
        Assert.Equal(Configuration, CloudApiVault.Decrypt(first, Password, Account));
    }

    [Fact]
    public void VaultRejectsWrongPassphraseAnotherAccountAndTamperedCiphertext()
    {
        var encrypted = CloudApiVault.Encrypt(Configuration, Password, Account);

        Assert.ThrowsAny<CryptographicException>(() => CloudApiVault.Decrypt(encrypted, Password + "!", Account));
        Assert.ThrowsAny<CryptographicException>(() => CloudApiVault.Decrypt(encrypted, Password, "account-other"));
        encrypted[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => CloudApiVault.Decrypt(encrypted, Password, Account));
    }

    [Fact]
    public void VaultRejectsInsecureEndpointShortPassphraseAndInvalidHeader()
    {
        Assert.Throws<InvalidDataException>(() => CloudApiVault.Encrypt(Configuration with
        {
            Endpoint = "http://service.example/v1"
        }, Password, Account));
        Assert.Throws<ArgumentException>(() => CloudApiVault.Encrypt(Configuration, "short", Account));
        Assert.Throws<InvalidDataException>(() => CloudApiVault.Decrypt(new byte[100], Password, Account));
    }
}
