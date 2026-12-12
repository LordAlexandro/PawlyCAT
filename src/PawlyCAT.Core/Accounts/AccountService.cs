using System.Net.Sockets;
using System.Text.Json;

namespace PawlyCAT.Core.Accounts;

public enum AccountState { SignedOut, Online, Offline, ReauthenticationRequired }

public sealed record AccountSnapshot(AccountState State, AccountProfile? Profile = null);

public sealed record AccountProfile(string Id, string Username, string DisplayName,
    string? AvatarRgb = null, bool ProfileCompleted = true, bool EmailVerified = false);

public sealed record AccountCapabilities(bool EmailVerificationRequired, bool EmailBindingAvailable);

public sealed record StoredAccountSession(
    string Origin, string RefreshToken, DateTimeOffset RefreshTokenExpiresAt,
    AccountProfile User, bool RefreshInProgress = false, string? LegalVersion = null);

public interface IAccountSessionStore
{
    Task<IDisposable> AcquireAsync(CancellationToken cancellationToken);
    StoredAccountSession? Read();
    void Write(StoredAccountSession session);
    void Clear();
}

public sealed partial class AccountService(IAccountSessionStore store, AccountApiClient? api) : IDisposable
{
    private string? _accessToken;
    private DateTimeOffset _accessTokenExpiresAt;
    private string? _activeRefreshToken;

    public bool IsConfigured => api is not null;
    private AccountApiClient Client => api ?? throw new InvalidOperationException("The account API is not configured.");

    public Task<AccountSnapshot> RegisterAsync(string username, string password, CancellationToken cancellationToken) =>
        AuthenticateAsync(username, password, register: true, cancellationToken);

    public Task<AccountSnapshot> LoginAsync(string username, string password, CancellationToken cancellationToken) =>
        AuthenticateAsync(username, password, register: false, cancellationToken);

    public const string CurrentLegalVersion = "2026-12-13.1";

    public Task<AccountSnapshot> LoginWithConsentAsync(string username, string password, CancellationToken cancellationToken) =>
        AuthenticateAsync(username, password, register: false, cancellationToken, consent: true);

    private async Task<AccountSnapshot> AuthenticateAsync(string username, string password, bool register,
        CancellationToken cancellationToken, bool consent = false)
    {
        using var access = await store.AcquireAsync(cancellationToken).ConfigureAwait(false);
        var request = register ? Client.RegisterAsync(username, password, cancellationToken)
            : Client.LoginAsync(username, password, cancellationToken, consent);
        var tokens = await request.ConfigureAwait(false);
        return StoreTokens(tokens, consent ? CurrentLegalVersion : null);
    }

    public async Task<AccountSnapshot> RestoreAsync(CancellationToken cancellationToken)
    {
        if (!IsConfigured)
            return new(AccountState.SignedOut);

        using var access = await store.AcquireAsync(cancellationToken).ConfigureAwait(false);
        StoredAccountSession? stored;
        try
        {
            stored = ReadSession();
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException)
        {
            ForgetAccessToken();
            return new(AccountState.ReauthenticationRequired);
        }
        if (stored is null)
            return new(AccountState.SignedOut);

        var cachedAccess = CanReuseAccessToken(stored, DateTimeOffset.UtcNow);
        var session = await GetSessionAsync(stored, cancellationToken).ConfigureAwait(false);
        return cachedAccess && session.State == AccountState.Online
            ? await ReadOnlineProfileAsync(session, cancellationToken).ConfigureAwait(false)
            : session;
    }

    public Task<AccountSnapshot> UpdateProfileAsync(string displayName, CancellationToken cancellationToken) =>
        UpdateProfileAsync(displayName, avatarRgb: null, cancellationToken);

    public Task<AccountSnapshot> UpdateProfileAsync(string displayName, string? avatarRgb,
        CancellationToken cancellationToken) =>
        SaveProfileAsync(expectedAccountId: null, displayName, avatarRgb, cancellationToken);

    public Task<AccountSnapshot> UpdateProfileAsync(string expectedAccountId, string displayName, string? avatarRgb,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedAccountId);
        return SaveProfileAsync(expectedAccountId, displayName, avatarRgb, cancellationToken);
    }

    private async Task<AccountSnapshot> SaveProfileAsync(string? expectedAccountId, string displayName, string? avatarRgb,
        CancellationToken cancellationToken)
    {
        using var access = await store.AcquireAsync(cancellationToken).ConfigureAwait(false);
        var stored = ReadSession();
        if (expectedAccountId is not null && stored?.User.Id != expectedAccountId)
            throw new AccountRequestException("profile_account_changed");
        if (stored is null)
            return new(AccountState.SignedOut);
        var session = await GetSessionAsync(stored, cancellationToken).ConfigureAwait(false);
        if (session.State != AccountState.Online)
            return session;
        if (expectedAccountId is not null && session.Profile?.Id != expectedAccountId)
            throw new AccountRequestException("profile_account_changed");

        try
        {
            var profile = await Client.UpdateProfileAsync(displayName, avatarRgb, _accessToken!, cancellationToken)
                .ConfigureAwait(false);
            if (!IsValidProfile(profile))
                throw new InvalidDataException("The account profile is incomplete.");
            if (ReadSession() is { } current)
                store.Write(current with { User = profile });
            return new(AccountState.Online, profile);
        }
        catch (AccountRequestException exception) when (exception.Code == "invalid_access_token")
        {
            ClearSession();
            return new(AccountState.ReauthenticationRequired);
        }
    }

    public async Task<AccountSnapshot> RefreshProfileAsync(CancellationToken cancellationToken)
    {
        if (!IsConfigured)
            return new(AccountState.SignedOut);

        using var access = await store.AcquireAsync(cancellationToken).ConfigureAwait(false);
        var stored = ReadSession();
        if (stored is null)
            return new(AccountState.SignedOut);
        var session = await GetSessionAsync(stored, cancellationToken).ConfigureAwait(false);
        if (session.State != AccountState.Online)
            return session;

        return await ReadOnlineProfileAsync(session, cancellationToken).ConfigureAwait(false);
    }

    private async Task<AccountSnapshot> ReadOnlineProfileAsync(AccountSnapshot session, CancellationToken cancellationToken)
    {
        try
        {
            var profile = await Client.GetProfileAsync(_accessToken!, cancellationToken).ConfigureAwait(false);
            if (!IsValidProfile(profile))
                throw new InvalidDataException("The account profile is incomplete.");
            if (ReadSession() is { } current && current.User != profile)
                store.Write(current with { User = profile });
            return new(AccountState.Online, profile);
        }
        catch (AccountRequestException exception) when (exception.Code == "invalid_access_token")
        {
            ClearSession();
            return new(AccountState.ReauthenticationRequired);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or AccountRequestException or JsonException or IOException or
                InvalidDataException or OperationCanceledException)
        {
            return new(AccountState.Offline, session.Profile);
        }
    }

    public async Task<AccountSnapshot> LogoutAsync(bool allDevices, bool localOnly, CancellationToken cancellationToken)
    {
        using var access = await store.AcquireAsync(cancellationToken).ConfigureAwait(false);
        if (!localOnly)
        {
            var stored = ReadSession();
            if (stored is not null)
            {
                var session = await GetSessionAsync(stored, cancellationToken).ConfigureAwait(false);
                if (session.State != AccountState.Online)
                    return session;

                try
                {
                    await Client.LogoutAsync(allDevices, _accessToken!, cancellationToken).ConfigureAwait(false);
                }
                catch (AccountRequestException exception) when (exception.Code == "invalid_access_token")
                {
                    ClearSession();
                    return new(AccountState.ReauthenticationRequired);
                }
            }
        }

        ClearSession();
        return new(AccountState.SignedOut);
    }

    private StoredAccountSession? ReadSession()
    {
        var session = store.Read();
        if (session is null)
            return null;
        if (!IsValidProfile(session.User))
        {
            ClearSession();
            return null;
        }

        return session.Origin == Client.Origin ? session : null;
    }

    private async Task<AccountSnapshot> GetSessionAsync(StoredAccountSession stored, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (stored.RefreshInProgress || stored.RefreshTokenExpiresAt <= now)
        {
            ForgetAccessToken();
            return new(AccountState.ReauthenticationRequired);
        }

        if (ClientNetworkAccess.IsAccountBlocked)
            return new(AccountState.Offline, stored.User);

        if (CanReuseAccessToken(stored, now))
            return new(AccountState.Online, stored.User);

        ForgetAccessToken();
        // Preserve an uncertainty marker across process termination before sending a one-use token.
        store.Write(stored with { RefreshInProgress = true });
        try
        {
            return StoreTokens(await Client.RefreshAsync(stored.RefreshToken, cancellationToken).ConfigureAwait(false), stored.LegalVersion);
        }
        catch (HttpRequestException exception) when (DefinitelyNotSent(exception))
        {
            store.Write(stored);
            return new(AccountState.Offline, stored.User);
        }
        catch (AccountRequestException exception) when (exception.Code == "invalid_refresh_token")
        {
            ClearSession();
            return new(AccountState.ReauthenticationRequired);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or AccountRequestException or JsonException or
                IOException or InvalidDataException or OperationCanceledException)
        {
            // The server may already have rotated the token. Keep the marker and require a fresh sign-in.
            return new(AccountState.ReauthenticationRequired);
        }
    }

    private static bool DefinitelyNotSent(HttpRequestException exception) =>
        exception is ClientNetworkBlockedException || exception.HttpRequestError == HttpRequestError.NameResolutionError ||
        exception.InnerException is SocketException
        {
            SocketErrorCode: SocketError.ConnectionRefused or SocketError.NetworkDown or
                SocketError.NetworkUnreachable or SocketError.HostUnreachable
        };

    private bool CanReuseAccessToken(StoredAccountSession stored, DateTimeOffset now) =>
        _accessToken is not null && _activeRefreshToken == stored.RefreshToken && _accessTokenExpiresAt > now.AddSeconds(30);

    private AccountSnapshot StoreTokens(TokenResponse tokens, string? legalVersion)
    {
        var now = DateTimeOffset.UtcNow;
        if (string.IsNullOrWhiteSpace(tokens.AccessToken) || string.IsNullOrWhiteSpace(tokens.RefreshToken) ||
            tokens.AccessTokenExpiresAt <= now || tokens.RefreshTokenExpiresAt <= now || !IsValidProfile(tokens.User))
            throw new InvalidDataException("The account response is incomplete.");

        store.Write(new(Client.Origin, tokens.RefreshToken, tokens.RefreshTokenExpiresAt, tokens.User, LegalVersion: legalVersion));
        _accessToken = tokens.AccessToken;
        _accessTokenExpiresAt = tokens.AccessTokenExpiresAt;
        _activeRefreshToken = tokens.RefreshToken;
        return new(AccountState.Online, tokens.User);
    }

    private static bool IsValidProfile(AccountProfile? profile) => profile is not null &&
        !string.IsNullOrWhiteSpace(profile.Id) && !string.IsNullOrWhiteSpace(profile.Username) &&
        !string.IsNullOrWhiteSpace(profile.DisplayName);

    private void ClearSession()
    {
        store.Clear();
        ForgetAccessToken();
    }

    private void ForgetAccessToken()
    {
        _accessToken = null;
        _activeRefreshToken = null;
        _accessTokenExpiresAt = default;
    }

    public void Dispose() => api?.Dispose();
}
