using System.Text.Json;
using System.Text.Json.Nodes;
using PawlyCAT.Core.Commands;
using PawlyCAT.Core.Storage;

namespace PawlyCAT.Core.Agent;

/// <summary>
/// Unified tool registry and execution gateway shared by built-in PawlyAgent and
/// external MCP callers. Enforces schema normalization, wire-name mapping, and
/// <see cref="AgentPermissionGate"/> checks.
/// </summary>
public sealed class AgentToolGateway
{
    private readonly CommandRegistry _commandRegistry;
    private readonly DocumentStore? _documentStore;
    private readonly AgentPermissionGate _permissionGate;
    private readonly IReadOnlyList<AgentToolDefinition> _allTools;
    private readonly Dictionary<string, ToolRegistration> _byCanonicalName;
    private readonly Dictionary<string, string> _canonicalNameByWireName;

    public AgentToolGateway(
        PawlyCATRuntime runtime,
        IEnumerable<IAgentToolProvider>? additionalProviders = null,
        AgentPermissionGate? permissionGate = null)
        : this(
            (runtime ?? throw new ArgumentNullException(nameof(runtime))).Commands,
            additionalProviders,
            permissionGate)
    {
        _documentStore = runtime.DocumentStore;
    }

    public AgentToolGateway(
        CommandRegistry commandRegistry,
        IEnumerable<IAgentToolProvider>? additionalProviders = null,
        AgentPermissionGate? permissionGate = null)
    {
        _commandRegistry = commandRegistry ?? throw new ArgumentNullException(nameof(commandRegistry));
        _permissionGate = permissionGate ?? new AgentPermissionGate();

        var byCanonical = new Dictionary<string, ToolRegistration>(StringComparer.Ordinal);
        var all = new List<AgentToolDefinition>();

        foreach (var definition in _commandRegistry.ExportAgentDefinitions())
        {
            var tool = new AgentToolDefinition(
                Name: definition.Name,
                Description: BuildCommandDescription(definition),
                Permission: definition.Permission,
                RiskLevel: AgentPermissionGate.ClassifyCommandRisk(definition.Name, definition.Permission),
                InputSchema: NormalizeParametersSchema(definition.InputSchema),
                AllowExternalMcp: true);

            if (byCanonical.TryAdd(tool.Name, new ToolRegistration(tool, null)))
                all.Add(tool);
        }

        foreach (var provider in additionalProviders ?? [])
        {
            foreach (var rawTool in provider.GetTools())
            {
                var normalizedTool = rawTool with
                {
                    InputSchema = NormalizeParametersSchema(rawTool.InputSchema)
                };

                if (!byCanonical.TryAdd(normalizedTool.Name, new ToolRegistration(normalizedTool, provider)))
                    throw new InvalidOperationException($"Duplicate agent tool name '{normalizedTool.Name}'.");

                all.Add(normalizedTool);
            }
        }

        _canonicalNameByWireName = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tool in all)
        {
            var wireName = ToWireToolName(tool.Name);
            if (wireName.Length is 0 or > 64 ||
                wireName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            {
                throw new InvalidOperationException($"Invalid agent tool name '{tool.Name}'.");
            }

            if (!_canonicalNameByWireName.TryAdd(wireName, tool.Name))
            {
                throw new InvalidOperationException(
                    $"Agent tools '{_canonicalNameByWireName[wireName]}' and '{tool.Name}' share wire name '{wireName}'.");
            }
        }

        _allTools = all.AsReadOnly();
        _byCanonicalName = byCanonical;
    }

    public static string ToWireToolName(string canonicalName)
    {
        if (string.IsNullOrWhiteSpace(canonicalName))
            return string.Empty;

        return canonicalName.Replace(".", "__", StringComparison.Ordinal);
    }

    public string? ResolveCanonicalToolName(string? wireOrCanonicalName)
    {
        if (string.IsNullOrWhiteSpace(wireOrCanonicalName))
            return null;

        var trimmed = wireOrCanonicalName.Trim();
        if (_byCanonicalName.ContainsKey(trimmed))
            return trimmed;

        return _canonicalNameByWireName.GetValueOrDefault(trimmed);
    }

    public IReadOnlyList<AgentToolDefinition> GetTools(AgentCallerScope callerScope)
    {
        if (callerScope != AgentCallerScope.ExternalMcp)
            return _allTools;

        return _allTools.Where(t => t.AllowExternalMcp).ToArray();
    }

    public bool TryGetTool(string wireOrCanonicalName, out AgentToolDefinition? tool)
    {
        var canonical = ResolveCanonicalToolName(wireOrCanonicalName);
        if (canonical is not null && _byCanonicalName.TryGetValue(canonical, out var reg))
        {
            tool = reg.Definition;
            return true;
        }

        tool = null;
        return false;
    }

    public Task<CommandResult<JsonElement?>> ExecuteToolAsync(
        string wireOrCanonicalName,
        string? rawArgumentsJson,
        AgentCallerScope callerScope,
        AgentAuthorizationLevel builtInLevel,
        AgentAuthorizationLevel? externalMcpMaxLevel = null,
        Func<AgentApprovalContext, CancellationToken, Task<bool>>? manualApprovalHandler = null,
        CancellationToken cancellationToken = default) =>
        ExecuteToolAsync(
            wireOrCanonicalName,
            rawArgumentsJson,
            callerScope,
            builtInLevel,
            externalMcpMaxLevel,
            manualApprovalHandler,
            officeTagVisibility: null,
            cancellationToken);

    public async Task<CommandResult<JsonElement?>> ExecuteToolAsync(
        string wireOrCanonicalName,
        string? rawArgumentsJson,
        AgentCallerScope callerScope,
        AgentAuthorizationLevel builtInLevel,
        AgentAuthorizationLevel? externalMcpMaxLevel,
        Func<AgentApprovalContext, CancellationToken, Task<bool>>? manualApprovalHandler,
        AgentOfficeTagVisibility? officeTagVisibility,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var canonicalName = ResolveCanonicalToolName(wireOrCanonicalName);
        if (canonicalName is null || !_byCanonicalName.TryGetValue(canonicalName, out var registration))
        {
            return CommandResult<JsonElement?>.Fail(
                "command_not_found",
                $"Unknown tool '{wireOrCanonicalName}'.");
        }

        if (rawArgumentsJson is null || !IsJsonObject(rawArgumentsJson))
        {
            return CommandResult<JsonElement?>.Fail(
                "validation_error",
                "Tool arguments must be a valid JSON object.");
        }

        var normalizedJson = rawArgumentsJson.Trim();
        var decision = await _permissionGate.EvaluateValidatedAsync(
            registration.Definition,
            normalizedJson,
            callerScope,
            builtInLevel,
            externalMcpMaxLevel,
            manualApprovalHandler,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (!decision.Allowed)
        {
            return CommandResult<JsonElement?>.Fail(
                decision.DenialCode ?? "permission_denied",
                decision.DenialMessage ?? "Permission denied.");
        }

        if (registration.Provider is null)
        {
            if (officeTagVisibility is not null && _documentStore is not null)
            {
                return await AgentOfficeTagAdapter
                    .ExecuteAsync(
                        _commandRegistry,
                        _documentStore,
                        registration.Definition.Name,
                        normalizedJson,
                        officeTagVisibility,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return await _commandRegistry
                .ExecuteJsonAsync(registration.Definition.Name, normalizedJson, cancellationToken)
                .ConfigureAwait(false);
        }

        return await registration.Provider
            .ExecuteAsync(registration.Definition.Name, normalizedJson, cancellationToken)
            .ConfigureAwait(false);
    }

    public static JsonNode NormalizeParametersSchema(JsonNode? schemaNode)
    {
        var obj = schemaNode is JsonObject schema ? (JsonObject)schema.DeepClone() : new JsonObject();
        obj.Remove("$schema");

        // The function arguments envelope is always an object. Nested schemas and
        // composition keywords still describe the constraints within that envelope.
        obj["type"] = "object";
        if (obj["properties"] is not JsonObject)
            obj["properties"] = new JsonObject();

        return obj;
    }

    internal static bool IsJsonObject(string? inputJson)
    {
        if (string.IsNullOrWhiteSpace(inputJson))
            return false;

        try
        {
            using var document = JsonDocument.Parse(inputJson);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string BuildCommandDescription(CommandDefinition definition)
    {
        var perm = definition.Permission == CommandPermission.Write ? "[Write]" : "[Read]";
        return string.IsNullOrWhiteSpace(definition.Description)
            ? $"{perm} {definition.Name}"
            : $"{perm} {definition.Description}";
    }

    private sealed record ToolRegistration(AgentToolDefinition Definition, IAgentToolProvider? Provider);
}
