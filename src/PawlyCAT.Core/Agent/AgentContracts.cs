using System.Text.Json;
using System.Text.Json.Nodes;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Documents;

namespace PawlyCAT.Core.Agent;

public enum AgentAuthorizationLevel
{
    DenyAll = 0,
    ManualApproval = 1,
    SmartApproval = 2,
    FullAccess = 3
}

public enum AgentCallerScope
{
    BuiltInGlobal = 0,
    BuiltInWorkspace = 1,
    ExternalMcp = 2
}

public enum AgentToolRiskLevel
{
    Read = 0,
    LowRiskWrite = 1,
    HighRiskWrite = 2
}

public sealed record AgentToolDefinition(
    string Name,
    string Description,
    CommandPermission Permission,
    AgentToolRiskLevel RiskLevel,
    JsonNode InputSchema,
    bool AllowExternalMcp = true);

public sealed record AgentLlmOptions(
    string BaseUrl,
    string ApiKey,
    string Model,
    string ThinkingLevel = "off",
    int MaxToolRounds = 12);

public sealed record AgentToolCall(
    string Id,
    string Name,
    string ArgumentsJson);

public sealed record AgentMessage(
    string Role,
    string? Content,
    string? ToolCallId = null,
    string? ToolName = null,
    IReadOnlyList<AgentToolCall>? ToolCalls = null);

public sealed record AgentApprovalContext(
    string ToolName,
    string RawInputJson,
    string FormattedInputJson,
    AgentToolRiskLevel RiskLevel,
    AgentCallerScope CallerScope);

public sealed record AgentPermissionDecision(
    bool Allowed,
    string? DenialCode = null,
    string? DenialMessage = null,
    bool RequiredManualApproval = false)
{
    public static AgentPermissionDecision Allow(bool requiredManualApproval = false) =>
        new(true, null, null, requiredManualApproval);

    public static AgentPermissionDecision Deny(string code, string message, bool requiredManualApproval = false) =>
        new(false, code, message, requiredManualApproval);
}

public sealed record AgentToolExecutionUpdate(
    string ToolCallId,
    string ToolName,
    bool IsCompleted,
    bool IsError,
    string? ResultSummary);

public sealed record AgentOfficeTagVisibility(
    bool HideDocxTags = true,
    bool HideXlsxTags = true,
    bool HidePptxTags = true,
    bool HideMarkdownTags = true,
    bool HideHtmlTags = true,
    IReadOnlyDictionary<string, bool>? HiddenFormats = null,
    bool DefaultHideOtherTaggedFormats = true)
{
    public static AgentOfficeTagVisibility AllHidden { get; } = new(true, true, true, true, true, DefaultHideOtherTaggedFormats: true);
    public static AgentOfficeTagVisibility AllVisible { get; } = new(false, false, false, false, false, DefaultHideOtherTaggedFormats: false);

    public bool ShouldHideTags(string? format)
    {
        var normalized = DocumentCodecRegistry.NormalizeFormat(format);
        if (normalized is null || !DocumentCodecRegistry.SupportsInlineTags(normalized))
            return false;
        if (HiddenFormats is not null && HiddenFormats.TryGetValue(normalized, out var custom))
            return custom;

        return normalized switch
        {
            "docx" => HideDocxTags,
            "xlsx" => HideXlsxTags,
            "pptx" => HidePptxTags,
            "md" => HideMarkdownTags,
            "html" => HideHtmlTags,
            _ => DefaultHideOtherTaggedFormats
        };
    }

    public bool HideAnyOfficeTags => HideDocxTags || HideXlsxTags || HidePptxTags || HideMarkdownTags || HideHtmlTags
        || DefaultHideOtherTaggedFormats || HiddenFormats?.Values.Any(v => v) == true;
}

public sealed record AgentTurnContext(
    string SessionId,
    AgentCallerScope CallerScope,
    string? ProjectId = null,
    string? ProjectName = null,
    string? DocumentId = null,
    string? DocumentName = null,
    string? DocumentFormat = null,
    AgentOfficeTagVisibility? OfficeTagVisibility = null);

public sealed class AgentTurnCallbacks
{
    public Action<string>? OnTextDelta { get; init; }
    public Action<AgentToolExecutionUpdate>? OnToolExecution { get; init; }
    public Func<AgentApprovalContext, CancellationToken, Task<bool>>? RequestManualApprovalAsync { get; init; }
}

public sealed record AgentTurnResult(
    bool Success,
    string AssistantText,
    int ToolCallCount,
    string? ErrorMessage = null,
    bool WasAborted = false);

public interface IAgentToolProvider
{
    IReadOnlyList<AgentToolDefinition> GetTools();
    Task<CommandResult<JsonElement?>> ExecuteAsync(string toolName, string inputJson, CancellationToken cancellationToken = default);
}

public sealed record LlmCompletionResult(
    string Content,
    IReadOnlyList<AgentToolCall> ToolCalls);

public interface ILlmClient
{
    Task<LlmCompletionResult> StreamCompletionAsync(
        AgentLlmOptions options,
        IReadOnlyList<AgentMessage> messages,
        IReadOnlyList<AgentToolDefinition> tools,
        Action<string>? onTextDelta,
        CancellationToken cancellationToken = default);
}
