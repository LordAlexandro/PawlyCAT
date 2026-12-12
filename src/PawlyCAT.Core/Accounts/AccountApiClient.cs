using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using PawlyCAT.Core.Updates;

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

    private AccountApiClient(Uri baseAddress, string? clientVersion)
    {
        _http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = baseAddress,
            Timeout = Timeout.InfiniteTimeSpan,
        };
        var platform = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" :
            OperatingSystem.IsLinux() ? "linux" : null;
        if (platform is not null && UpdateProtocol.IsVersion(clientVersion))
        {
            _http.DefaultRequestHeaders.Add("X-PawlyCAT-Client-Version", clientVersion);
            _http.DefaultRequestHeaders.Add("X-PawlyCAT-Client-Platform", platform);
        }
    }

    internal string Origin => _http.BaseAddress!.AbsoluteUri;

    public static AccountApiClient? TryCreate(string? configured, bool allowLoopbackHttp = false) =>
        TryCreate(configured, allowLoopbackHttp, clientVersion: null);

    public static AccountApiClient? TryCreate(string? configured, bool allowLoopbackHttp, string? clientVersion)
    {
        if (string.IsNullOrWhiteSpace(configured) ||
            !Uri.TryCreate(configured.TrimEnd('/') + "/", UriKind.Absolute, out var address) ||
            address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
            return null;

        return address.Scheme == Uri.UriSchemeHttps ||
            (allowLoopbackHttp && address.IsLoopback && address.Scheme == Uri.UriSchemeHttp) ? new(address, clientVersion) : null;
    }

    internal Task<TokenResponse> RegisterAsync(string username, string password, CancellationToken ct) =>
        RequestAsync<TokenResponse>(HttpMethod.Post, "v1/auth/register", new { username, password }, null, ct);

    internal Task<TokenResponse> LoginAsync(string username, string password, CancellationToken ct, bool consent = false) =>
        SendAsync(HttpMethod.Post, "v1/auth/login", new { username, password }, null, ct,
            (response, token) => ReadJsonAsync<TokenResponse>(response, NormalJsonLimit, token),
            configure: consent ? AddConsent : null);

    private static void AddConsent(HttpRequestMessage request)
    {
        request.Headers.Add("X-PawlyCAT-Legal-Version", AccountService.CurrentLegalVersion);
        request.Headers.Add("X-PawlyCAT-Overseas-Consent", "yes");
    }

    internal Task<TokenResponse> RefreshAsync(string refreshToken, CancellationToken ct) =>
        RequestAsync<TokenResponse>(HttpMethod.Post, RefreshResource, new { refreshToken }, null, ct);

    internal Task<AccountProfile> UpdateProfileAsync(string displayName, string? avatarRgb, string accessToken,
        CancellationToken ct) => RequestAsync<AccountProfile>(HttpMethod.Patch, "v1/account/profile",
        JsonContent.Create(new { displayName, avatarRgb }, options: ProfileJson), accessToken, ct);

    internal Task<AccountProfile> GetProfileAsync(string accessToken, CancellationToken ct) =>
        RequestAsync<AccountProfile>(HttpMethod.Get, "v1/account/me", null, accessToken, ct);

    internal Task<AccountCapabilities> GetCapabilitiesAsync(CancellationToken ct) =>
        RequestAsync<AccountCapabilities>(HttpMethod.Get, "v1/auth/capabilities", null, null, ct);

    internal Task<bool> RequestEmailBindingCodeAsync(string email, string accessToken, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "v1/account/email/request", new { email }, accessToken, ct,
            static (_, _) => Task.FromResult(true));

    internal Task<bool> ConfirmEmailBindingAsync(string email, string emailCode, string accessToken, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "v1/account/email", new { email, emailCode }, accessToken, ct,
            static (_, _) => Task.FromResult(true));

    internal Task LogoutAsync(bool allDevices, string accessToken, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "v1/auth/logout", new { allDevices }, accessToken, ct,
            static (_, _) => Task.FromResult(true));

    private Task<T> RequestAsync<T>(HttpMethod method, string resource, object? body,
        string? accessToken, CancellationToken cancellationToken, bool useRevision = false, string? revision = null,
        bool largeTransfer = false, int limit = NormalJsonLimit) where T : class =>
        SendAsync(method, resource, body, accessToken, cancellationToken,
            (response, ct) => ReadJsonAsync<T>(response, limit, ct), useRevision, revision, largeTransfer);

    private const int NormalJsonLimit = 64 * 1024;

    private async Task<T> SendAsync<T>(HttpMethod method, string resource, object? body,
        string? accessToken, CancellationToken cancellationToken, Func<HttpResponseMessage, CancellationToken, Task<T>> read,
        bool useRevision = false, string? revision = null, bool largeTransfer = false, string? knownVersion = null,
        Action<HttpRequestMessage>? configure = null)
    {
        using var deadline = ClientNetworkAccess.BeginRequest(cancellationToken, account: true);
        deadline.CancelAfter(TimeSpan.FromSeconds(largeTransfer ? 120 : 12));
        var ct = deadline.Token;
        using var request = new HttpRequestMessage(method, resource);
        if (body is HttpContent content)
            request.Content = content;
        else if (body is byte[] binary)
            request.Content = new ByteArrayContent(binary) { Headers = { ContentType = new("application/octet-stream") } };
        else if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);
        if (accessToken is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (knownVersion is not null)
            request.Headers.IfNoneMatch.Add(VersionTag(knownVersion));
        if (useRevision && revision is null)
            request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        else if (useRevision)
            request.Headers.IfMatch.Add(VersionTag(revision!));
        configure?.Invoke(request);

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode || (response.StatusCode == HttpStatusCode.NotModified && knownVersion is not null))
            return await read(response, ct).ConfigureAwait(false);

        var error = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized when accessToken is not null => "invalid_access_token",
            HttpStatusCode.Unauthorized when resource == RefreshResource => "invalid_refresh_token",
            HttpStatusCode.TooManyRequests => "rate_limited",
            HttpStatusCode.PreconditionFailed => "storage_changed",
            HttpStatusCode.RequestEntityTooLarge => "storage_quota_exceeded",
            HttpStatusCode.NotFound when resource == ApiVaultResource => "api_vault_not_found",
            (HttpStatusCode)428 => "precondition_required",
            _ => "request_failed"
        };
        if ((int)response.StatusCode is 400 or 401 or 404 or 409 or 412 or 413 or 428)
        {
            try
            {
                var code = (await ReadJsonAsync<ErrorResponse>(response, NormalJsonLimit, ct).ConfigureAwait(false)).ErrorCode;
                if (code is { Length: > 0 and <= 80 } && code.All(c => char.IsAsciiLetterLower(c) || c == '_'))
                    error = code;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                // Fall back to the status code when an intermediary does not return an API error body.
            }
        }
        var retry = response.Headers.RetryAfter?.Delta?.TotalSeconds;
        throw new AccountRequestException(error, retry.HasValue ? (int)Math.Clamp(retry.Value, 1, 3600) : null);
    }

    private static EntityTagHeaderValue VersionTag(string revision) => new($"\"{revision}\"");

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, int limit, CancellationToken ct) where T : class =>
        JsonSerializer.Deserialize<T>(await ReadBytesAsync(response.Content, limit, ct).ConfigureAwait(false), Json)
        ?? throw new InvalidDataException("The account response is empty.");

    private static async Task<byte[]> ReadBytesAsync(HttpContent content, int limit, CancellationToken ct)
    {
        var length = content.Headers.ContentLength;
        if (length > limit)
            throw new InvalidDataException("The account response exceeds its size limit.");
        using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (length is long count)
        {
            var bytes = new byte[(int)count];
            await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
            return bytes;
        }
        var buffer = new byte[81920];
        using var output = new MemoryStream();
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, (int)(limit - output.Length + 1))), ct)
            .ConfigureAwait(false)) != 0)
        {
            if (output.Length + read > limit)
                throw new InvalidDataException("The account response exceeds its size limit.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    public void Dispose() => _http.Dispose();

    private sealed record ErrorResponse(string? ErrorCode);
}
