using System.Text.Json.Serialization;

namespace PawlyCAT.Core.Segments;

[JsonConverter(typeof(JsonStringEnumConverter<SegmentStatus>))]
public enum SegmentStatus { Draft, Translated, Confirmed }

public sealed record SegmentDto(
    string Id, string DocumentId, string ProjectId, int Seq, string SourceText, string TargetText,
    SegmentStatus Status, DateTimeOffset UpdatedAt, string? Location = null, bool HasTags = false);

public sealed record ListSegmentsInput(string DocumentId);
public sealed record UpdateSegmentInput(string SegmentId, string TargetText, SegmentStatus? Status = null);
public sealed record ConfirmSegmentInput(string SegmentId, string? TargetText = null);
public sealed record SegmentUpdatedEvent(SegmentDto Segment);

public static class SegmentCommandNames
{
    public const string List = "segment.list";
    public const string Update = "segment.update";
    public const string ReplacePreview = "segment.replace.preview";
    public const string ReplaceApply = "segment.replace.apply";
    public const string ReplaceUndo = "segment.replace.undo";

    internal static bool IsDesktopOnly(string name) => name is ReplacePreview or ReplaceApply or ReplaceUndo;

    public const string Confirm = "segment.confirm";
}
