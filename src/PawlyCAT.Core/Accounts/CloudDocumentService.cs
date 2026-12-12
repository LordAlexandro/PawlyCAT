using System.Security.Cryptography;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.Storage;
using PawlyCAT.Core.TranslationMemory;

namespace PawlyCAT.Core.Accounts;

public sealed class CloudDocumentService(PawlyCATRuntime runtime, AccountService accountService)
{
    private const string Structure = "structure";
    private const string Segments = "segments";

    public Task<IReadOnlyList<CloudDocumentSummary>> ListCloudDocumentsAsync(string accountId, string? projectId,
        CancellationToken ct) => accountService.ListCloudDocumentsAsync(accountId, projectId, ct);

    public async Task<CloudDocumentMutationResult> ConvertLocalToCloudAsync(string accountId, string documentId,
        string? secondaryPassword, CancellationToken ct)
    {
        ValidateNewPassword(secondaryPassword);
        var local = await runtime.DocumentStore.ReadFullForCloudAsync(documentId, ct).ConfigureAwait(false);
        var doc = local.Document;
        var isEncrypted = !string.IsNullOrEmpty(secondaryPassword);
        var meta = new CloudDocumentUploadMeta(doc.ProjectId, doc.Name, doc.Format, doc.LineEnding, local.Project.SourceLang,
            local.Project.TargetLang, isEncrypted, doc.SegmentCount, doc.ConfirmedCount);
        var structure = CloudDocumentCrypto.PackStructure(local.SkeletonJson, local.SourceBlob);
        var segments = PackSegments(local.Segments);
        if (isEncrypted)
        {
            CheckSize((long)structure.Length + segments.Length + 2 * CloudDocumentCrypto.HeaderSize,
                CloudDocumentCrypto.MaximumBlobBytes);
            structure = EncryptPart(structure, secondaryPassword!, accountId, documentId, Structure);
            segments = EncryptPart(segments, secondaryPassword!, accountId, documentId, Segments);
        }
        var status = await accountService.ReadStorageAsync(accountId, ct).ConfigureAwait(false);
        CheckSize((long)structure.Length + segments.Length, status.MaxDocumentBytes);
        var container = CloudDocumentCrypto.BuildPcdcContainer(meta, structure, segments);
        await EnsureRemoteProjectAsync(accountId, local.Project, ct).ConfigureAwait(false);
        var uploaded = await accountService.UploadCloudDocumentAsync(accountId, doc.Id, container, revision: null, ct)
            .ConfigureAwait(false);
        // Keep the local copy if the upload failed or edits arrived after taking the snapshot.
        var deleted = await runtime.Commands.ExecuteAsync<DeleteDocumentInput, DeleteDocumentResult>("document.delete",
            new(doc.Id) { ExpectedUpdatedAt = doc.UpdatedAt }, ct).ConfigureAwait(false);
        if (!deleted.Success) throw new AccountRequestException(deleted.Error?.Code ?? "local_document_delete_failed");
        return uploaded;
    }

    public async Task<(DocumentDto LocalDocument, CloudStorageStatus Storage)> ConvertCloudToLocalAsync(string accountId,
        CloudDocumentSummary doc, string? secondaryPassword, CancellationToken ct)
    {
        var download = await DownloadAsync(accountId, doc, secondaryPassword, ct).ConfigureAwait(false);
        var (skeleton, sourceBlob) = CloudDocumentCrypto.UnpackStructure(download.Structure);
        var records = CloudDocumentCrypto.UnpackSegments(download.Segments);
        DocumentDto local;
        try
        {
            local = await runtime.DocumentStore.ImportFromCloudAsync(doc, skeleton, sourceBlob, records, ct).ConfigureAwait(false);
            runtime.Events.Publish(new DocumentImportedEvent(local, local.SegmentCount));
        }
        catch (CommandException error) when (error.Code == "project_not_found")
        {
            throw new AccountRequestException(error.Code);
        }
        catch (AccountRequestException error) when (error.Code == "local_document_exists")
        {
            // A prior attempt may have saved the document locally before the cloud delete completed.
            var existing = await runtime.DocumentStore.ReadFullForCloudAsync(doc.Id, ct).ConfigureAwait(false);
            local = existing.Document;
            if (local.ProjectId != doc.ProjectId || local.Name != doc.Name || local.Format != doc.Format ||
                local.LineEnding != doc.LineEnding || existing.SkeletonJson != skeleton ||
                (existing.SourceBlob is null) != (sourceBlob is null) ||
                !existing.SourceBlob.AsSpan().SequenceEqual(sourceBlob) ||
                !existing.Segments.SequenceEqual(records.OrderBy(record => record.Seq)))
                throw;
        }
        var storage = await DeleteCloudDocumentAsync(accountId, doc.Id, doc.Version, ct).ConfigureAwait(false);
        return (local, storage);
    }

    public async Task<CloudDocumentOpenSession> OpenCloudDocumentSegmentsAsync(string accountId, CloudDocumentSummary doc,
        string? secondaryPassword, CancellationToken ct)
    {
        var part = await accountService.DownloadCloudDocumentSegmentsAsync(accountId, doc.Id, ct).ConfigureAwait(false);
        VerifyPart(doc, part, structure: false);
        var records = CloudDocumentCrypto.UnpackSegments(DecodePart(part, doc, accountId, secondaryPassword, Segments));
        return new(doc, part.Version, records, records.Select(record => DocumentStore.ToSegmentDto(doc, record)).ToArray());
    }

    public Task<CloudDocumentMutationResult> PatchPlaintextSegmentsAsync(string accountId, string documentId,
        IReadOnlyList<CloudSegmentPatchItem> updates, string revision, CancellationToken ct) =>
        accountService.PatchCloudDocumentSegmentsAsync(accountId, documentId, updates, revision, ct);

    public async Task<CloudDocumentMutationResult> SaveEncryptedSegmentsAsync(string accountId, string documentId,
        IReadOnlyList<CloudSegmentRecord> allRecords, string secondaryPassword, string revision, CancellationToken ct)
    {
        if (!CloudDocumentCrypto.IsValidPassword(secondaryPassword))
            throw new InvalidDataException("A valid secondary password is required to unlock this document.");
        var current = await accountService.DownloadCloudDocumentSegmentsAsync(accountId, documentId, ct).ConfigureAwait(false);
        if (current.Version != revision) throw new AccountRequestException("storage_changed");
        if (!current.IsEncrypted) throw new AccountRequestException("document_not_encrypted");
        // Verify the password first: a typo must not encrypt the segments with a different password from the structure.
        var verified = CloudDocumentCrypto.Decrypt(current.Bytes, secondaryPassword, accountId, documentId, Segments);
        CryptographicOperations.ZeroMemory(verified);
        var ciphertext = EncryptPart(PackSegments(allRecords), secondaryPassword, accountId, documentId, Segments);
        return await accountService.PutCloudDocumentSegmentsAsync(accountId, documentId, ciphertext, revision, allRecords.Count,
            DocumentStore.CountConfirmed(allRecords), ct).ConfigureAwait(false);
    }

    public async Task SyncConfirmedSegmentToLocalTmAsync(string projectId, SegmentDto segment, CancellationToken ct)
    {
        var entries = await runtime.DocumentStore.SyncConfirmedSegmentToLocalTmAsync(projectId, segment, ct).ConfigureAwait(false);
        foreach (var entry in entries) runtime.Events.Publish(new TmEntryUpsertedEvent(entry));
    }

    public async Task<CloudDocumentMutationResult> UpdateSecondaryPasswordAsync(string accountId, CloudDocumentSummary doc,
        string? currentPassword, string? newPassword, CancellationToken ct)
    {
        ValidateNewPassword(newPassword);
        var (structure, segments) = await DownloadAsync(accountId, doc, currentPassword, ct).ConfigureAwait(false);
        var isEncrypted = !string.IsNullOrEmpty(newPassword);
        if (isEncrypted)
        {
            CheckSize((long)structure.Length + segments.Length + 2 * CloudDocumentCrypto.HeaderSize,
                CloudDocumentCrypto.MaximumBlobBytes);
            structure = EncryptPart(structure, newPassword!, accountId, doc.Id, Structure);
            segments = EncryptPart(segments, newPassword!, accountId, doc.Id, Segments);
        }
        CheckSize((long)structure.Length + segments.Length, CloudDocumentCrypto.MaximumBlobBytes);
        var meta = new CloudDocumentUploadMeta(doc.ProjectId, doc.Name, doc.Format, doc.LineEnding, doc.SourceLang,
            doc.TargetLang, isEncrypted, doc.SegmentCount, doc.ConfirmedCount);
        return await accountService.UpdateCloudDocumentSecurityAsync(accountId, doc.Id,
            CloudDocumentCrypto.BuildPcdcContainer(meta, structure, segments), doc.Version, ct).ConfigureAwait(false);
    }

    public async Task<ExportDocumentPreflightResult> PreflightCloudExportAsync(string accountId, CloudDocumentSummary doc,
        string? secondaryPassword, CancellationToken ct) => DocumentStore.Preflight(
        await ReadExportSnapshotAsync(accountId, doc, secondaryPassword, ct).ConfigureAwait(false), ct);

    public async Task<ExportDocumentResult> ExportCloudDocumentAsync(string accountId, CloudDocumentSummary doc, string outputPath,
        bool allowFormatLoss, string? secondaryPassword, CancellationToken ct) => await runtime.DocumentStore.ExportSnapshotAsync(doc.Id,
        outputPath, await ReadExportSnapshotAsync(accountId, doc, secondaryPassword, ct).ConfigureAwait(false), allowFormatLoss, ct)
        .ConfigureAwait(false);

    public async Task<CloudStorageStatus> DeleteCloudDocumentAsync(string accountId, string documentId, string revision,
        CancellationToken ct) => (await accountService.DeleteCloudDocumentAsync(accountId, documentId, revision, ct)
        .ConfigureAwait(false)).Storage;

    private async Task EnsureRemoteProjectAsync(string accountId, Projects.ProjectDto project, CancellationToken ct)
    {
        // Try create-only first to avoid replacing a concurrently updated or deleted cloud project.
        CloudProjectMutationResult created;
        try
        {
            created = await accountService.UpsertCloudProjectAsync(accountId, ProjectCloudSyncService.ToCloudProject(project), null, ct)
                .ConfigureAwait(false);
        }
        catch (AccountRequestException error) when (error.Code == "storage_changed")
        {
            // The document upload will distinguish an existing active project from a tombstone.
            return;
        }

        await runtime.ProjectStore.SaveCloudSyncAsync(accountId, project.Id, created.Project.Version, null, ct,
            trackedActiveProject: true).ConfigureAwait(false);
    }

    private async Task<DocumentExportContext> ReadExportSnapshotAsync(string accountId, CloudDocumentSummary doc,
        string? secondaryPassword, CancellationToken ct)
    {
        var download = await DownloadAsync(accountId, doc, secondaryPassword, ct).ConfigureAwait(false);
        var (skeleton, sourceBlob) = CloudDocumentCrypto.UnpackStructure(download.Structure);
        return DocumentStore.CreateCloudExportSnapshot(doc, skeleton, sourceBlob, CloudDocumentCrypto.UnpackSegments(download.Segments));
    }

    private async Task<(byte[] Structure, byte[] Segments)> DownloadAsync(string accountId,
        CloudDocumentSummary doc, string? secondaryPassword, CancellationToken ct)
    {
        var structure = await accountService.DownloadCloudDocumentStructureAsync(accountId, doc.Id, ct).ConfigureAwait(false);
        VerifyPart(doc, structure, structure: true);
        var segments = await accountService.DownloadCloudDocumentSegmentsAsync(accountId, doc.Id, ct).ConfigureAwait(false);
        VerifyPart(doc, segments, structure: false);
        return (DecodePart(structure, doc, accountId, secondaryPassword, Structure),
            DecodePart(segments, doc, accountId, secondaryPassword, Segments));
    }

    private static void VerifyPart(CloudDocumentSummary doc, CloudBlobDownload part, bool structure)
    {
        if (part.Version != doc.Version || part.IsEncrypted != doc.IsEncrypted)
            throw new AccountRequestException("storage_changed");
        if (part.Bytes.LongLength != (structure ? doc.StructureBytes : doc.SegmentsBytes) ||
            !string.Equals(part.Sha256, structure ? doc.StructureSha256 : doc.SegmentsSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The downloaded cloud document did not match its catalog metadata.");
    }

    private static byte[] DecodePart(CloudBlobDownload blob, CloudDocumentSummary doc, string accountId,
        string? password, string part)
    {
        if (!blob.IsEncrypted) return blob.Bytes;
        if (!CloudDocumentCrypto.IsValidPassword(password))
            throw new InvalidDataException("A valid secondary password is required to unlock this document.");
        return CloudDocumentCrypto.Decrypt(blob.Bytes, password!, accountId, doc.Id, part);
    }

    private static byte[] EncryptPart(byte[] plaintext, string password, string accountId, string documentId, string part)
    {
        try { return CloudDocumentCrypto.Encrypt(plaintext, password, accountId, documentId, part); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private static byte[] PackSegments(IReadOnlyList<CloudSegmentRecord> records)
    {
        var bytes = CloudDocumentCrypto.PackSegments(records);
        CheckSize(bytes.Length, CloudDocumentCrypto.MaximumJsonBytes);
        return bytes;
    }

    private static void CheckSize(long bytes, int maximum)
    {
        if (bytes > maximum) throw new AccountRequestException("document_size_limit_exceeded");
    }

    private static void ValidateNewPassword(string? password)
    {
        if (!string.IsNullOrEmpty(password) && !CloudDocumentCrypto.IsValidPassword(password))
            throw new ArgumentException("A secondary password of 6–256 characters is required.", nameof(password));
    }
}
