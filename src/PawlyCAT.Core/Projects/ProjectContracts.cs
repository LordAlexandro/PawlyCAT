namespace PawlyCAT.Core.Projects;

public sealed record ProjectDto(
    string Id,
    string Name,
    string SourceLang,
    string TargetLang,
    string? Description,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? LastOpenedAt);

public sealed record ListProjectsInput;
public sealed record CreateProjectInput(string Name, string SourceLang, string TargetLang, string? Description = null,
    IReadOnlyList<ProjectTmMountInput>? TmMounts = null, IReadOnlyList<ProjectTbMountInput>? TbMounts = null);
public sealed record ProjectTmMountInput(string LibraryId, bool IsEnabled = true, bool SyncOnConfirm = true, int Priority = 0);
public sealed record ProjectTbMountInput(string LibraryId, bool IsEnabled = true, bool AutoSync = true, int Priority = 0);
public sealed record ProjectTmMountDto(string LibraryId, string LibraryName, string? SourceLang, string? TargetLang, long EntryCount, bool IsEnabled, bool SyncOnConfirm, int Priority);
public sealed record ProjectTbMountDto(string LibraryId, string LibraryName, string? SourceLang, string? TargetLang, long EntryCount, bool IsEnabled, bool AutoSync, int Priority);
public sealed record ProjectSettingsDto(ProjectDto Project, IReadOnlyList<ProjectTmMountDto> TmMounts, IReadOnlyList<ProjectTbMountDto> TbMounts);
public sealed record GetProjectSettingsInput(string ProjectId);
public sealed record UpdateProjectSettingsInput(string ProjectId, string Name, string? Description, IReadOnlyList<ProjectTmMountInput> TmMounts, IReadOnlyList<ProjectTbMountInput> TbMounts);
public sealed record ProjectSettingsUpdatedEvent(ProjectSettingsDto Settings);
public sealed record OpenProjectInput(string Id);
public sealed record DeleteProjectInput(string Id);
public sealed record DeleteProjectResult(string Id);

public sealed record ProjectCreatedEvent(ProjectDto Project);
public sealed record ProjectOpenedEvent(ProjectDto Project);
public sealed record ProjectDeletedEvent(string ProjectId);
