using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Events;
using PawlyCAT.Core.Storage;

namespace PawlyCAT.Core.Projects;

public static class ProjectCommandNames
{
    public const string List = "project.list";
    public const string Create = "project.create";
    public const string Open = "project.open";
    public const string Delete = "project.delete";
    public const string GetSettings = "project.settings.get";
    public const string UpdateSettings = "project.settings.update";
}

internal static class ProjectCommands
{
    public static void Register(CommandRegistry registry, ProjectStore store, IEventBus events)
    {
        registry.Register(new ProjectCommand<GetProjectSettingsInput, ProjectSettingsDto>(
            ProjectCommandNames.GetSettings, "Get project library mounts and synchronization settings.", CommandPermission.Read,
            (input, token) => store.GetSettingsAsync(input.ProjectId, token)));
        registry.Register(new ProjectCommand<UpdateProjectSettingsInput, ProjectSettingsDto>(
            ProjectCommandNames.UpdateSettings, "Replace project metadata and library mounts.", CommandPermission.Write,
            async (input, token) =>
            {
                var settings = await store.UpdateSettingsAsync(input, token).ConfigureAwait(false);
                events.Publish(new ProjectSettingsUpdatedEvent(settings));
                return settings;
            }));
        registry.Register(new ProjectCommand<ListProjectsInput, IReadOnlyList<ProjectDto>>(
            ProjectCommandNames.List, "List projects by most recent update or open time.", CommandPermission.Read,
            (_, token) => store.ListAsync(token)));
        registry.Register(new ProjectCommand<CreateProjectInput, ProjectDto>(
            ProjectCommandNames.Create, "Create a translation project.", CommandPermission.Write,
            async (input, token) =>
            {
                Require(input.Name, "Name");
                Require(input.SourceLang, "SourceLang");
                Require(input.TargetLang, "TargetLang");
                var project = await store.CreateAsync(input, token).ConfigureAwait(false);
                events.Publish(new ProjectCreatedEvent(project));
                return project;
            }));
        registry.Register(new ProjectCommand<OpenProjectInput, ProjectDto>(
            ProjectCommandNames.Open, "Open a project and record its last open time.", CommandPermission.Write,
            async (input, token) =>
            {
                Require(input.Id, "Id");
                var project = await store.OpenProjectAsync(input.Id.Trim(), token).ConfigureAwait(false);
                events.Publish(new ProjectOpenedEvent(project));
                return project;
            }));
        registry.Register(new ProjectCommand<DeleteProjectInput, DeleteProjectResult>(
            ProjectCommandNames.Delete, "Delete a project.", CommandPermission.Write,
            async (input, token) =>
            {
                Require(input.Id, "Id");
                var id = input.Id.Trim();
                await store.DeleteAsync(id, token).ConfigureAwait(false);
                events.Publish(new ProjectDeletedEvent(id));
                return new DeleteProjectResult(id);
            }));
    }

    private static void Require(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new CommandException("validation_error", $"{field} must not be empty.");
    }

    private sealed class ProjectCommand<TInput, TOutput>(
        string name, string description, CommandPermission permission,
        Func<TInput, CancellationToken, Task<TOutput>> execute) : ICommand<TInput, TOutput> where TInput : class
    {
        public string Name { get; } = name;
        public string Description { get; } = description;
        public CommandPermission Permission { get; } = permission;
        public Task<TOutput> ExecuteAsync(TInput input, CancellationToken cancellationToken = default) => execute(input, cancellationToken);
    }
}
