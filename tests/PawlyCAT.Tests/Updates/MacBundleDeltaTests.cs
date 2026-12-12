using System.Buffers.Binary;
using PawlyCAT.Core.Updates;

namespace PawlyCAT.Tests.Updates;

public sealed class MacBundleDeltaTests : IDisposable
{
    private const string MainExecutable = "Contents/MacOS/PawlyCAT.Desktop";
    private const string Resource = "Contents/Resources/release.json";
    private readonly string root = Directory.CreateTempSubdirectory("pawlycat-delta-test-").FullName;
    private string Patch => Path.Combine(root, "mac.delta");
    private string Destination => Path.Combine(root, "Destination.app");

    [Fact]
    public void ReconstructsShiftedAndRenamedBinaryWithSmallPatch()
    {
        string oldApp = CreateApp("Old");
        string newApp = CreateApp("New");
        var data = new byte[4 * 1024 * 1024];
        new Random(2171).NextBytes(data);
        Write(oldApp, "Contents/MacOS/previous", data);
        Write(oldApp, "Contents/Resources/removed.txt", "removed"u8.ToArray());

        byte[] shifted = [.. new byte[913], .. data, .. new byte[17]];
        shifted[2_000_000] ^= 0x10;
        Write(newApp, MainExecutable, shifted);
        Write(newApp, Resource, new byte[128 * 1024]);
        Write(newApp, "Contents/Resources/empty", []);
        Directory.CreateDirectory(Path.Combine(newApp, "Contents/Resources/empty-folder"));
        Write(newApp, "Contents/_CodeSignature/CodeResources", "resource hashes"u8.ToArray());

        MacBundleDelta.Create(oldApp, newApp, Patch);
        MacBundleDelta.Apply(oldApp, Patch, Destination);

        Assert.InRange(new FileInfo(Patch).Length, 1, 256 * 1024);
        Assert.Equal(shifted, File.ReadAllBytes(Path.Combine(Destination, MainExecutable)));
        Assert.Equal(new byte[128 * 1024], File.ReadAllBytes(Path.Combine(Destination, Resource)));
        Assert.Empty(File.ReadAllBytes(Path.Combine(Destination, "Contents/Resources/empty")));
        Assert.True(Directory.Exists(Path.Combine(Destination, "Contents/Resources/empty-folder")));
        Assert.Equal("resource hashes", File.ReadAllText(Path.Combine(Destination, "Contents/_CodeSignature/CodeResources")));
        Assert.False(File.Exists(Path.Combine(Destination, "Contents/MacOS/previous")));
        Assert.False(File.Exists(Path.Combine(Destination, "Contents/Resources/removed.txt")));
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            Assert.Equal(executable, File.GetUnixFileMode(Path.Combine(Destination, MainExecutable)) & executable);
            Assert.Equal(executable, File.GetUnixFileMode(Path.Combine(Destination, "Contents/MacOS")) & executable);
            Assert.Equal((UnixFileMode)0, File.GetUnixFileMode(Path.Combine(Destination, Resource)) & executable);
        }
        AssertNoWorkFolders();
    }

    [Fact]
    public void RefusesWrongBaseEvenWhenTheChangedFileIsNotCopied()
    {
        string oldApp = CreateApp("Old");
        string newApp = CreateApp("New");
        Write(oldApp, Resource, [1, 2, 3]);
        Write(newApp, Resource, [4, 5, 6]);
        MacBundleDelta.Create(oldApp, newApp, Patch);

        Write(oldApp, Resource, [1, 2, 4]);

        var error = Assert.Throws<InvalidDataException>(() => MacBundleDelta.Apply(oldApp, Patch, Destination));
        Assert.Contains("base bundle", error.Message);
        Assert.False(Path.Exists(Destination));
    }

    [Theory]
    [InlineData("path")]
    [InlineData("target-digest")]
    [InlineData("file-data")]
    [InlineData("header-truncated")]
    [InlineData("block-truncated")]
    [InlineData("trailing")]
    public void RejectsInvalidPatchWithoutPublishingCandidate(string mutation)
    {
        string oldApp = CreateApp("Old");
        string newApp = CreateApp("New");
        Write(newApp, Resource, [1, 2, 3]);
        MacBundleDelta.Create(oldApp, newApp, Patch);
        byte[] delta = File.ReadAllBytes(Patch);
        const int targetDigestStart = 8 + 32;
        const int targetCountStart = targetDigestStart + 32;
        int firstPath = targetCountStart + sizeof(int) + sizeof(byte) + sizeof(ushort);
        switch (mutation)
        {
            case "path":
                Assert.Equal("Contents"u8.ToArray(), delta[firstPath..(firstPath + 8)]);
                "../xxxxx"u8.CopyTo(delta.AsSpan(firstPath));
                break;
            case "target-digest":
                delta[targetDigestStart] ^= 1;
                break;
            case "file-data":
                delta[^1] ^= 1;
                break;
            case "header-truncated":
                delta = delta[..(targetCountStart + 1)];
                break;
            case "block-truncated":
                delta = delta[..^1];
                break;
            case "trailing":
                delta = [.. delta, 0];
                break;
        }
        File.WriteAllBytes(Patch, delta);

        Assert.Throws<InvalidDataException>(() => MacBundleDelta.Apply(oldApp, Patch, Destination));
        Assert.False(Path.Exists(Destination));
        AssertNoWorkFolders();
    }

    [Fact]
    public void RefusesExistingDestinationAndSymlinks()
    {
        string oldApp = CreateApp("Old");
        string newApp = CreateApp("New");
        MacBundleDelta.Create(oldApp, newApp, Patch);
        Directory.CreateDirectory(Destination);
        string marker = Path.Combine(Destination, "marker");
        File.WriteAllText(marker, "keep");
        Assert.Throws<IOException>(() => MacBundleDelta.Apply(oldApp, Patch, Destination));
        Assert.Equal("keep", File.ReadAllText(marker));

        string link = Path.Combine(oldApp, Resource);
        try
        {
            File.CreateSymbolicLink(link, marker);
        }
        catch (Exception error) when (OperatingSystem.IsWindows() && error is (IOException or UnauthorizedAccessException))
        {
            // Windows runners without Developer Mode may require elevation to create a symlink.
            return;
        }

        Assert.Throws<InvalidDataException>(() => MacBundleDelta.Apply(oldApp, Patch, Path.Combine(root, "Clean.app")));
        Assert.Throws<InvalidDataException>(() => MacBundleDelta.Create(oldApp, newApp, Path.Combine(root, "second.delta")));
    }

    [Fact]
    public void RejectsOutOfRangeCopyWithoutPublishingCandidate()
    {
        string oldApp = CreateApp("Old");
        string newApp = CreateApp("New");
        MacBundleDelta.Create(oldApp, newApp, Patch);
        byte[] delta = File.ReadAllBytes(Patch);
        // The only file is a reused Info.plist followed by the two directory records.
        int copy = 8 + 32 + 32 + sizeof(int) + 3 + "Contents".Length +
            3 + "Contents/Info.plist".Length + sizeof(long) + 32;
        Assert.Equal(0, delta[copy]);
        BinaryPrimitives.WriteInt64LittleEndian(delta.AsSpan(copy + 1 + sizeof(ushort)), long.MaxValue);
        File.WriteAllBytes(Patch, delta);

        Assert.Throws<InvalidDataException>(() => MacBundleDelta.Apply(oldApp, Patch, Destination));
        Assert.False(Path.Exists(Destination));
        AssertNoWorkFolders();
    }

    private string CreateApp(string name)
    {
        string app = Path.Combine(root, name + ".app");
        Write(app, "Contents/Info.plist", "sample info"u8.ToArray());
        Directory.CreateDirectory(Path.Combine(app, "Contents/MacOS"));
        Directory.CreateDirectory(Path.Combine(app, "Contents/Resources"));
        return app;
    }

    private static void Write(string app, string relative, byte[] data)
    {
        string path = Path.Combine(app, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
    }

    private void AssertNoWorkFolders() => Assert.Empty(Directory.EnumerateDirectories(root, ".pawlycat-delta-*"));

    public void Dispose() => Directory.Delete(root, recursive: true);
}
