using System.Collections.Concurrent;
using System.Text.Json;
using PawlyCAT.Core;
using PawlyCAT.Core.Agent;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Services;

namespace PawlyCAT.Desktop.ViewModels;

public sealed record SegmentSuggestionOutcome(SegmentSuggestionResult? Result, string? ErrorMessage = null);

public sealed record AgentAuthorizationOption(
    AgentAuthorizationLevel Level,
    string Label,
    string Description);

public sealed record AgentTextDeltaEvent(string SessionId, string Delta);

public sealed record AgentToolExecutionEvent(
    string SessionId,
    string ToolCallId,
    string ToolName,
    bool IsCompleted,
    bool IsError,
    string? ResultSummary);

public sealed record AgentRunSettledEvent(
    string SessionId,
    bool WasAborted,
    string? ErrorMessage = null);

public sealed record AgentErrorEvent(
    string SessionId,
    string ErrorMessage);

public sealed record AgentWriteApprovalRequest(
    Guid RequestId,
    string Command,
    string RawInputJson,
    string FormattedInputJson,
    AgentToolRiskLevel RiskLevel,
    string? SessionId,
    DateTimeOffset RequestedAtUtc,
    DateTimeOffset ExpiresAtUtc);

public enum AgentWriteApprovalOutcome
{
    Approved = 0,
    DeniedByUser = 1,
    CancelledOrTimedOut = 2,
    DeniedNoActiveHost = 3,
    DeniedWindowClosed = 4,
    DeniedRuntimeStopped = 5
}

public sealed record AgentWriteApprovalResolutionEvent(
    AgentWriteApprovalRequest Request,
    bool Approved,
    AgentWriteApprovalOutcome Outcome,
    object? OwnerWorkspace = null);

public enum AgentRuntimeState
{
    Stopped = 0,
    Starting = 1,
    Ready = 2,
    Running = 3,
    Stopping = 4,
    Error = 5
}

/// <summary>
/// In-process native .NET PawlyAgent runtime service hosted by the desktop application.
/// Replaces the external Node/Pi subprocess while preserving fail-closed write approvals,
/// multi-session isolation, and IPC bridging.
/// </summary>
public sealed class AgentRuntimeService : IDisposable
{
    public const string GlobalSessionId = "global";
    private static readonly TimeSpan WriteApprovalTimeout = TimeSpan.FromMinutes(2);

    private readonly DesktopSettingsService _settingsService;
    private readonly AgentPermissionGate _permissionGate;
    private readonly AgentToolGateway _toolGateway;
    private readonly ILlmClient _llmClient;
    private readonly PawlyAgentEngine _engine;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeRuns = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _approvalTurnLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly object _approvalLock = new();
    private readonly List<ApprovalHostRegistration> _approvalHosts = [];

    private PendingApprovalState? _pendingApproval;
    private bool _disposed;

    public static AgentRuntimeService? Shared { get; private set; }

    public static IReadOnlyList<AgentAuthorizationOption> BuildAuthorizationOptions() =>
    [
        new(AgentAuthorizationLevel.DenyAll, Loc.T("Loc.AgentAuth.DenyAll"), Loc.T("Loc.AgentAuth.DenyAllDesc")),
        new(AgentAuthorizationLevel.ManualApproval, Loc.T("Loc.AgentAuth.ManualApproval"), Loc.T("Loc.AgentAuth.ManualApprovalDesc")),
        new(AgentAuthorizationLevel.SmartApproval, Loc.T("Loc.AgentAuth.SmartApproval"), Loc.T("Loc.AgentAuth.SmartApprovalDesc")),
        new(AgentAuthorizationLevel.FullAccess, Loc.T("Loc.AgentAuth.FullAccess"), Loc.T("Loc.AgentAuth.FullAccessDesc"))
    ];

    public static string GetAuthorizationLabel(AgentAuthorizationLevel level) => level switch
    {
        AgentAuthorizationLevel.DenyAll => Loc.T("Loc.AgentAuth.DenyAll"),
        AgentAuthorizationLevel.ManualApproval => Loc.T("Loc.AgentAuth.ManualApproval"),
        AgentAuthorizationLevel.SmartApproval => Loc.T("Loc.AgentAuth.SmartApproval"),
        AgentAuthorizationLevel.FullAccess => Loc.T("Loc.AgentAuth.FullAccess"),
        _ => Loc.T("Loc.AgentAuth.ManualApproval")
    };

    public static string GetAuthorizationDescription(AgentAuthorizationLevel level) => level switch
    {
        AgentAuthorizationLevel.DenyAll => Loc.T("Loc.AgentAuth.DenyAllDesc"),
        AgentAuthorizationLevel.ManualApproval => Loc.T("Loc.AgentAuth.ManualApprovalDesc"),
        AgentAuthorizationLevel.SmartApproval => Loc.T("Loc.AgentAuth.SmartApprovalDesc"),
        AgentAuthorizationLevel.FullAccess => Loc.T("Loc.AgentAuth.FullAccessDesc"),
        _ => Loc.T("Loc.AgentAuth.ManualApprovalDesc")
    };

    public AgentRuntimeState State { get; private set; } = AgentRuntimeState.Ready;
    public bool IsRunning => State is AgentRuntimeState.Starting or AgentRuntimeState.Ready or AgentRuntimeState.Running;
    public bool IsStreaming => !_activeRuns.IsEmpty;
    public string? LastError { get; private set; }
    public int RegisteredToolCount => _toolGateway.GetTools(AgentCallerScope.BuiltInGlobal).Count;
    public int ExternalMcpToolCount => _toolGateway.GetTools(AgentCallerScope.ExternalMcp).Count;
    public bool IsLlmConfigured =>
        OpenAiCompatibleLlmClient.NormalizeOpenAiApiBaseUrl(_settingsService.AgentBaseUrl) is not null &&
        !string.IsNullOrWhiteSpace(_settingsService.AgentModel);
    public bool IsConnectionVerified => _settingsService.IsAgentConnectionVerified;
    public bool IsReadyForChat => IsLlmConfigured && IsConnectionVerified && State == AgentRuntimeState.Ready;

    public AgentWriteApprovalRequest? PendingWriteApproval
    {
        get
        {
            lock (_approvalLock)
                return _pendingApproval?.Request;
        }
    }

    public event EventHandler<AgentRuntimeState>? StateChanged;
    public event EventHandler<AgentTextDeltaEvent>? TextDeltaReceived;
    public event EventHandler<AgentToolExecutionEvent>? ToolExecutionChanged;
    public event EventHandler<AgentWriteApprovalRequest?>? PendingWriteApprovalChanged;
    public event EventHandler<AgentWriteApprovalResolutionEvent>? WriteApprovalResolved;
    public event EventHandler<AgentRunSettledEvent>? RunSettled;
    public event EventHandler<AgentErrorEvent>? ErrorOccurred;

    public AgentRuntimeService(
        PawlyCATRuntime coreRuntime,
        DesktopSettingsService settingsService,
        ILlmClient? llmClient = null,
        bool setAsShared = true)
    {
        ArgumentNullException.ThrowIfNull(coreRuntime);
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));

        _permissionGate = new AgentPermissionGate();
        _toolGateway = new AgentToolGateway(coreRuntime, permissionGate: _permissionGate);
        _llmClient = llmClient ?? DesktopAiContentClient.Shared;
        _engine = new PawlyAgentEngine(_llmClient, _toolGateway);

        if (setAsShared)
            Shared = this;
    }

    public void RegisterApprovalHost(object host, object? workspace = null)
    {
        ArgumentNullException.ThrowIfNull(host);

        lock (_approvalLock)
        {
            PruneDeadApprovalHostsNoLock();
            if (_approvalHosts.Any(reg => reg.HostRef.TryGetTarget(out var existing) && ReferenceEquals(existing, host)))
                return;

            _approvalHosts.Add(new ApprovalHostRegistration
            {
                HostRef = new WeakReference<object>(host),
                WorkspaceRef = workspace is null ? null : new WeakReference<object>(workspace)
            });
        }
    }

    public void UnregisterApprovalHost(object host, bool denyIfOwnerOrLast = true)
    {
        if (host is null)
            return;

        var shouldDeny = false;
        lock (_approvalLock)
        {
            var removedGlobal = false;
            object? removedWorkspace = null;

            for (var i = _approvalHosts.Count - 1; i >= 0; i--)
            {
                if (!_approvalHosts[i].HostRef.TryGetTarget(out var existing) || ReferenceEquals(existing, host))
                {
                    if (ReferenceEquals(existing, host))
                    {
                        if (_approvalHosts[i].WorkspaceRef is null)
                            removedGlobal = true;
                        else if (_approvalHosts[i].WorkspaceRef!.TryGetTarget(out var ws))
                            removedWorkspace = ws;
                    }

                    _approvalHosts.RemoveAt(i);
                }
            }

            if (denyIfOwnerOrLast && _pendingApproval is not null)
            {
                if (_pendingApproval.OwnerWorkspaceRef is null)
                {
                    if (removedGlobal || !HasLiveApprovalHostNoLock(workspace: null))
                        shouldDeny = true;
                }
                else
                {
                    var pendingOwnerAlive = _pendingApproval.OwnerWorkspaceRef.TryGetTarget(out var pendingOwner);
                    var removedWasPendingOwner = pendingOwnerAlive &&
                                                 removedWorkspace is not null &&
                                                 ReferenceEquals(pendingOwner, removedWorkspace);
                    var pendingOwnerStillHasHost = pendingOwnerAlive &&
                                                   pendingOwner is not null &&
                                                   HasLiveApprovalHostNoLock(pendingOwner);

                    if (!pendingOwnerAlive || !pendingOwnerStillHasHost || removedWasPendingOwner || _approvalHosts.Count == 0)
                        shouldDeny = true;
                }
            }
        }

        if (shouldDeny)
            DenyPendingWriteApproval(AgentWriteApprovalOutcome.DeniedWindowClosed);
    }

    public void NotifyWorkspaceClosed(object? workspace)
    {
        if (workspace is null)
            return;

        var shouldDeny = false;
        lock (_approvalLock)
        {
            for (var i = _approvalHosts.Count - 1; i >= 0; i--)
            {
                if (!_approvalHosts[i].HostRef.TryGetTarget(out _) ||
                    (_approvalHosts[i].WorkspaceRef?.TryGetTarget(out var ws) == true && ReferenceEquals(ws, workspace)))
                {
                    _approvalHosts.RemoveAt(i);
                }
            }

            if (_pendingApproval?.OwnerWorkspaceRef is not null &&
                (!_pendingApproval.OwnerWorkspaceRef.TryGetTarget(out var pendingOwner) ||
                 ReferenceEquals(pendingOwner, workspace)))
            {
                shouldDeny = true;
            }
        }

        if (shouldDeny)
            DenyPendingWriteApproval(AgentWriteApprovalOutcome.DeniedWindowClosed);
    }

    public bool HasLiveApprovalHostForWorkspace(object? workspace)
    {
        lock (_approvalLock)
            return HasLiveApprovalHostNoLock(workspace);
    }

    public bool HasLiveGlobalApprovalHost()
    {
        lock (_approvalLock)
            return HasLiveApprovalHostNoLock(workspace: null);
    }

    public bool TryGetPendingApprovalOwnerWorkspace(Guid requestId, out object? ownerWorkspace)
    {
        lock (_approvalLock)
        {
            if (_pendingApproval is null || _pendingApproval.Request.RequestId != requestId)
            {
                ownerWorkspace = null;
                return false;
            }

            if (_pendingApproval.OwnerWorkspaceRef is null)
            {
                ownerWorkspace = null;
                return true;
            }

            if (_pendingApproval.OwnerWorkspaceRef.TryGetTarget(out ownerWorkspace))
                return true;

            ownerWorkspace = null;
            return false;
        }
    }

    public bool IsWriteApprovalOwnedBy(Guid requestId, object? workspace)
    {
        lock (_approvalLock)
        {
            if (_pendingApproval is null || _pendingApproval.Request.RequestId != requestId)
                return false;

            if (workspace is null)
                return _pendingApproval.OwnerWorkspaceRef is null;

            return _pendingApproval.OwnerWorkspaceRef is not null &&
                   _pendingApproval.OwnerWorkspaceRef.TryGetTarget(out var owner) &&
                   ReferenceEquals(owner, workspace);
        }
    }

    public AgentWriteApprovalRequest? GetPendingWriteApprovalForWorkspace(object? workspace)
    {
        if (workspace is null)
            return null;

        lock (_approvalLock)
        {
            if (_pendingApproval?.OwnerWorkspaceRef is not null &&
                _pendingApproval.OwnerWorkspaceRef.TryGetTarget(out var owner) &&
                ReferenceEquals(owner, workspace))
            {
                return _pendingApproval.Request;
            }

            return null;
        }
    }

    public AgentWriteApprovalRequest? GetPendingWriteApprovalForGlobal()
    {
        lock (_approvalLock)
        {
            return _pendingApproval is not null && _pendingApproval.OwnerWorkspaceRef is null
                ? _pendingApproval.Request
                : null;
        }
    }

    public bool ResolveWriteApproval(Guid requestId, bool approved, object? callerWorkspace = null)
    {
        PendingApprovalState? pending;
        lock (_approvalLock)
        {
            if (_pendingApproval is null || _pendingApproval.Request.RequestId != requestId)
                return false;

            if (callerWorkspace is null)
            {
                if (_pendingApproval.OwnerWorkspaceRef is not null)
                    return false;
            }
            else
            {
                if (_pendingApproval.OwnerWorkspaceRef is null ||
                    !_pendingApproval.OwnerWorkspaceRef.TryGetTarget(out var owner) ||
                    !ReferenceEquals(owner, callerWorkspace))
                {
                    return false;
                }
            }

            pending = _pendingApproval;
        }

        return FinishPendingApproval(
            pending.Request.RequestId,
            approved ? AgentWriteApprovalOutcome.Approved : AgentWriteApprovalOutcome.DeniedByUser);
    }

    public bool DenyPendingWriteApproval(AgentWriteApprovalOutcome outcome = AgentWriteApprovalOutcome.CancelledOrTimedOut)
    {
        PendingApprovalState? pending;
        lock (_approvalLock)
            pending = _pendingApproval;

        if (pending is null)
            return false;

        if (outcome == AgentWriteApprovalOutcome.Approved)
            outcome = AgentWriteApprovalOutcome.DeniedByUser;

        return FinishPendingApproval(pending.Request.RequestId, outcome);
    }

    /// <summary>
    /// Bridges <see cref="PawlyCAT.Core.Ipc.AgentIpcServer"/> write approvals through the
    /// unified 4-tier <see cref="AgentPermissionGate"/> and desktop approval UI.
    /// </summary>
    public async Task<bool> RequestWriteApprovalAsync(
        string command,
        string inputJson,
        CancellationToken cancellationToken)
    {
        if (_disposed || State == AgentRuntimeState.Stopped)
            return false;

        if (!_toolGateway.TryGetTool(command, out var tool) || tool is null)
            return false;

        var decision = await _permissionGate.EvaluateAsync(
            tool,
            inputJson,
            AgentCallerScope.BuiltInGlobal,
            _settingsService.AgentAuthorizationLevel,
            externalMcpMaxLevel: null,
            manualApprovalHandler: (approvalCtx, ct) =>
                RequestManualApprovalAsync(approvalCtx, sessionId: "ipc", ownerWorkspace: null, ct),
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return decision.Allowed;
    }

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        LastError = null;
        UpdateAggregateState();
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (_disposed)
            return;

        SetState(AgentRuntimeState.Stopping);
        await AbortRunAsync().ConfigureAwait(false);
        DenyPendingWriteApproval(AgentWriteApprovalOutcome.DeniedRuntimeStopped);
        SetState(AgentRuntimeState.Stopped);
    }

    public Task AbortRunAsync(string? sessionId = null)
    {
        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            if (_activeRuns.TryGetValue(sessionId, out var cts))
                CancelSafely(cts);
            return Task.CompletedTask;
        }

        foreach (var pair in _activeRuns)
            CancelSafely(pair.Value);

        return Task.CompletedTask;
    }

    public void ClearSession(string sessionId)
    {
        _engine.ClearSession(sessionId);
    }

    public async Task PromptAsync(
        string prompt,
        AgentTurnContext context,
        object? ownerWorkspace = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Prompt cannot be empty.", nameof(prompt));

        var rawBaseUrl = (_settingsService.AgentBaseUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(rawBaseUrl))
            throw new InvalidOperationException(Loc.T("Loc.AgentRuntime.Error.BaseUrlRequired"));

        if (OpenAiCompatibleLlmClient.NormalizeOpenAiApiBaseUrl(rawBaseUrl) is null)
            throw new InvalidOperationException(Loc.T("Loc.AgentRuntime.Error.BaseUrlInvalid"));

        var model = (_settingsService.AgentModel ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException(Loc.T("Loc.AgentRuntime.Error.ModelRequired"));

        if (State == AgentRuntimeState.Stopped)
            await StartAsync(cancellationToken).ConfigureAwait(false);

        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (!_activeRuns.TryAdd(context.SessionId, runCts))
            throw new InvalidOperationException("A response is already running in this session.");

        LastError = null;
        UpdateAggregateState();

        var llmOptions = new AgentLlmOptions(
            BaseUrl: rawBaseUrl,
            ApiKey: _settingsService.AgentApiKey ?? string.Empty,
            Model: model,
            ThinkingLevel: _settingsService.AgentThinkingLevel);

        var authLevel = _settingsService.AgentAuthorizationLevel;
        var callbacks = new AgentTurnCallbacks
        {
            OnTextDelta = delta => TextDeltaReceived?.Invoke(this, new AgentTextDeltaEvent(context.SessionId, delta)),
            OnToolExecution = update => ToolExecutionChanged?.Invoke(
                this,
                new AgentToolExecutionEvent(
                    context.SessionId,
                    update.ToolCallId,
                    update.ToolName,
                    update.IsCompleted,
                    update.IsError,
                    update.ResultSummary)),
            RequestManualApprovalAsync = (approvalCtx, ct) =>
                RequestManualApprovalAsync(approvalCtx, context.SessionId, ownerWorkspace, ct)
        };

        try
        {
            var result = await _engine.RunTurnAsync(
                context,
                prompt,
                llmOptions,
                authLevel,
                callbacks,
                runCts.Token).ConfigureAwait(false);

            if (!result.Success && !result.WasAborted)
            {
                var err = string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? "Agent request failed."
                    : result.ErrorMessage;
                LastError = err;
                ErrorOccurred?.Invoke(this, new AgentErrorEvent(context.SessionId, err));
            }

            RunSettled?.Invoke(this, new AgentRunSettledEvent(
                context.SessionId,
                result.WasAborted,
                result.Success ? null : result.ErrorMessage));
        }
        finally
        {
            _activeRuns.TryRemove(context.SessionId, out _);
            UpdateAggregateState();
        }
    }

    internal bool HasAutomaticSuggestionConsent => _llmClient is not DesktopAiContentClient client ||
        client.HasConfirmation(_settingsService.AgentBaseUrl, _settingsService.AgentModel);

    public async Task<SegmentSuggestionOutcome> GenerateSegmentSuggestionAsync(
        SegmentSuggestionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_disposed || !IsLlmConfigured || string.IsNullOrWhiteSpace(request.SourceText))
            return new SegmentSuggestionOutcome(null, null);

        var rawBaseUrl = (_settingsService.AgentBaseUrl ?? string.Empty).Trim();
        var model = (_settingsService.AgentModel ?? string.Empty).Trim();
        var llmOptions = new AgentLlmOptions(
            BaseUrl: rawBaseUrl,
            ApiKey: _settingsService.AgentApiKey ?? string.Empty,
            Model: model,
            ThinkingLevel: _settingsService.AgentThinkingLevel,
            MaxToolRounds: 1);

        var messages = SegmentSuggestionPromptBuilder.BuildMessages(request);
        Exception? lastException = null;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (attempt > 0)
            {
                try
                {
                    await Task.Delay(300, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return new SegmentSuggestionOutcome(null, null);
                }
            }

            try
            {
                var completion = await _llmClient.StreamCompletionAsync(
                    llmOptions,
                    messages,
                    Array.Empty<AgentToolDefinition>(),
                    onTextDelta: null,
                    cancellationToken).ConfigureAwait(false);

                if (SegmentSuggestionParser.TryParse(completion.Content, out var parsed) && parsed is not null)
                    return new SegmentSuggestionOutcome(parsed);

                if (TryParseLenientSuggestion(completion.Content, out var lenient) && lenient is not null)
                    return new SegmentSuggestionOutcome(lenient);

                lastException = new InvalidOperationException(Loc.T("Loc.FloatingAgent.EmptyResponseError"));
            }
            catch (OperationCanceledException)
            {
                return new SegmentSuggestionOutcome(null, null);
            }
            catch (DesktopAiConsentDeclinedException exception)
            {
                return new SegmentSuggestionOutcome(null, exception.Message);
            }
            catch (Exception ex)
            {
                lastException = ex;
            }
        }

        return new SegmentSuggestionOutcome(
            null,
            string.IsNullOrWhiteSpace(lastException?.Message)
                ? Loc.T("Loc.FloatingAgent.EmptyResponseError")
                : lastException.Message);
    }

    private static bool TryParseLenientSuggestion(string? rawContent, out SegmentSuggestionResult? result)
    {
        result = null;
        if (string.IsNullOrWhiteSpace(rawContent))
            return false;

        var stripped = StripMarkdownFences(rawContent);
        if (string.IsNullOrWhiteSpace(stripped))
            return false;

        var start = stripped.IndexOf('{');
        var end = stripped.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try
            {
                using var doc = JsonDocument.Parse(stripped.AsMemory(start, end - start + 1));
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var translation = ReadFirstNonEmptyString(
                        root,
                        "translation",
                        "suggested_translation",
                        "suggestedTranslation",
                        "target",
                        "text");
                    if (translation is not null)
                    {
                        var terms = new List<SuggestedTermItem>();
                        if (root.TryGetProperty("terms", out var termArray) && termArray.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var item in termArray.EnumerateArray())
                            {
                                if (item.ValueKind != JsonValueKind.Object)
                                    continue;
                                var source = ReadFirstNonEmptyString(item, "source", "sourceTerm", "source_term");
                                var target = ReadFirstNonEmptyString(item, "target", "targetTerm", "target_term");
                                if (source is null || target is null)
                                    continue;
                                if (terms.Any(t => StringComparer.OrdinalIgnoreCase.Equals(t.SourceTerm, source)
                                    && StringComparer.OrdinalIgnoreCase.Equals(t.TargetTerm, target)))
                                    continue;
                                terms.Add(new SuggestedTermItem(source, target, ReadFirstNonEmptyString(item, "note")));
                                if (terms.Count == 4)
                                    break;
                            }
                        }

                        var reason = ReadFirstNonEmptyString(root, "reason", "explanation", "note");
                        result = new SegmentSuggestionResult(translation, terms, reason);
                        return true;
                    }
                }
            }
            catch
            {
                // Do not leak malformed raw JSON objects into the UI as plain text.
                return false;
            }
        }

        if (stripped.StartsWith('{') && stripped.EndsWith('}'))
            return false;

        result = new SegmentSuggestionResult(stripped, [], null);
        return true;
    }

    private static string StripMarkdownFences(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
            return trimmed;

        var firstNewLine = trimmed.IndexOf('\n');
        if (firstNewLine < 0)
            return trimmed.Trim('`').Trim();

        var inner = trimmed[(firstNewLine + 1)..];
        var lastFence = inner.LastIndexOf("```", StringComparison.Ordinal);
        if (lastFence >= 0)
            inner = inner[..lastFence];

        return inner.Trim();
    }

    private static string? ReadFirstNonEmptyString(JsonElement obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (obj.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String)
            {
                var str = val.GetString()?.Trim();
                if (!string.IsNullOrEmpty(str))
                    return str;
            }
        }
        return null;
    }

    private async Task<bool> RequestManualApprovalAsync(
        AgentApprovalContext approvalContext,
        string? sessionId,
        object? ownerWorkspace,
        CancellationToken cancellationToken)
    {
        await _approvalTurnLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed || State == AgentRuntimeState.Stopped)
                return false;

            var now = DateTimeOffset.UtcNow;
            var request = new AgentWriteApprovalRequest(
                RequestId: Guid.NewGuid(),
                Command: approvalContext.ToolName,
                RawInputJson: approvalContext.RawInputJson,
                FormattedInputJson: approvalContext.FormattedInputJson,
                RiskLevel: approvalContext.RiskLevel,
                SessionId: sessionId,
                RequestedAtUtc: now,
                ExpiresAtUtc: now.Add(WriteApprovalTimeout));

            PendingApprovalState pending;
            lock (_approvalLock)
            {
                PruneDeadApprovalHostsNoLock();
                if (_disposed || State == AgentRuntimeState.Stopped || !HasLiveApprovalHostNoLock(ownerWorkspace))
                {
                    WriteApprovalResolved?.Invoke(
                        this,
                        new AgentWriteApprovalResolutionEvent(
                            request,
                            Approved: false,
                            AgentWriteApprovalOutcome.DeniedNoActiveHost,
                            ownerWorkspace));
                    return false;
                }

                pending = new PendingApprovalState
                {
                    Request = request,
                    OwnerWorkspaceRef = ownerWorkspace is null ? null : new WeakReference<object>(ownerWorkspace),
                    Completion = new TaskCompletionSource<AgentWriteApprovalOutcome>(TaskCreationOptions.RunContinuationsAsynchronously)
                };
                _pendingApproval = pending;
            }

            PendingWriteApprovalChanged?.Invoke(this, request);

            using var timeoutCts = new CancellationTokenSource(WriteApprovalTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            try
            {
                var outcome = await pending.Completion.Task.WaitAsync(linkedCts.Token).ConfigureAwait(false);
                return outcome == AgentWriteApprovalOutcome.Approved;
            }
            catch (OperationCanceledException)
            {
                FinishPendingApproval(request.RequestId, AgentWriteApprovalOutcome.CancelledOrTimedOut);
                return false;
            }
        }
        finally
        {
            _approvalTurnLock.Release();
        }
    }

    private bool FinishPendingApproval(Guid requestId, AgentWriteApprovalOutcome outcome)
    {
        PendingApprovalState? pending;
        object? ownerWorkspace = null;
        lock (_approvalLock)
        {
            if (_pendingApproval is null || _pendingApproval.Request.RequestId != requestId)
                return false;

            pending = _pendingApproval;
            if (pending.OwnerWorkspaceRef is not null)
                pending.OwnerWorkspaceRef.TryGetTarget(out ownerWorkspace);
            _pendingApproval = null;
        }

        if (!pending.Completion.TrySetResult(outcome))
            return false;

        PendingWriteApprovalChanged?.Invoke(this, null);
        WriteApprovalResolved?.Invoke(
            this,
            new AgentWriteApprovalResolutionEvent(
                pending.Request,
                outcome == AgentWriteApprovalOutcome.Approved,
                outcome,
                ownerWorkspace));
        return true;
    }

    private bool HasLiveApprovalHostNoLock(object? workspace)
    {
        PruneDeadApprovalHostsNoLock();
        if (workspace is null)
            return _approvalHosts.Any(reg => reg.WorkspaceRef is null && reg.HostRef.TryGetTarget(out _));

        return _approvalHosts.Any(reg =>
            reg.HostRef.TryGetTarget(out _) &&
            reg.WorkspaceRef is not null &&
            reg.WorkspaceRef.TryGetTarget(out var ws) &&
            ReferenceEquals(ws, workspace));
    }

    private void PruneDeadApprovalHostsNoLock()
    {
        for (var i = _approvalHosts.Count - 1; i >= 0; i--)
        {
            var hostAlive = _approvalHosts[i].HostRef.TryGetTarget(out _);
            var wsAlive = _approvalHosts[i].WorkspaceRef is null ||
                          _approvalHosts[i].WorkspaceRef!.TryGetTarget(out _);
            if (!hostAlive || !wsAlive)
                _approvalHosts.RemoveAt(i);
        }
    }

    private void UpdateAggregateState()
    {
        if (_disposed)
            return;

        if (!_activeRuns.IsEmpty)
        {
            SetState(AgentRuntimeState.Running);
            return;
        }

        if (State == AgentRuntimeState.Stopped)
            return;

        SetState(!string.IsNullOrWhiteSpace(LastError)
            ? AgentRuntimeState.Error
            : AgentRuntimeState.Ready);
    }

    private void SetState(AgentRuntimeState newState)
    {
        lock (_stateLock)
        {
            if (State == newState)
                return;

            State = newState;
        }

        StateChanged?.Invoke(this, newState);
    }

    private static void CancelSafely(CancellationTokenSource cts)
    {
        try { cts.Cancel(); }
        catch { /* Ignore already-disposed or cancelled CTS. */ }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        foreach (var pair in _activeRuns)
            CancelSafely(pair.Value);
        _activeRuns.Clear();

        DenyPendingWriteApproval(AgentWriteApprovalOutcome.DeniedRuntimeStopped);
        SetState(AgentRuntimeState.Stopped);
        _approvalTurnLock.Dispose();
    }

    private sealed class ApprovalHostRegistration
    {
        public required WeakReference<object> HostRef { get; init; }
        public WeakReference<object>? WorkspaceRef { get; init; }
    }

    private sealed class PendingApprovalState
    {
        public required AgentWriteApprovalRequest Request { get; init; }
        public WeakReference<object>? OwnerWorkspaceRef { get; init; }
        public required TaskCompletionSource<AgentWriteApprovalOutcome> Completion { get; init; }
    }
}
