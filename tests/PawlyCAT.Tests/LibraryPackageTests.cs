using Microsoft.Data.Sqlite;
using System.Text.Json;
using System.Text.Json.Nodes;
using PawlyCAT.Core;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Tests;

public sealed class LibraryPackageTests : IDisposable
{
    private readonly DocumentTestWorkspace _workspace = new();
    private static readonly JsonSerializerOptions Json = CommandJson.CreateOptions();

    [Theory]
    [InlineData("tm")]
    [InlineData("tb")]
    public async Task LibrariesIsolateKeysAndRoundTripAllEntriesAndMetadata(string kind)
    {
        var defaults = await Execute(kind + ".library.list", new { });
        var defaultLibrary = Assert.Single(defaults.EnumerateArray());
        Assert.Equal("default-" + kind, defaultLibrary.GetProperty("id").GetString());
        Assert.Equal(kind == "tm" ? "默认记忆库" : "默认术语库", defaultLibrary.GetProperty("name").GetString());
        var created = await Execute(kind + ".library.create", new { name = " First ", sourceLang = " EN ", targetLang = " ZH ", description = " description " });
        var id = created.GetProperty("id").GetString()!;
        Assert.Equal("First", created.GetProperty("name").GetString());
        Assert.Equal("en", created.GetProperty("sourceLang").GetString());
        var original = await Upsert(kind, id, "cat", "猫");
        var updated = await Upsert(kind, id, "cat", "猫咪");
        Assert.Equal(original.GetProperty("id").GetString(), updated.GetProperty("id").GetString());
        Assert.Equal("First", updated.GetProperty("libraryName").GetString());
        var other = await Upsert(kind, "default-" + kind, "cat", "默认");
        Assert.NotEqual(updated.GetProperty("id").GetString(), other.GetProperty("id").GetString());
        // Whitespace translations accepted by tm.upsert must also round-trip.
        await Upsert(kind, id, "dog", kind == "tm" ? " " : "狗");
        var listed = await Execute(kind + ".list", new { libraryId = id });
        Assert.Equal(2, listed.GetArrayLength());
        Assert.All(listed.EnumerateArray(), e => Assert.Equal(id, e.GetProperty("libraryId").GetString()));
        var renamed = await Execute(kind + ".library.update", new { id, name = "Renamed", sourceLang = "en", targetLang = "zh", description = "kept" });
        Assert.Equal(2, renamed.GetProperty("entryCount").GetInt64());
        Assert.Equal(created.GetProperty("createdAt").GetString(), renamed.GetProperty("createdAt").GetString());
        Assert.Single((await Execute(kind + ".library.list", new { query = "KEPT" })).EnumerateArray());
        var path = _workspace.PathFor($"export.pawly{kind}.json");
        var exported = await Execute(kind + ".library.export", new { libraryId = id, outputPath = path });
        Assert.Equal(2, exported.GetProperty("entryCount").GetInt32());
        var package = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        Assert.Equal(1, package["version"]!.GetValue<int>());
        Assert.Equal(kind, package["kind"]!.GetValue<string>());
        Assert.Equal(2, package["entries"]!.AsArray().Count);
        if (kind == "tb") Assert.True(package["entries"]![0]!["caseSensitive"]!.GetValue<bool>());
        var imported = await Execute(kind + ".library.import", new { filePath = path, nameOverride = "Copy" });
        var copy = imported.GetProperty("library");
        var copyId = copy.GetProperty("id").GetString()!;
        Assert.NotEqual(id, copyId);
        Assert.Equal("Copy", copy.GetProperty("name").GetString());
        Assert.Equal("kept", copy.GetProperty("description").GetString());
        Assert.Equal(renamed.GetProperty("createdAt").GetString(), copy.GetProperty("createdAt").GetString());
        Assert.Equal(2, imported.GetProperty("importedCount").GetInt32());
        var importedEntries = await Execute(kind + ".list", new { libraryId = copyId });
        foreach (var entry in listed.EnumerateArray())
        {
            var sourceField = kind == "tm" ? "sourceText" : "sourceTerm";
            var corresponding = Assert.Single(importedEntries.EnumerateArray(), e => e.GetProperty(sourceField).GetString() == entry.GetProperty(sourceField).GetString());
            foreach (var field in entry.EnumerateObject().Where(p => p.Name is not ("id" or "libraryId" or "libraryName")))
                Assert.Equal(field.Value.GetRawText(), corresponding.GetProperty(field.Name).GetRawText());
        }
        // The package is self-contained and keeps its ID when the target database has no conflict.
        var second = new PawlyCATRuntime(_workspace.PathFor("second/main.db"));
        var importedElsewhere = await Execute(kind + ".library.import", new { filePath = path }, second);
        Assert.Equal(id, importedElsewhere.GetProperty("library").GetProperty("id").GetString());
        Assert.Equal(2, importedElsewhere.GetProperty("importedCount").GetInt32());
        await Execute(kind + ".library.delete", new { id });
        Assert.Empty((await Execute(kind + ".list", new { libraryId = id })).EnumerateArray());
        Assert.Equal(2, (await Execute(kind + ".list", new { libraryId = copyId })).GetArrayLength());
        await Fails(kind + ".library.delete", new { id }, "not_found");
        // A non-unique default library is deletable, while the last remaining package is protected.
        await Execute(kind + ".library.delete", new { id = "default-" + kind });
        await Fails(kind + ".library.delete", new { id = copyId }, "validation_error");
        var reopened = new PawlyCATRuntime(_workspace.DatabasePath);
        Assert.Single((await Execute(kind + ".library.list", new { }, reopened)).EnumerateArray());
    }

    [Theory]
    [InlineData("tm")]
    [InlineData("tb")]
    public async Task InvalidPackagesRollbackAllEntriesAndPublishNoEvents(string kind)
    {
        var id = "default-" + kind;
        await Upsert(kind, id, "cat", "猫");
        var path = _workspace.PathFor($"broken.pawly{kind}.json");
        await Execute(kind + ".library.export", new { libraryId = id, outputPath = path });
        var package = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        var count = (await Execute(kind + ".library.list", new { })).GetArrayLength();
        var tmEvents = new List<TmLibraryUpsertedEvent>();
        var tbEvents = new List<TbLibraryUpsertedEvent>();
        using var tmSubscription = _workspace.Runtime.Events.Subscribe<TmLibraryUpsertedEvent>(tmEvents.Add);
        using var tbSubscription = _workspace.Runtime.Events.Subscribe<TbLibraryUpsertedEvent>(tbEvents.Add);
        package["entries"]!.AsArray().Add(new JsonObject());
        await File.WriteAllTextAsync(path, package.ToJsonString());
        await Fails(kind + ".library.import", new { filePath = path }, "invalid_package");
        Assert.Equal(count, (await Execute(kind + ".library.list", new { })).GetArrayLength());
        Assert.Single((await Execute(kind + ".list", new { })).EnumerateArray());
        package["entries"]!.AsArray().RemoveAt(1);
        package["entries"]!.AsArray().Add(package["entries"]![0]!.DeepClone());
        await File.WriteAllTextAsync(path, package.ToJsonString());
        await Fails(kind + ".library.import", new { filePath = path }, "invalid_package");
        package["entries"]!.AsArray().RemoveAt(1);
        if (kind == "tm") package["entries"]![0]!["usageCount"] = "bad";
        else package["entries"]![0]!["caseSensitive"] = "bad";
        await File.WriteAllTextAsync(path, package.ToJsonString());
        await Fails(kind + ".library.import", new { filePath = path }, "invalid_package");
        package["kind"] = "wrong";
        await File.WriteAllTextAsync(path, package.ToJsonString());
        await Fails(kind + ".library.import", new { filePath = path }, "invalid_package");
        await File.WriteAllTextAsync(path, "{bad");
        await Fails(kind + ".library.import", new { filePath = path }, "invalid_package");
        await Fails(kind + ".library.export", new { libraryId = id, outputPath = _workspace.DatabasePath }, "validation_error");
        await Fails(kind + ".library.import", new { filePath = _workspace.PathFor($"missing.pawly{kind}.json") }, "file_not_found");
        await Fails(kind + ".library.update", new { id = "missing", name = "n" }, "not_found");
        await Fails(kind + ".library.create", new { name = " " }, "validation_error");
        Assert.Empty(tmEvents);
        Assert.Empty(tbEvents);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var result = await _workspace.Runtime.Commands.ExecuteJsonAsync(kind + ".library.create", "{\"name\":\"cancelled\"}", cancelled.Token);
        Assert.Equal("cancelled", result.Error?.Code);
        Assert.Equal(count, (await Execute(kind + ".library.list", new { })).GetArrayLength());
    }

    [Fact]
    public async Task LibraryEventsObserveCommittedChangesAndSchemasExposeExactContracts()
    {
        var observed = new List<TmLibraryDto>();
        using var subscription = _workspace.Runtime.Events.Subscribe<TmLibraryUpsertedEvent>(e =>
        {
            var libraries = _workspace.Runtime.Commands.ExecuteAsync<ListTmLibrariesInput, IReadOnlyList<TmLibraryDto>>(TmCommandNames.LibraryList, new()).GetAwaiter().GetResult();
            observed.Add(Assert.Single(libraries.Data!, l => l.Id == e.Library.Id));
        });
        var created = await _workspace.Execute<CreateTmLibraryInput, TmLibraryDto>(TmCommandNames.LibraryCreate, new("event"));
        Assert.Equal(created, Assert.Single(observed));
        var definitions = _workspace.Runtime.Commands.ExportDefinitions();
        foreach (var kind in new[] { "tm", "tb" })
        {
            foreach (var operation in new[] { "list", "create", "update", "delete", "export", "import" })
            {
                var definition = Assert.Single(definitions, d => d.Name == $"{kind}.library.{operation}");
                Assert.Equal(operation == "list" ? CommandPermission.Read : CommandPermission.Write, definition.Permission);
            }
        }
        Assert.Contains("libraryIds", Assert.Single(definitions, d => d.Name == TmCommandNames.Search).InputSchema.ToJsonString());
        Assert.Contains("projectId", Assert.Single(definitions, d => d.Name == TbCommandNames.Match).InputSchema.ToJsonString());
        Assert.Contains("libraryId", Assert.Single(definitions, d => d.Name == TbCommandNames.Upsert).OutputSchema.ToJsonString());
    }

    [Theory]
    [InlineData("tm")]
    [InlineData("tb")]
    public async Task PackageExportIncludesEntriesBeyondDefaultListLimits(string kind)
    {
        var id = "default-" + kind;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = kind == "tm" ? _workspace.Runtime.TmDatabasePath : _workspace.Runtime.TbDatabasePath,
            Pooling = false
        }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            var textColumns = kind == "tm" ? "source_text, target_text, origin" : "source_term, target_term, note";
            command.CommandText = $"""
                WITH RECURSIVE numbers(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM numbers WHERE n < 205)
                INSERT INTO {kind}_entries (id, library_id, source_lang, target_lang, source_normalized, created_at, updated_at, {textColumns})
                SELECT 'entry-' || n, $library, 'en', 'zh', 'SOURCE-' || n,
                    '2026-01-01T00:00:00.0000000+00:00', '2026-01-01T00:00:00.0000000+00:00',
                    'source-' || n, 'target-' || n, 'batch' FROM numbers;
                """;
            command.Parameters.AddWithValue("$library", id);
            command.ExecuteNonQuery();
        }
        Assert.Equal(kind == "tm" ? 100 : 200, (await Execute(kind + ".list", new { libraryId = id })).GetArrayLength());
        var path = _workspace.PathFor($"complete.pawly{kind}.json");
        var exported = await Execute(kind + ".library.export", new { libraryId = id, outputPath = path });
        Assert.Equal(205, exported.GetProperty("entryCount").GetInt32());
        var imported = await Execute(kind + ".library.import", new { filePath = path });
        Assert.Equal(205, imported.GetProperty("importedCount").GetInt32());
        Assert.Equal(205, imported.GetProperty("library").GetProperty("entryCount").GetInt64());
    }

    private Task<JsonElement> Upsert(string kind, string id, string source, string target) => kind == "tm"
        ? Execute("tm.upsert", new UpsertTmInput("en", "zh", source, target, "test", "origin-project", id))
        : Execute("tb.upsert", new UpsertTbInput("en", "zh", source, target, "note", true, "domain", "origin-project", id));

    private async Task<JsonElement> Execute(string name, object input, PawlyCATRuntime? runtime = null)
    {
        var result = await (runtime ?? _workspace.Runtime).Commands.ExecuteJsonAsync(name, JsonSerializer.Serialize(input, input.GetType(), Json));
        Assert.True(result.Success, $"{result.Error?.Code}: {result.Error?.Message}");
        return result.Data!.Value;
    }
    private async Task Fails(string name, object input, string code)
    {
        var result = await _workspace.Runtime.Commands.ExecuteJsonAsync(name, JsonSerializer.Serialize(input, input.GetType(), Json));
        Assert.False(result.Success);
        Assert.Equal(code, result.Error?.Code);
    }
    public void Dispose() => _workspace.Dispose();
}
