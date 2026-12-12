namespace PawlyCAT.Core.Accounts;

public sealed partial class AccountService
{
    public Task<AccountCapabilities> GetCapabilitiesAsync(CancellationToken ct) => Client.GetCapabilitiesAsync(ct);

    public Task RequestEmailBindingCodeAsync(string accountId, string email, CancellationToken ct) =>
        RunStorageAsync(accountId, (token, cancel) => Client.RequestEmailBindingCodeAsync(email, token, cancel), ct);

    public Task ConfirmEmailBindingAsync(string accountId, string email, string emailCode, CancellationToken ct) =>
        RunStorageAsync(accountId, (token, cancel) => Client.ConfirmEmailBindingAsync(email, emailCode, token, cancel), ct);

    public Task<CloudStorageStatus> ReadStorageAsync(string accountId, CancellationToken ct) =>
        RunStorageAsync(accountId, Client.ReadStorageAsync, ct);

    public Task<CloudStorageStatus> PutWorkloadAsync(string accountId, CloudWorkloadSnapshot workload,
        string? revision, CancellationToken ct) => RunStorageAsync(accountId,
        (token, cancel) => Client.PutWorkloadAsync(token, workload, revision, cancel), ct);

    public Task<CloudStorageStatus> PutVaultAsync(string accountId, byte[] vault, string? revision, CancellationToken ct) =>
        RunStorageAsync(accountId, (token, cancel) => Client.PutVaultAsync(token, vault, revision, cancel), ct);

    public Task<CloudStorageStatus> DeleteStorageItemAsync(string accountId, bool vault, string revision, CancellationToken ct) =>
        RunStorageAsync(accountId, (token, cancel) => Client.DeleteStorageItemAsync(token, vault, revision, cancel), ct);

    public Task<byte[]> ReadVaultAsync(string accountId, string revision, CancellationToken ct) =>
        RunStorageAsync(accountId, (token, cancel) => Client.ReadVaultAsync(token, revision, cancel), ct);

    public Task<CloudStorageStatus> ApplyStorageAsync(string accountId, bool vault, string revision,
        Func<Task> apply, CancellationToken ct) => RunStorageAsync(accountId, async (token, cancel) =>
        {
            var status = await Client.ReadStorageAsync(token, cancel).ConfigureAwait(false);
            if ((vault ? status.ApiVaultVersion : status.WorkloadVersion) != revision)
                throw new AccountRequestException("storage_changed");
            cancel.ThrowIfCancellationRequested();
            await apply().ConfigureAwait(false);
            return status;
        }, ct);

    private async Task<T> RunStorageAsync<T>(string accountId,
        Func<string, CancellationToken, Task<T>> operation, CancellationToken ct)
    {
        using var access = await store.AcquireAsync(ct).ConfigureAwait(false);
        var stored = ReadSession();
        if (stored?.User.Id != accountId)
            throw new AccountRequestException("storage_account_changed");
        var session = await GetSessionAsync(stored, ct).ConfigureAwait(false);
        if (session.State != AccountState.Online || session.Profile?.Id != accountId)
            throw new AccountRequestException(session.State == AccountState.Offline ? "storage_offline" : "invalid_access_token");

        try
        {
            return await operation(_accessToken!, ct).ConfigureAwait(false);
        }
        catch (AccountRequestException error) when (error.Code == "invalid_access_token")
        {
            ClearSession();
            throw;
        }
    }
}
