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
        RequestAsync<CloudStorageStatus>(HttpMethod.Put, WorkloadResource,
            new { workload.WordCount, workload.SegmentCount }, accessToken, ct, useRevision: true, revision);

    internal Task<CloudStorageStatus> PutVaultAsync(string accessToken, byte[] vault, string? revision, CancellationToken ct) =>
        RequestAsync<CloudStorageStatus>(HttpMethod.Put, ApiVaultResource, vault, accessToken, ct, useRevision: true, revision);

    internal Task<CloudStorageStatus> DeleteStorageItemAsync(string accessToken, bool vault, string revision, CancellationToken ct) =>
        RequestAsync<CloudStorageStatus>(HttpMethod.Delete, vault ? ApiVaultResource : WorkloadResource, null,
            accessToken, ct, useRevision: true, revision);

    internal async Task<byte[]> ReadVaultAsync(string accessToken, string revision, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, ApiVaultResource, null, accessToken, ct,
            completion: HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (response.Headers.ETag is not { IsWeak: false } tag || tag.Tag != $"\"{revision}\"")
            throw new AccountRequestException("storage_changed");

        if (response.Content.Headers.ContentType?.MediaType != "application/octet-stream" ||
            response.Content.Headers.ContentLength is not (> 0 and <= CloudApiVault.MaximumEnvelopeSize) ||
            response.Content.Headers.ContentLength is not long length)
            throw new InvalidDataException("The API vault response is invalid.");

        var envelope = new byte[(int)length];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_http.Timeout);
        using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        await stream.ReadExactlyAsync(envelope, deadline.Token).ConfigureAwait(false);
        return envelope;
    }
}
