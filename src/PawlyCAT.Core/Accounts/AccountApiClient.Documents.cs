using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;

namespace PawlyCAT.Core.Accounts;

public sealed partial class AccountApiClient
{
    private const string ProjectsResource = StorageResource + "/projects";
    private const string DocumentsResource = StorageResource + "/documents";
    private static string ProjectResource(string id) => $"{ProjectsResource}/{RouteId(id, "invalid_project_id")}";
    private static string DocumentResource(string id) => $"{DocumentsResource}/{RouteId(id, "invalid_document_id")}";

    private static string RouteId(string id, string errorCode) => id is { Length: >= 1 and <= 128 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ? id : throw new AccountRequestException(errorCode);

    internal Task<CloudStorageStatus> PutMaxDocumentBytesAsync(string token, int maxDocumentBytes, string? revision,
        CancellationToken ct) => RequestAsync<CloudStorageStatus>(HttpMethod.Put, StorageResource + "/settings",
        new { maxDocumentBytes }, token, ct, useRevision: true, revision);

    internal Task<CloudProjectCatalog?> ReadProjectsAsync(string token, string? knownVersion, CancellationToken ct) =>
        SendAsync<CloudProjectCatalog?>(HttpMethod.Get, ProjectsResource, null, token, ct,
            async (response, cancel) => response.StatusCode == HttpStatusCode.NotModified ? null :
                await ReadJsonAsync<CloudProjectCatalog>(response, CloudDocumentCrypto.MaximumJsonBytes, cancel).ConfigureAwait(false),
            knownVersion: knownVersion);

    internal Task<CloudProjectMutationResult> UpsertCloudProjectAsync(string token, CloudProjectDto project, string? revision,
        CancellationToken ct) => RequestAsync<CloudProjectMutationResult>(HttpMethod.Put, ProjectResource(project.Id),
        new { project.Name, project.SourceLang, project.TargetLang, project.Description, project.CreatedAt,
            project.UpdatedAt, project.LastOpenedAt, project.DeletedAt }, token, ct, useRevision: true, revision);

    internal Task<CloudProjectDeleteResult> DeleteCloudProjectAsync(string token, string projectId, string? revision,
        CancellationToken ct) => RequestAsync<CloudProjectDeleteResult>(HttpMethod.Delete, ProjectResource(projectId),
        null, token, ct, useRevision: true, revision);

    internal async Task<IReadOnlyList<CloudDocumentSummary>> ListCloudDocumentsAsync(string token, string? projectId,
        CancellationToken ct) => (await RequestAsync<CloudDocumentList>(HttpMethod.Get,
        projectId is null ? DocumentsResource : $"{DocumentsResource}?projectId={RouteId(projectId, "invalid_project_id")}", null,
        token, ct, limit: CloudDocumentCrypto.MaximumJsonBytes).ConfigureAwait(false)).Documents;

    internal Task<CloudDocumentMutationResult> UploadCloudDocumentAsync(string token, string documentId, byte[] container,
        string? revision, CancellationToken ct) => RequestAsync<CloudDocumentMutationResult>(HttpMethod.Put,
        DocumentResource(documentId), container, token, ct, useRevision: true, revision, largeTransfer: true);

    internal Task<CloudDocumentMutationResult> UpdateCloudDocumentSecurityAsync(string token, string documentId, byte[] container,
        string revision, CancellationToken ct) => RequestAsync<CloudDocumentMutationResult>(HttpMethod.Put,
        DocumentResource(documentId) + "/security", container, token, ct, useRevision: true, revision, largeTransfer: true);

    internal Task<CloudBlobDownload> DownloadCloudDocumentPartAsync(string token, string documentId, bool structure,
        CancellationToken ct) => SendAsync(HttpMethod.Get, DocumentResource(documentId) + (structure ? "/structure" : "/segments"),
        null, token, ct, async (response, cancel) =>
        {
            var hash = ReadHeader(response, "X-PawlyCAT-Sha256");
            var encryption = ReadHeader(response, "X-PawlyCAT-Encrypted");
            if (response.Headers.ETag is not { IsWeak: false } tag || tag.Tag.Length < 3 ||
                encryption is not ("0" or "1") || hash is not { Length: 64 } || !hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("The cloud document response headers are invalid.");
            var limit = structure || encryption == "1" ? CloudDocumentCrypto.MaximumBlobBytes : CloudDocumentCrypto.MaximumJsonBytes;
            var bytes = await ReadBytesAsync(response.Content, limit, cancel).ConfigureAwait(false);
            if (!string.Equals(hash, Convert.ToHexString(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The cloud document payload did not match its checksum.");
            return new CloudBlobDownload(bytes, tag.Tag[1..^1], encryption == "1", hash);
        }, largeTransfer: true);

    internal Task<CloudDocumentMutationResult> PatchCloudDocumentSegmentsAsync(string token, string documentId,
        IReadOnlyList<CloudSegmentPatchItem> updates, string revision, CancellationToken ct) =>
        RequestAsync<CloudDocumentMutationResult>(HttpMethod.Patch, DocumentResource(documentId) + "/segments",
            JsonContent.Create(new { updates }, options: CloudDocumentCrypto.SegmentJson), token, ct,
            useRevision: true, revision, largeTransfer: true);

    internal Task<CloudDocumentMutationResult> PutCloudDocumentSegmentsAsync(string token, string documentId, byte[] bytes,
        string revision, int? segmentCount, int? confirmedCount, CancellationToken ct) => SendAsync(HttpMethod.Put,
        DocumentResource(documentId) + "/segments", bytes, token, ct,
        (response, cancel) => ReadJsonAsync<CloudDocumentMutationResult>(response, NormalJsonLimit, cancel),
        useRevision: true, revision, largeTransfer: true, configure: request =>
        {
            if (segmentCount.HasValue)
                request.Headers.Add("X-PawlyCAT-Segment-Count", segmentCount.Value.ToString(CultureInfo.InvariantCulture));
            if (confirmedCount.HasValue)
                request.Headers.Add("X-PawlyCAT-Confirmed-Count", confirmedCount.Value.ToString(CultureInfo.InvariantCulture));
        });

    internal Task<CloudDocumentDeleteResult> DeleteCloudDocumentAsync(string token, string documentId, string revision,
        CancellationToken ct) => RequestAsync<CloudDocumentDeleteResult>(HttpMethod.Delete, DocumentResource(documentId),
        null, token, ct, useRevision: true, revision);

    private static string? ReadHeader(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.SingleOrDefault() : null;

    private sealed record CloudDocumentList(IReadOnlyList<CloudDocumentSummary> Documents);
}
