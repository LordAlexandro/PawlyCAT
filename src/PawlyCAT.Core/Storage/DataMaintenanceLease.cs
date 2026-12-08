namespace PawlyCAT.Core.Storage;

/// <summary>Coordinates database file replacement with desktop and CLI readers.</summary>
public static class DataMaintenanceLease
{
    public const string RestoreJournalDirectoryName = ".restore-applying";

    public static IDisposable Acquire(string? databasePath, string? tmDatabasePath = null,
        string? tbDatabasePath = null, bool exclusive = false)
    {
        var main = Path.GetFullPath(databasePath ?? PawlyCATRuntime.DefaultDatabasePath);
        var tm = Path.GetFullPath(tmDatabasePath ?? Path.Combine(Path.GetDirectoryName(main)!, "pawlycat-tm.db"));
        var tb = Path.GetFullPath(tbDatabasePath ?? Path.Combine(Path.GetDirectoryName(tm)!, "pawlycat-tb.db"));
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var leases = new LeaseSet();
        try
        {
            foreach (var path in new[] { main, tm, tb }.Distinct(comparer).Order(comparer))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                leases.Add(new FileStream(path + ".maintenance-lock", FileMode.OpenOrCreate,
                    exclusive ? FileAccess.ReadWrite : FileAccess.Read,
                    exclusive ? FileShare.None : FileShare.Read));
                if (!exclusive && Directory.Exists(Path.Combine(Path.GetDirectoryName(path)!, RestoreJournalDirectoryName)))
                    throw new IOException("Open the PawlyCAT desktop app to finish recovering its data directory.");
            }

            return leases;
        }
        catch
        {
            leases.Dispose();
            throw;
        }
    }

    private sealed class LeaseSet : IDisposable
    {
        private readonly List<FileStream> _streams = [];
        public void Add(FileStream stream) => _streams.Add(stream);

        public void Dispose()
        {
            foreach (var stream in _streams)
                stream.Dispose();
        }
    }
}
