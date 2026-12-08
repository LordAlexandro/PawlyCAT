using System.Security.Cryptography;
using PawlyCAT.Core.Updates;

namespace PawlyCAT.Tests.Updates;

public sealed class UpdateProtocolTests
{
    [Theory]
    [InlineData("app/PawlyCAT.Desktop.exe", true)]
    [InlineData("PawlyCAT.exe", true)]
    [InlineData("runtime/net.exe", false)]
    [InlineData("app/../x.exe", false)]
    [InlineData("app/COM1.txt", false)]
    [InlineData("app/app.dll:other", false)]
    [InlineData("app/sibling.dll.", false)]
    [InlineData("app/.pawlycat-baseline.json", false)]
    [InlineData("app/one//x.dll", false)]
    public void ManagedPathsAreUnambiguousWindowsBinaryLocations(string path, bool accepted) =>
        Assert.Equal(accepted, UpdateProtocol.IsManagedPath(path));

    [Fact]
    public void VerifiesPublishedBytesAndRejectsTamperingOrExpiry()
    {
        var now = DateTimeOffset.UtcNow;
        using var root = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var release = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spki = Convert.ToBase64String(root.ExportSubjectPublicKeyInfo());
        var key = new UpdateKey("release", Convert.ToBase64String(release.ExportSubjectPublicKeyInfo()));
        var keys = UpdateProtocol.Sign(new UpdateKeyDirectory(1, now.AddDays(2), [key]), "root", root);
        var manifest = CreateManifest(now);
        var signed = UpdateProtocol.Sign(manifest, key.Id, release);
        Assert.Equal(manifest.Version, UpdateProtocol.VerifyManifest(
            keys, signed, spki, now, out _, out _, out _).Version);
        var altered = Convert.FromBase64String(signed.Payload);
        altered[5] ^= 1;
        Assert.Throws<InvalidDataException>(() => UpdateProtocol.VerifyManifest(
            keys, signed with { Payload = Convert.ToBase64String(altered) }, spki, now, out _, out _, out _));
        Assert.Throws<InvalidDataException>(() => UpdateProtocol.VerifyManifest(
            keys, signed, spki, now.AddHours(25), out _, out _, out _));
    }

    [Fact]
    public void RejectsRollbackOrRepublishingTheSameSequence()
    {
        Assert.Throws<InvalidDataException>(() => UpdateProtocol.CheckSequence(1, "same", 2, "same"));
        Assert.Throws<InvalidDataException>(() => UpdateProtocol.CheckSequence(1, "new", 1, "old"));
        UpdateProtocol.CheckSequence(1, "same", 1, "same");
        UpdateProtocol.CheckSequence(2, "different", 1, "previous");
    }

    [Fact]
    public void ChangedRuntimeInventoryRequiresFullInstallationEvenWithTheSameVersion()
    {
        var current = CreateManifest(DateTimeOffset.UtcNow) with
        {
            RuntimeFiles =
            [
                new("runtime/host/fxr/10.0.14/hostfxr.dll", new string('a', 64), 100),
                new("runtime/shared/Microsoft.NETCore.App/10.0.14/coreclr.dll", new string('b', 64), 1000)
            ]
        };
        var reordered = current with { RuntimeFiles = current.RuntimeFiles!.Reverse().ToArray() };
        var changed = current with { RuntimeFiles = [current.RuntimeFiles![0], current.RuntimeFiles[1] with { Size = 999 }] };
        Assert.True(UpdateProtocol.HasCompatibleRuntime(current, reordered));
        Assert.False(UpdateProtocol.HasCompatibleRuntime(current, changed));
        Assert.False(UpdateProtocol.HasCompatibleRuntime(current, current with { RuntimeVersion = "10.0.6" }));
        Assert.False(UpdateProtocol.IsRuntimePath("runtime/host/fxr/10.0.14/../hostfxr.dll", "10.0.14"));
        Assert.False(UpdateProtocol.IsRuntimePath("runtime/host/fxr/10.0.6/hostfxr.dll", "10.0.14"));
    }

    private static UpdateManifest CreateManifest(DateTimeOffset now)
    {
        var entries = new[] { "app/version.json", "app/PawlyCAT.Desktop.exe", "PawlyCAT.exe", "pawlycat-cli.exe" }
            .Select(path => new UpdateFile(path, new string('a', 64), 10, 5)).ToArray();
        return new(1, 1, "2.0.1-preview", now, now.AddDays(1), "win-x64", "10.0.14", 1, null, null, entries);
    }
}
