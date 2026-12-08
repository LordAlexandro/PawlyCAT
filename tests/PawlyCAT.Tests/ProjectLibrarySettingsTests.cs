using Microsoft.Data.Sqlite;
using PawlyCAT.Core;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Tests;

public sealed class ProjectLibrarySettingsTests : IDisposable
{
    private readonly DocumentTestWorkspace _workspace = new();
    private static readonly System.Text.Json.JsonSerializerOptions Json = CommandJson.CreateOptions();

    [Fact]
    public async Task CreateSettingsReplaceMountsAndTmSearchUsesEnabledProjectLibraries()
    {
        var createdLibrary = await _workspace.Runtime.Commands.ExecuteAsync<CreateTmLibraryInput, TmLibraryDto>(TmCommandNames.LibraryCreate, new("extra"));
        var extraId = createdLibrary.Data!.Id;
        var project = await _workspace.Execute<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create, new("mounted", "en", "zh",
            TmMounts: [new("default-tm", true, false, 2), new(extraId, true, true, 0)],
            TbMounts: []));
        await _workspace.Execute<UpsertTmInput, TmEntryDto>(TmCommandNames.Upsert, new("en", "zh", "cat", "猫", LibraryId: "default-tm"));
        await _workspace.Execute<UpsertTmInput, TmEntryDto>(TmCommandNames.Upsert, new("en", "zh", "cat", "喵", LibraryId: extraId));
        var matches = await _workspace.Execute<SearchTmInput, IReadOnlyList<TmMatchDto>>(TmCommandNames.Search, new("cat", "en", "zh", ProjectId: project.Id));
        Assert.Equal(2, matches.Count);
        Assert.Equal(extraId, matches[0].Entry.LibraryId);
        Assert.Empty(await _workspace.Execute<SearchTmInput, IReadOnlyList<TmMatchDto>>(TmCommandNames.Search, new("cat", "en", "zh", ProjectId: "no-mounts")));
        var explicitOverride = await _workspace.Execute<SearchTmInput, IReadOnlyList<TmMatchDto>>(TmCommandNames.Search,
            new("cat", "en", "zh", ProjectId: project.Id, LibraryIds: ["default-tm"]));
        Assert.Equal("default-tm", Assert.Single(explicitOverride).Entry.LibraryId);
        Assert.Empty(await _workspace.Execute<SearchTmInput, IReadOnlyList<TmMatchDto>>(TmCommandNames.Search,
            new("cat", "en", "zh", ProjectId: project.Id, LibraryIds: [])));
        var settings = await _workspace.Execute<GetProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.GetSettings, new(project.Id));
        Assert.Equal(new[] { extraId, "default-tm" }, settings.TmMounts.Select(m => m.LibraryId));
        Assert.False(settings.TmMounts.Single(m => m.LibraryId == "default-tm").SyncOnConfirm);
        Assert.Empty(settings.TbMounts);
        var updated = await _workspace.Execute<UpdateProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.UpdateSettings,
            new(project.Id, "renamed", "desc", [new("default-tm", false, true, 1)], [new("default-tb", false, false, 4)]));
        Assert.Equal("renamed", updated.Project.Name);
        Assert.False(Assert.Single(updated.TmMounts).IsEnabled);
        Assert.False(Assert.Single(updated.TbMounts).AutoSync);
        Assert.Empty(await _workspace.Execute<SearchTmInput, IReadOnlyList<TmMatchDto>>(TmCommandNames.Search, new("cat", "en", "zh", ProjectId: project.Id)));
        var updatedEvents = new List<ProjectSettingsUpdatedEvent>();
        using var subscription = _workspace.Runtime.Events.Subscribe<ProjectSettingsUpdatedEvent>(updatedEvents.Add);
        await _workspace.Execute<UpdateProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.UpdateSettings,
            new(project.Id, "final", null, [], []));
        Assert.Equal("final", Assert.Single(updatedEvents).Settings.Project.Name);
        await Fails(ProjectCommandNames.GetSettings, new GetProjectSettingsInput("missing"), "project_not_found");
        await Fails(ProjectCommandNames.UpdateSettings, new UpdateProjectSettingsInput(project.Id, "rollback", null, [new("missing")], []), "not_found");
        Assert.Equal("final", (await _workspace.Execute<GetProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.GetSettings, new(project.Id))).Project.Name);
        await Fails(ProjectCommandNames.Create, new CreateProjectInput("bad", "en", "zh", TmMounts: [new("missing")]), "not_found");
        Assert.Single(await _workspace.Execute<ListProjectsInput, IReadOnlyList<ProjectDto>>(ProjectCommandNames.List, new()));
        Assert.Single(updatedEvents);
    }

    [Fact]
    public async Task CreateProjectNullMountsDefaultButExplicitEmptyIsEmptyAndTbMatchFilters()
    {
        var defaults = await _workspace.CreateProject();
        var defaultsSettings = await _workspace.Execute<GetProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.GetSettings, new(defaults.Id));
        Assert.Equal("default-tm", Assert.Single(defaultsSettings.TmMounts).LibraryId);
        Assert.True(defaultsSettings.TmMounts[0].SyncOnConfirm);
        Assert.Equal("default-tb", Assert.Single(defaultsSettings.TbMounts).LibraryId);
        Assert.True(defaultsSettings.TbMounts[0].AutoSync);
        var noMounts = await _workspace.Execute<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create, new("none", "en", "zh", TmMounts: [], TbMounts: []));
        var emptySettings = await _workspace.Execute<GetProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.GetSettings, new(noMounts.Id));
        Assert.Empty(emptySettings.TmMounts);
        Assert.Empty(emptySettings.TbMounts);
        await _workspace.Execute<UpsertTbInput, TbEntryDto>(TbCommandNames.Upsert, new("en", "zh", "cat", "猫"));
        var second = await _workspace.Execute<CreateTbLibraryInput, TbLibraryDto>(TbCommandNames.LibraryCreate, new("other"));
        await _workspace.Execute<UpsertTbInput, TbEntryDto>(TbCommandNames.Upsert, new("en", "zh", "cat", "喵", LibraryId: second.Id));
        var project = await _workspace.Execute<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create, new("tb mounted", "en", "zh",
            TbMounts: [new(second.Id)]));
        var matches = await _workspace.Execute<MatchTbInput, IReadOnlyList<TbMatchDto>>(TbCommandNames.Match, new("cat", "en", "zh", ProjectId: project.Id));
        Assert.Equal(second.Id, Assert.Single(matches).Entry.LibraryId);
        Assert.Empty(await _workspace.Execute<MatchTbInput, IReadOnlyList<TbMatchDto>>(TbCommandNames.Match, new("cat", "en", "zh", ProjectId: noMounts.Id)));
        var overridden = await _workspace.Execute<MatchTbInput, IReadOnlyList<TbMatchDto>>(TbCommandNames.Match, new("cat", "en", "zh", ProjectId: noMounts.Id, LibraryIds: ["default-tb"]));
        Assert.Equal("default-tb", Assert.Single(overridden).Entry.LibraryId);
        Assert.Empty(await _workspace.Execute<MatchTbInput, IReadOnlyList<TbMatchDto>>(TbCommandNames.Match, new("cat", "en", "zh", LibraryIds: [])));
        await Fails(ProjectCommandNames.UpdateSettings, new UpdateProjectSettingsInput(project.Id, "dup", null, [], [new(second.Id), new(second.Id)]), "validation_error");
    }

    [Fact]
    public async Task ConfirmSyncWritesOnlyToSyncEnabledTmMountsInSameCommit()
    {
        var workspace = _workspace;
        var project = await workspace.CreateProject();
        var syncLibrary = await workspace.Execute<CreateTmLibraryInput, TmLibraryDto>(TmCommandNames.LibraryCreate, new("sync"));
        var noSyncLibrary = await workspace.Execute<CreateTmLibraryInput, TmLibraryDto>(TmCommandNames.LibraryCreate, new("no-sync"));
        await workspace.Execute<UpdateProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.UpdateSettings,
            new(project.Id, project.Name, project.Description,
                [new("default-tm", true, false), new(syncLibrary.Id, true, true), new(noSyncLibrary.Id, false, true)], []));
        var doc = await workspace.WriteTxt("cat\n");
        var imported = await workspace.Execute<ImportDocumentInput, ImportDocumentResult>("document.import", new(project.Id, doc));
        var segment = Assert.Single(await workspace.Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>(SegmentCommandNames.List, new(imported.Document.Id)));
        var confirmed = await workspace.Execute<ConfirmSegmentInput, SegmentDto>(SegmentCommandNames.Confirm, new(segment.Id, "猫"));
        Assert.Equal(SegmentStatus.Confirmed, confirmed.Status);
        Assert.Empty(await workspace.Execute<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new(LibraryId: "default-tm")));
        Assert.Single(await workspace.Execute<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new(LibraryId: syncLibrary.Id)));
        Assert.Empty(await workspace.Execute<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new(LibraryId: noSyncLibrary.Id)));
        var noSyncProject = await workspace.CreateProject();
        await workspace.Execute<UpdateProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.UpdateSettings,
            new(noSyncProject.Id, noSyncProject.Name, null, [new("default-tm", true, false)], []));
        var nextDoc = await workspace.WriteTxt("dog\n", name: "second.txt");
        var next = await workspace.Execute<ImportDocumentInput, ImportDocumentResult>("document.import", new(noSyncProject.Id, nextDoc));
        var nextSegment = Assert.Single(await workspace.Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>(SegmentCommandNames.List, new(next.Document.Id)));
        await workspace.Execute<ConfirmSegmentInput, SegmentDto>(SegmentCommandNames.Confirm, new(nextSegment.Id, "狗"));
        Assert.Single(await workspace.Execute<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new(LibraryId: syncLibrary.Id)));
    }

    [Fact]
    public async Task ConfirmationToMultipleLibrariesRollsBackSegmentAndEveryLibraryOnFailure()
    {
        var first = await _workspace.Execute<CreateTmLibraryInput, TmLibraryDto>(TmCommandNames.LibraryCreate, new("first"));
        var second = await _workspace.Execute<CreateTmLibraryInput, TmLibraryDto>(TmCommandNames.LibraryCreate, new("second"));
        var project = await _workspace.Execute<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create,
            new("atomic", "en", "zh", TmMounts: [new(first.Id, Priority: 0), new(second.Id, Priority: 1)], TbMounts: []));
        var imported = await _workspace.Execute<ImportDocumentInput, ImportDocumentResult>(DocumentCommandNames.Import,
            new(project.Id, await _workspace.WriteTxt("atomic source")));
        var segment = Assert.Single(await _workspace.Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>(SegmentCommandNames.List, new(imported.Document.Id)));
        var tmEvents = new List<TmEntryUpsertedEvent>();
        var segmentEvents = new List<SegmentUpdatedEvent>();
        using var tmSubscription = _workspace.Runtime.Events.Subscribe<TmEntryUpsertedEvent>(tmEvents.Add);
        using var segmentSubscription = _workspace.Runtime.Events.Subscribe<SegmentUpdatedEvent>(segmentEvents.Add);
        using (var connection = Open(_workspace.Runtime.TmDatabasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = $"CREATE TRIGGER fail_second BEFORE INSERT ON tm_entries WHEN NEW.library_id = '{second.Id}' BEGIN SELECT RAISE(ABORT, 'test failure'); END;";
            command.ExecuteNonQuery();
        }
        await Fails(SegmentCommandNames.Confirm, new ConfirmSegmentInput(segment.Id, "原子确认"), "storage_error");
        Assert.Equal(segment, Assert.Single(await _workspace.Execute<ListSegmentsInput, IReadOnlyList<SegmentDto>>(SegmentCommandNames.List, new(imported.Document.Id))));
        Assert.Empty(await _workspace.Execute<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new()));
        Assert.Empty(tmEvents);
        Assert.Empty(segmentEvents);
        using (var connection = Open(_workspace.Runtime.TmDatabasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TRIGGER fail_second;";
            command.ExecuteNonQuery();
        }
        await _workspace.Execute<ConfirmSegmentInput, SegmentDto>(SegmentCommandNames.Confirm, new(segment.Id, "原子确认"));
        var entries = await _workspace.Execute<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new());
        Assert.Equal(2, entries.Count);
        Assert.Equal(new[] { first.Id, second.Id }.Order(), entries.Select(e => e.LibraryId).Order());
        Assert.All(entries, e => Assert.Equal("segment.confirm", e.Origin));
        Assert.Equal(2, tmEvents.Count);
        Assert.Single(segmentEvents);
        await _workspace.Execute<ConfirmSegmentInput, SegmentDto>(SegmentCommandNames.Confirm, new(segment.Id));
        Assert.All(await _workspace.Execute<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new()), e => Assert.Equal(2, e.UsageCount));
        await _workspace.Execute<UpdateProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.UpdateSettings, new(project.Id, project.Name, null, [], []));
        await _workspace.Execute<ConfirmSegmentInput, SegmentDto>(SegmentCommandNames.Confirm, new(segment.Id, "不同译文"));
        Assert.All(await _workspace.Execute<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new()), e => Assert.Equal(2, e.UsageCount));
    }

    [Fact]
    public async Task DeletedLibrariesRemoveMountsAndProjectDeletionKeepsIndependentEntries()
    {
        var tm = await _workspace.Execute<CreateTmLibraryInput, TmLibraryDto>(TmCommandNames.LibraryCreate, new("mounted tm"));
        var tb = await _workspace.Execute<CreateTbLibraryInput, TbLibraryDto>(TbCommandNames.LibraryCreate, new("mounted tb"));
        var project = await _workspace.Execute<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create, new("mounts", "en", "zh", TmMounts: [new(tm.Id)], TbMounts: [new(tb.Id)]));
        await _workspace.Execute<DeleteTmLibraryInput, DeleteTmLibraryResult>(TmCommandNames.LibraryDelete, new(tm.Id));
        await _workspace.Execute<DeleteTbLibraryInput, DeleteTbLibraryResult>(TbCommandNames.LibraryDelete, new(tb.Id));
        var settings = await _workspace.Execute<GetProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.GetSettings, new(project.Id));
        Assert.Empty(settings.TmMounts);
        Assert.Empty(settings.TbMounts);
        using (var connection = Open(_workspace.DatabasePath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT (SELECT COUNT(*) FROM project_tm_mounts) + (SELECT COUNT(*) FROM project_tb_mounts);";
            Assert.Equal(0L, command.ExecuteScalar());
        }
        await _workspace.Execute<UpsertTmInput, TmEntryDto>(TmCommandNames.Upsert, new("en", "zh", "cat", "猫", ProjectId: project.Id));
        await _workspace.Execute<UpsertTbInput, TbEntryDto>(TbCommandNames.Upsert, new("en", "zh", "cat", "猫", ProjectId: project.Id));
        await _workspace.Execute<DeleteProjectInput, DeleteProjectResult>(ProjectCommandNames.Delete, new(project.Id));
        Assert.Single(await _workspace.Execute<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new()));
        Assert.Single(await _workspace.Execute<ListTbInput, IReadOnlyList<TbEntryDto>>(TbCommandNames.List, new()));
    }

    [Fact]
    public async Task OldTmAndTbDatabasesMigrateExistingEntriesToDefaultLibraries()
    {
        var tmPath = _workspace.PathFor("old-tm.db");
        var tbPath = _workspace.PathFor("old-tb.db");
        CreateOldTm(tmPath);
        CreateOldTb(tbPath);
        var mainPath = _workspace.PathFor("old-main.db");
        using (var connection = Open(mainPath))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE projects (id TEXT PRIMARY KEY, name TEXT NOT NULL, source_lang TEXT NOT NULL,
                    target_lang TEXT NOT NULL, description TEXT, created_at TEXT NOT NULL, updated_at TEXT NOT NULL, last_opened_at TEXT);
                INSERT INTO projects VALUES ('legacy-project','legacy','en','zh',NULL,'2020-01-01T00:00:00Z','2020-01-01T00:00:00Z',NULL);
                """;
            command.ExecuteNonQuery();
        }
        var migrated = new PawlyCATRuntime(mainPath, tmPath, tbPath);
        var tm = await migrated.Commands.ExecuteAsync<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new());
        Assert.True(tm.Success, tm.Error?.Message);
        Assert.Equal("default-tm", Assert.Single(tm.Data!).LibraryId);
        Assert.Equal("default-tm", Assert.Single((await migrated.Commands.ExecuteAsync<ListTmLibrariesInput, IReadOnlyList<TmLibraryDto>>(TmCommandNames.LibraryList, new())).Data!).Id);
        var tb = await migrated.Commands.ExecuteAsync<ListTbInput, IReadOnlyList<TbEntryDto>>(TbCommandNames.List, new());
        Assert.True(tb.Success, tb.Error?.Message);
        Assert.Equal("default-tb", Assert.Single(tb.Data!).LibraryId);
        Assert.Equal("default-tb", Assert.Single((await migrated.Commands.ExecuteAsync<ListTbLibrariesInput, IReadOnlyList<TbLibraryDto>>(TbCommandNames.LibraryList, new())).Data!).Id);
        var settings = (await migrated.Commands.ExecuteAsync<GetProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.GetSettings, new("legacy-project"))).Data!;
        Assert.True(Assert.Single(settings.TmMounts).SyncOnConfirm);
        Assert.True(Assert.Single(settings.TbMounts).AutoSync);
        foreach (var (kind, path) in new[] { ("tm", tmPath), ("tb", tbPath) })
        {
            using var connection = Open(path);
            using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA index_info(ux_{kind}_entries_pair_source);";
            using var reader = command.ExecuteReader();
            var columns = new List<string>();
            while (reader.Read()) columns.Add(reader.GetString(2));
            Assert.Equal(new[] { "library_id", "source_lang", "target_lang", "source_normalized" }, columns);
        }
        await migrated.Commands.ExecuteAsync<UpdateProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.UpdateSettings, new("legacy-project", "legacy", null, [], []));
        var reopened = new PawlyCATRuntime(mainPath, tmPath, tbPath);
        var persisted = (await reopened.Commands.ExecuteAsync<GetProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.GetSettings, new("legacy-project"))).Data!;
        Assert.Empty(persisted.TmMounts);
        Assert.Empty(persisted.TbMounts);
        Assert.Single((await reopened.Commands.ExecuteAsync<ListTmInput, IReadOnlyList<TmEntryDto>>(TmCommandNames.List, new())).Data!);
        Assert.Single((await reopened.Commands.ExecuteAsync<ListTbInput, IReadOnlyList<TbEntryDto>>(TbCommandNames.List, new())).Data!);
    }

    [Fact]
    public async Task ImplicitLegacyCallsRestoreDeletedDefaultsWithoutChangingExplicitMounts()
    {
        await _workspace.Execute<CreateTmLibraryInput, TmLibraryDto>(TmCommandNames.LibraryCreate, new("keep tm"));
        await _workspace.Execute<CreateTbLibraryInput, TbLibraryDto>(TbCommandNames.LibraryCreate, new("keep tb"));
        await _workspace.Execute<DeleteTmLibraryInput, DeleteTmLibraryResult>(TmCommandNames.LibraryDelete, new("default-tm"));
        await _workspace.Execute<DeleteTbLibraryInput, DeleteTbLibraryResult>(TbCommandNames.LibraryDelete, new("default-tb"));
        await Fails(TmCommandNames.Upsert, new UpsertTmInput("en", "zh", "cat", "猫", LibraryId: "default-tm"), "not_found");
        await Fails(TbCommandNames.Upsert, new UpsertTbInput("en", "zh", "cat", "猫", LibraryId: "default-tb"), "not_found");
        var empty = await _workspace.Execute<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create,
            new("explicit empty", "en", "zh", TmMounts: [], TbMounts: []));
        Assert.Single(await _workspace.Execute<ListTmLibrariesInput, IReadOnlyList<TmLibraryDto>>(TmCommandNames.LibraryList, new()));
        Assert.Single(await _workspace.Execute<ListTbLibrariesInput, IReadOnlyList<TbLibraryDto>>(TbCommandNames.LibraryList, new()));
        var legacy = await _workspace.CreateProject();
        var settings = await _workspace.Execute<GetProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.GetSettings, new(legacy.Id));
        Assert.Equal("default-tm", Assert.Single(settings.TmMounts).LibraryId);
        Assert.Equal("default-tb", Assert.Single(settings.TbMounts).LibraryId);
        var unchanged = await _workspace.Execute<GetProjectSettingsInput, ProjectSettingsDto>(ProjectCommandNames.GetSettings, new(empty.Id));
        Assert.Empty(unchanged.TmMounts);
        Assert.Empty(unchanged.TbMounts);
        await _workspace.Execute<DeleteTmLibraryInput, DeleteTmLibraryResult>(TmCommandNames.LibraryDelete, new("default-tm"));
        await _workspace.Execute<DeleteTbLibraryInput, DeleteTbLibraryResult>(TbCommandNames.LibraryDelete, new("default-tb"));
        var tm = await _workspace.Execute<UpsertTmInput, TmEntryDto>(TmCommandNames.Upsert, new("en", "zh", "cat", "猫"));
        var tb = await _workspace.Execute<UpsertTbInput, TbEntryDto>(TbCommandNames.Upsert, new("en", "zh", "cat", "猫"));
        Assert.Equal("default-tm", tm.LibraryId);
        Assert.Equal("default-tb", tb.LibraryId);
    }

    private void CreateOldTm(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE tm_entries (id TEXT PRIMARY KEY, source_lang TEXT NOT NULL, target_lang TEXT NOT NULL,
            source_text TEXT NOT NULL, source_normalized TEXT NOT NULL, target_text TEXT NOT NULL, origin TEXT NOT NULL,
            project_id TEXT, usage_count INTEGER NOT NULL DEFAULT 1, created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
            CREATE UNIQUE INDEX ux_tm_entries_pair_source ON tm_entries(source_lang, target_lang, source_normalized);
            CREATE INDEX ix_tm_entries_pair ON tm_entries(source_lang, target_lang, updated_at);
            INSERT INTO tm_entries VALUES ('legacy-tm','en','zh','cat','CAT','猫','old',NULL,1,'2020-01-01T00:00:00Z','2020-01-01T00:00:00Z');
            """;
        command.ExecuteNonQuery();
    }
    private void CreateOldTb(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = Open(path);
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE tb_entries (id TEXT PRIMARY KEY, source_lang TEXT NOT NULL, target_lang TEXT NOT NULL,
            source_term TEXT NOT NULL, source_normalized TEXT NOT NULL, target_term TEXT NOT NULL, note TEXT,
            case_sensitive INTEGER NOT NULL DEFAULT 0, domain TEXT, project_id TEXT, created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
            CREATE UNIQUE INDEX ux_tb_entries_pair_source ON tb_entries(source_lang, target_lang, source_normalized);
            CREATE INDEX ix_tb_entries_pair ON tb_entries(source_lang, target_lang);
            INSERT INTO tb_entries VALUES ('legacy-tb','en','zh','cat','CAT','猫',NULL,0,NULL,NULL,'2020-01-01T00:00:00Z','2020-01-01T00:00:00Z');
            """;
        command.ExecuteNonQuery();
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
    private async Task Fails<TIn>(string name, TIn input, string code) where TIn : class
    {
        var result = await _workspace.Runtime.Commands.ExecuteJsonAsync(name, System.Text.Json.JsonSerializer.Serialize(input, Json));
        Assert.False(result.Success);
        Assert.Equal(code, result.Error?.Code);
    }
    public void Dispose() => _workspace.Dispose();
}
