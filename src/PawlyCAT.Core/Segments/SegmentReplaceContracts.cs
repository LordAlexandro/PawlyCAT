using System.Text.Json.Serialization;

namespace PawlyCAT.Core.Segments;

[JsonConverter(typeof(JsonStringEnumConverter<SegmentSearchField>))]
public enum SegmentSearchField { Source, Target, Both }

[JsonConverter(typeof(JsonStringEnumConverter<SegmentSearchStatusFilter>))]
public enum SegmentSearchStatusFilter { All, Unconfirmed, Confirmed }

public sealed record SegmentSearchOptions(string SearchText, SegmentSearchField Field = SegmentSearchField.Both,
    bool MatchCase = false, SegmentSearchStatusFilter StatusFilter = SegmentSearchStatusFilter.All);

public sealed record SegmentSearchHit(string SegmentId, SegmentSearchField Field, int Start, int Length);

public sealed record SegmentReplacePreviewInput(string DocumentId, string SearchText, string ReplacementText,
    bool MatchCase = false, SegmentSearchStatusFilter StatusFilter = SegmentSearchStatusFilter.All);
public sealed record SegmentReplacePreviewRow(string SegmentId, int Seq, string? Location, string BeforeTarget,
    SegmentStatus BeforeStatus, DateTimeOffset UpdatedAt, string AfterTarget, string? ValidationCode);
public sealed record SegmentReplacePreviewResult(string PreviewId, IReadOnlyList<SegmentReplacePreviewRow> Rows);

public sealed record SegmentReplaceApplyInput(string DocumentId, string PreviewId, IReadOnlyList<string> SegmentIds);
public sealed record SegmentReplaceApplyResult(string UndoId, IReadOnlyList<SegmentDto> Segments);
public sealed record SegmentReplaceUndoInput(string DocumentId, string UndoId);
public sealed record SegmentReplaceUndoResult(IReadOnlyList<SegmentDto> Segments);

// A workspace publishes this on document changes or closure with the receipts it owns.
public sealed record SegmentReplaceDiscardedEvent(string DocumentId, string? PreviewId = null, string? UndoId = null);
