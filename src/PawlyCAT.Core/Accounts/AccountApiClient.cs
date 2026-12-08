using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PawlyCAT.Core.Accounts;

public sealed class AccountRequestException(string code, int? retryAfterSeconds = null) : Exception(code)
{
    public string Code { get; } = code;
    public int? RetryAfterSeconds { get; } = retryAfterSeconds;
}

internal sealed record TokenResponse(string AccessToken, DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken, DateTimeOffset RefreshTokenExpiresAt, AccountProfile User);

public sealed partial class AccountApiClient : IDisposable
{
    private const string RefreshResource = "v1/auth/refresh";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly JsonSerializerOptions ProfileJson = new(Json)
    {
        // The avatar is Base64. Escaping '+' inflates valid profiles beyond the request limit.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private readonly HttpClient _http;

    private AccountApiClient(Uri baseAddress)
    {
        _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = baseAddress,
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 64 * 1024
        };
    }

    internal string Origin => _http.BaseAddress!.AbsoluteUri;

    public static AccountApiClient? TryCreate(string? configured, bool allowLoopbackHttp = false)
    {
        if (string.IsNullOrWhiteSpace(configured) ||
            !Uri.TryCreate(configured.TrimEnd('/') + "/", UriKind.Absolute, out var address) ||
            address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
            return null;

        return address.Scheme == Uri.UriSchemeHttps ||
            (allowLoopbackHttp && address.IsLoopback && address.Scheme == Uri.UriSchemeHttp) ? new(address) : null;
    }

    internal Task<TokenResponse> RegisterAsync(string username, string password, CancellationToken ct) =>
        RequestAsync<TokenResponse>(HttpMethod.Post, "v1/auth/register", new { username, password }, null, ct);

    internal Task<TokenResponse> LoginAsync(string username, string password, CancellationToken ct) =>
        RequestAsync<TokenResponse>(HttpMethod.Post, "v1/auth/login", new { username, password }, null, ct);

    internal Task<TokenResponse> RefreshAsync(string refreshToken, CancellationToken ct) =>
        RequestAsync<TokenResponse>(HttpMethod.Post, RefreshResource, new { refreshToken }, null, ct);

    internal Task<AccountProfile> UpdateProfileAsync(string displayName, string? avatarRgb, string accessToken,
        CancellationToken ct) => RequestAsync<AccountProfile>(HttpMethod.Patch, "v1/account/profile",
        JsonContent.Create(new { displayName, avatarRgb }, options: ProfileJson), accessToken, ct);

    internal Task<AccountProfile> GetProfileAsync(string accessToken, CancellationToken ct) =>
        RequestAsync<AccountProfile>(HttpMethod.Get, "v1/account/me", null, accessToken, ct);

    internal async Task LogoutAsync(bool allDevices, string accessToken, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, "v1/auth/logout", new { allDevices }, accessToken, ct)
            .ConfigureAwait(false);
    }

    private async Task<T> RequestAsync<T>(HttpMethod method, string resource, object? body,
        string? accessToken, CancellationToken cancellationToken, bool useRevision = false, string? revision = null) where T : class
    {
        using var response = await SendAsync(method, resource, body, accessToken, cancellationToken, useRevision, revision).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("The account response is empty.");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string resource, object? body,
        string? accessToken, CancellationToken cancellationToken, bool useRevision = false, string? revision = null,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        using var request = new HttpRequestMessage(method, resource);
        if (body is HttpContent content)
            request.Content = content;
        else if (body is byte[] vault)
            request.Content = new ByteArrayContent(vault) { Headers = { ContentType = new("application/octet-stream") } };
        else if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);
        if (accessToken is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (useRevision && revision is null)
            request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        else if (useRevision)
            request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{revision}\""));
        var response = await _http.SendAsync(request, completion, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
            return response;

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                if (accessToken is not null)
                    throw new AccountRequestException("invalid_access_token");
                if (resource == RefreshResource)
                    throw new AccountRequestException("invalid_refresh_token");
            }

            var error = response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => "rate_limited",
                HttpStatusCode.PreconditionFailed => "storage_changed",
                HttpStatusCode.RequestEntityTooLarge => "storage_quota_exceeded",
                HttpStatusCode.NotFound when resource == ApiVaultResource => "api_vault_not_found",
                _ => "request_failed"
            };
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            {
                try
                {
                    var code = (await response.Content.ReadFromJsonAsync<ErrorResponse>(Json, cancellationToken)
                        .ConfigureAwait(false))?.ErrorCode;
                    if (code is "invalid_credentials"
                        or "username_taken" or "invalid_registration")
                        error = code;
                }
                catch (JsonException)
                {
                    // Failed or malformed server responses use a local generic error.
                }
            }
            var retry = response.Headers.RetryAfter?.Delta?.TotalSeconds;
            throw new AccountRequestException(error, retry.HasValue ? (int)Math.Clamp(retry.Value, 1, 3600) : null);
        }
    }

    public void Dispose() => _http.Dispose();

    private sealed record ErrorResponse(string? ErrorCode);
}
