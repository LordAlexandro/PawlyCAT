using System.Security.Cryptography;
using PawlyCAT.Core.Updates;

namespace PawlyCAT.Tests.Updates;

public sealed class MacUpdateProtocolTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-11T00:00:00Z");
    private static readonly MacUpdateManifest Release = new(UpdateProtocol.Version, 2, "2.0.1-preview.18", 5,
        Now, Now.AddDays(1), "osx-arm64", null,
        new("installers/PawlyCAT-2.0.1-preview.18-osx-arm64-rev5-seq2.dmg", new string('a', 64), 400));

    [Fact]
    public void NewRevisionUsesTheSameDisplayVersionWithAHigherSequence()
    {
        var verified = Verify(Release, "osx-arm64");
        var installed = new MacUpdateBuild("2.0.1-preview.18", "osx-arm64", 4, 1);
        Assert.Equal(installed.Version, verified.Version);
        Assert.True(MacUpdateProtocol.IsNewer(installed, verified.ToBuild()));
        Assert.False(MacUpdateProtocol.IsNewer(verified.ToBuild(), verified.ToBuild()));
        Assert.Throws<InvalidDataException>(() => MacUpdateProtocol.IsNewer(installed,
            verified.ToBuild() with { ReleaseSequence = installed.ReleaseSequence }));
        Assert.Throws<InvalidDataException>(() => MacUpdateProtocol.IsNewer(verified.ToBuild(),
            installed with { ReleaseSequence = verified.ReleaseSequence + 1 }));
    }

    [Fact]
    public void NewPreviewNamingRetainsAnUpdatePathFromThePublishedMacBuild()
    {
        var installed = new MacUpdateBuild("2.0.1-preview.18", "osx-arm64", 4, 1);
        var next = Verify(Release with { Version = "2.0.2-preview", Revision = 1 }, "osx-arm64");

        Assert.Equal("2.0.1-preview.18", UpdateProtocol.FormatDisplayVersion(installed.Version));
        Assert.Equal("preview.2.0.2", UpdateProtocol.FormatDisplayVersion(next.Version));
        Assert.True(MacUpdateProtocol.IsNewer(installed, next.ToBuild()));
    }

    [Fact]
    public void RejectsExpiredOrWrongArchitectureManifest()
    {
        Assert.Throws<InvalidDataException>(() => Verify(Release, "osx-x64"));
        var expired = Release with { PublishedAt = Now.AddDays(-2), ExpiresAt = Now.AddDays(-1) };
        Assert.Throws<InvalidDataException>(() => Verify(expired, "osx-arm64"));
    }

    [Theory]
    [InlineData("installers/.dmg")]
    [InlineData("installers/../patch.dmg")]
    [InlineData("installers/patch%2fother.dmg")]
    [InlineData("installers/patch.exe")]
    [InlineData("//example.com/patch.dmg")]
    public void RejectsInstallerUrlsOutsideTheFeedDirectory(string path)
    {
        var invalid = Release with { Installer = Release.Installer with { Path = path } };
        Assert.Throws<InvalidDataException>(() => Verify(invalid, "osx-arm64"));
    }

    [Fact]
    public void SelectsOnlyTheExactBaselineAndRejectsInvalidPatches()
    {
        var installed = new MacUpdateBuild("2.0.1-preview.18", "osx-arm64", 4, 1);
        var hash = new string('b', 64);
        var patch = new UpdateInstaller($"deltas/{hash}.pcdelta", hash, 100);
        var delta = new MacDelta(installed, patch);
        var manifest = Verify(Release with { Deltas = [delta] }, installed.RuntimeId);
        Assert.Equal(patch, MacUpdateProtocol.SelectPatch(manifest, installed));
        Assert.Null(MacUpdateProtocol.SelectPatch(manifest, installed with { Revision = 2 }));
        Assert.Null(MacUpdateProtocol.SelectPatch(Release, installed));
        foreach (var bad in new[] {
            delta with { From = installed with { RuntimeId = "osx-x64" } },
            delta with { From = installed with { Revision = 6 } },
            delta with { Patch = patch with { Path = "deltas/../update.pcdelta" } },
            delta with { Patch = patch with { Size = Release.Installer.Size } },
            delta with { Patch = patch with { Size = 0 } }
        })
            Assert.Throws<InvalidDataException>(() => Verify(Release with { Deltas = [bad] }, installed.RuntimeId));
        Assert.Throws<InvalidDataException>(() => Verify(Release with { Deltas = [delta, delta] }, installed.RuntimeId));
    }

    private static MacUpdateManifest Verify(MacUpdateManifest manifest, string runtimeId)
    {
        using var root = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var publisher = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rootKey = Convert.ToBase64String(root.ExportSubjectPublicKeyInfo());
        var releaseKey = new UpdateKey("release", Convert.ToBase64String(publisher.ExportSubjectPublicKeyInfo()));
        var keys = UpdateProtocol.Sign(new UpdateKeyDirectory(1, Now.AddDays(2), [releaseKey]), "root", root);
        var signedManifest = UpdateProtocol.Sign(manifest, releaseKey.Id, publisher);
        return MacUpdateProtocol.VerifyManifest(keys, signedManifest, rootKey, runtimeId, Now, out _, out _);
    }
    [Fact]
    public void InstallerOnlyRequiresANoticeAndCannotOfferADelta()
    {
        var full = Release with { InstallerOnly = true, ReleaseNotes = "Repair", MinimumSupportedVersion = Release.Version };
        Assert.True(Verify(full, Release.RuntimeId).InstallerOnly);
        Assert.Null(Verify(full with { MinimumSupportedVersion = null }, Release.RuntimeId).MinimumSupportedVersion);
        Assert.Throws<InvalidDataException>(() => Verify(full with { ReleaseNotes = null }, Release.RuntimeId));
        Assert.Throws<InvalidDataException>(() => Verify(full with { Deltas = [] }, Release.RuntimeId));
        Assert.Throws<InvalidDataException>(() => Verify(full with { MinimumSupportedVersion = "9.0.0" }, Release.RuntimeId));
    }

}
