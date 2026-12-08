using System.Text.Json;
using Microsoft.Data.Sqlite;
using PawlyCAT.Core;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Events;
using PawlyCAT.Core.Projects;

namespace PawlyCAT.Tests;

public sealed class ProjectCommandTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PawlyCAT.Tests", Guid.NewGuid().ToString("N"));
    private readonly PawlyCATRuntime _runtime;

    public ProjectCommandTests()
    {
        Directory.CreateDirectory(_directory);
        _runtime = new PawlyCATRuntime(Path.Combine(_directory, "projects.db"));
    }

    [Fact]
    public async Task CreateListOpenAndDeletePublishEventsAndPersist()
    {
        ProjectCreatedEvent? createdEvent = null;
        ProjectOpenedEvent? openedEvent = null;
        ProjectDeletedEvent? deletedEvent = null;
        _runtime.Events.Subscribe<ProjectCreatedEvent>(value => createdEvent = value);
        _runtime.Events.Subscribe<ProjectOpenedEvent>(value => openedEvent = value);
        _runtime.Events.Subscribe<ProjectDeletedEvent>(value => deletedEvent = value);

        var created = await Execute<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create,
            new("PawlyCAT", "en", "zh-CN", "Translation project"));
        Assert.Equal("PawlyCAT", created.Name);
        Assert.Equal(created, createdEvent!.Project);
        Assert.Null(created.LastOpenedAt);

        var reopenedRuntime = new PawlyCATRuntime(_runtime.DatabasePath);
        var list = await reopenedRuntime.Commands.ExecuteAsync<ListProjectsInput, IReadOnlyList<ProjectDto>>(
            ProjectCommandNames.List, new());
        Assert.True(list.Success);
        Assert.Equal(created.Id, Assert.Single(list.Data!).Id);

        var opened = await Execute<OpenProjectInput, ProjectDto>(ProjectCommandNames.Open, new(created.Id));
        Assert.NotNull(opened.LastOpenedAt);
        Assert.Equal(opened, openedEvent!.Project);
        var listed = await Execute<ListProjectsInput, IReadOnlyList<ProjectDto>>(ProjectCommandNames.List, new());
        Assert.Equal(created.Id, Assert.Single(listed).Id);

        var deleted = await Execute<DeleteProjectInput, DeleteProjectResult>(ProjectCommandNames.Delete, new(created.Id));
        Assert.Equal(created.Id, deleted.Id);
        Assert.Equal(created.Id, deletedEvent!.ProjectId);
        Assert.Empty(await Execute<ListProjectsInput, IReadOnlyList<ProjectDto>>(ProjectCommandNames.List, new()));
    }

    [Fact]
    public async Task CreateRejectsMissingRequiredFieldsAndDoesNotPublishEvent()
    {
        var published = false;
        _runtime.Events.Subscribe<ProjectCreatedEvent>(_ => published = true);
        var result = await ExecuteResult<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create,
            new(" ", "en", "zh"));
        Assert.False(result.Success);
        Assert.Equal("validation_error", result.Error!.Code);
        Assert.False(published);
    }

    [Fact]
    public async Task OpenAndDeleteMissingProjectReturnNotFound()
    {
        var opened = await ExecuteResult<OpenProjectInput, ProjectDto>(ProjectCommandNames.Open, new("missing"));
        var deleted = await ExecuteResult<DeleteProjectInput, DeleteProjectResult>(ProjectCommandNames.Delete, new("missing"));
        Assert.Equal("project_not_found", opened.Error!.Code);
        Assert.Equal("project_not_found", deleted.Error!.Code);
    }

    [Fact]
    public async Task JsonDispatchValidatesInputAndSerializesOutput()
    {
        var success = await _runtime.Commands.ExecuteJsonAsync(ProjectCommandNames.Create,
            "{\"name\":\"Json Project\",\"sourceLang\":\"en\",\"targetLang\":\"fr\"}");
        Assert.True(success.Success);
        Assert.Equal("Json Project", success.Data!.Value.GetProperty("name").GetString());

        var invalid = await _runtime.Commands.ExecuteJsonAsync(ProjectCommandNames.Create, "{\"name\":\"missing languages\"}");
        Assert.False(invalid.Success);
        Assert.Equal("validation_error", invalid.Error!.Code);
        var unknown = await _runtime.Commands.ExecuteJsonAsync("project.unknown", "{}");
        Assert.Equal("command_not_found", unknown.Error!.Code);
    }

    [Theory]
    [InlineData("", "en", "zh")]
    [InlineData("Project", " ", "zh")]
    [InlineData("Project", "en", "")]
    [InlineData(null, "en", "zh")]
    [InlineData("Project", null, "zh")]
    [InlineData("Project", "en", null)]
    public async Task RequiredFieldsAreValidated(string? name, string? source, string? target)
    {
        var result = await ExecuteResult<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create,
            new(name!, source!, target!));
        Assert.Equal("validation_error", result.Error!.Code);
        Assert.Empty(await Execute<ListProjectsInput, IReadOnlyList<ProjectDto>>(ProjectCommandNames.List, new()));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"name\":null,\"sourceLang\":\"en\",\"targetLang\":\"zh\"}")]
    [InlineData("{\"name\":\"test\",\"sourceLang\":\"en\",\"targetLang\":\"zh\",\"typo\":1}")]
    public async Task InvalidJsonReturnsSerializableFailure(string json)
    {
        var result = await _runtime.Commands.ExecuteJsonAsync(ProjectCommandNames.Create, json);
        Assert.False(result.Success);
        Assert.Equal("validation_error", result.Error!.Code);
        var serialized = JsonSerializer.Serialize(result, CommandJson.CreateOptions());
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(serialized).RootElement.GetProperty("data").ValueKind);
    }

    [Fact]
    public async Task ListUsesLatestUpdateOrOpen()
    {
        var first = await Execute<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create, new("First", "en", "zh"));
        var second = await Execute<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create, new("Second", "en", "fr"));
        using (var connection = new SqliteConnection($"Data Source={_runtime.DatabasePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE projects SET updated_at = '2020-01-01T00:00:00.0000000+00:00', last_opened_at = NULL;
                UPDATE projects SET updated_at = '2021-01-01T00:00:00.0000000+00:00' WHERE id = $id;
                """;
            command.Parameters.AddWithValue("$id", second.Id);
            command.ExecuteNonQuery();
        }
        var list = await Execute<ListProjectsInput, IReadOnlyList<ProjectDto>>(ProjectCommandNames.List, new());
        Assert.Equal(second.Id, list[0].Id);
        var opened = await Execute<OpenProjectInput, ProjectDto>(ProjectCommandNames.Open, new(first.Id));
        Assert.Equal(2020, opened.UpdatedAt.Year);
        list = await Execute<ListProjectsInput, IReadOnlyList<ProjectDto>>(ProjectCommandNames.List, new());
        Assert.Equal(first.Id, list[0].Id);
    }

    [Fact]
    public async Task RegistryValidatesTypesNullAndCancellation()
    {
        var mismatch = await _runtime.Commands.ExecuteAsync<ListProjectsInput, ProjectDto>(ProjectCommandNames.List, new());
        Assert.Equal("type_mismatch", mismatch.Error!.Code);
        var nullInput = await _runtime.Commands.ExecuteAsync<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create, null!);
        Assert.Equal("validation_error", nullInput.Error!.Code);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = await _runtime.Commands.ExecuteAsync<ListProjectsInput, IReadOnlyList<ProjectDto>>(
            ProjectCommandNames.List, new(), cancellation.Token);
        Assert.Equal("cancelled", cancelled.Error!.Code);
    }

    [Fact]
    public async Task SubscriberFailureDoesNotFailCommittedWriteOrOtherSubscribers()
    {
        var notified = false;
        _runtime.Events.Subscribe<ProjectCreatedEvent>(_ => throw new InvalidOperationException("view failed"));
        _runtime.Events.Subscribe<ProjectCreatedEvent>(_ => notified = true);
        await Execute<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create, new("Persisted", "en", "zh"));
        Assert.True(notified);
        Assert.Single(await Execute<ListProjectsInput, IReadOnlyList<ProjectDto>>(ProjectCommandNames.List, new()));
    }

    [Fact]
    public void RegistryRejectsDuplicateCommandAndExportsSchemasAndPermissions()
    {
        var command = Assert.Single(_runtime.Commands.Commands, item => item.Name == ProjectCommandNames.Create);
        Assert.Equal(CommandPermission.Write, command.Permission);
        var definition = Assert.Single(_runtime.Commands.ExportDefinitions(), item => item.Name == ProjectCommandNames.Create);
        Assert.Equal(JsonValueKind.Object, JsonDocument.Parse(definition.InputSchema.ToJsonString()).RootElement.ValueKind);
        using var schema = JsonDocument.Parse(definition.InputSchema.ToJsonString());
        var required = schema.RootElement.GetProperty("required").EnumerateArray().Select(item => item.GetString()).ToArray();
        Assert.Contains("name", required);
        Assert.Contains("sourceLang", required);
        Assert.Contains("targetLang", required);
        Assert.DoesNotContain("description", required);
        Assert.Equal(CommandPermission.Read, Assert.Single(_runtime.Commands.Commands,
            item => item.Name == ProjectCommandNames.List).Permission);
        Assert.Throws<InvalidOperationException>(() => _runtime.Commands.Register(new DuplicateCommand()));
    }

    [Fact]
    public async Task BlankIdsAreRejectedWithoutPublishingEvents()
    {
        var events = 0;
        _runtime.Events.Subscribe<ProjectOpenedEvent>(_ => events++);
        _runtime.Events.Subscribe<ProjectDeletedEvent>(_ => events++);
        var opened = await ExecuteResult<OpenProjectInput, ProjectDto>(ProjectCommandNames.Open, new(" "));
        var deleted = await ExecuteResult<DeleteProjectInput, DeleteProjectResult>(ProjectCommandNames.Delete, new(""));
        Assert.Equal("validation_error", opened.Error!.Code);
        Assert.Equal("validation_error", deleted.Error!.Code);
        Assert.Equal(0, events);
    }

    [Fact]
    public async Task CreateNormalizesFieldsAndUsesSqlParameters()
    {
        var project = await Execute<CreateProjectInput, ProjectDto>(ProjectCommandNames.Create,
            new("  O'Brien; DROP TABLE projects;  ", " en ", " zh ", " Description "));
        Assert.Equal("O'Brien; DROP TABLE projects;", project.Name);
        Assert.Equal("en", project.SourceLang);
        Assert.Equal("zh", project.TargetLang);
        Assert.Equal("Description", project.Description);
        Assert.True(Guid.TryParse(project.Id, out _));
        Assert.Equal(TimeSpan.Zero, project.CreatedAt.Offset);
        Assert.Equal(project.CreatedAt, project.UpdatedAt);
        Assert.Single(await Execute<ListProjectsInput, IReadOnlyList<ProjectDto>>(ProjectCommandNames.List, new()));
    }

    [Fact]
    public void DatabaseHasExpectedProjectColumnsAndDefaultPath()
    {
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PawlyCAT", "pawlycat.db"), PawlyCATRuntime.DefaultDatabasePath);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = _runtime.DatabasePath, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA table_info(projects);";
        using var reader = command.ExecuteReader();
        var columns = new List<(string Name, string Type, bool Required, bool Key)>();
        while (reader.Read()) columns.Add((reader.GetString(1), reader.GetString(2), reader.GetInt32(3) == 1, reader.GetInt32(5) == 1));
        Assert.Equal(new[] { "id", "name", "source_lang", "target_lang", "description", "created_at", "updated_at", "last_opened_at" },
            columns.Select(column => column.Name));
        Assert.All(columns, column => Assert.Equal("TEXT", column.Type));
        Assert.True(columns[0].Key);
        Assert.All(columns.Where(column => column.Name is "name" or "source_lang" or "target_lang" or "created_at" or "updated_at"),
            column => Assert.True(column.Required));
    }

    [Fact]
    public void EventBusPublishesAndSupportsUnsubscription()
    {
        var bus = new InMemoryEventBus();
        var calls = 0;
        var subscription = bus.Subscribe<string>(_ => calls++);
        bus.Publish("first");
        subscription.Dispose();
        bus.Publish("second");
        Assert.Equal(1, calls);
    }

    private async Task<TOutput> Execute<TInput, TOutput>(string name, TInput input) where TInput : class
    {
        var result = await ExecuteResult<TInput, TOutput>(name, input);
        Assert.True(result.Success, result.Error?.Message);
        return result.Data!;
    }

    private Task<CommandResult<TOutput>> ExecuteResult<TInput, TOutput>(string name, TInput input) where TInput : class =>
        _runtime.Commands.ExecuteAsync<TInput, TOutput>(name, input);

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    private sealed class DuplicateCommand : ICommand<ListProjectsInput, IReadOnlyList<ProjectDto>>
    {
        public string Name => ProjectCommandNames.List;
        public string Description => "duplicate";
        public CommandPermission Permission => CommandPermission.Read;
        public Task<IReadOnlyList<ProjectDto>> ExecuteAsync(ListProjectsInput input, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProjectDto>>([]);
    }
}
