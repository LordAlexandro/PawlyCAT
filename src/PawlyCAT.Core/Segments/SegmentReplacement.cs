using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Events;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Storage;

namespace PawlyCAT.Core.Segments;

internal sealed class SegmentReplacement
{
    private readonly DocumentStore _store;
    private readonly IEventBus _events;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly Dictionary<string, Preview> _previews = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Receipt> _receipts = new(StringComparer.Ordinal);

    public SegmentReplacement(DocumentStore store, IEventBus events)
    {
        _store = store;
        _events = events;
        events.Subscribe<DocumentDeletedEvent>(deleted => Clear(deleted.DocumentId, null));
        events.Subscribe<ProjectDeletedEvent>(deleted => Clear(null, deleted.ProjectId));
        events.Subscribe<SegmentReplaceDiscardedEvent>(discarded =>
        {
            _gate.Wait();
            try
            {
                if (discarded.PreviewId is { } previewId && _previews.TryGetValue(previewId, out var preview)
                    && preview.DocumentId == discarded.DocumentId)
                    _previews.Remove(previewId);
                if (discarded.UndoId is { } undoId && _receipts.TryGetValue(undoId, out var receipt)
                    && receipt.DocumentId == discarded.DocumentId)
                    _receipts.Remove(undoId);
            }
            finally { _gate.Release(); }
        });
    }

    public async Task<SegmentReplacePreviewResult> PreviewAsync(SegmentReplacePreviewInput input, CancellationToken token)
    {
        Require(input.DocumentId, nameof(input.DocumentId));
        SegmentSearch.Validate(input.SearchText, input.StatusFilter);
        if (input.ReplacementText is null)
            throw new CommandException("validation_error", "ReplacementText must not be null.");

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            PrunePreviews();
            var snapshot = await _store.ReadReplacementSnapshot(input.DocumentId, token).ConfigureAwait(false);
            var rows = new List<PreviewItem>();
            foreach (var segment in snapshot.Segments)
            {
                token.ThrowIfCancellationRequested();
                if (SegmentSearch.MatchesStatus(segment.Status, input.StatusFilter)
                    && SegmentReplacementText.Preview(snapshot.Format, segment, input) is { } row)
                    rows.Add(new(segment, row));
            }

            token.ThrowIfCancellationRequested();
            var id = Guid.NewGuid().ToString("N");
            _previews.Add(id, new(input.DocumentId, snapshot.ProjectId, DateTimeOffset.UtcNow.AddHours(1), rows));
            return new(id, rows.Select(item => item.Row).ToArray());
        }
        finally { _gate.Release(); }
    }

    public async Task<SegmentReplaceApplyResult> ApplyAsync(SegmentReplaceApplyInput input, CancellationToken token)
    {
        Require(input.DocumentId, nameof(input.DocumentId));
        Require(input.PreviewId, nameof(input.PreviewId));
        if (input.SegmentIds is null || input.SegmentIds.Count == 0)
            throw new CommandException("validation_error", "Select at least one segment.");
        var ids = input.SegmentIds.ToHashSet(StringComparer.Ordinal);
        if (ids.Count != input.SegmentIds.Count || ids.Any(string.IsNullOrWhiteSpace))
            throw new CommandException("validation_error", "SegmentIds must contain distinct nonempty IDs.");

        string undoId;
        IReadOnlyList<SegmentDto> updated;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            PrunePreviews();
            if (!_previews.TryGetValue(input.PreviewId, out var preview) || preview.DocumentId != input.DocumentId)
                throw new CommandException("replace_preview_unavailable", "The preview expired, was consumed, or belongs to another document.");
            var selected = preview.Items.Where(item => ids.Contains(item.Before.Id)).ToArray();
            if (selected.Length != ids.Count)
                throw new CommandException("replace_conflict", "A selected segment is outside the preview.");

            var writes = new List<SegmentReplacementWrite>(selected.Length);
            foreach (var item in selected)
            {
                var row = item.Row;
                var status = row.AfterTarget == row.BeforeTarget ? row.BeforeStatus
                    : row.AfterTarget.Length == 0 ? SegmentStatus.Draft : SegmentStatus.Translated;
                writes.Add(new(item.Before, row.AfterTarget, status, row.ValidationCode));
            }

            undoId = Guid.NewGuid().ToString("N");
            updated = await _store.WriteReplacementBatch(input.DocumentId, writes, token).ConfigureAwait(false);
            var before = selected.ToDictionary(item => item.Before.Id, item => item.Before, StringComparer.Ordinal);
            _receipts.Add(undoId, new(input.DocumentId, preview.ProjectId, updated.Select(segment =>
            {
                var original = before[segment.Id];
                return new SegmentReplacementWrite(segment, original.TargetText, original.Status);
            }).ToArray()));
            _previews.Remove(input.PreviewId);
        }
        finally { _gate.Release(); }

        Publish(updated);
        return new(undoId, updated);
    }

    public async Task<SegmentReplaceUndoResult> UndoAsync(SegmentReplaceUndoInput input, CancellationToken token)
    {
        Require(input.DocumentId, nameof(input.DocumentId));
        Require(input.UndoId, nameof(input.UndoId));

        IReadOnlyList<SegmentDto> updated;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            PrunePreviews();
            if (!_receipts.TryGetValue(input.UndoId, out var receipt) || receipt.DocumentId != input.DocumentId)
                throw new CommandException("replace_undo_unavailable", "The undo receipt was consumed, discarded, or belongs to another document.");

            updated = await _store.WriteReplacementBatch(input.DocumentId, receipt.Rows, token).ConfigureAwait(false);
            _receipts.Remove(input.UndoId);
        }
        finally { _gate.Release(); }

        Publish(updated);
        return new(updated);
    }

    private void Publish(IReadOnlyList<SegmentDto> segments)
    {
        foreach (var segment in segments) _events.Publish(new SegmentUpdatedEvent(segment));
    }

    private void Clear(string? documentId, string? projectId)
    {
        _gate.Wait();
        try
        {
            foreach (var id in _previews.Where(item => item.Value.DocumentId == documentId || item.Value.ProjectId == projectId)
                .Select(item => item.Key).ToArray())
                _previews.Remove(id);
            foreach (var id in _receipts.Where(item => item.Value.DocumentId == documentId || item.Value.ProjectId == projectId)
                .Select(item => item.Key).ToArray())
                _receipts.Remove(id);
        }
        finally { _gate.Release(); }
    }

    private void PrunePreviews()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var id in _previews.Where(item => item.Value.ExpiresAt <= now).Select(item => item.Key).ToArray())
            _previews.Remove(id);
    }

    private static void Require(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new CommandException("validation_error", $"{name} must not be empty.");
    }

    private sealed record PreviewItem(SegmentDto Before, SegmentReplacePreviewRow Row);
    private sealed record Preview(string DocumentId, string ProjectId, DateTimeOffset ExpiresAt, IReadOnlyList<PreviewItem> Items);
    private sealed record Receipt(string DocumentId, string ProjectId, IReadOnlyList<SegmentReplacementWrite> Rows);
}
