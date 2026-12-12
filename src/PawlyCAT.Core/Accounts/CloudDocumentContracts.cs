using PawlyCAT.Core.Segments;

namespace PawlyCAT.Core.Accounts;

public sealed record CloudProjectDto(string Id, string Name, string SourceLang, string TargetLang,
    string? Description, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? LastOpenedAt,
    DateTimeOffset? DeletedAt, string Version);
public sealed record CloudProjectCatalog(string? ProjectsVersion, IReadOnlyList<CloudProjectDto> Projects);
public sealed record CloudProjectMutationResult(CloudProjectDto Project, string? ProjectsVersion, CloudStorageStatus Storage);
public sealed record CloudProjectDeleteResult(string? ProjectsVersion, CloudStorageStatus Storage);

public sealed record CloudDocumentSummary(string Id, string ProjectId, string Name, string Format,
    string LineEnding, string SourceLang, string TargetLang, bool IsEncrypted, int SegmentCount,
    int ConfirmedCount, long StructureBytes, string StructureSha256, long SegmentsBytes, string SegmentsSha256,
    long TotalBytes, string Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed record CloudDocumentUploadMeta(string ProjectId, string Name, string Format, string LineEnding,
    string SourceLang, string TargetLang, bool IsEncrypted, int SegmentCount, int ConfirmedCount);
public sealed record CloudDocumentMutationResult(CloudDocumentSummary Document, CloudStorageStatus Storage);
public sealed record CloudDocumentDeleteResult(CloudStorageStatus Storage);
public sealed record CloudSegmentRecord(string Id, int Seq, string SourceText, string TargetText,
    SegmentStatus Status, string? ContextJson, DateTimeOffset UpdatedAt);
public sealed record CloudSegmentPatchItem(string Id, string TargetText, SegmentStatus Status, DateTimeOffset UpdatedAt);
public sealed record CloudBlobDownload(byte[] Bytes, string Version, bool IsEncrypted, string Sha256);
public sealed record CloudDocumentOpenSession(CloudDocumentSummary Document, string Version,
    IReadOnlyList<CloudSegmentRecord> Records, IReadOnlyList<SegmentDto> Segments);
