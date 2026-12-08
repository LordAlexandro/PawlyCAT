using System.Globalization;
using System.Text.Json;
using PawlyCAT.Core;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Cli;

namespace PawlyCAT.Tests;

public sealed class TermBaseTests : IDisposable
{
    private readonly DocumentTestWorkspace _workspace = new();

    [Fact]
    public async Task RegisteredCommandsValidatePermissionsEmitEventsAndUseDispatcherJson()
    {
        ICommandDispatcher dispatcher = _workspace.Runtime.Commands;
        var definitions = _workspace.Runtime.Commands.ExportDefinitions();
        Assert.Equal(39, definitions.Count);
        Assert.Equal(CommandPermission.Read, Assert.Single(definitions, item => item.Name == TbCommandNames.Match).Permission);
        Assert.Equal(CommandPermission.Read, Assert.Single(definitions, item => item.Name == TbCommandNames.List).Permission);
        Assert.Equal(CommandPermission.Write, Assert.Single(definitions, item => item.Name == TbCommandNames.Upsert).Permission);
        Assert.Equal(CommandPermission.Write, Assert.Single(definitions, item => item.Name == TbCommandNames.Delete).Permission);
        Assert.Contains("sourceText", Assert.Single(definitions, item => item.Name == TbCommandNames.Match).InputSchema.ToJsonString());

        TbEntryUpsertedEvent? updated = null;
        TbEntryDeletedEvent? deleted = null;
        _workspace.Runtime.Events.Subscribe<TbEntryUpsertedEvent>(value => updated = value);
        _workspace.Runtime.Events.Subscribe<TbEntryDeletedEvent>(value => deleted = value);
        var upsert = await dispatcher.ExecuteJsonAsync(TbCommandNames.Upsert,
            "{\"sourceLang\":\"en\",\"targetLang\":\"zh\",\"sourceTerm\":\"cat\",\"targetTerm\":\"猫\"}");
        Assert.True(upsert.Success, upsert.Error?.Message);
        var entry = upsert.Data!.Value.Deserialize<TbEntryDto>(CommandJson.CreateOptions())!;
        Assert.Equal(entry, updated!.Entry);
        var list = await dispatcher.ExecuteAsync<ListTbInput, IReadOnlyList<TbEntryDto>>(TbCommandNames.List, new());
        Assert.True(list.Success, list.Error?.Message);
        Assert.Equal(entry, Assert.Single(list.Data!));
        var match = await dispatcher.ExecuteAsync<MatchTbInput, IReadOnlyList<TbMatchDto>>(TbCommandNames.Match, new("cat cat", "en", "zh"));
        Assert.True(match.Success, match.Error?.Message);
        Assert.Equal(new[] { new TbTermSpanDto(0, 3), new(4, 3) }, Assert.Single(match.Data!).Spans);
        var delete = await dispatcher.ExecuteAsync<DeleteTbInput, DeleteTbResult>(TbCommandNames.Delete, new(entry.Id));
        Assert.True(delete.Success, delete.Error?.Message);
        Assert.Equal(entry.Id, deleted!.Id);
        Assert.Empty((await dispatcher.ExecuteAsync<ListTbInput, IReadOnlyList<TbEntryDto>>(TbCommandNames.List, new())).Data!);
    }

    [Fact]
    public async Task ValidationCoversRequiredFieldsLimitsAndUnknownJsonProperties()
    {
        var runtime = _workspace.Runtime;
        foreach (var input in new[]
        {
            new UpsertTbInput("", "zh", "cat", "猫"),
            new UpsertTbInput("en", "zh", " ", "猫"),
            new UpsertTbInput("en", "zh", "cat", " ")
        })
        {
            var result = await runtime.Commands.ExecuteAsync<UpsertTbInput, TbEntryDto>(TbCommandNames.Upsert, input);
            Assert.Equal("validation_error", result.Error!.Code);
        }
        Assert.Equal("validation_error", (await runtime.Commands.ExecuteAsync<MatchTbInput, IReadOnlyList<TbMatchDto>>(
            TbCommandNames.Match, new(" ", "en", "zh"))).Error!.Code);
        Assert.Equal("validation_error", (await runtime.Commands.ExecuteAsync<MatchTbInput, IReadOnlyList<TbMatchDto>>(
            TbCommandNames.Match, new("text", "en", "zh", 0))).Error!.Code);
        Assert.Equal("validation_error", (await runtime.Commands.ExecuteAsync<ListTbInput, IReadOnlyList<TbEntryDto>>(
            TbCommandNames.List, new(Limit: 10001))).Error!.Code);
        Assert.Equal("validation_error", (await runtime.Commands.ExecuteAsync<DeleteTbInput, DeleteTbResult>(
            TbCommandNames.Delete, new(" "))).Error!.Code);
        var unknown = await runtime.Commands.ExecuteJsonAsync(TbCommandNames.Upsert,
            "{\"sourceLang\":\"en\",\"targetLang\":\"zh\",\"sourceTerm\":\"a\",\"targetTerm\":\"b\",\"unknown\":1}");
        Assert.Equal("validation_error", unknown.Error!.Code);
        var missing = await runtime.Commands.ExecuteAsync<DeleteTbInput, DeleteTbResult>(TbCommandNames.Delete, new("absent"));
        Assert.Equal("tb_entry_not_found", missing.Error!.Code);
    }

    [Theory]
    [InlineData("tb.match", "{}")]
    [InlineData("tb.match", "{\"sourceText\":\"cat\",\"sourceLang\":\" \",\"targetLang\":\"zh\"}")]
    [InlineData("tb.match", "{\"sourceText\":\"cat\",\"sourceLang\":\"en\",\"targetLang\":\" \"}")]
    [InlineData("tb.match", "{\"sourceText\":\"cat\",\"sourceLang\":\"en\",\"targetLang\":\"zh\",\"maxResults\":10001}")]
    [InlineData("tb.list", "{\"sourceLang\":\" \"}")]
    [InlineData("tb.list", "{\"targetLang\":\" \"}")]
    [InlineData("tb.list", "{\"limit\":0}")]
    [InlineData("tb.list", "{\"unknown\":true}")]
    [InlineData("tb.upsert", "{\"sourceLang\":\"en\",\"targetLang\":\" \",\"sourceTerm\":\"cat\",\"targetTerm\":\"猫\"}")]
    [InlineData("tb.upsert", "{\"sourceLang\":\"en\",\"targetLang\":\"zh\",\"sourceTerm\":null,\"targetTerm\":\"猫\"}")]
    [InlineData("tb.upsert", "{\"sourceLang\":\"en\",\"targetLang\":\"zh\",\"sourceTerm\":\"cat\",\"targetTerm\":\"猫\",\"caseSensitive\":\"true\"}")]
    [InlineData("tb.delete", "{}")]
    [InlineData("tb.delete", "null")]
    [InlineData("tb.delete", "{\"id\":null}")]
    public async Task InvalidJsonContractsNeverWriteOrPublish(string command, string json)
    {
        var events = 0;
        using var upserted = _workspace.Runtime.Events.Subscribe<TbEntryUpsertedEvent>(_ => events++);
        using var deleted = _workspace.Runtime.Events.Subscribe<TbEntryDeletedEvent>(_ => events++);
        var result = await _workspace.Runtime.Commands.ExecuteJsonAsync(command, json);
        Assert.False(result.Success);
        Assert.Equal("validation_error", result.Error!.Code);
        Assert.Equal(0, events);
        Assert.Empty(await new TbStore(_workspace.Runtime.TbDatabasePath).ListAsync(new()));
    }

    [Fact]
    public async Task EventsObserveCommittedChangesAndFailuresAndCancellationEmitNothing()
    {
        var store = new TbStore(_workspace.Runtime.TbDatabasePath);
        var upserts = 0;
        var deletes = 0;
        TbEntryDto? visibleAtUpsert = null;
        IReadOnlyList<TbEntryDto>? visibleAtDelete = null;
        using var upserted = _workspace.Runtime.Events.Subscribe<TbEntryUpsertedEvent>(_ =>
        {
            upserts++;
            visibleAtUpsert = store.ListAsync(new()).GetAwaiter().GetResult().Single();
        });
        using var deleted = _workspace.Runtime.Events.Subscribe<TbEntryDeletedEvent>(_ =>
        {
            deletes++;
            visibleAtDelete = store.ListAsync(new()).GetAwaiter().GetResult();
        });
        var entry = await _workspace.Execute<UpsertTbInput, TbEntryDto>(TbCommandNames.Upsert, new("en", "zh", "cat", "猫"));
        Assert.Equal(entry, visibleAtUpsert);
        var updated = await _workspace.Execute<UpsertTbInput, TbEntryDto>(TbCommandNames.Upsert, new("en", "zh", "CAT", "猫咪"));
        Assert.Equal(entry.Id, updated.Id);
        Assert.Equal(updated, visibleAtUpsert);
        await _workspace.Execute<DeleteTbInput, DeleteTbResult>(TbCommandNames.Delete, new(entry.Id));
        Assert.NotNull(visibleAtDelete);
        Assert.Empty(visibleAtDelete);
        var missing = await _workspace.Runtime.Commands.ExecuteAsync<DeleteTbInput, DeleteTbResult>(TbCommandNames.Delete, new(entry.Id));
        Assert.Equal("tb_entry_not_found", missing.Error!.Code);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var cancelledWrite = await _workspace.Runtime.Commands.ExecuteAsync<UpsertTbInput, TbEntryDto>(TbCommandNames.Upsert,
            new("en", "zh", "dog", "狗"), cancelled.Token);
        Assert.Equal("cancelled", cancelledWrite.Error!.Code);
        Assert.Equal(2, upserts);
        Assert.Equal(1, deletes);
        Assert.Empty(await store.ListAsync(new()));
    }

    [Fact]
    public async Task SqliteWriteFailureDoesNotPublishAndReportsStorageError()
    {
        var events = 0;
        using var subscription = _workspace.Runtime.Events.Subscribe<TbEntryUpsertedEvent>(_ => events++);
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            { DataSource = _workspace.Runtime.TbDatabasePath, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER fail_tb BEFORE INSERT ON tb_entries BEGIN SELECT RAISE(ABORT, 'test failure'); END;";
        command.ExecuteNonQuery();
        var result = await _workspace.Runtime.Commands.ExecuteAsync<UpsertTbInput, TbEntryDto>(TbCommandNames.Upsert, new("en", "zh", "cat", "猫"));
        Assert.Equal("storage_error", result.Error!.Code);
        Assert.Equal(0, events);
        Assert.Empty(await new TbStore(_workspace.Runtime.TbDatabasePath).ListAsync(new()));
    }

    public void Dispose() => _workspace.Dispose();
}

public sealed class TermBaseCliTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PawlyCAT.Tests", Guid.NewGuid().ToString("N"));
    private readonly string _databasePath;
    private readonly string _tbDatabasePath;

    public TermBaseCliTests()
    {
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "pawlycat.db");
        _tbDatabasePath = Path.Combine(_directory, "nested", "terms.db");
    }

    [Fact]
    public async Task CliTermBaseLifecycleUsesDispatcherAndCustomPath()
    {
        var upsert = await RunJson("tb", "upsert", "--source", "en", "--target", "zh", "--src-term", "cat", "--tgt-term", "猫",
            "--note", "pet", "--case-sensitive", "--domain", "Animals", "--project", "p1");
        var id = upsert.GetProperty("id").GetString()!;
        Assert.True(upsert.GetProperty("caseSensitive").GetBoolean());
        Assert.Equal("Animals", upsert.GetProperty("domain").GetString());
        Assert.Equal("pet", upsert.GetProperty("note").GetString());
        Assert.Equal("p1", upsert.GetProperty("projectId").GetString());
        var match = await RunJson("tb", "match", "--text", "Cat cat category", "--source", "en", "--target", "zh");
        Assert.Equal(new[] { 4 }, match[0].GetProperty("spans").EnumerateArray().Select(span => span.GetProperty("start").GetInt32()));
        var list = await RunJson("tb", "list", "--source", "en", "--target", "zh", "--query", "CAT");
        Assert.Single(list.EnumerateArray());
        var updated = await RunJson("tb", "upsert", "--source", "en", "--target", "zh", "--src-term", "cat", "--tgt-term", "猫咪");
        Assert.Equal(id, updated.GetProperty("id").GetString());
        Assert.False(updated.GetProperty("caseSensitive").GetBoolean());
        var insensitive = await RunJson("tb", "match", "--text", "Cat cat category", "--source", "en", "--target", "zh");
        Assert.Equal(new[] { 0, 4 }, insensitive[0].GetProperty("spans").EnumerateArray().Select(span => span.GetProperty("start").GetInt32()));
        var deleted = await RunJson("tb", "delete", id);
        Assert.Equal(id, deleted.GetProperty("id").GetString());
        Assert.Empty((await RunJson("tb", "list")).EnumerateArray());
        Assert.True(File.Exists(_tbDatabasePath));
        Assert.False(File.Exists(_databasePath) && new PawlyCATRuntime(_databasePath, tbDatabasePath: _tbDatabasePath).TbDatabasePath == _databasePath);
    }

    [Theory]
    [InlineData("tb", "match", "--text", "text", "--source", "en")]
    [InlineData("tb", "match", "--text", "text", "--source", "en", "--target", "zh", "--limit", "0")]
    [InlineData("tb", "list", "--limit", "0")]
    [InlineData("tb", "upsert", "--source", "en", "--target", "zh", "--src-term", "text")]
    [InlineData("tb", "delete")]
    [InlineData("tb", "upsert", "--source", "en", "--target", "zh", "--src-term", "text", "--tgt-term", "target", "--tb-db", "--bad")]
    [InlineData("tb", "match", "--text", "text", "--source", "en", "--target", "zh", "--case-sensitive")]
    [InlineData("tb", "list", "--limit", "10001")]
    [InlineData("tb", "list", "--limit", "many")]
    [InlineData("tb", "list", "--limit", "1", "--limit", "2")]
    [InlineData("tb", "delete", "id", "extra")]
    [InlineData("tb", "list", "--note", "not supported")]
    [InlineData("tb", "upsert", "--source", "en", "--target", "zh", "--src-term", "cat", "--tgt-term", "猫", "--case-sensitive", "--case-sensitive")]
    [InlineData("tb", "list", "--unknown")]
    public async Task InvalidArgumentsUseJsonErrorOnStderr(params string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await CliApplication.RunAsync([.. arguments, "--db", _databasePath, "--tb-db", _tbDatabasePath, "--json"], output, error);
        Assert.Equal(2, code);
        Assert.Empty(output.ToString());
        using var json = JsonDocument.Parse(error.ToString());
        Assert.Equal("usage_error", json.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.False(File.Exists(_databasePath));
        Assert.False(File.Exists(_tbDatabasePath));
    }

    [Fact]
    public async Task HumanOutputSeparatesStdoutAndMissingDeleteError()
    {
        var empty = await Run("tb", "list");
        Assert.Equal(0, empty.Code);
        Assert.Contains("No TB entries.", empty.Output, StringComparison.Ordinal);
        var noMatch = await Run("tb", "match", "--text", "cat", "--source", "en", "--target", "zh");
        Assert.Equal(0, noMatch.Code);
        Assert.Contains("No matches.", noMatch.Output, StringComparison.Ordinal);
        var added = await Run("tb", "upsert", "--source", "en", "--target", "zh", "--src-term", "cat", "--tgt-term", "猫");
        Assert.Equal(0, added.Code);
        Assert.Empty(added.Error);
        Assert.Contains("cat\t猫", added.Output, StringComparison.Ordinal);
        var id = added.Output.Split('\t')[0];
        var listed = await Run("tb", "list");
        Assert.Contains(id, listed.Output, StringComparison.Ordinal);
        Assert.Empty(listed.Error);
        var matched = await Run("tb", "match", "--text", "cat cat", "--source", "en", "--target", "zh");
        Assert.Equal(0, matched.Code);
        Assert.Contains("spans=0:3,4:3", matched.Output, StringComparison.Ordinal);
        Assert.Empty(matched.Error);
        var deleted = await Run("tb", "delete", id);
        Assert.Equal(0, deleted.Code);
        Assert.Contains($"Deleted TB entry {id}.", deleted.Output, StringComparison.Ordinal);
        Assert.Empty(deleted.Error);
        var missing = await Run("tb", "delete", id);
        Assert.Equal(1, missing.Code);
        Assert.Empty(missing.Output);
        Assert.Contains("tb_entry_not_found", missing.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HelpDocumentsAllTbCommandsWithoutOpeningDatabase()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await CliApplication.RunAsync(["tb", "--help"], output, error));
        foreach (var command in new[] { "tb list", "tb match", "tb upsert", "tb delete", "--tb-db", "--case-sensitive" })
            Assert.Contains(command, output.ToString(), StringComparison.Ordinal);
        Assert.Empty(error.ToString());
        Assert.False(File.Exists(_databasePath));
    }

    [Fact]
    public async Task ExecutionErrorsReturnJsonOnStderrAndCancellationDoesNotWrite()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await CliApplication.RunAsync(["tb", "upsert", "--source", "en", "--target", "zh",
            "--src-term", " ", "--tgt-term", "猫", "--db", _databasePath, "--tb-db", _tbDatabasePath, "--json"], output, error);
        Assert.Equal(1, code);
        Assert.Empty(output.ToString());
        using (var json = JsonDocument.Parse(error.ToString()))
            Assert.Equal("validation_error", json.RootElement.GetProperty("error").GetProperty("code").GetString());
        error.GetStringBuilder().Clear();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        code = await CliApplication.RunAsync(["tb", "upsert", "--source", "en", "--target", "zh",
            "--src-term", "cat", "--tgt-term", "猫", "--db", _databasePath, "--tb-db", _tbDatabasePath, "--json"], output, error, cancelled.Token);
        Assert.Equal(1, code);
        Assert.Empty(output.ToString());
        using (var json = JsonDocument.Parse(error.ToString()))
            Assert.Equal("cancelled", json.RootElement.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty((await RunJson("tb", "list")).EnumerateArray());
    }

    private async Task<JsonElement> RunJson(params string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await CliApplication.RunAsync([.. args, "--db", _databasePath, "--tb-db", _tbDatabasePath, "--json"], output, error);
        Assert.Equal(0, code);
        Assert.Empty(error.ToString());
        using var json = JsonDocument.Parse(output.ToString());
        Assert.True(json.RootElement.GetProperty("success").GetBoolean());
        return json.RootElement.GetProperty("data").Clone();
    }

    private async Task<(int Code, string Output, string Error)> Run(params string[] args)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await CliApplication.RunAsync([.. args, "--db", _databasePath, "--tb-db", _tbDatabasePath], output, error);
        return (code, output.ToString(), error.ToString());
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
