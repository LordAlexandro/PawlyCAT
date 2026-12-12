using System.Reflection;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using PawlyCAT.Core.Accounts;
using PawlyCAT.Core.Updates;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Services;

internal sealed class DesktopAccountSessionStore(string dataDirectory) : IAccountSessionStore
{
    private readonly string _path = Path.Combine(dataDirectory, "auth.dat");
    private readonly string _lockPath = Path.Combine(dataDirectory, "auth.lock");
    private readonly IDesktopSecretProtector _protector = DesktopSecretProtectors.AccountSession;

    private static readonly string? ConfiguredEndpoint = ReadMetadata("PawlyCAT.CloudApiBaseUrl");

    internal static string? LocalVerificationInstance { get; } =
        Guid.TryParseExact(ReadMetadata("PawlyCAT.CloudVerificationInstance"), "N", out var id) &&
        Uri.TryCreate(ConfiguredEndpoint, UriKind.Absolute, out var endpoint) &&
        endpoint.IsLoopback && endpoint.Scheme == Uri.UriSchemeHttp ? id.ToString("N") : null;

    private static string? ReadMetadata(string key) => typeof(DesktopAccountSessionStore).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(entry => entry.Key == key)?.Value;

    internal static AccountService CreateService(string dataDirectory)
    {
        var store = new DesktopAccountSessionStore(dataDirectory);
        var configured = ConfiguredEndpoint;
        var allowLoopback = LocalVerificationInstance is not null;
#if DEBUG
        if (string.IsNullOrWhiteSpace(configured))
        {
            configured = Environment.GetEnvironmentVariable("PAWLYCAT_CLOUD_API_BASE_URL");
            allowLoopback = true;
        }
#endif
        return new(store, store._protector.IsSupported
            ? AccountApiClient.TryCreate(configured, allowLoopback, ReadClientVersion())
            : null);
    }

    private static string? ReadClientVersion()
    {
        try
        {
            var versionFile = Path.Combine(AppContext.BaseDirectory, "version.json");
            var installed = UpdateInstallation.Read<AppVersionInfo>(versionFile)?.Version;
            if (installed is not null || !OperatingSystem.IsMacOS())
                return installed;

            var bundle = Path.Combine(AppContext.BaseDirectory, "..", "Info.plist");
            if (!File.Exists(bundle))
                return null;

            using var reader = XmlReader.Create(bundle, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                MaxCharactersInDocument = 32_768
            });
            var entries = XDocument.Load(reader).Root?.Element("dict")?.Elements();
            return entries?.FirstOrDefault(node => node.Name == "key" && node.Value == "PawlyCATPreviewVersion")
                ?.ElementsAfterSelf().FirstOrDefault(node => node.Name == "string")?.Value;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or XmlException)
        {
            return null;
        }
    }

    public async Task<IDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(dataDirectory);
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException exception) when (attempt < 150 && IsLockContention(exception))
            {
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsLockContention(IOException exception) => OperatingSystem.IsMacOS()
        // FileStream's flock reports Darwin's raw EWOULDBLOCK instead of Win32 ERROR_SHARING_VIOLATION.
        ? exception.HResult == 35
        : (exception.HResult & 0xffff) == 32;

    public StoredAccountSession? Read()
    {
        if (!File.Exists(_path))
            return null;

        if (new FileInfo(_path).Length > 64 * 1024)
            throw new InvalidDataException("The protected account session is too large.");
        if (!_protector.TryUnprotect(File.ReadAllText(_path), out var json, out _) ||
            string.IsNullOrEmpty(json))
            throw new InvalidDataException("The protected account session could not be read.");

        var session = JsonSerializer.Deserialize<StoredAccountSession>(json)
            ?? throw new InvalidDataException("The protected account session is empty.");
        // A previous release's session cannot authorize a new transfer policy.
        return session.LegalVersion == AccountService.CurrentLegalVersion ? session : null;
    }

    public void Write(StoredAccountSession session)
    {
        if (!_protector.TryProtect(JsonSerializer.Serialize(session), out var ciphertext, out _) ||
            string.IsNullOrEmpty(ciphertext))
            throw new IOException("The account session could not be encrypted.");

        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(ciphertext);
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (OperatingSystem.IsMacOS())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public void Clear() => File.Delete(_path);
}
