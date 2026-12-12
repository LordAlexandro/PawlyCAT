using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PawlyCAT.Core;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public enum ModelConnectivityOutcome
{
    Succeeded = 0,
    Failed = 1,
    Cancelled = 2,
    TimedOut = 3
}

public sealed record ModelConnectivityTestResult(
    ModelConnectivityOutcome Outcome,
    string Message,
    long ElapsedMilliseconds = 0,
    HttpStatusCode? StatusCode = null)
{
    public bool IsSuccess => Outcome == ModelConnectivityOutcome.Succeeded;
}

/// <summary>
/// Standalone OpenAI-compatible <c>/v1/chat/completions</c> connectivity probe.
/// Completely independent of <see cref="AgentRuntimeService"/> and any Pi subprocess.
/// </summary>
public sealed partial class OpenAiModelConnectivityTester
{
    private const string RedactedPlaceholder = "[REDACTED]";
    private const int MinExplicitSecretLength = 3;

    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    private static readonly HttpClient SharedHttpClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public static OpenAiModelConnectivityTester Shared { get; } = new();

    private readonly HttpClient _httpClient;
    private readonly TimeSpan _timeout;

    public OpenAiModelConnectivityTester(HttpClient? httpClient = null, TimeSpan? timeout = null)
    {
        _httpClient = httpClient ?? SharedHttpClient;
        _timeout = timeout is { } t && t > TimeSpan.Zero ? t : DefaultTimeout;
    }

    public static Uri? BuildChatCompletionsUri(string? baseUrl)
    {
        var apiBase = DesktopSettingsService.NormalizeOpenAiApiBaseUrl(baseUrl);
        if (apiBase is null)
            return null;

        return Uri.TryCreate($"{apiBase}/chat/completions", UriKind.Absolute, out var chatUri)
            ? chatUri
            : null;
    }

    public async Task<ModelConnectivityTestResult> TestAsync(
        string? baseUrl,
        string? apiKey,
        string? model,
        CancellationToken cancellationToken = default)
    {
        var rawBaseUrl = (baseUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(rawBaseUrl))
            return new ModelConnectivityTestResult(ModelConnectivityOutcome.Failed, Loc.T("Loc.AgentRuntime.Error.BaseUrlRequired"));

        var endpointUri = BuildChatCompletionsUri(rawBaseUrl);
        if (endpointUri is null || !PawlyCAT.Desktop.Services.DesktopAiContentClient.IsAllowedEndpoint(endpointUri))
            return new ModelConnectivityTestResult(ModelConnectivityOutcome.Failed, Loc.T("Loc.AgentRuntime.Error.BaseUrlInvalid"));

        var trimmedModel = (model ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedModel))
            return new ModelConnectivityTestResult(ModelConnectivityOutcome.Failed, Loc.T("Loc.AgentRuntime.Error.ModelRequired"));

        var rawApiKey = apiKey ?? string.Empty;
        var trimmedApiKey = rawApiKey.Trim();

        using var timeoutCts = new CancellationTokenSource(_timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        var stopwatch = Stopwatch.StartNew();

        try
        {
            using var network = ClientNetworkAccess.BeginRequest(linkedCts.Token);
            var (statusCode, reasonPhrase, responseBody, isSuccess) = await SendProbeRequestAsync(
                endpointUri,
                trimmedApiKey,
                trimmedModel,
                useMaxCompletionTokens: false,
                network.Token).ConfigureAwait(false);

            if (!isSuccess &&
                statusCode == HttpStatusCode.BadRequest &&
                ShouldRetryWithMaxCompletionTokens(responseBody))
            {
                (statusCode, reasonPhrase, responseBody, isSuccess) = await SendProbeRequestAsync(
                    endpointUri,
                    trimmedApiKey,
                    trimmedModel,
                    useMaxCompletionTokens: true,
                    network.Token).ConfigureAwait(false);
            }

            stopwatch.Stop();

            if (!isSuccess)
            {
                var errorMessage = FormatHttpErrorMessage(
                    statusCode,
                    reasonPhrase,
                    responseBody,
                    rawApiKey,
                    trimmedApiKey);
                return new ModelConnectivityTestResult(
                    ModelConnectivityOutcome.Failed,
                    errorMessage,
                    stopwatch.ElapsedMilliseconds,
                    statusCode);
            }

            if (!TryValidateChatCompletionResponse(responseBody, out var embeddedApiError))
            {
                var failureMessage = !string.IsNullOrWhiteSpace(embeddedApiError)
                    ? SanitizeErrorText(embeddedApiError, rawApiKey, trimmedApiKey)
                    : Loc.T("Loc.Settings.Agent.TestInvalidResponse");
                return new ModelConnectivityTestResult(
                    ModelConnectivityOutcome.Failed,
                    failureMessage,
                    stopwatch.ElapsedMilliseconds,
                    statusCode);
            }

            return new ModelConnectivityTestResult(
                ModelConnectivityOutcome.Succeeded,
                Loc.F("Loc.Settings.Agent.TestSuccessFormat", trimmedModel, stopwatch.ElapsedMilliseconds),
                stopwatch.ElapsedMilliseconds,
                statusCode);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            var seconds = Math.Max(1, (int)Math.Ceiling(_timeout.TotalSeconds));
            return new ModelConnectivityTestResult(
                ModelConnectivityOutcome.TimedOut,
                Loc.F("Loc.Settings.Agent.TestTimeoutFormat", seconds),
                stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            return new ModelConnectivityTestResult(
                ModelConnectivityOutcome.Cancelled,
                Loc.T("Loc.Settings.Agent.TestCancelledStatus"),
                stopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return new ModelConnectivityTestResult(
                ModelConnectivityOutcome.Failed,
                SanitizeErrorText(ex.Message, rawApiKey, trimmedApiKey),
                stopwatch.ElapsedMilliseconds);
        }
    }

    private async Task<(HttpStatusCode StatusCode, string? ReasonPhrase, string ResponseBody, bool IsSuccess)> SendProbeRequestAsync(
        Uri endpointUri,
        string trimmedApiKey,
        string trimmedModel,
        bool useMaxCompletionTokens,
        CancellationToken cancellationToken)
    {
        var payload = useMaxCompletionTokens
            ? new Dictionary<string, object?>
            {
                ["model"] = trimmedModel,
                ["messages"] = new[]
                {
                    new Dictionary<string, string>
                    {
                        ["role"] = "user",
                        ["content"] = "Reply with OK."
                    }
                },
                ["max_completion_tokens"] = 16,
                ["stream"] = false
            }
            : new Dictionary<string, object?>
            {
                ["model"] = trimmedModel,
                ["messages"] = new[]
                {
                    new Dictionary<string, string>
                    {
                        ["role"] = "user",
                        ["content"] = "Reply with OK."
                    }
                },
                ["max_tokens"] = 16,
                ["stream"] = false
            };

        var json = JsonSerializer.Serialize(payload);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpointUri)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        if (!string.IsNullOrWhiteSpace(trimmedApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", trimmedApiKey);

        using var response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        var body = await response.Content
            .ReadAsStringAsync(cancellationToken)
            .ConfigureAwait(false);

        return (response.StatusCode, response.ReasonPhrase, body, response.IsSuccessStatusCode);
    }

    private static bool ShouldRetryWithMaxCompletionTokens(string? responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
            return false;

        return responseBody.Contains("max_tokens", StringComparison.OrdinalIgnoreCase) &&
               (responseBody.Contains("max_completion_tokens", StringComparison.OrdinalIgnoreCase) ||
                responseBody.Contains("unsupported", StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryValidateChatCompletionResponse(string? responseBody, out string? embeddedApiError)
    {
        embeddedApiError = null;
        if (string.IsNullOrWhiteSpace(responseBody))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            if (doc.RootElement.TryGetProperty("error", out var errorElement) &&
                errorElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                embeddedApiError = TryExtractApiErrorMessage(responseBody)
                    ?? errorElement.ToString();
                return false;
            }

            if (!doc.RootElement.TryGetProperty("choices", out var choicesElement) ||
                choicesElement.ValueKind != JsonValueKind.Array ||
                choicesElement.GetArrayLength() == 0)
            {
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string FormatHttpErrorMessage(
        HttpStatusCode statusCode,
        string? reasonPhrase,
        string? responseBody,
        string rawApiKey,
        string trimmedApiKey)
    {
        var apiErrorDetail = TryExtractApiErrorMessage(responseBody);
        var sanitizedDetail = string.IsNullOrWhiteSpace(apiErrorDetail)
            ? string.Empty
            : SanitizeErrorText(apiErrorDetail, rawApiKey, trimmedApiKey);

        if (sanitizedDetail.Length > 180)
            sanitizedDetail = $"{sanitizedDetail[..177]}...";

        if (statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            var authBase = $"{Loc.T("Loc.Settings.Agent.TestAuthFailed")} (HTTP {(int)statusCode})";
            return string.IsNullOrWhiteSpace(sanitizedDetail)
                ? authBase
                : $"{authBase}: {sanitizedDetail}";
        }

        var statusText = string.IsNullOrWhiteSpace(reasonPhrase)
            ? $"HTTP {(int)statusCode}"
            : $"HTTP {(int)statusCode} {reasonPhrase}";

        return string.IsNullOrWhiteSpace(sanitizedDetail)
            ? statusText
            : $"{statusText}: {sanitizedDetail}";
    }

    private static string? TryExtractApiErrorMessage(string? responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;

            if (doc.RootElement.TryGetProperty("error", out var errorElem))
            {
                if (errorElem.ValueKind == JsonValueKind.Object &&
                    errorElem.TryGetProperty("message", out var msgElem) &&
                    msgElem.ValueKind == JsonValueKind.String)
                {
                    return msgElem.GetString()?.Trim();
                }

                if (errorElem.ValueKind == JsonValueKind.String)
                    return errorElem.GetString()?.Trim();
            }

            if (doc.RootElement.TryGetProperty("message", out var rootMsgElem) &&
                rootMsgElem.ValueKind == JsonValueKind.String)
            {
                return rootMsgElem.GetString()?.Trim();
            }

            if (doc.RootElement.TryGetProperty("detail", out var detailElem) &&
                detailElem.ValueKind == JsonValueKind.String)
            {
                return detailElem.GetString()?.Trim();
            }
        }
        catch
        {
            // Ignore non-JSON error bodies.
        }

        return null;
    }

    public static string SanitizeErrorText(string? message, params string?[] secrets)
    {
        var text = (message ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        foreach (var secret in secrets)
        {
            if (string.IsNullOrWhiteSpace(secret))
                continue;

            text = SecretRedaction.Redact(text, secret);

            var trimmed = secret.Trim();
            if (trimmed.Length >= MinExplicitSecretLength)
            {
                text = text.Replace(secret, RedactedPlaceholder, StringComparison.Ordinal);
                if (!string.Equals(trimmed, secret, StringComparison.Ordinal))
                    text = text.Replace(trimmed, RedactedPlaceholder, StringComparison.Ordinal);
            }
        }

        text = BearerTokenRegex().Replace(text, $"Bearer {RedactedPlaceholder}");
        text = CommonApiKeyPrefixRegex().Replace(text, RedactedPlaceholder);

        return text;
    }

    [GeneratedRegex(@"\bBearer\s+[^\s""',;]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"\b(?:sk|rk|pk)-[A-Za-z0-9_\-]{6,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex CommonApiKeyPrefixRegex();
}
