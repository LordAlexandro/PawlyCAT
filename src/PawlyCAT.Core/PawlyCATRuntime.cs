using PawlyCAT.Core.Analytics;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Events;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Storage;
using PawlyCAT.Core.TranslationMemory;
using PawlyCAT.Core.TermBase;

namespace PawlyCAT.Core;

public sealed class PawlyCATRuntime
{
    public static string DefaultDatabasePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PawlyCAT", "pawlycat.db");

    public string DatabasePath { get; }
    public string TmDatabasePath { get; }
    public string TbDatabasePath { get; }
    public CommandRegistry Commands { get; }
    public IEventBus Events { get; }
    internal DocumentStore DocumentStore { get; }
    internal ProjectStore ProjectStore { get; }

    public PawlyCATRuntime(string? databasePath = null, string? tmDatabasePath = null, string? tbDatabasePath = null)
    {
        if (databasePath is not null) ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        if (tmDatabasePath is not null) ArgumentException.ThrowIfNullOrWhiteSpace(tmDatabasePath);
        if (tbDatabasePath is not null) ArgumentException.ThrowIfNullOrWhiteSpace(tbDatabasePath);
        DatabasePath = Path.GetFullPath(databasePath ?? DefaultDatabasePath);
        TmDatabasePath = Path.GetFullPath(tmDatabasePath ?? Path.Combine(Path.GetDirectoryName(DatabasePath)!, "pawlycat-tm.db"));
        TbDatabasePath = Path.GetFullPath(tbDatabasePath ?? Path.Combine(Path.GetDirectoryName(TmDatabasePath)!, "pawlycat-tb.db"));
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var paths = new[] { DatabasePath, TmDatabasePath, TbDatabasePath };
        for (var i = 0; i < paths.Length; i++)
        for (var j = i + 1; j < paths.Length; j++)
            if (paths[i].Equals(paths[j], pathComparison) || paths[i].Equals(paths[j] + "-wal", pathComparison)
                || paths[i].Equals(paths[j] + "-shm", pathComparison) || paths[j].Equals(paths[i] + "-wal", pathComparison)
                || paths[j].Equals(paths[i] + "-shm", pathComparison)
                || paths[i].Equals(paths[j] + "-journal", pathComparison) || paths[j].Equals(paths[i] + "-journal", pathComparison))
                throw new ArgumentException("The main, TM, and TB databases must use separate database files.",
                    i == 0 && j == 1 ? nameof(tmDatabasePath) : nameof(tbDatabasePath));
        Events = new InMemoryEventBus();
        Commands = new CommandRegistry();
        var tbStore = new TbStore(TbDatabasePath);
        var database = new PawlyCATDatabase(DatabasePath, TmDatabasePath, TbDatabasePath);
        DocumentStore = new DocumentStore(database);
        ProjectStore = new ProjectStore(database);
        ProjectCommands.Register(Commands, ProjectStore, Events);
        DocumentCommands.Register(Commands, DocumentStore, Events);
        TmCommands.Register(Commands, new TmStore(database), Events);
        TbCommands.Register(Commands, new TbStore(tbStore, database), Events);
        LibraryCommands.Register(Commands, database, Events);
    }

    public Task<TranslationActivitySummaryDto> GetTranslationActivityAsync(
        int weeks = 53,
        DateOnly? todayLocal = null,
        TimeZoneInfo? timeZone = null,
        CancellationToken cancellationToken = default) =>
        DocumentStore.GetTranslationActivityAsync(weeks, todayLocal, timeZone, cancellationToken);
}
