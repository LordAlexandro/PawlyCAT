namespace PawlyCAT.Core.Accounts;

public sealed partial class AccountApiClient
{
    private const string StorageResource = "v1/account/storage";
    private const string WorkloadResource = StorageResource + "/workload";
    private const string ApiVaultResource = StorageResource + "/api-vault";

    internal Task<CloudStorageStatus> ReadStorageAsync(string accessToken, CancellationToken ct) =>
        RequestAsync<CloudStorageStatus>(HttpMethod.Get, StorageResource, null, accessToken, ct);

    internal Task<CloudStorageStatus> PutWorkloadAsync(string accessToken, CloudWorkloadSnapshot workload,
        string? revision, CancellationToken ct) =>
        workload.Days is null
            ? RequestAsync<CloudStorageStatus>(HttpMethod.Put, WorkloadResource,
                new { workload.WordCount, workload.SegmentCount }, accessToken, ct, useRevision: true, revision)
            : RequestAsync<CloudStorageStatus>(HttpMethod.Put, WorkloadResource + "/activity",
                new { workload.WordCount, workload.SegmentCount, workload.Days }, accessToken, ct, useRevision: true, revision);

    internal Task<CloudStorageStatus> PutVaultAsync(string accessToken, byte[] vault, string? revision, CancellationToken ct) =>
        RequestAsync<CloudStorageStatus>(HttpMethod.Put, ApiVaultResource, vault, accessToken, ct, useRevision: true, revision);

    internal Task<CloudStorageStatus> DeleteStorageItemAsync(string accessToken, bool vault, string revision, CancellationToken ct) =>
        RequestAsync<CloudStorageStatus>(HttpMethod.Delete, vault ? ApiVaultResource : WorkloadResource, null,
            accessToken, ct, useRevision: true, revision);

    internal Task<byte[]> ReadVaultAsync(string accessToken, string revision, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, ApiVaultResource, null, accessToken, ct, (response, cancel) =>
        {
            if (response.Headers.ETag is not { IsWeak: false } tag || tag.Tag != $"\"{revision}\"")
                throw new AccountRequestException("storage_changed");
            if (response.Content.Headers.ContentType?.MediaType != "application/octet-stream" ||
                response.Content.Headers.ContentLength is not (> 0 and <= CloudApiVault.MaximumEnvelopeSize))
                throw new InvalidDataException("The API vault response is invalid.");
            return ReadBytesAsync(response.Content, CloudApiVault.MaximumEnvelopeSize, cancel);
        });
}
