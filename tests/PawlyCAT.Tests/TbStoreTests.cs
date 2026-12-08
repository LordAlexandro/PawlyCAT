using Microsoft.Data.Sqlite;
using PawlyCAT.Core;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.TermBase;

namespace PawlyCAT.Tests;

public sealed class TbStoreTests : IDisposable
{
    private readonly DocumentTestWorkspace _workspace = new();
    private TbStore Store() => new(_workspace.Runtime.TbDatabasePath);

    [Fact]
    public async Task IndependentDatabaseHasExactSchemaDefaultsAndIndexesAndReopensIdempotently()
    {
        var store = Store();
        var entry = await store.UpsertAsync(new("en", "zh", "cat", "猫"));
        using var connection = Open(store.DatabasePath);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;";
        using (var reader = command.ExecuteReader())
        {
            Assert.True(reader.Read());
            Assert.Equal("tb_entries", reader.GetString(0));
            Assert.True(reader.Read());
            Assert.Equal("tb_libraries", reader.GetString(0));
            Assert.False(reader.Read());
        }
        command.CommandText = "PRAGMA table_info(tb_entries);";
        using (var reader = command.ExecuteReader())
        {
            var columns = new List<string>();
            while (reader.Read())
            {
                var name = reader.GetString(1);
                columns.Add(name);
                Assert.Equal(name == "case_sensitive" ? "INTEGER" : "TEXT", reader.GetString(2));
                if (name == "case_sensitive")
                {
                    Assert.Equal(1, reader.GetInt32(3));
                    Assert.Equal("0", reader.GetString(4));
                }
                if (name is "note" or "domain" or "project_id") Assert.Equal(0, reader.GetInt32(3));
                if (name == "id") Assert.Equal(1, reader.GetInt32(5));
            }
            Assert.Equal(new[] { "id", "source_lang", "target_lang", "source_term", "source_normalized", "target_term",
                "note", "case_sensitive", "domain", "project_id", "created_at", "updated_at", "library_id" }, columns);
        }
        command.CommandText = "SELECT name, \"unique\" FROM pragma_index_list('tb_entries') WHERE origin = 'c' ORDER BY name;";
        using (var reader = command.ExecuteReader())
        {
            Assert.True(reader.Read());
            Assert.Equal("ix_tb_entries_pair", reader.GetString(0));
            Assert.Equal(0, reader.GetInt32(1));
            Assert.True(reader.Read());
            Assert.Equal("ux_tb_entries_pair_source", reader.GetString(0));
            Assert.Equal(1, reader.GetInt32(1));
            Assert.False(reader.Read());
        }
        foreach (var (index, expected) in new[]
        {
            ("ix_tb_entries_pair", new[] { "source_lang", "target_lang" }),
            ("ux_tb_entries_pair_source", new[] { "library_id", "source_lang", "target_lang", "source_normalized" })
        })
        {
            command.CommandText = $"PRAGMA index_info({index});";
            using var reader = command.ExecuteReader();
            var columns = new List<string>();
            while (reader.Read()) columns.Add(reader.GetString(2));
            Assert.Equal(expected, columns);
        }
        command.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("wal", command.ExecuteScalar());
        var reopened = new TbStore(store.DatabasePath);
        Assert.Equal(entry, Assert.Single(await reopened.ListAsync(new())));
        Assert.Equal(entry, Assert.Single(await Store().ListAsync(new())));
    }

    [Fact]
    public async Task UpsertNormalizesKeyPreservesIdentityAndCreationAndUpdatesAllMetadata()
    {
        var store = Store();
        var first = await store.UpsertAsync(new(" EN ", " ZH ", " Cat ", "猫", "old", false, "pets", "p1"));
        var updated = await store.UpsertAsync(new("en", "zh", "CAT", "猫咪", "new", true, " Animals ", " p2 "));
        Assert.Equal(first.Id, updated.Id);
        Assert.Equal(first.CreatedAt, updated.CreatedAt);
        Assert.True(updated.UpdatedAt >= first.UpdatedAt);
        Assert.Equal("en", updated.SourceLang);
        Assert.Equal("zh", updated.TargetLang);
        Assert.Equal("CAT", updated.SourceNormalized);
        Assert.Equal("CAT", updated.SourceTerm);
        Assert.Equal("猫咪", updated.TargetTerm);
        Assert.Equal("new", updated.Note);
        Assert.True(updated.CaseSensitive);
        Assert.Equal("Animals", updated.Domain);
        Assert.Equal("p2", updated.ProjectId);
        Assert.Single(await store.ListAsync(new()));
        var cleared = await store.UpsertAsync(new("en", "zh", "cat", "猫"));
        Assert.Equal(first.Id, cleared.Id);
        Assert.Null(cleared.Note);
        Assert.Null(cleared.Domain);
        Assert.Null(cleared.ProjectId);
        Assert.False(cleared.CaseSensitive);
        Assert.NotEqual(first.Id, (await store.UpsertAsync(new("en", "fr", "cat", "chat"))).Id);
        Assert.NotEqual(first.Id, (await store.UpsertAsync(new("fr", "zh", "cat", "猫"))).Id);
        Assert.Equal(3, (await store.ListAsync(new())).Count);
    }

    [Fact]
    public async Task ListFiltersEitherLanguageAndLiteralSourceOrTargetQueryBeforeLimit()
    {
        var store = Store();
        await store.UpsertAsync(new("en", "zh", "alpha", "甲"));
        await store.UpsertAsync(new("en", "zh", "alphabet", "乙"));
        await store.UpsertAsync(new("en", "fr", "alpha", "a"));
        await store.UpsertAsync(new("fr", "zh", "gamma", "丙"));
        Assert.Equal(3, (await store.ListAsync(new(SourceLang: " EN "))).Count);
        Assert.Equal(3, (await store.ListAsync(new(TargetLang: "ZH"))).Count);
        Assert.Equal(2, (await store.ListAsync(new("en", "zh", "ALPHA"))).Count);
        Assert.Single(await store.ListAsync(new("en", "zh", "alpha", 1)));
        Assert.Equal("alpha", Assert.Single(await store.ListAsync(new(Query: "甲", Limit: 1))).SourceTerm);
        var literal = await store.UpsertAsync(new("en", "zh", "a%_'; DROP TABLE tb_entries;--", "literal"));
        Assert.Equal(literal.Id, Assert.Single(await store.ListAsync(new(Query: "%_'"))).Id);
        Assert.Empty(await store.ListAsync(new(SourceLang: "en' OR 1=1 --")));
        Assert.Equal(5, (await store.ListAsync(new())).Count);
    }

    [Fact]
    public async Task MatchingLoadsEntirePairBeforeApplyingResultLimitAndDeletePersists()
    {
        var store = Store();
        var first = await store.UpsertAsync(new("en", "zh", "cat", "猫"));
        await store.UpsertAsync(new("en", "zh", "unmatched", "无"));
        await store.UpsertAsync(new("en", "fr", "cat", "chat"));
        var match = Assert.Single(await store.MatchAsync(new("cat cat", " EN ", " ZH ", 1)));
        Assert.Equal(first.Id, match.Entry.Id);
        Assert.Equal(new[] { new TbTermSpanDto(0, 3), new(4, 3) }, match.Spans);
        await store.DeleteAsync(first.Id);
        Assert.DoesNotContain(await Store().ListAsync(new()), entry => entry.Id == first.Id);
        var missing = await Assert.ThrowsAsync<CommandException>(() => store.DeleteAsync(first.Id));
        Assert.Equal("tb_entry_not_found", missing.Code);
        await Assert.ThrowsAsync<CommandException>(() => store.DeleteAsync("' OR 1=1 --"));
        Assert.Equal(2, (await store.ListAsync(new())).Count);
    }

    [Fact]
    public async Task RuntimeDefaultsToTmSiblingAndCustomTbPathIsIsolatedAcrossRuntimes()
    {
        var runtime = _workspace.Runtime;
        Assert.Equal(_workspace.PathFor("pawlycat-tb.db"), runtime.TbDatabasePath);
        var customTm = _workspace.PathFor(Path.Combine("custom", "memory.db"));
        var withCustomTm = new PawlyCATRuntime(_workspace.DatabasePath, customTm);
        Assert.Equal(_workspace.PathFor(Path.Combine("custom", "pawlycat-tb.db")), withCustomTm.TbDatabasePath);
        var customTb = _workspace.PathFor(Path.Combine("other", "terms.db"));
        var isolated = new PawlyCATRuntime(_workspace.DatabasePath, tbDatabasePath: customTb);
        var entry = await isolated.Commands.ExecuteAsync<UpsertTbInput, TbEntryDto>(TbCommandNames.Upsert, new("en", "zh", "cat", "猫"));
        Assert.True(entry.Success, entry.Error?.Message);
        Assert.Empty(await Store().ListAsync(new()));
        Assert.Equal(entry.Data, Assert.Single(await new TbStore(customTb).ListAsync(new())));
        var reopened = new PawlyCATRuntime(_workspace.DatabasePath, tbDatabasePath: customTb);
        var listed = await reopened.Commands.ExecuteAsync<ListTbInput, IReadOnlyList<TbEntryDto>>(TbCommandNames.List, new());
        Assert.Equal(entry.Data, Assert.Single(listed.Data!));
        using var main = Open(runtime.DatabasePath);
        using var command = main.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type='table' AND name='tb_entries';";
        Assert.Equal(0L, command.ExecuteScalar());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" " )]
    [InlineData("main")]
    [InlineData("main-wal")]
    [InlineData("main-shm")]
    [InlineData("main-journal")]
    [InlineData("tm")]
    [InlineData("tm-wal")]
    [InlineData("tm-shm")]
    [InlineData("tm-journal")]
    public void RuntimeRejectsEmptyAndConflictingTbPaths(string path)
    {
        var main = _workspace.PathFor("main");
        var tm = _workspace.PathFor("tm");
        var tb = string.IsNullOrWhiteSpace(path) ? path : _workspace.PathFor(path);
        Assert.ThrowsAny<ArgumentException>(() => new PawlyCATRuntime(main, tm, tb));
        Assert.False(File.Exists(main));
    }

    [Theory]
    [InlineData("-wal")]
    [InlineData("-shm")]
    [InlineData("-journal")]
    public void RuntimeRejectsReverseSidecarConflicts(string suffix)
    {
        var tb = _workspace.PathFor("terms");
        Assert.Throws<ArgumentException>(() => new PawlyCATRuntime(tb + suffix, tbDatabasePath: tb));
        Assert.Throws<ArgumentException>(() => new PawlyCATRuntime(_workspace.DatabasePath, tb + suffix, tb));
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
    public void Dispose() => _workspace.Dispose();
}
