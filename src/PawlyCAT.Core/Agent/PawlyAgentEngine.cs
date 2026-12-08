using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace PawlyCAT.Core.Agent;

/// <summary>
/// Pure .NET multi-session tool-calling agent engine for PawlyCAT.
/// Maintains isolated session histories, rolls back incomplete turns on abort/error,
/// and enforces <see cref="AgentToolGateway"/> + 4-tier authorization.
/// </summary>
public sealed class PawlyAgentEngine
{
    private const int DefaultMaxToolRounds = 12;

    private static readonly JsonSerializerOptions ResultSerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly ILlmClient _llmClient;
    private readonly AgentToolGateway _toolGateway;
    private readonly ConcurrentDictionary<string, Session> _sessions = new(StringComparer.Ordinal);

    public PawlyAgentEngine(ILlmClient llmClient, AgentToolGateway toolGateway)
    {
        _llmClient = llmClient ?? throw new ArgumentNullException(nameof(llmClient));
        _toolGateway = toolGateway ?? throw new ArgumentNullException(nameof(toolGateway));
    }

    public AgentToolGateway ToolGateway => _toolGateway;

    public void ClearSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return;

        if (_sessions.TryGetValue(sessionId, out var session))
        {
            lock (session)
            {
                session.Messages = [];
                session.Revision++;
            }
        }
    }

    public IReadOnlyList<AgentMessage> GetSessionMessages(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || !_sessions.TryGetValue(sessionId, out var session))
            return [];

        lock (session)
            return session.Messages;
    }

    public async Task<AgentTurnResult> RunTurnAsync(
        AgentTurnContext context,
        string userPrompt,
        AgentLlmOptions llmOptions,
        AgentAuthorizationLevel authorizationLevel,
        AgentTurnCallbacks? callbacks = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(llmOptions);

        if (string.IsNullOrWhiteSpace(context.SessionId))
            throw new ArgumentException("SessionId is required.", nameof(context));

        if (string.IsNullOrWhiteSpace(userPrompt))
            throw new ArgumentException("Prompt cannot be empty.", nameof(userPrompt));

        var session = _sessions.GetOrAdd(context.SessionId, _ => new Session());
        var entered = false;
        var totalToolCalls = 0;
        var finalAssistantText = new StringBuilder();
        try
        {
            await session.TurnLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            entered = true;

            List<AgentMessage> history;
            long revision;
            lock (session)
            {
                history = [.. session.Messages, new AgentMessage("user", userPrompt)];
                revision = session.Revision;
            }

            var tools = _toolGateway.GetTools(context.CallerScope);
            var maxRounds = llmOptions.MaxToolRounds > 0 ? llmOptions.MaxToolRounds : DefaultMaxToolRounds;

            for (var round = 0; round < maxRounds; round++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var promptMessages = BuildRequestMessages(context, authorizationLevel, history);
                var completion = await _llmClient.StreamCompletionAsync(
                    llmOptions,
                    promptMessages,
                    tools,
                    delta =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        callbacks?.OnTextDelta?.Invoke(delta);
                    },
                    cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.IsNullOrEmpty(completion.Content))
                {
                    if (finalAssistantText.Length > 0)
                        finalAssistantText.Append('\n');
                    finalAssistantText.Append(completion.Content);
                }

                if (completion.ToolCalls.Count == 0)
                {
                    history.Add(new AgentMessage("assistant", completion.Content));
                    lock (session)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        // A clear during this turn invalidates its pending history.
                        if (session.Revision == revision)
                            session.Messages = history.AsReadOnly();
                    }

                    return new AgentTurnResult(
                        Success: true,
                        AssistantText: finalAssistantText.ToString(),
                        ToolCallCount: totalToolCalls);
                }

                var toolIds = new HashSet<string>(StringComparer.Ordinal);
                var toolCalls = new List<AgentToolCall>(completion.ToolCalls.Count);
                foreach (var call in completion.ToolCalls)
                {
                    if (string.IsNullOrWhiteSpace(call.Id) || !toolIds.Add(call.Id) || string.IsNullOrWhiteSpace(call.Name))
                        throw new InvalidOperationException("The model returned an invalid or duplicate tool call.");

                    toolCalls.Add(call with { Name = _toolGateway.ResolveCanonicalToolName(call.Name) ?? call.Name });
                }

                history.Add(new AgentMessage("assistant", completion.Content, ToolCalls: toolCalls.AsReadOnly()));
                foreach (var toolCall in toolCalls)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    totalToolCalls++;

                    callbacks?.OnToolExecution?.Invoke(new AgentToolExecutionUpdate(
                        toolCall.Id,
                        toolCall.Name,
                        IsCompleted: false,
                        IsError: false,
                        ResultSummary: null));

                    var toolResult = await _toolGateway.ExecuteToolAsync(
                        toolCall.Name,
                        toolCall.ArgumentsJson,
                        context.CallerScope,
                        authorizationLevel,
                        externalMcpMaxLevel: null,
                        manualApprovalHandler: callbacks?.RequestManualApprovalAsync,
                        officeTagVisibility: context.OfficeTagVisibility,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();

                    var serializedResult = JsonSerializer.Serialize(toolResult, ResultSerializerOptions);
                    callbacks?.OnToolExecution?.Invoke(new AgentToolExecutionUpdate(
                        toolCall.Id,
                        toolCall.Name,
                        IsCompleted: true,
                        IsError: !toolResult.Success,
                        ResultSummary: BuildResultSummary(toolResult)));

                    history.Add(new AgentMessage(
                        Role: "tool",
                        Content: serializedResult,
                        ToolCallId: toolCall.Id,
                        ToolName: toolCall.Name));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new AgentTurnResult(
                Success: false,
                AssistantText: finalAssistantText.ToString(),
                ToolCallCount: totalToolCalls,
                ErrorMessage: $"Stopped after reaching the maximum tool round limit ({maxRounds}).");
        }
        catch (Exception ex)
        {
            // A tool or host callback may report failure concurrently with cancellation.
            var aborted = cancellationToken.IsCancellationRequested;
            return new AgentTurnResult(
                Success: false,
                AssistantText: finalAssistantText.ToString(),
                ToolCallCount: totalToolCalls,
                ErrorMessage: aborted ? "Run aborted." : OpenAiCompatibleLlmClient.SanitizeErrorText(ex.Message, llmOptions.ApiKey),
                WasAborted: aborted);
        }
        finally
        {
            if (entered)
                session.TurnLock.Release();
        }
    }

    private static IReadOnlyList<AgentMessage> BuildRequestMessages(
        AgentTurnContext context,
        AgentAuthorizationLevel authorizationLevel,
        List<AgentMessage> history)
    {
        var messages = new List<AgentMessage>
        {
            new("system", BuildSystemPrompt(context, authorizationLevel))
        };

        messages.AddRange(history);
        return messages;
    }

    private static string BuildSystemPrompt(
        AgentTurnContext context,
        AgentAuthorizationLevel authorizationLevel)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are PawlyAgent, the native AI assistant built into PawlyCAT (a desktop Computer-Assisted Translation workstation).");
        sb.AppendLine("Use the registered PawlyCAT tools to inspect and manage projects, documents, segments, Translation Memory (TM), and Term Base (TB) libraries.");
        sb.AppendLine("Never fabricate tool results, IDs, or database state. Respond concisely in the user's language.");

        if (context.CallerScope == AgentCallerScope.BuiltInWorkspace && !string.IsNullOrWhiteSpace(context.ProjectId))
        {
            sb.Append($"Current scope: Project workspace '{context.ProjectName ?? context.ProjectId}' (projectId={context.ProjectId})");
            if (!string.IsNullOrWhiteSpace(context.DocumentId))
                sb.Append($", active document '{context.DocumentName ?? context.DocumentId}' (documentId={context.DocumentId})");
            sb.AppendLine(".");
        }
        else
        {
            sb.AppendLine("Current scope: Global PawlyCAT workspace (cross-project management across all projects, documents, TM, and TB libraries).");
        }

        sb.Append("Current authorization level: ");
        sb.AppendLine(authorizationLevel switch
        {
            AgentAuthorizationLevel.DenyAll => "DenyAll (read-only; write tools are disabled).",
            AgentAuthorizationLevel.ManualApproval => "ManualApproval (all write tools require explicit user confirmation).",
            AgentAuthorizationLevel.SmartApproval => "SmartApproval (low-risk writes run automatically; high-risk writes like delete/export require user confirmation).",
            AgentAuthorizationLevel.FullAccess => "FullAccess (all registered read and write tools run automatically within PawlyCAT).",
            _ => authorizationLevel.ToString()
        });

        if (context.OfficeTagVisibility is { } vis)
        {
            var format = PawlyCAT.Core.Documents.DocumentCodecRegistry.NormalizeFormat(context.DocumentFormat);
            var isShowTagsFormattedDoc = PawlyCAT.Core.Documents.DocumentCodecRegistry.SupportsInlineTags(format)
                && !vis.ShouldHideTags(format);
            if (isShowTagsFormattedDoc)
            {
                sb.AppendLine("Format tags are currently shown for the active formatted document; preserve inline tags such as <g id=\"1\">, </g>, and <x id=\"1\"/> when updating tagged segments.");
            }
            else if (vis.ShouldHideTags(format) || (string.IsNullOrWhiteSpace(format) && vis.HideAnyOfficeTags))
            {
                sb.AppendLine("Inline formatting tags are managed automatically in the lower layer in hidden-tag mode. Read and write clean plain actual text only; do not emit <g> or <x> formatting tags.");
            }
        }

        return sb.ToString();
    }

    private static string BuildResultSummary(Commands.CommandResult<JsonElement?> result)
    {
        if (!result.Success)
        {
            var code = result.Error?.Code ?? "error";
            var msg = result.Error?.Message ?? "Command failed.";
            return Truncate($"{code}: {msg}", 180);
        }

        if (result.Data is null)
            return "ok";

        var raw = result.Data.Value.GetRawText();
        return Truncate(raw, 180);
    }

    private static string Truncate(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
            return text;

        return $"{text[..(maxLength - 3)]}...";
    }

    private sealed class Session
    {
        public SemaphoreSlim TurnLock { get; } = new(1, 1);
        public IReadOnlyList<AgentMessage> Messages { get; set; } = [];
        public long Revision { get; set; }
    }
}
