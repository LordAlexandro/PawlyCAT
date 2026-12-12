namespace PawlyCAT.Core.Accounts;

public sealed partial class AccountService
{
    public Task<CloudStorageStatus> PutMaxDocumentBytesAsync(string accountId, int maxDocumentBytes, string? revision,
        CancellationToken ct) => RunStorageAsync(accountId,
        (token, cancel) => Client.PutMaxDocumentBytesAsync(token, maxDocumentBytes, revision, cancel), ct);

    /// <summary>Returns null when the catalog still matches <paramref name="knownVersion"/>.</summary>
    public Task<CloudProjectCatalog?> ReadProjectsAsync(string accountId, string? knownVersion, CancellationToken ct) =>
        RunStorageAsync(accountId, (token, cancel) => Client.ReadProjectsAsync(token, knownVersion, cancel), ct);

    public Task<CloudProjectMutationResult> UpsertCloudProjectAsync(string accountId, CloudProjectDto project,
        string? revision, CancellationToken ct) => RunStorageAsync(accountId,
        (token, cancel) => Client.UpsertCloudProjectAsync(token, project, revision, cancel), ct);

    public Task<CloudProjectDeleteResult> DeleteCloudProjectAsync(string accountId, string projectId, string? revision,
        CancellationToken ct) => RunStorageAsync(accountId,
        (token, cancel) => Client.DeleteCloudProjectAsync(token, projectId, revision, cancel), ct);

    public Task<IReadOnlyList<CloudDocumentSummary>> ListCloudDocumentsAsync(string accountId, string? projectId,
        CancellationToken ct) => RunStorageAsync(accountId,
        (token, cancel) => Client.ListCloudDocumentsAsync(token, projectId, cancel), ct);

    public Task<CloudDocumentMutationResult> UploadCloudDocumentAsync(string accountId, string documentId, byte[] container,
        string? revision, CancellationToken ct) => RunStorageAsync(accountId,
        (token, cancel) => Client.UploadCloudDocumentAsync(token, documentId, container, revision, cancel), ct);

    public Task<CloudDocumentMutationResult> UpdateCloudDocumentSecurityAsync(string accountId, string documentId,
        byte[] container, string revision, CancellationToken ct) => RunStorageAsync(accountId,
        (token, cancel) => Client.UpdateCloudDocumentSecurityAsync(token, documentId, container, revision, cancel), ct);

    public Task<CloudBlobDownload> DownloadCloudDocumentStructureAsync(string accountId, string documentId,
        CancellationToken ct) => RunStorageAsync(accountId,
        (token, cancel) => Client.DownloadCloudDocumentPartAsync(token, documentId, true, cancel), ct);

    public Task<CloudBlobDownload> DownloadCloudDocumentSegmentsAsync(string accountId, string documentId,
        CancellationToken ct) => RunStorageAsync(accountId,
        (token, cancel) => Client.DownloadCloudDocumentPartAsync(token, documentId, false, cancel), ct);

    public Task<CloudDocumentMutationResult> PatchCloudDocumentSegmentsAsync(string accountId, string documentId,
        IReadOnlyList<CloudSegmentPatchItem> updates, string revision, CancellationToken ct) => RunStorageAsync(accountId,
        (token, cancel) => Client.PatchCloudDocumentSegmentsAsync(token, documentId, updates, revision, cancel), ct);

    public Task<CloudDocumentMutationResult> PutCloudDocumentSegmentsAsync(string accountId, string documentId, byte[] bytes,
        string revision, int? segmentCount, int? confirmedCount, CancellationToken ct) => RunStorageAsync(accountId,
        (token, cancel) => Client.PutCloudDocumentSegmentsAsync(token, documentId, bytes, revision, segmentCount, confirmedCount, cancel), ct);

    public Task<CloudDocumentDeleteResult> DeleteCloudDocumentAsync(string accountId, string documentId, string revision,
        CancellationToken ct) => RunStorageAsync(accountId,
        (token, cancel) => Client.DeleteCloudDocumentAsync(token, documentId, revision, cancel), ct);
}
