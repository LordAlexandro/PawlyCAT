using System.Text.Encodings.Web;
using System.Text.Json;
using PawlyCAT.Core.Commands;

namespace PawlyCAT.Core.Agent;

/// <summary>
/// Evaluates tool execution against PawlyCAT's 4-tier authorization model and enforces
/// the external MCP privilege ceiling (external MCP can never exceed built-in PawlyAgent).
/// </summary>
public sealed class AgentPermissionGate
{
    private static readonly JsonSerializerOptions FormattedJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly HashSet<string> LowRiskWriteCommands = new(StringComparer.Ordinal)
    {
        "project.create",
        "document.import",
        "document.import_txt",
        "segment.update",
        "segment.confirm",
        "tm.upsert",
        "tb.upsert",
        "tm.library.create",
        "tm.library.update",
        "tm.library.import",
        "tb.library.create",
        "tb.library.update",
        "tb.library.import"
    };

    public static AgentToolRiskLevel ClassifyCommandRisk(string commandName, CommandPermission permission)
    {
        if (permission == CommandPermission.Read)
            return AgentToolRiskLevel.Read;

        return LowRiskWriteCommands.Contains(commandName)
            ? AgentToolRiskLevel.LowRiskWrite
            : AgentToolRiskLevel.HighRiskWrite;
    }

    public static string FormatInputJson(string? rawInputJson)
    {
        var candidate = string.IsNullOrWhiteSpace(rawInputJson) ? "{}" : rawInputJson.Trim();
        try
        {
            using var doc = JsonDocument.Parse(candidate);
            return JsonSerializer.Serialize(doc.RootElement, FormattedJsonOptions);
        }
        catch (JsonException)
        {
            return candidate;
        }
    }

    public static AgentAuthorizationLevel ResolveEffectiveLevel(
        AgentCallerScope callerScope,
        AgentAuthorizationLevel builtInLevel,
        AgentAuthorizationLevel? externalMcpMaxLevel = null)
    {
        if (callerScope != AgentCallerScope.ExternalMcp)
            return builtInLevel;

        var cap = externalMcpMaxLevel ?? builtInLevel;
        return (AgentAuthorizationLevel)Math.Min((int)builtInLevel, (int)cap);
    }

    public async Task<AgentPermissionDecision> EvaluateAsync(
        AgentToolDefinition tool,
        string rawInputJson,
        AgentCallerScope callerScope,
        AgentAuthorizationLevel builtInLevel,
        AgentAuthorizationLevel? externalMcpMaxLevel,
        Func<AgentApprovalContext, CancellationToken, Task<bool>>? manualApprovalHandler,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tool);
        cancellationToken.ThrowIfCancellationRequested();
        if (!AgentToolGateway.IsJsonObject(rawInputJson))
            return AgentPermissionDecision.Deny("validation_error", "Tool arguments must be a valid JSON object.");

        return await EvaluateValidatedAsync(
            tool, rawInputJson, callerScope, builtInLevel, externalMcpMaxLevel,
            manualApprovalHandler, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<AgentPermissionDecision> EvaluateValidatedAsync(
        AgentToolDefinition tool,
        string rawInputJson,
        AgentCallerScope callerScope,
        AgentAuthorizationLevel builtInLevel,
        AgentAuthorizationLevel? externalMcpMaxLevel,
        Func<AgentApprovalContext, CancellationToken, Task<bool>>? manualApprovalHandler,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (callerScope == AgentCallerScope.ExternalMcp && !tool.AllowExternalMcp)
        {
            return AgentPermissionDecision.Deny(
                "permission_denied",
                $"Tool '{tool.Name}' is not exposed to external MCP clients.");
        }

        if (tool.Permission == CommandPermission.Read && tool.RiskLevel == AgentToolRiskLevel.Read)
            return AgentPermissionDecision.Allow();

        if (tool.Permission != CommandPermission.Write)
        {
            return AgentPermissionDecision.Deny(
                "permission_denied",
                $"Unsupported permission '{tool.Permission}' for tool '{tool.Name}'.");
        }

        var effectiveLevel = ResolveEffectiveLevel(callerScope, builtInLevel, externalMcpMaxLevel);

        switch (effectiveLevel)
        {
            case AgentAuthorizationLevel.DenyAll:
                return AgentPermissionDecision.Deny(
                    "permission_denied",
                    $"Write tool '{tool.Name}' was blocked because authorization is set to DenyAll.");

            case AgentAuthorizationLevel.FullAccess:
                return AgentPermissionDecision.Allow();

            case AgentAuthorizationLevel.SmartApproval:
                if (tool.RiskLevel == AgentToolRiskLevel.LowRiskWrite)
                    return AgentPermissionDecision.Allow();
                break;

            case AgentAuthorizationLevel.ManualApproval:
                break;

            default:
                return AgentPermissionDecision.Deny(
                    "permission_denied",
                    $"Unknown authorization level '{effectiveLevel}'.");
        }

        if (manualApprovalHandler is null)
        {
            return AgentPermissionDecision.Deny(
                "permission_denied",
                $"Manual approval is required for '{tool.Name}', but no active approval host is available.",
                requiredManualApproval: true);
        }

        var formatted = FormatInputJson(rawInputJson);
        var context = new AgentApprovalContext(
            tool.Name,
            rawInputJson,
            formatted,
            tool.RiskLevel,
            callerScope);

        bool approved;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            approved = await manualApprovalHandler(context, cancellationToken)
                .WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            approved = false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return approved
            ? AgentPermissionDecision.Allow(requiredManualApproval: true)
            : AgentPermissionDecision.Deny(
                "permission_denied",
                $"Host approval for '{tool.Name}' was denied or unavailable.",
                requiredManualApproval: true);
    }
}
