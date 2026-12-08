using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PawlyCAT.Core.Storage;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Services;

internal sealed class DesktopDataBackup(string directory)
{
    internal const string Extension = ".pawlybackup";
    private const string ManifestName = "manifest.json";
    private const string SettingsName = "desktop-settings.json";
    private const long MaximumDatabaseSize = 16L * 1024 * 1024 * 1024;
    private static readonly string[] Databases = ["pawlycat.db", "pawlycat-tm.db", "pawlycat-tb.db"];
    private static readonly string[] Files = [.. Databases, SettingsName];
    private static readonly string[] OriginalFiles = [.. Files, .. Databases.SelectMany(x => new[] { x + "-wal", x + "-shm", x + "-journal" })];
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private string Pending => Path.Combine(directory, ".restore-pending");
    private string Applying => Path.Combine(directory, DataMaintenanceLease.RestoreJournalDirectoryName);

    public void Write(string destination, PortableDesktopSettings settings)
    {
        if (!destination.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The destination must have the PawlyCAT backup extension.");

        var working = CreateWorkDirectory();
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            CopyConsistentDatabases(working);
            WriteJson(Path.Combine(working, SettingsName), settings);
            var manifest = new Manifest(1, GetApplicationVersion(), DateTimeOffset.UtcNow,
                Files.ToDictionary(name => name, name => GetDigest(Path.Combine(working, name)), StringComparer.Ordinal));
            WriteJson(Path.Combine(working, ManifestName), manifest);
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                    foreach (var name in Files.Append(ManifestName))
                        archive.CreateEntryFromFile(Path.Combine(working, name), name);
                output.Flush(flushToDisk: true);
            }

            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            TryDeleteFile(temporary);
            TryDeleteDirectory(working);
        }
    }

    public void StageRestore(string package)
    {
        var working = CreateWorkDirectory();
        try
        {
            using var archive = ZipFile.OpenRead(package);
            var expected = Files.Append(ManifestName).ToHashSet(StringComparer.Ordinal);
            if (archive.Entries.Count != expected.Count || archive.Entries.Any(entry => !expected.Remove(entry.FullName)))
                throw new InvalidDataException("Unexpected or duplicate files in the backup.");

            foreach (var entry in archive.Entries)
            {
                var limit = Array.IndexOf(Databases, entry.FullName) >= 0 ? MaximumDatabaseSize : 1024 * 1024;
                if (entry.Length <= 0 || entry.Length > limit)
                    throw new InvalidDataException("A backup entry exceeds its size limit.");
                using var input = entry.Open();
                using var output = File.Create(Path.Combine(working, entry.FullName));
                var buffer = new byte[64 * 1024];
                long bytes = 0;
                int read;
                while ((read = input.Read(buffer)) > 0)
                {
                    bytes += read;
                    if (bytes > entry.Length)
                        throw new InvalidDataException("A backup entry exceeds its declared size.");
                    output.Write(buffer, 0, read);
                }

                if (bytes != entry.Length)
                    throw new InvalidDataException("A backup entry is incomplete.");
                output.Flush(flushToDisk: true);
            }

            ValidatePayload(working);
            Directory.Move(working, Pending);
        }
        finally
        {
            TryDeleteDirectory(working);
        }
    }

    /// <returns>Whether an interrupted or unsuccessful restore was rolled back.</returns>
    public bool ApplyStartupRestore()
    {
        if (!Directory.Exists(Pending) && !Directory.Exists(Applying))
            return false;

        using var lease = DataMaintenanceLease.Acquire(Path.Combine(directory, Databases[0]), exclusive: true);
        foreach (var name in OriginalFiles)
        {
            var path = Path.Combine(directory, name);
            if (File.Exists(path))
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
        }

        if (Directory.Exists(Applying))
        {
            RollBack();
            DiscardTransaction(Applying);
            return true;
        }

        try
        {
            ValidatePayload(Pending);
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or SqliteException)
        {
            DiscardTransaction(Pending);
            return true;
        }
        var original = Path.Combine(Pending, "original");
        if (Directory.Exists(original))
            Directory.Delete(original, recursive: true);
        Directory.CreateDirectory(original);
        var originalHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in OriginalFiles)
        {
            var source = Path.Combine(directory, name);
            if (File.Exists(source))
            {
                var copy = Path.Combine(original, name);
                CopyDurably(source, copy);
                originalHashes.Add(name, GetDigest(copy));
            }
        }
        WriteJson(Path.Combine(original, ManifestName), originalHashes);

        Directory.Move(Pending, Applying);
        try
        {
            foreach (var name in OriginalFiles)
            {
                var destination = Path.Combine(directory, name);
                if (Files.Contains(name))
                    ReplaceDurably(Path.Combine(Applying, name), destination);
                else
                    File.Delete(destination);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            RollBack();
            DiscardTransaction(Applying);
            return true;
        }

        // Renaming the journal directory is the commit point. Partial cleanup cannot trigger rollback.
        DiscardTransaction(Applying);
        return false;
    }

    private void CopyConsistentDatabases(string destination)
    {
        using var main = OpenDatabase(Path.Combine(directory, Databases[0]), SqliteOpenMode.ReadWrite);
        using var mainLock = main.BeginTransaction(deferred: false);
        using var tm = OpenDatabase(Path.Combine(directory, Databases[1]), SqliteOpenMode.ReadWrite);
        using var tmLock = tm.BeginTransaction(deferred: false);
        using var tb = OpenDatabase(Path.Combine(directory, Databases[2]), SqliteOpenMode.ReadWrite);
        using var tbLock = tb.BeginTransaction(deferred: false);

        foreach (var name in Databases)
        {
            using var source = OpenDatabase(Path.Combine(directory, name), SqliteOpenMode.ReadOnly);
            using var target = OpenDatabase(Path.Combine(destination, name), SqliteOpenMode.ReadWriteCreate);
            source.BackupDatabase(target);
            using var command = target.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=DELETE;";
            command.ExecuteNonQuery();
        }
    }

    private static SqliteConnection OpenDatabase(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void ValidatePayload(string payload)
    {
        if (Files.Append(ManifestName).Any(name => !File.Exists(Path.Combine(payload, name))))
            throw new InvalidDataException("The PawlyCAT backup is missing an entry.");
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllBytes(Path.Combine(payload, ManifestName)));
        if (manifest is not { Version: 1, Hashes.Count: 4 } || Files.Any(name =>
                !manifest.Hashes.TryGetValue(name, out var hash) || hash != GetDigest(Path.Combine(payload, name))))
            throw new InvalidDataException("The PawlyCAT backup manifest or checksums are invalid.");

        var settings = JsonSerializer.Deserialize<PortableDesktopSettings>(File.ReadAllBytes(Path.Combine(payload, SettingsName)),
            new JsonSerializerOptions { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow });
        if (settings is null)
            throw new InvalidDataException("The backup settings are invalid.");

        var requiredTables = new[] { "projects", "tm_entries", "tb_entries" };
        for (var index = 0; index < Databases.Length; index++)
        {
            using var db = OpenDatabase(Path.Combine(payload, Databases[index]), SqliteOpenMode.ReadOnly);
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA quick_check(1);";
            if (!Equals(command.ExecuteScalar(), "ok"))
                throw new InvalidDataException("A backup database is corrupt.");
            command.CommandText = "SELECT count(*) FROM sqlite_schema WHERE type='table' AND name=$name";
            command.Parameters.AddWithValue("$name", requiredTables[index]);
            if (!Equals(command.ExecuteScalar(), 1L))
                throw new InvalidDataException("A backup database is missing its expected schema.");
        }
    }

    private void RollBack()
    {
        var original = Path.Combine(Applying, "original");
        if (!Directory.Exists(original))
            throw new InvalidDataException("The original files required for restore recovery are missing.");
        var hashes = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(Path.Combine(original, ManifestName)));
        if (hashes is null || hashes.Any(pair => !OriginalFiles.Contains(pair.Key) ||
                !File.Exists(Path.Combine(original, pair.Key)) || pair.Value != GetDigest(Path.Combine(original, pair.Key))))
            throw new InvalidDataException("The original files required for restore recovery are corrupt.");

        foreach (var name in OriginalFiles)
        {
            var source = Path.Combine(original, name);
            var destination = Path.Combine(directory, name);
            if (hashes.ContainsKey(name))
                ReplaceDurably(source, destination);
            else
                File.Delete(destination);
        }
    }

    private void DiscardTransaction(string path)
    {
        var finished = Path.Combine(directory, ".restore-finished-" + Guid.NewGuid().ToString("N"));
        Directory.Move(path, finished);
        TryDeleteDirectory(finished);
    }

    private string CreateWorkDirectory() => Directory.CreateDirectory(Path.Combine(directory,
        ".backup-" + Guid.NewGuid().ToString("N"))).FullName;

    private static string GetDigest(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }

    private static string GetApplicationVersion()
    {
        var versionPath = Path.Combine(AppContext.BaseDirectory, "version.json");
        if (File.Exists(versionPath))
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(versionPath));
            if (document.RootElement.TryGetProperty("version", out var version) && version.GetString() is { } value)
                return value;
        }

        return typeof(DesktopDataBackup).Assembly.GetName().Version?.ToString() ?? "unknown";
    }

    private static void WriteJson<T>(string path, T value)
    {
        using var output = File.Create(path);
        JsonSerializer.Serialize(output, value, JsonOptions);
        output.Flush(flushToDisk: true);
    }

    private static void CopyDurably(string source, string destination)
    {
        using var input = File.OpenRead(source);
        using var output = File.Create(destination);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
    }

    private static void ReplaceDurably(string source, string destination)
    {
        var temporary = destination + ".restore-tmp";
        CopyDurably(source, temporary);
        File.Move(temporary, destination, overwrite: true);
    }

    private static void TryDeleteDirectory(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    private sealed record Manifest(int Version, string AppVersion, DateTimeOffset CreatedAt, Dictionary<string, string> Hashes);
}
