using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using PawlyCAT.Core;
using PawlyCAT.Core.Updates;

namespace PawlyCAT.Tests.Updates;

[CollectionDefinition("Desktop network policy", DisableParallelization = true)]
public sealed class DesktopNetworkPolicyCollection;

[Collection("Desktop network policy")]
public sealed class UpdateServiceTests
{
    [Theory]
    [InlineData(true, "2.0.2-preview", true, UpdateStatus.Available)]
    [InlineData(false, "2.0.2-preview", true, UpdateStatus.FullInstaller)]
    [InlineData(true, "2.0.1-preview", false, UpdateStatus.Available)]
    [InlineData(true, null, false, UpdateStatus.Available)]
    public async Task OnlySignedVersionBelowTheFloorRequiresUpdate(bool registered, string? minimum, bool required,
        UpdateStatus status)
    {
        await using var feed = await TestFeed.StartAsync();
        feed.Publish(feed.Next with { MinimumSupportedVersion = minimum }, feed.RotatedKeys, feed.NewPublisher);
        var client = new UpdateService(feed.Installation.Root, feed.BaseAddress, feed.RootKey, true, _ => registered);

        var check = await client.CheckAsync(default);

        Assert.Equal(status, check.Status);
        Assert.Equal(required, check.IsRequired);
    }

    [Fact]
    public async Task RejectsSignedFloorAboveTheReleaseVersion()
    {
        await using var feed = await TestFeed.StartAsync();
        feed.Publish(feed.Next with { MinimumSupportedVersion = "2.0.3" }, feed.RotatedKeys, feed.NewPublisher);
        await Assert.ThrowsAsync<InvalidDataException>(() => feed.Client.CheckAsync(default));
    }

    [Fact]
    public async Task OfflineCancelsRequestsAndMakesNoFeedCallsWhileRequiredUpdateBlocksOnlyAccounts()
    {
        await using var feed = await TestFeed.StartAsync();
        feed.Publish(feed.Original, feed.InitialKeys, feed.OldPublisher);
        using var account = ClientNetworkAccess.BeginRequest(default, account: true);
        using var other = ClientNetworkAccess.BeginRequest(default);
        try
        {
            ClientNetworkAccess.SetUpdateRequired(true);
            Assert.True(account.IsCancellationRequested);
            Assert.False(other.IsCancellationRequested);
            Assert.Throws<ClientNetworkBlockedException>(() => ClientNetworkAccess.BeginRequest(default, account: true));
            Assert.Equal(UpdateStatus.UpToDate, (await feed.Client.CheckAsync(default)).Status);
            feed.Requests.Clear();

            ClientNetworkAccess.SetOffline(true);
            Assert.True(other.IsCancellationRequested);
            await Assert.ThrowsAsync<ClientNetworkBlockedException>(() => feed.Client.CheckAsync(default));
            Assert.Empty(feed.Requests);

            ClientNetworkAccess.SetOffline(false);
            Assert.True(ClientNetworkAccess.IsAccountBlocked);
            Assert.Equal(UpdateStatus.UpToDate, (await feed.Client.CheckAsync(default)).Status);
        }
        finally
        {
            ClientNetworkAccess.SetOffline(false);
            ClientNetworkAccess.SetUpdateRequired(false);
        }
    }

    [Fact]
    public async Task OldManifestRemainsReadableDuringRotationButStaleFeedIsRejectedAfterAcceptance()
    {
        await using var feed = await TestFeed.StartAsync();
        feed.Publish(feed.Original, feed.RotatedKeys, feed.OldPublisher);
        Assert.Equal(UpdateStatus.UpToDate, (await feed.Client.CheckAsync(default)).Status);

        feed.Publish(feed.Next, feed.RotatedKeys, feed.NewPublisher);
        Assert.Equal(UpdateStatus.Available, (await feed.Client.CheckAsync(default)).Status);

        feed.Publish(feed.Original, feed.RotatedKeys, feed.OldPublisher);
        await Assert.ThrowsAsync<InvalidDataException>(() => feed.Client.CheckAsync(default));
        feed.Publish(feed.Next with { ReleaseNotes = "same sequence, different body" }, feed.RotatedKeys, feed.NewPublisher);
        await Assert.ThrowsAsync<InvalidDataException>(() => feed.Client.CheckAsync(default));
    }

    [Fact]
    public async Task OnlineInstallerLinkCanExtendAnIdenticalOfflineBaselineOnlyBeforeFirstAcceptance()
    {
        await using var feed = await TestFeed.StartAsync();
        var installer = new UpdateInstaller("installers/1/PawlyCAT.exe", new string('a', 64), 123);
        var publication = feed.Original with { Installer = installer };
        feed.Publish(publication, feed.InitialKeys, feed.OldPublisher);
        Assert.Equal(UpdateStatus.UpToDate, (await feed.Client.CheckAsync(default)).Status);

        feed.Publish(publication with { Installer = installer with { Size = 124 } }, feed.InitialKeys, feed.OldPublisher);
        await Assert.ThrowsAsync<InvalidDataException>(() => feed.Client.CheckAsync(default));
    }

    [Fact]
    public async Task RuntimeIncompatibilityOffersFullInstaller()
    {
        await using var feed = await TestFeed.StartAsync();
        feed.Publish(feed.Next with
        {
            RuntimeVersion = "10.0.15",
            Installer = new("installers/2/PawlyCAT.exe", new string('a', 64), 123)
        }, feed.RotatedKeys, feed.NewPublisher);
        var result = await feed.Client.CheckAsync(default);
        Assert.Equal(UpdateStatus.FullInstaller, result.Status);
        Assert.Equal("/installers/2/PawlyCAT.exe", result.Installer?.AbsolutePath);
        Assert.Equal(0, result.DownloadBytes);
    }

    [Theory]
    [InlineData(true, "2.0.1-preview.10", "2.0.1-preview.9", UpdateStatus.UpToDate)]
    [InlineData(false, "2.0.1-preview.10", "2.0.1-preview.9", UpdateStatus.UpToDate)]
    [InlineData(true, "2.0.1", "2.0.1-preview.15", UpdateStatus.UpToDate)]
    [InlineData(false, "2.0.1-preview.9", "2.0.1-preview.10", UpdateStatus.FullInstaller)]
    public async Task NewerLocalPreviewDoesNotOfferAnOlderInstallerWithoutASignedBaseline(
        bool registered, string localVersion, string publishedVersion, UpdateStatus expected)
    {
        await using var feed = await TestFeed.StartAsync();
        File.Delete(feed.Installation.CurrentBundle);
        UpdateInstallation.Write(feed.Installation.VersionFile, new AppVersionInfo(localVersion, "10.0.14", "win-x64"));
        feed.Publish(feed.Original with { Version = publishedVersion }, feed.InitialKeys, feed.OldPublisher);
        var client = new UpdateService(feed.Installation.Root, feed.BaseAddress, feed.RootKey, true, _ => registered);

        var result = await client.CheckAsync(default);

        Assert.Equal(expected, result.Status);
        Assert.Equal(expected == UpdateStatus.UpToDate ? localVersion : publishedVersion, result.Version);
    }

    [Theory]
    [InlineData(UpdateProtocol.UpdaterVersion, UpdateStatus.Available)]
    [InlineData(UpdateProtocol.UpdaterVersion + 1, UpdateStatus.FullInstaller)]
    public async Task OffersDeltaOnlyWhenTheUpdaterSupportsTheManifest(int minimumUpdater, UpdateStatus expected)
    {
        await using var feed = await TestFeed.StartAsync();
        feed.Publish(feed.Next with { MinUpdaterVersion = minimumUpdater }, feed.RotatedKeys, feed.NewPublisher);

        Assert.Equal(expected, (await feed.Client.CheckAsync(default)).Status);
    }

    [Fact]
    public async Task RejectsPlaintextProductionFeedAndNeverFollowsRedirects()
    {
        await using var feed = await TestFeed.StartAsync();
        var production = new UpdateService(feed.Installation.Root, feed.BaseAddress, feed.RootKey, false, _ => true);
        Assert.False(production.IsConfigured);
        await Assert.ThrowsAsync<InvalidOperationException>(() => production.CheckAsync(default));

        feed.Responses["/manifest.json"] = context =>
        {
            context.Response.Redirect("/keys.json");
            return Task.CompletedTask;
        };
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => feed.Client.CheckAsync(default));
        Assert.Equal(HttpStatusCode.Found, failure.StatusCode);
        Assert.Equal(new[] { "/manifest.json" }, feed.Requests);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("oversized-compressed")]
    [InlineData("oversized-decoded")]
    [InlineData("wrong-hash")]
    public async Task InvalidBlobsLeaveNoStagedFileAndCanBeRetried(string failure)
    {
        await using var feed = await TestFeed.StartAsync();
        var good = Compress("expected"u8.ToArray());
        var sent = failure switch
        {
            "oversized-compressed" => [.. good, (byte)0],
            "oversized-decoded" => Compress(new byte[1000]),
            "wrong-hash" => Compress("replaced"u8.ToArray()),
            _ => good
        };
        var item = feed.Next.Files[^1];
        var path = $"/blobs/{item.Sha256}.br";
        var files = feed.Next.Files.Take(feed.Next.Files.Count - 1).Append(item with
        {
            CompressedSize = failure is "wrong-hash" or "oversized-decoded" ? sent.Length : good.Length
        }).ToArray();
        feed.Publish(feed.Next with { Files = files }, feed.RotatedKeys, feed.NewPublisher);
        if (failure != "missing")
            feed.Responses[path] = context => context.Response.Body.WriteAsync(sent).AsTask();

        var check = await feed.Client.CheckAsync(default);
        Assert.Equal(UpdateStatus.Available, check.Status);
        if (failure == "missing")
        {
            var error = await Assert.ThrowsAsync<HttpRequestException>(() => feed.Client.DownloadAsync(check, null, default));
            Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
        }
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => feed.Client.DownloadAsync(check, null, default));
        var staged = feed.Installation.DataFile(item.Sha256);
        var staging = Path.GetDirectoryName(staged)!;
        Assert.False(File.Exists(staged));
        Assert.False(Directory.Exists(staging) && Directory.EnumerateFileSystemEntries(staging).Any());
        Assert.False(File.Exists(feed.Installation.CandidateBundle));

        if (files[^1].CompressedSize == good.Length)
        {
            feed.Responses[path] = context => context.Response.Body.WriteAsync(good).AsTask();
            await feed.Client.DownloadAsync(check, null, default);
            Assert.True(UpdateInstallation.Matches(staged, item));
            Assert.False(File.Exists(feed.Installation.CandidateBundle));
        }
    }

    private static byte[] Compress(byte[] bytes)
    {
        using var buffer = new MemoryStream();
        using (var encoder = new BrotliStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
            encoder.Write(bytes);
        return buffer.ToArray();
    }

    private sealed class TestFeed : IAsyncDisposable
    {
        private readonly ECDsa _root = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public ECDsa OldPublisher { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public ECDsa NewPublisher { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly WebApplication _app;
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("pawlycat-feed-");
        public ConcurrentDictionary<string, RequestDelegate> Responses { get; } = new();
        public ConcurrentQueue<string> Requests { get; } = new();
        public UpdateInstallation Installation { get; }
        public SignedUpdate InitialKeys { get; }
        public SignedUpdate RotatedKeys { get; }
        public UpdateManifest Original { get; }
        public UpdateManifest Next { get; }
        public string RootKey => PublicKey(_root);
        public string BaseAddress => Assert.Single(_app.Urls);
        public UpdateService Client => _client ??= new(Installation.Root, BaseAddress, RootKey, true, _ => true);
        private UpdateService? _client;

        private TestFeed(WebApplication app)
        {
            _app = app;
            Installation = new(_directory.FullName);
            UpdateInstallation.Write(Installation.VersionFile, new AppVersionInfo("2.0.1-preview", "10.0.14", "win-x64"));
            var paths = new[] { "app/PawlyCAT.Desktop.exe", "PawlyCAT.exe", "pawlycat-cli.exe", "app/PawlyCAT.Updater.exe" };
            foreach (var path in paths)
                File.WriteAllText(Installation.Resolve(path), path);
            var files = paths.Append("app/version.json").Select(path =>
            {
                var content = File.ReadAllBytes(Installation.Resolve(path));
                return Describe(path, content);
            }).ToArray();
            var now = DateTimeOffset.UtcNow;
            Original = new(1, 1, "2.0.1-preview", now, now.AddDays(1), "win-x64", "10.0.14", 1, null, null, files);
            Next = Original with { ReleaseSequence = 2, Version = "2.0.2-preview", Files = [.. files, Describe("app/new.txt", "expected"u8.ToArray())] };
            UpdateKey oldKey = new("old", PublicKey(OldPublisher));
            UpdateKey newKey = new("new", PublicKey(NewPublisher));
            InitialKeys = UpdateProtocol.Sign(new UpdateKeyDirectory(1, now.AddDays(2), [oldKey]), "root", _root);
            RotatedKeys = UpdateProtocol.Sign(new UpdateKeyDirectory(2, now.AddDays(2), [newKey, oldKey]), "root", _root);
            var initial = new UpdateBundle(InitialKeys, UpdateProtocol.Sign(Original, "old", OldPublisher));
            UpdateInstallation.Write(Installation.CurrentBundle, initial);
            _app.Run(async context =>
            {
                var path = context.Request.Path.Value!;
                Requests.Enqueue(path);
                if (Responses.TryGetValue(path, out var response))
                    await response(context);
                else
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
            });
        }

        public static async Task<TestFeed> StartAsync()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            var feed = new TestFeed(builder.Build());
            await feed._app.StartAsync();
            return feed;
        }

        public void Publish(UpdateManifest manifest, SignedUpdate keys, ECDsa publisher)
        {
            var signed = UpdateProtocol.Sign(manifest, publisher == OldPublisher ? "old" : "new", publisher);
            Responses["/keys.json"] = context => context.Response.WriteAsJsonAsync(keys, UpdateProtocol.Json);
            Responses["/manifest.json"] = context => context.Response.WriteAsJsonAsync(signed, UpdateProtocol.Json);
        }

        private static string PublicKey(ECDsa key) => Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());

        private static UpdateFile Describe(string path, byte[] bytes) =>
            new(path, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length, Compress(bytes).Length);

        public async ValueTask DisposeAsync()
        {
            await _app.DisposeAsync();
            _root.Dispose();
            OldPublisher.Dispose();
            NewPublisher.Dispose();
            _directory.Delete(recursive: true);
        }
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublisherSelectsInstallerIndependentlyOfMinimumVersion(bool required)
    {
        await using var feed = await TestFeed.StartAsync();
        var release = feed.Next with
        {
            InstallerOnly = true,
            Installer = new("installers/2/PawlyCAT.exe", new string('a', 64), 123),
            MinimumSupportedVersion = required ? feed.Next.Version : null
        };
        feed.Publish(release, feed.RotatedKeys, feed.NewPublisher);
        var result = await feed.Client.CheckAsync(default);
        Assert.Equal(UpdateStatus.FullInstaller, result.Status);
        Assert.Equal(required, result.IsRequired);
        Assert.NotNull(result.Installer);
        Assert.Equal(0, result.DownloadBytes);
    }

}
