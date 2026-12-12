using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Events;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.Storage;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Core.Documents;

internal static class DocumentCommands
{
    public static void Register(CommandRegistry registry, DocumentStore store, IEventBus events)
    {
        var replacement = new SegmentReplacement(store, events);
        registry.Register(new Handler<SegmentReplacePreviewInput, SegmentReplacePreviewResult>(
            SegmentCommandNames.ReplacePreview, "Preview replacements in document translations.", CommandPermission.Read, replacement.PreviewAsync));
        registry.Register(new Handler<SegmentReplaceApplyInput, SegmentReplaceApplyResult>(
            SegmentCommandNames.ReplaceApply, "Apply selected replacement rows atomically.", CommandPermission.Write, replacement.ApplyAsync));
        registry.Register(new Handler<SegmentReplaceUndoInput, SegmentReplaceUndoResult>(
            SegmentCommandNames.ReplaceUndo, "Undo a replacement batch atomically.", CommandPermission.Write, replacement.UndoAsync));

        registry.Register(new Handler<ImportDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.Import,
            $"Import a document ({string.Join(", ", DocumentCodecRegistry.SupportedExtensions.Select(extension => "." + extension))}).",
            CommandPermission.Write, async (input, token) =>
            {
                Require(input.ProjectId, nameof(input.ProjectId));
                Require(input.FilePath, nameof(input.FilePath));
                var result = await store.ImportAsync(input, token).ConfigureAwait(false);
                events.Publish(new DocumentImportedEvent(result.Document, result.SegmentCount));
                return result;
            }));
        registry.Register(new Handler<ExportDocumentInput, ExportDocumentResult>(
            DocumentCommandNames.Export, "Export translations using the original document format.", CommandPermission.Write, (input, token) =>
            {
                Require(input.DocumentId, nameof(input.DocumentId));
                Require(input.OutputPath, nameof(input.OutputPath));
                return store.ExportAsync(input.DocumentId, input.OutputPath, token, allowFormatLoss: input.AllowFormatLoss);
            }));
        registry.Register(new Handler<ExportDocumentPreflightInput, ExportDocumentPreflightResult>(
            "document.export_preflight", "Inspect translations for Office export risks.", CommandPermission.Read, (input, token) =>
            {
                Require(input.DocumentId, nameof(input.DocumentId));
                return store.ExportPreflightAsync(input.DocumentId, token);
            }));
        registry.Register(new Handler<ImportTxtDocumentInput, ImportDocumentResult>(
            DocumentCommandNames.ImportTxt, "Import a UTF-8 TXT document.", CommandPermission.Write, async (input, token) =>
            {
                Require(input.ProjectId, nameof(input.ProjectId));
                Require(input.FilePath, nameof(input.FilePath));
                var result = await store.ImportAsync(input, token).ConfigureAwait(false);
                events.Publish(new DocumentImportedEvent(result.Document, result.SegmentCount));
                return result;
            }));
        registry.Register(new Handler<ListDocumentsInput, IReadOnlyList<DocumentDto>>(
            DocumentCommandNames.List, "List a project's documents and translation progress.", CommandPermission.Read, (input, token) =>
            {
                Require(input.ProjectId, nameof(input.ProjectId));
                return store.ListDocumentsAsync(input.ProjectId, token);
            }));
        registry.Register(new Handler<DeleteDocumentInput, DeleteDocumentResult>(
            DocumentCommandNames.Delete, "Delete a document and its segments.", CommandPermission.Write, async (input, token) =>
            {
                Require(input.DocumentId, nameof(input.DocumentId));
                var deleted = await store.DeleteAsync(input.DocumentId, token, input.ExpectedUpdatedAt).ConfigureAwait(false);
                events.Publish(deleted);
                return new(input.DocumentId);
            }));
        registry.Register(new Handler<ExportTxtDocumentInput, ExportDocumentResult>(
            DocumentCommandNames.ExportTxt, "Export TXT translations preserving the original line structure.", CommandPermission.Write, (input, token) =>
            {
                Require(input.DocumentId, nameof(input.DocumentId));
                Require(input.OutputPath, nameof(input.OutputPath));
                return store.ExportAsync(input.DocumentId, input.OutputPath, token, txtOnly: true);
            }));
        registry.Register(new Handler<ListSegmentsInput, IReadOnlyList<SegmentDto>>(
            SegmentCommandNames.List, "List document segments in sequence order.", CommandPermission.Read, (input, token) =>
            {
                Require(input.DocumentId, nameof(input.DocumentId));
                return store.ListSegmentsAsync(input.DocumentId, token);
            }));
        registry.Register(new Handler<UpdateSegmentInput, SegmentDto>(
            SegmentCommandNames.Update, "Update a segment's translation and status.", CommandPermission.Write, async (input, token) =>
            {
                Require(input.SegmentId, nameof(input.SegmentId));
                ValidateTarget(input.TargetText, allowNull: false);
                if (input.Status is { } status && !Enum.IsDefined(status))
                    throw new CommandException("validation_error", "Unknown segment status.");
                var result = await store.UpdateAsync(input.SegmentId, input.TargetText, input.Status, false, token).ConfigureAwait(false);
                events.Publish(new SegmentUpdatedEvent(result.Segment));
                return result.Segment;
            }));
        registry.Register(new Handler<ConfirmSegmentInput, SegmentDto>(
            SegmentCommandNames.Confirm, "Confirm a segment, optionally replacing its translation.", CommandPermission.Write, async (input, token) =>
            {
                Require(input.SegmentId, nameof(input.SegmentId));
                ValidateTarget(input.TargetText, allowNull: true);
                var result = await store.UpdateAsync(input.SegmentId, input.TargetText, null, true, token).ConfigureAwait(false);
                events.Publish(new SegmentUpdatedEvent(result.Segment));
                foreach (var entry in result.TmEntries) events.Publish(new TmEntryUpsertedEvent(entry));
                return result.Segment;
            }));
    }

    private static void Require(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new CommandException("validation_error", $"{field} must not be empty.");
    }

    private static void ValidateTarget(string? value, bool allowNull)
    {
        if (value is null && !allowNull) throw new CommandException("validation_error", "TargetText must not be null.");
        if (value is not null)
        {
            try { System.Xml.XmlConvert.VerifyXmlChars(value); }
            catch (System.Xml.XmlException) { throw new CommandException("validation_error", "TargetText contains characters that cannot be stored in Office XML."); }
        }
    }

    private sealed class Handler<TInput, TOutput>(string name, string description, CommandPermission permission,
        Func<TInput, CancellationToken, Task<TOutput>> execute) : ICommand<TInput, TOutput> where TInput : class
    {
        public string Name { get; } = name;
        public string Description { get; } = description;
        public CommandPermission Permission { get; } = permission;
        public Task<TOutput> ExecuteAsync(TInput input, CancellationToken cancellationToken = default) => execute(input, cancellationToken);
    }
}
