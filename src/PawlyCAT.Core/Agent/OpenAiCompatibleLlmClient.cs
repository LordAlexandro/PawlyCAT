using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PawlyCAT.Core.Agent;

/// <summary>
/// Lightweight OpenAI-compatible SSE streaming <see cref="ILlmClient"/> implemented
/// purely with <see cref="HttpClient"/> and <see cref="System.Text.Json"/>.
/// </summary>
public sealed partial class OpenAiCompatibleLlmClient : ILlmClient
{
    private const string RedactedPlaceholder = "[REDACTED]";
    private const string BearerTokenExpression = @"\bBearer\s+[""']?(?<token>[^\s""'<>\\,;()\[\]{}]+)";
    private const string PrefixedKeyExpression = @"(?<![A-Za-z0-9_])(?<token>(?:sk|rk|pk)-[A-Za-z0-9_-]+)";
    private const RegexOptions CredentialRegexOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly HttpClient SharedHttpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(5)
    };

    private readonly HttpClient _httpClient;

    public OpenAiCompatibleLlmClient(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? SharedHttpClient;
    }

    public static string? NormalizeOpenAiApiBaseUrl(string? baseUrl)
    {
        var trimmed = (baseUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return null;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var baseUri) ||
            (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        var normalized = trimmed.TrimEnd('/');
        return normalized.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
            ? normalized
            : $"{normalized}/v1";
    }

    public static Uri? BuildChatCompletionsUri(string? baseUrl)
    {
        var apiBase = NormalizeOpenAiApiBaseUrl(baseUrl);
        if (apiBase is null)
            return null;

        return Uri.TryCreate($"{apiBase}/chat/completions", UriKind.Absolute, out var uri)
            ? uri
            : null;
    }

    public static string SanitizeErrorText(string? message, params string?[] secrets)
    {
        if (string.IsNullOrWhiteSpace(message))
            return string.Empty;

        var spans = new List<(int Start, int End)>();
        foreach (Match match in CredentialPattern().Matches(message))
        {
            var token = match.Groups["token"];
            spans.Add((token.Index, token.Index + token.Length));
        }

        var explicitSecrets = secrets
            .Where(secret => !string.IsNullOrWhiteSpace(secret))
            .SelectMany(secret => new[] { secret!, secret!.Trim() })
            .Distinct(StringComparer.Ordinal);
        foreach (var secret in explicitSecrets)
        {
            var start = message.IndexOf(secret, StringComparison.Ordinal);
            while (start >= 0)
            {
                spans.Add((start, start + secret.Length));
                start = message.IndexOf(secret, start + 1, StringComparison.Ordinal);
            }
        }

        if (spans.Count == 0)
            return message;

        spans.Sort();
        var sanitized = new StringBuilder();
        var cursor = 0;
        foreach (var (start, end) in spans)
        {
            if (cursor == 0 || start >= cursor)
                sanitized.Append(message.AsSpan(cursor, start - cursor)).Append(RedactedPlaceholder);

            cursor = Math.Max(cursor, end);
        }

        return sanitized.Append(message.AsSpan(cursor)).ToString();
    }

    public async Task<LlmCompletionResult> StreamCompletionAsync(
        AgentLlmOptions options,
        IReadOnlyList<AgentMessage> messages,
        IReadOnlyList<AgentToolDefinition> tools,
        Action<string>? onTextDelta,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(tools);
        using var network = ClientNetworkAccess.BeginRequest(cancellationToken);
        var networkToken = network.Token;

        var endpointUri = BuildChatCompletionsUri(options.BaseUrl)
            ?? throw new InvalidOperationException("Invalid OpenAI-compatible Base URL.");

        var model = (options.Model ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException("Agent model name is required.");

        var rawApiKey = options.ApiKey ?? string.Empty;
        var trimmedApiKey = rawApiKey.Trim();
        var reasoningEffort = MapReasoningEffort(options.ThinkingLevel);

        try
        {
            var payload = BuildRequestJson(model, messages, tools, reasoningEffort);
            using var response = await SendAsync(endpointUri, trimmedApiKey, payload, networkToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode &&
                response.StatusCode == HttpStatusCode.BadRequest &&
                reasoningEffort is not null)
            {
                var errorBody = await response.Content.ReadAsStringAsync(networkToken).ConfigureAwait(false);
                if (ShouldRetryWithoutReasoningEffort(errorBody))
                {
                    var retryPayload = BuildRequestJson(model, messages, tools, reasoningEffort: null);
                    using var retryResponse = await SendAsync(endpointUri, trimmedApiKey, retryPayload, networkToken).ConfigureAwait(false);
                    return await ParseResponseAsync(retryResponse, onTextDelta, networkToken).ConfigureAwait(false);
                }

                throw new InvalidOperationException(
                    FormatHttpError(response.StatusCode, response.ReasonPhrase, errorBody));
            }

            return await ParseResponseAsync(response, onTextDelta, networkToken).ConfigureAwait(false);
        }
        catch (Exception) when (networkToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new OperationCanceledException(networkToken);
        }
        catch (Exception ex)
        {
            // The original exception may also expose credentials in its message or inner exceptions.
            var sanitized = SanitizeErrorText(ex.Message, rawApiKey, trimmedApiKey);
            throw new InvalidOperationException(sanitized.Length > 256 ? $"{sanitized[..253]}..." : sanitized);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        Uri endpointUri,
        string trimmedApiKey,
        string payloadJson,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var request = new HttpRequestMessage(HttpMethod.Post, endpointUri)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        if (!string.IsNullOrWhiteSpace(trimmedApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", trimmedApiKey);

        return await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<LlmCompletionResult> ParseResponseAsync(
        HttpResponseMessage response,
        Action<string>? onTextDelta,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException(
                FormatHttpError(response.StatusCode, response.ReasonPhrase, errorBody));
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase) ||
            mediaType?.EndsWith("+json", StringComparison.OrdinalIgnoreCase) == true)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseNonStreamingJson(body, onTextDelta, cancellationToken);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var content = new StringBuilder();
        var toolCalls = new SortedDictionary<int, ToolCallAccumulator>();
        var eventData = new StringBuilder();
        string? finishReason = null;
        var sawSseField = false;

        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null || line.Length == 0)
            {
                if (eventData.Length > 0)
                {
                    var data = eventData.ToString().Trim();
                    eventData.Clear();
                    if (data == "[DONE]")
                        break;

                    if (data.Length > 0)
                    {
                        finishReason = AppendCompletionChunk(data, content, toolCalls, onTextDelta)
                            ?? finishReason;
                    }
                }

                if (line is not null)
                    continue;
                if (finishReason is not null)
                    break;

                throw new InvalidOperationException("The completion stream ended before a final event.");
            }

            // Some compatible endpoints omit or mislabel the JSON content type.
            if (!sawSseField && line.TrimStart().StartsWith('{'))
            {
                var rest = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                return ParseNonStreamingJson(line + "\n" + rest, onTextDelta, cancellationToken);
            }

            if (line.StartsWith("data:", StringComparison.Ordinal) || line == "data")
            {
                sawSseField = true;
                var value = line.Length > 4 ? line.AsSpan(5) : ReadOnlySpan<char>.Empty;
                if (!value.IsEmpty && value[0] == ' ')
                    value = value[1..];

                eventData.Append(value).Append('\n');
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return BuildCompletion(content, toolCalls, finishReason);
    }

    private static string? AppendCompletionChunk(
        string json,
        StringBuilder content,
        SortedDictionary<int, ToolCallAccumulator> toolCalls,
        Action<string>? onTextDelta)
    {
        using var document = JsonDocument.Parse(json);
        var choice = GetFirstChoice(document.RootElement);
        if (choice.ValueKind == JsonValueKind.Undefined)
            return null;

        if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
            AppendMessage(delta, streamed: true, content, toolCalls, onTextDelta);
        else if (choice.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
            AppendMessage(message, streamed: false, content, toolCalls, onTextDelta);

        return GetStringProperty(choice, "finish_reason");
    }

    private static LlmCompletionResult ParseNonStreamingJson(
        string json,
        Action<string>? onTextDelta,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var document = JsonDocument.Parse(json);
        var choice = GetFirstChoice(document.RootElement);
        if (choice.ValueKind == JsonValueKind.Undefined ||
            !choice.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("The completion response did not contain an assistant message.");
        }

        var content = new StringBuilder();
        var toolCalls = new SortedDictionary<int, ToolCallAccumulator>();
        AppendMessage(message, streamed: false, content, toolCalls, onTextDelta);
        cancellationToken.ThrowIfCancellationRequested();
        return BuildCompletion(content, toolCalls, GetStringProperty(choice, "finish_reason"));
    }

    private static JsonElement GetFirstChoice(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The completion response must be a JSON object.");

        if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
            throw new InvalidOperationException(ExtractErrorMessageFromElement(error) ?? error.ToString());

        if (!root.TryGetProperty("choices", out var choices))
            return default;
        if (choices.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("The completion choices must be a JSON array.");
        if (choices.GetArrayLength() == 0)
            return default;

        var choice = choices[0];
        if (choice.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("The completion choice must be a JSON object.");
        return choice;
    }

    private static void AppendMessage(
        JsonElement message,
        bool streamed,
        StringBuilder content,
        SortedDictionary<int, ToolCallAccumulator> toolCalls,
        Action<string>? onTextDelta)
    {
        var text = GetStringProperty(message, "content");
        if (!string.IsNullOrEmpty(text))
        {
            content.Append(text);
            onTextDelta?.Invoke(text);
        }

        if (!message.TryGetProperty("tool_calls", out var calls) || calls.ValueKind == JsonValueKind.Null)
            return;
        if (calls.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("Tool calls must be a JSON array.");

        if (!streamed && calls.GetArrayLength() > 0 && toolCalls.Count > 0)
            throw new InvalidOperationException("A full tool call message followed earlier tool call deltas.");

        var position = 0;
        foreach (var call in calls.EnumerateArray())
        {
            if (call.ValueKind != JsonValueKind.Object ||
                (call.TryGetProperty("type", out var type) &&
                 type.ValueKind != JsonValueKind.Null && GetStringProperty(call, "type") != "function"))
            {
                throw new InvalidOperationException("The model returned an invalid function tool call.");
            }

            var index = position++;
            if (streamed)
            {
                if (call.TryGetProperty("index", out var indexElement))
                {
                    if (indexElement.ValueKind != JsonValueKind.Number ||
                        !indexElement.TryGetInt32(out index) || index < 0)
                    {
                        throw new InvalidOperationException("A tool call delta had an invalid index.");
                    }
                }
                else if (calls.GetArrayLength() > 1 || (toolCalls.Count > 0 && !toolCalls.ContainsKey(0)) ||
                         toolCalls.Count > 1)
                {
                    throw new InvalidOperationException("A tool call delta was missing its index.");
                }
            }

            if (!toolCalls.TryGetValue(index, out var accumulator))
            {
                accumulator = new ToolCallAccumulator(index);
                toolCalls.Add(index, accumulator);
            }

            var id = GetStringProperty(call, "id");
            if (!string.IsNullOrWhiteSpace(id))
            {
                if (accumulator.Id is not null && accumulator.Id != id)
                    throw new InvalidOperationException("The ID of a streamed tool call changed.");
                accumulator.Id = id;
            }

            if (!call.TryGetProperty("function", out var function) || function.ValueKind == JsonValueKind.Null)
                continue;
            if (function.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("The tool call function must be a JSON object.");

            accumulator.NameBuilder.Append(GetStringProperty(function, "name"));
            if (function.TryGetProperty("arguments", out var arguments) && arguments.ValueKind != JsonValueKind.Null)
            {
                if (arguments.ValueKind != JsonValueKind.String)
                    throw new InvalidOperationException("Tool call arguments must be encoded as a JSON string.");
                accumulator.ArgumentsBuilder.Append(arguments.GetString());
            }
        }
    }

    private static string? GetStringProperty(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static LlmCompletionResult BuildCompletion(
        StringBuilder content,
        SortedDictionary<int, ToolCallAccumulator> toolCalls,
        string? finishReason)
    {
        if (toolCalls.Count > 0 && finishReason is "length" or "content_filter")
            throw new InvalidOperationException("The model stopped before completing its tool calls.");

        var calls = toolCalls.Values.Select(accumulator => accumulator.ToToolCall()).ToArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (calls.Any(call => string.IsNullOrWhiteSpace(call.Name) || !ids.Add(call.Id)))
            throw new InvalidOperationException("The model returned an incomplete or duplicate tool call.");

        return new LlmCompletionResult(content.ToString(), calls);
    }
    private static string BuildRequestJson(
        string model,
        IReadOnlyList<AgentMessage> messages,
        IReadOnlyList<AgentToolDefinition> tools,
        string? reasoningEffort)
    {
        var root = new JsonObject
        {
            ["model"] = model,
            ["stream"] = true
        };

        if (!string.IsNullOrWhiteSpace(reasoningEffort))
            root["reasoning_effort"] = reasoningEffort;

        var msgArray = new JsonArray();
        foreach (var msg in messages)
        {
            var msgObj = new JsonObject
            {
                ["role"] = msg.Role
            };

            if (string.Equals(msg.Role, "assistant", StringComparison.Ordinal) &&
                msg.ToolCalls is { Count: > 0 })
            {
                msgObj["content"] = string.IsNullOrEmpty(msg.Content) ? null : msg.Content;
                var tcArray = new JsonArray();
                foreach (var tc in msg.ToolCalls)
                {
                    tcArray.Add(new JsonObject
                    {
                        ["id"] = tc.Id,
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = AgentToolGateway.ToWireToolName(tc.Name),
                            ["arguments"] = tc.ArgumentsJson ?? string.Empty
                        }
                    });
                }
                msgObj["tool_calls"] = tcArray;
            }
            else if (string.Equals(msg.Role, "tool", StringComparison.Ordinal))
            {
                msgObj["tool_call_id"] = msg.ToolCallId ?? string.Empty;
                msgObj["content"] = msg.Content ?? "{}";
            }
            else
            {
                msgObj["content"] = msg.Content ?? string.Empty;
            }

            msgArray.Add(msgObj);
        }
        root["messages"] = msgArray;

        if (tools.Count > 0)
        {
            var toolArray = new JsonArray();
            foreach (var tool in tools)
            {
                toolArray.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = AgentToolGateway.ToWireToolName(tool.Name),
                        ["description"] = tool.Description,
                        ["parameters"] = AgentToolGateway.NormalizeParametersSchema(tool.InputSchema)
                    }
                });
            }

            root["tools"] = toolArray;
            root["tool_choice"] = "auto";
        }

        return root.ToJsonString();
    }

    private static string? MapReasoningEffort(string? thinkingLevel)
    {
        var normalized = (thinkingLevel ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "minimal" => "minimal",
            "low" => "low",
            "medium" => "medium",
            "high" => "high",
            "xhigh" or "max" => "high",
            _ => null
        };
    }

    private static bool ShouldRetryWithoutReasoningEffort(string? responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
            return false;

        try
        {
            using var document = JsonDocument.Parse(responseBody);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.Object &&
                GetStringProperty(error, "param") is { Length: > 0 } parameter)
            {
                return parameter.Equals("reasoning_effort", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (JsonException)
        {
            // Some providers report unsupported parameters in a plain-text body.
        }

        var message = TryExtractApiErrorMessage(responseBody) ?? responseBody;
        return message.Contains("reasoning_effort", StringComparison.OrdinalIgnoreCase) &&
               (message.Contains("unsupported", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("not supported", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("does not support", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("unknown", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("unrecognized", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("not allowed", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("unexpected", StringComparison.OrdinalIgnoreCase));
    }

    private static string FormatHttpError(
        HttpStatusCode statusCode,
        string? reasonPhrase,
        string? responseBody)
    {
        var apiError = TryExtractApiErrorMessage(responseBody);
        var statusText = string.IsNullOrWhiteSpace(reasonPhrase)
            ? $"HTTP {(int)statusCode}"
            : $"HTTP {(int)statusCode} {reasonPhrase}";

        return string.IsNullOrWhiteSpace(apiError)
            ? statusText
            : $"{statusText}: {apiError}";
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

            if (doc.RootElement.TryGetProperty("error", out var err))
                return ExtractErrorMessageFromElement(err);

            if (doc.RootElement.TryGetProperty("message", out var msg) &&
                msg.ValueKind == JsonValueKind.String)
            {
                return msg.GetString()?.Trim();
            }
        }
        catch (JsonException)
        {
            // Ignore non-JSON bodies.
        }

        return null;
    }

    private static string? ExtractErrorMessageFromElement(JsonElement errorElement)
    {
        if (errorElement.ValueKind == JsonValueKind.String)
            return errorElement.GetString()?.Trim();

        if (errorElement.ValueKind == JsonValueKind.Object &&
            errorElement.TryGetProperty("message", out var msgElem) &&
            msgElem.ValueKind == JsonValueKind.String)
        {
            return msgElem.GetString()?.Trim();
        }

        return null;
    }

    private sealed class ToolCallAccumulator(int index)
    {
        public string? Id { get; set; }
        public StringBuilder NameBuilder { get; } = new();
        public StringBuilder ArgumentsBuilder { get; } = new();

        public AgentToolCall ToToolCall()
        {
            var id = string.IsNullOrWhiteSpace(Id) ? $"call_{index}_{Guid.NewGuid():N}" : Id;
            return new AgentToolCall(id, NameBuilder.ToString().Trim(), ArgumentsBuilder.ToString());
        }
    }

    [GeneratedRegex(BearerTokenExpression + "|" + PrefixedKeyExpression, CredentialRegexOptions)]
    private static partial Regex CredentialPattern();
}
