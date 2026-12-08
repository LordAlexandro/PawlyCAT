using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;
using PawlyCAT.Core;
using PawlyCAT.Core.Agent;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed class DocumentListToolViewModel : Document
{
    public ProjectWorkspaceViewModel Workspace { get; }
    public DocumentListToolViewModel(ProjectWorkspaceViewModel workspace)
    {
        Workspace = workspace;
        Id = "DocumentsTool";
        Title = Loc.T("Loc.Workspace.Dock.Documents");
        CanClose = true; CanPin = false; CanFloat = true; CanDrag = true; CanDrop = true;
    }
}

public sealed class SegmentEditorDocumentViewModel : Document
{
    public ProjectWorkspaceViewModel Workspace { get; }
    public SegmentEditorDocumentViewModel(ProjectWorkspaceViewModel workspace)
    {
        Workspace = workspace;
        Id = "SegmentEditorDoc";
        Title = Loc.T("Loc.Workspace.Dock.SegmentEditor");
        CanClose = false; CanPin = false; CanFloat = true; CanDrag = true; CanDrop = true;
    }
}

public sealed class SegmentInputDockableViewModel : Document
{
    public ProjectWorkspaceViewModel Workspace { get; }
    public SegmentInputDockableViewModel(ProjectWorkspaceViewModel workspace)
    {
        Workspace = workspace;
        Id = "SegmentInputTool";
        Title = Loc.T("Loc.Workspace.Dock.SegmentInput");
        CanClose = true; CanPin = false; CanFloat = true; CanDrag = true; CanDrop = true;
    }
}

public sealed class TmMatchesDockableViewModel : Document
{
    public ProjectWorkspaceViewModel Workspace { get; }
    public TmMatchesDockableViewModel(ProjectWorkspaceViewModel workspace)
    {
        Workspace = workspace;
        Id = "TmMatchesTool";
        Title = Loc.T("Loc.Workspace.Dock.TmMatches");
        CanClose = true; CanPin = false; CanFloat = true; CanDrag = true; CanDrop = true;
    }
}

public sealed class TbMatchesDockableViewModel : Document
{
    public ProjectWorkspaceViewModel Workspace { get; }
    public TbMatchesDockableViewModel(ProjectWorkspaceViewModel workspace)
    {
        Workspace = workspace;
        Id = "TbMatchesTool";
        Title = Loc.T("Loc.Workspace.Dock.TbMatches");
        CanClose = true; CanPin = false; CanFloat = true; CanDrag = true; CanDrop = true;
    }
}

public sealed class AgentSlotToolViewModel : Document, IDisposable
{
    private readonly AgentRuntimeService _runtime;
    private readonly DesktopSettingsService? _settings;
    private readonly StringBuilder _outputBuilder = new();
    private readonly WeakRuntimeBridge _bridge;
    private readonly string _sessionId;

    private AgentChatMessageItem? _activeAssistantMessage;
    private string _promptInput = string.Empty;
    private string _streamingOutput = string.Empty;
    private string? _transientError;
    private bool _awaitingFirstAssistantChunk;
    private bool _isPromptActive;
    private AgentWriteApprovalRequest? _pendingWriteApproval;

    public ProjectWorkspaceViewModel Workspace { get; }
    internal AgentRuntimeService RuntimeService => _runtime;
    public ObservableCollection<AgentChatMessageItem> Messages { get; } = [];

    public event EventHandler? ScrollToBottomRequested;

    public AgentWriteApprovalRequest? PendingWriteApproval => _pendingWriteApproval;
    public bool HasPendingWriteApproval => _pendingWriteApproval is not null;
    public string PendingApprovalCommand => _pendingWriteApproval?.Command ?? string.Empty;
    public string PendingApprovalInputJson => _pendingWriteApproval?.FormattedInputJson ?? string.Empty;
    public bool IsPendingApprovalHighRisk => _pendingWriteApproval?.RiskLevel == AgentToolRiskLevel.HighRiskWrite;
    public bool IsPendingApprovalLowRisk => _pendingWriteApproval?.RiskLevel == AgentToolRiskLevel.LowRiskWrite;
    public string PendingApprovalRiskLabel => _pendingWriteApproval is null
        ? string.Empty
        : _pendingWriteApproval.RiskLevel == AgentToolRiskLevel.HighRiskWrite
            ? Loc.T("Loc.AgentApproval.RiskHigh")
            : Loc.T("Loc.AgentApproval.RiskLow");
    public string PendingApprovalTimeoutHint => _pendingWriteApproval is null
        ? string.Empty
        : Loc.T("Loc.AgentPanel.WriteApprovalTimeoutHint");

    public string AuthorizationBadgeLabel =>
        AgentRuntimeService.GetAuthorizationLabel(_settings?.AgentAuthorizationLevel ?? AgentAuthorizationLevel.ManualApproval);

    public string AuthorizationDescription =>
        AgentRuntimeService.GetAuthorizationDescription(_settings?.AgentAuthorizationLevel ?? AgentAuthorizationLevel.ManualApproval);

    public string PromptInput
    {
        get => _promptInput;
        set
        {
            if (SetProperty(ref _promptInput, value))
            {
                OnPropertyChanged(nameof(CanSendPrompt));
                SendPromptCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string StreamingOutput
    {
        get => _streamingOutput;
        private set
        {
            if (SetProperty(ref _streamingOutput, value))
            {
                NotifyOutputPresenceChanged();
            }
        }
    }

    public bool HasOutput => Messages.Count > 0 || !string.IsNullOrEmpty(StreamingOutput);
    public bool IsEmptyOutput => !HasOutput;

    public bool IsModelConnectionVerified => _settings?.IsAgentConnectionVerified ?? _runtime.IsConnectionVerified;
    public bool IsAgentVerifiedReady => _runtime.IsLlmConfigured && IsModelConnectionVerified;
    public bool IsNotReadyOverlayVisible => !IsAgentVerifiedReady && !IsStateRunning;
    public bool IsChatAreaVisible => !IsNotReadyOverlayVisible;
    public bool ShowReadyEmptyState => IsChatAreaVisible && IsEmptyOutput;
    public bool ShowMessageStream => IsChatAreaVisible && HasOutput;
    public bool CanOpenAgentSettings => Workspace.CanOpenAgentSettings;

    public AgentRuntimeState RuntimeState => _runtime.State;
    public bool IsRunning => _runtime.IsRunning;
    public bool IsStreaming => _isPromptActive;
    public bool IsStateRunning =>
        _isPromptActive ||
        _runtime.State is AgentRuntimeState.Starting or AgentRuntimeState.Running or AgentRuntimeState.Stopping;
    public bool IsStateReady => !IsStateRunning && IsAgentVerifiedReady && _runtime.State == AgentRuntimeState.Ready;
    public bool IsStateError => !IsStateRunning && _runtime.State == AgentRuntimeState.Error;
    public bool IsStateStopped => !IsStateRunning && !IsStateReady && !IsStateError;

    public bool CanSendPrompt =>
        IsAgentVerifiedReady &&
        !_isPromptActive &&
        !string.IsNullOrWhiteSpace(PromptInput) &&
        _runtime.State is not (AgentRuntimeState.Starting or AgentRuntimeState.Stopping);

    public bool CanAbortRun => _isPromptActive;
    public bool ShowSendButton => !CanAbortRun;
    public bool CanClearOutput => HasOutput;

    public string RuntimeStatusLabel => _runtime.State switch
    {
        AgentRuntimeState.Starting => Loc.T("Loc.AgentRuntime.State.Starting"),
        AgentRuntimeState.Stopping => Loc.T("Loc.AgentRuntime.State.Stopping"),
        AgentRuntimeState.Running => Loc.T("Loc.AgentRuntime.State.Running"),
        _ when _isPromptActive => Loc.T("Loc.AgentRuntime.State.Running"),
        AgentRuntimeState.Error => Loc.T("Loc.AgentRuntime.State.Error"),
        AgentRuntimeState.Ready when !IsAgentVerifiedReady => Loc.T("Loc.AgentPanel.StateNotReady"),
        AgentRuntimeState.Ready => Loc.T("Loc.AgentRuntime.State.Ready"),
        _ => Loc.T("Loc.AgentRuntime.State.Stopped")
    };

    public string StatusDetail
    {
        get
        {
            var err = _transientError ?? _runtime.LastError;
            if (!string.IsNullOrWhiteSpace(err))
                return err;

            var model = _settings?.AgentModel;
            if (string.IsNullOrWhiteSpace(model) || !_runtime.IsLlmConfigured)
                return Loc.T("Loc.AgentPanel.NotConfiguredHint");

            if (!IsModelConnectionVerified)
                return Loc.T("Loc.AgentPanel.NotReadyDetailHint");

            return Loc.F("Loc.AgentPanel.ModelFormat", model);
        }
    }

    public IAsyncRelayCommand AbortRunCommand { get; }
    public IAsyncRelayCommand SendPromptCommand { get; }
    public IRelayCommand ClearOutputCommand { get; }
    public IRelayCommand ApproveWriteApprovalCommand { get; }
    public IRelayCommand DenyWriteApprovalCommand { get; }
    public IRelayCommand OpenAgentSettingsCommand { get; }

    public AgentSlotToolViewModel(ProjectWorkspaceViewModel workspace)
    {
        Workspace = workspace;
        _sessionId = $"workspace:{workspace.ProjectId}";
        Id = "AgentSlotTool";
        Title = Loc.T("Loc.Workspace.Dock.AgentSlot");
        CanClose = true;
        CanPin = false;
        CanFloat = true;
        CanDrag = true;
        CanDrop = true;

        _settings = DesktopSettingsService.Shared;
        _runtime = AgentRuntimeService.Shared ?? CreateFallbackRuntime();

        AbortRunCommand = new AsyncRelayCommand(AbortRunAsync, () => CanAbortRun);
        SendPromptCommand = new AsyncRelayCommand(SendPromptAsync, () => CanSendPrompt);
        ClearOutputCommand = new RelayCommand(ClearOutput, () => CanClearOutput);
        ApproveWriteApprovalCommand = new RelayCommand(ApproveWriteApproval, () => HasPendingWriteApproval);
        DenyWriteApprovalCommand = new RelayCommand(DenyWriteApproval, () => HasPendingWriteApproval);
        OpenAgentSettingsCommand = new RelayCommand(() => Workspace.OpenAgentSettings(), () => CanOpenAgentSettings);

        _runtime.RegisterApprovalHost(this, workspace);
        _pendingWriteApproval = _runtime.GetPendingWriteApprovalForWorkspace(workspace);
        _bridge = new WeakRuntimeBridge(this, _runtime, _settings);
    }

    public override bool OnClose()
    {
        _runtime.UnregisterApprovalHost(this, denyIfOwnerOrLast: true);
        _bridge.Unsubscribe();
        return base.OnClose();
    }

    public void Dispose() => OnClose();

    private static AgentRuntimeService CreateFallbackRuntime()
    {
        var core = new PawlyCATRuntime();
        var settings = DesktopSettingsService.Shared ?? new DesktopSettingsService(core.DatabasePath);
        return new AgentRuntimeService(core, settings);
    }

    private async Task AbortRunAsync()
    {
        try
        {
            await _runtime.AbortRunAsync(_sessionId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _transientError = ex.Message;
            RefreshRuntimeBindings();
        }
    }

    private async Task SendPromptAsync()
    {
        if (!IsAgentVerifiedReady)
            return;

        var prompt = PromptInput.Trim();
        if (string.IsNullOrEmpty(prompt) || _isPromptActive)
            return;

        _transientError = null;
        PromptInput = string.Empty;

        if (_outputBuilder.Length > 0)
        {
            if (_outputBuilder[^1] != '\n')
                _outputBuilder.Append('\n');
            _outputBuilder.Append('\n');
        }

        _outputBuilder.Append(Loc.T("Loc.AgentPanel.UserPrefix"));
        _outputBuilder.Append(": ");
        _outputBuilder.AppendLine(prompt);
        _outputBuilder.Append(Loc.T("Loc.AgentPanel.AssistantPrefix"));
        _outputBuilder.Append(": ");
        _awaitingFirstAssistantChunk = true;
        _isPromptActive = true;

        FinalizeActiveAssistantMessage(removeIfEmpty: true);
        Messages.Add(AgentChatMessageItem.CreateUser(prompt));
        _activeAssistantMessage = AgentChatMessageItem.CreateAssistant(isStreaming: true);
        Messages.Add(_activeAssistantMessage);

        StreamingOutput = _outputBuilder.ToString();
        NotifyOutputPresenceChanged();
        RequestScrollToBottom();
        RefreshRuntimeBindings();

        try
        {
            var context = new AgentTurnContext(
                SessionId: _sessionId,
                CallerScope: AgentCallerScope.BuiltInWorkspace,
                ProjectId: Workspace.ProjectId,
                ProjectName: Workspace.ProjectName,
                DocumentId: Workspace.SelectedDocument?.Id,
                DocumentName: Workspace.SelectedDocument?.Name,
                DocumentFormat: Workspace.SelectedDocument?.Format,
                OfficeTagVisibility: Workspace.BuildAgentOfficeTagVisibility());
            await _runtime.PromptAsync(prompt, context, ownerWorkspace: Workspace).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _isPromptActive = false;
            _transientError = OpenAiCompatibleLlmClient.SanitizeErrorText(ex.Message, _settings?.AgentApiKey);
            if (_awaitingFirstAssistantChunk)
                _awaitingFirstAssistantChunk = false;
            else
                _outputBuilder.Append('\n');

            _outputBuilder.Append('[');
            _outputBuilder.Append(Loc.T("Loc.AgentPanel.ErrorPrefix"));
            _outputBuilder.Append("] ");
            _outputBuilder.AppendLine(_transientError);

            FinalizeActiveAssistantMessage(removeIfEmpty: true);
            Messages.Add(AgentChatMessageItem.CreateNotice(AgentChatNoticeTone.Error, _transientError));

            StreamingOutput = _outputBuilder.ToString();
            NotifyOutputPresenceChanged();
            RequestScrollToBottom();
            RefreshRuntimeBindings();
        }
    }

    private void ClearOutput()
    {
        _outputBuilder.Clear();
        _activeAssistantMessage = null;
        Messages.Clear();
        _transientError = null;
        StreamingOutput = string.Empty;
        _runtime.ClearSession(_sessionId);
        NotifyOutputPresenceChanged();
        RefreshRuntimeBindings();
    }

    private void ApproveWriteApproval()
    {
        var request = _pendingWriteApproval;
        if (request is null)
            return;

        _runtime.ResolveWriteApproval(request.RequestId, approved: true, Workspace);
    }

    private void DenyWriteApproval()
    {
        var request = _pendingWriteApproval;
        if (request is null)
            return;

        _runtime.ResolveWriteApproval(request.RequestId, approved: false, Workspace);
    }

    private void OnPendingWriteApprovalChanged(AgentWriteApprovalRequest? request)
    {
        var ownedRequest = request is not null && _runtime.IsWriteApprovalOwnedBy(request.RequestId, Workspace)
            ? request
            : null;
        _pendingWriteApproval = ownedRequest;
        RefreshApprovalBindings();

        if (ownedRequest is not null && Owner is IDock ownerDock && !ReferenceEquals(ownerDock.ActiveDockable, this))
            ownerDock.ActiveDockable = this;
    }

    private void OnWriteApprovalResolved(AgentWriteApprovalResolutionEvent resolution)
    {
        if (!ReferenceEquals(resolution.OwnerWorkspace, Workspace))
            return;

        if (_outputBuilder.Length > 0 && _outputBuilder[^1] != '\n')
            _outputBuilder.AppendLine();

        var (logLine, noticeTone, noticeText) = resolution.Outcome switch
        {
            AgentWriteApprovalOutcome.Approved => (
                Loc.F("Loc.AgentPanel.WriteApprovalApprovedLogFormat", resolution.Request.Command),
                AgentChatNoticeTone.Success,
                Loc.F("Loc.AgentChat.ApprovalApprovedFormat", resolution.Request.Command)),
            AgentWriteApprovalOutcome.DeniedByUser => (
                Loc.F("Loc.AgentPanel.WriteApprovalDeniedLogFormat", resolution.Request.Command),
                AgentChatNoticeTone.Warning,
                Loc.F("Loc.AgentChat.ApprovalDeniedFormat", resolution.Request.Command)),
            AgentWriteApprovalOutcome.CancelledOrTimedOut => (
                Loc.F("Loc.AgentPanel.WriteApprovalCancelledLogFormat", resolution.Request.Command),
                AgentChatNoticeTone.Warning,
                Loc.F("Loc.AgentChat.ApprovalCancelledFormat", resolution.Request.Command)),
            _ => (
                Loc.F("Loc.AgentPanel.WriteApprovalAutoDeniedLogFormat", resolution.Request.Command),
                AgentChatNoticeTone.Warning,
                Loc.F("Loc.AgentChat.ApprovalAutoDeniedFormat", resolution.Request.Command))
        };

        _outputBuilder.AppendLine(logLine);
        FinalizeActiveAssistantMessage(removeIfEmpty: true);
        Messages.Add(AgentChatMessageItem.CreateNotice(noticeTone, noticeText));
        StreamingOutput = _outputBuilder.ToString();
        NotifyOutputPresenceChanged();
        RequestScrollToBottom();
    }

    private void RefreshApprovalBindings()
    {
        OnPropertyChanged(nameof(PendingWriteApproval));
        OnPropertyChanged(nameof(HasPendingWriteApproval));
        OnPropertyChanged(nameof(PendingApprovalCommand));
        OnPropertyChanged(nameof(PendingApprovalInputJson));
        OnPropertyChanged(nameof(PendingApprovalRiskLabel));
        OnPropertyChanged(nameof(IsPendingApprovalHighRisk));
        OnPropertyChanged(nameof(IsPendingApprovalLowRisk));
        OnPropertyChanged(nameof(PendingApprovalTimeoutHint));

        ApproveWriteApprovalCommand.NotifyCanExecuteChanged();
        DenyWriteApprovalCommand.NotifyCanExecuteChanged();
    }

    private void OnTextDelta(string delta)
    {
        _awaitingFirstAssistantChunk = false;
        _outputBuilder.Append(delta);

        if (_activeAssistantMessage is null)
        {
            _activeAssistantMessage = AgentChatMessageItem.CreateAssistant(isStreaming: true);
            Messages.Add(_activeAssistantMessage);
            NotifyOutputPresenceChanged();
        }

        _activeAssistantMessage.AppendDelta(delta);
        StreamingOutput = _outputBuilder.ToString();
        RequestScrollToBottom();
    }

    private void OnToolExecutionChanged(AgentToolExecutionEvent toolEvent)
    {
        if (toolEvent.IsCompleted)
        {
            _outputBuilder.AppendLine(Loc.F(
                toolEvent.IsError ? "Loc.AgentPanel.ToolFailedFormat" : "Loc.AgentPanel.ToolCompletedFormat",
                toolEvent.ToolName));
            if (!string.IsNullOrWhiteSpace(toolEvent.ResultSummary))
                _outputBuilder.AppendLine(Loc.F("Loc.AgentPanel.ToolResultFormat", toolEvent.ResultSummary));

            var matched = false;
            for (var i = Messages.Count - 1; i >= 0; i--)
            {
                var round = Messages[i];
                if (!round.IsToolStep)
                    continue;

                var step = round.FindRunningStep(toolEvent.ToolCallId, toolEvent.ToolName);
                if (step is not null)
                {
                    round.CompleteToolStep(step, toolEvent.IsError, toolEvent.ResultSummary);
                    matched = true;
                    break;
                }
            }

            if (!matched)
            {
                var finalState = toolEvent.IsError ? AgentChatToolState.Failed : AgentChatToolState.Completed;
                if (Messages.Count > 0 && Messages[^1].IsToolStep)
                {
                    Messages[^1].AddToolStep(toolEvent.ToolCallId, toolEvent.ToolName, finalState, toolEvent.ResultSummary);
                }
                else
                {
                    Messages.Add(AgentChatMessageItem.CreateToolRound(
                        toolEvent.ToolCallId,
                        toolEvent.ToolName,
                        finalState,
                        toolEvent.ResultSummary));
                }
            }
        }
        else
        {
            if (_outputBuilder.Length > 0 && _outputBuilder[^1] != '\n')
                _outputBuilder.AppendLine();
            _outputBuilder.AppendLine(Loc.F("Loc.AgentPanel.ToolRunningFormat", toolEvent.ToolName));

            FinalizeActiveAssistantMessage(removeIfEmpty: true);
            if (Messages.Count > 0 && Messages[^1].IsToolStep)
            {
                Messages[^1].AddToolStep(toolEvent.ToolCallId, toolEvent.ToolName);
            }
            else
            {
                Messages.Add(AgentChatMessageItem.CreateToolRound(toolEvent.ToolCallId, toolEvent.ToolName));
            }
        }

        StreamingOutput = _outputBuilder.ToString();
        NotifyOutputPresenceChanged();
        RequestScrollToBottom();
    }

    private void OnError(string error)
    {
        _transientError = error;
        FinalizeActiveAssistantMessage(removeIfEmpty: true);
        if (!string.IsNullOrWhiteSpace(error))
        {
            Messages.Add(AgentChatMessageItem.CreateNotice(AgentChatNoticeTone.Error, error));
        }

        if (_outputBuilder.Length > 0)
        {
            if (_outputBuilder[^1] != '\n')
                _outputBuilder.Append('\n');
            _outputBuilder.Append('[');
            _outputBuilder.Append(Loc.T("Loc.AgentPanel.ErrorPrefix"));
            _outputBuilder.Append("] ");
            _outputBuilder.AppendLine(error);
            StreamingOutput = _outputBuilder.ToString();
        }

        NotifyOutputPresenceChanged();
        RequestScrollToBottom();
        RefreshRuntimeBindings();
    }

    private void OnRunSettled(bool aborted)
    {
        _isPromptActive = false;
        FinalizeActiveAssistantMessage(removeIfEmpty: true);

        if (aborted)
        {
            Messages.Add(AgentChatMessageItem.CreateNotice(AgentChatNoticeTone.Info, Loc.T("Loc.AgentChat.AbortedNotice")));
            RequestScrollToBottom();
        }

        if (_outputBuilder.Length > 0 && _outputBuilder[^1] != '\n')
        {
            _outputBuilder.Append('\n');
            StreamingOutput = _outputBuilder.ToString();
        }

        NotifyOutputPresenceChanged();
        RefreshRuntimeBindings();
    }

    private void FinalizeActiveAssistantMessage(bool removeIfEmpty)
    {
        if (_activeAssistantMessage is null)
            return;

        _activeAssistantMessage.IsStreaming = false;
        if (removeIfEmpty && string.IsNullOrEmpty(_activeAssistantMessage.Text))
            Messages.Remove(_activeAssistantMessage);

        _activeAssistantMessage = null;
    }

    private void NotifyOutputPresenceChanged()
    {
        OnPropertyChanged(nameof(HasOutput));
        OnPropertyChanged(nameof(IsEmptyOutput));
        OnPropertyChanged(nameof(ShowReadyEmptyState));
        OnPropertyChanged(nameof(ShowMessageStream));
        OnPropertyChanged(nameof(CanClearOutput));
        ClearOutputCommand.NotifyCanExecuteChanged();
    }

    private void RequestScrollToBottom() =>
        ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);

    private void NotifyMessagesLocalizationChanged()
    {
        foreach (var message in Messages)
            message.NotifyLocalizationChanged();
    }

    private void RefreshRuntimeBindings()
    {
        OnPropertyChanged(nameof(IsModelConnectionVerified));
        OnPropertyChanged(nameof(IsAgentVerifiedReady));
        OnPropertyChanged(nameof(IsNotReadyOverlayVisible));
        OnPropertyChanged(nameof(IsChatAreaVisible));
        OnPropertyChanged(nameof(ShowReadyEmptyState));
        OnPropertyChanged(nameof(ShowMessageStream));
        OnPropertyChanged(nameof(CanOpenAgentSettings));
        OnPropertyChanged(nameof(RuntimeState));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsStreaming));
        OnPropertyChanged(nameof(IsStateReady));
        OnPropertyChanged(nameof(IsStateRunning));
        OnPropertyChanged(nameof(IsStateError));
        OnPropertyChanged(nameof(IsStateStopped));
        OnPropertyChanged(nameof(CanSendPrompt));
        OnPropertyChanged(nameof(CanAbortRun));
        OnPropertyChanged(nameof(ShowSendButton));
        OnPropertyChanged(nameof(CanClearOutput));
        OnPropertyChanged(nameof(RuntimeStatusLabel));
        OnPropertyChanged(nameof(AuthorizationBadgeLabel));
        OnPropertyChanged(nameof(AuthorizationDescription));
        OnPropertyChanged(nameof(StatusDetail));

        AbortRunCommand.NotifyCanExecuteChanged();
        SendPromptCommand.NotifyCanExecuteChanged();
        ClearOutputCommand.NotifyCanExecuteChanged();
        OpenAgentSettingsCommand.NotifyCanExecuteChanged();
        RefreshApprovalBindings();
    }

    private sealed class WeakRuntimeBridge
    {
        private readonly WeakReference<AgentSlotToolViewModel> _target;
        private readonly AgentRuntimeService _runtime;
        private readonly DesktopSettingsService? _settings;
        private int _unsubscribed;

        public WeakRuntimeBridge(
            AgentSlotToolViewModel owner,
            AgentRuntimeService runtime,
            DesktopSettingsService? settings)
        {
            _target = new WeakReference<AgentSlotToolViewModel>(owner);
            _runtime = runtime;
            _settings = settings;

            _runtime.StateChanged += OnStateChanged;
            _runtime.TextDeltaReceived += OnTextDeltaReceived;
            _runtime.ToolExecutionChanged += OnToolExecutionChangedEvent;
            _runtime.PendingWriteApprovalChanged += OnPendingWriteApprovalChangedEvent;
            _runtime.WriteApprovalResolved += OnWriteApprovalResolvedEvent;
            _runtime.RunSettled += OnRunSettledEvent;
            _runtime.ErrorOccurred += OnErrorOccurred;
            if (_settings is not null)
                _settings.AgentSettingsChanged += OnAgentSettingsChanged;
            LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        }

        private void OnStateChanged(object? sender, AgentRuntimeState state) =>
            Dispatch(vm => vm.RefreshRuntimeBindings());

        private void OnTextDeltaReceived(object? sender, AgentTextDeltaEvent evt) =>
            DispatchForSession(evt.SessionId, vm => vm.OnTextDelta(evt.Delta));

        private void OnToolExecutionChangedEvent(object? sender, AgentToolExecutionEvent toolEvent) =>
            DispatchForSession(toolEvent.SessionId, vm => vm.OnToolExecutionChanged(toolEvent));

        private void OnPendingWriteApprovalChangedEvent(object? sender, AgentWriteApprovalRequest? request) =>
            Dispatch(vm => vm.OnPendingWriteApprovalChanged(request));

        private void OnWriteApprovalResolvedEvent(object? sender, AgentWriteApprovalResolutionEvent resolution) =>
            Dispatch(vm => vm.OnWriteApprovalResolved(resolution));

        private void OnRunSettledEvent(object? sender, AgentRunSettledEvent evt) =>
            DispatchForSession(evt.SessionId, vm => vm.OnRunSettled(evt.WasAborted));

        private void OnErrorOccurred(object? sender, AgentErrorEvent evt) =>
            DispatchForSession(evt.SessionId, vm => vm.OnError(evt.ErrorMessage));

        private void DispatchForSession(string sessionId, Action<AgentSlotToolViewModel> action)
        {
            if (_target.TryGetTarget(out var vm) &&
                string.Equals(vm._sessionId, sessionId, StringComparison.Ordinal))
            {
                Dispatch(action);
            }
        }

        private void OnAgentSettingsChanged(object? sender, EventArgs e) =>
            Dispatch(vm => vm.RefreshRuntimeBindings());

        private void OnLanguageChanged(object? sender, string languageCode) =>
            Dispatch(vm =>
            {
                vm.Title = Loc.T("Loc.Workspace.Dock.AgentSlot");
                vm.NotifyMessagesLocalizationChanged();
                vm.RefreshRuntimeBindings();
            });

        private void Dispatch(Action<AgentSlotToolViewModel> action)
        {
            if (!_target.TryGetTarget(out var vm))
            {
                Unsubscribe();
                return;
            }

            if (Dispatcher.UIThread.CheckAccess())
            {
                if (_target.TryGetTarget(out var liveVm))
                    action(liveVm);
            }
            else
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_target.TryGetTarget(out var liveVm))
                        action(liveVm);
                    else
                        Unsubscribe();
                });
            }
        }

        public void Unsubscribe()
        {
            if (Interlocked.Exchange(ref _unsubscribed, 1) != 0)
                return;

            _runtime.StateChanged -= OnStateChanged;
            _runtime.TextDeltaReceived -= OnTextDeltaReceived;
            _runtime.ToolExecutionChanged -= OnToolExecutionChangedEvent;
            _runtime.PendingWriteApprovalChanged -= OnPendingWriteApprovalChangedEvent;
            _runtime.WriteApprovalResolved -= OnWriteApprovalResolvedEvent;
            _runtime.RunSettled -= OnRunSettledEvent;
            _runtime.ErrorOccurred -= OnErrorOccurred;
            if (_settings is not null)
                _settings.AgentSettingsChanged -= OnAgentSettingsChanged;
            LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        }
    }
}

public sealed class WorkspaceToolVisibilityViewModel : ViewModelBase
{
    private readonly WorkspaceDockFactory _factory;

    internal WorkspaceToolVisibilityViewModel(WorkspaceDockFactory factory, IDockable dockable, IDock homeDock)
    {
        _factory = factory;
        Dockable = dockable;
        HomeDock = homeDock;
    }

    internal IDockable Dockable { get; }
    internal IDock HomeDock { get; }
    public string Title => Dockable.Title;

    public bool IsVisible
    {
        get => _factory.IsToolVisible(Dockable);
        set
        {
            if (value != IsVisible)
                _factory.SetToolVisibility(this, value);
        }
    }

    internal void NotifyVisibilityChanged() => OnPropertyChanged(nameof(IsVisible));

    internal void RefreshTitle()
    {
        WorkspaceDockFactory.RefreshDockableTitles(Dockable);
        OnPropertyChanged(nameof(Title));
    }
}

public sealed class WorkspaceDockFactory : Factory
{
    private readonly ProjectWorkspaceViewModel _workspace;
    private readonly Dictionary<IDock, ToolDockPlacement> _toolDockPlacements = new();
    private IRootDock? _workspaceRoot;
    private bool _toolRefreshPending;

    public IReadOnlyList<WorkspaceToolVisibilityViewModel> WorkspaceTools { get; private set; } = [];

    public WorkspaceDockFactory(ProjectWorkspaceViewModel workspace)
    {
        _workspace = workspace;
        DefaultContextLocator = () => _workspace;
        DefaultHostWindowLocator = CreateHostWindow;
        HostWindowLocator = new Dictionary<string, Func<IHostWindow?>>
        {
            [nameof(IDockWindow)] = CreateHostWindow
        };
        DockableAdded += (_, _) => RefreshToolVisibilityAfterLayoutChange();
        DockableRemoved += (_, _) => RefreshToolVisibilityAfterLayoutChange();
        WindowAdded += (_, _) => RefreshToolVisibilityAfterLayoutChange();
        WindowRemoved += (_, _) => RefreshToolVisibilityAfterLayoutChange();
    }

    public override void CloseDockable(IDockable dockable)
    {
        if (ContainsDockable(_workspaceRoot, dockable) && WorkspaceTools.Any(tool => ReferenceEquals(tool.Dockable, dockable)))
        {
            var owner = dockable.Owner as IDock;
            HideDockable(dockable);
            if (owner?.IsEmpty == true)
                CollapseDock(owner);
        }
        else
        {
            base.CloseDockable(dockable);
        }
    }

    internal bool IsToolVisible(IDockable dockable) =>
        ContainsDockable(_workspaceRoot, dockable) ||
        _workspaceRoot?.Windows?.Any(window => ContainsDockable(window.Layout, dockable)) == true;

    internal void SetToolVisibility(WorkspaceToolVisibilityViewModel tool, bool visible)
    {
        var dockable = tool.Dockable;
        if (!visible)
        {
            CloseDockable(dockable);
        }
        else
        {
            if (_workspaceRoot?.HiddenDockables?.Contains(dockable) == true)
            {
                var owner = dockable.OriginalOwner as IDock;
                var target = owner is not null && (ContainsDockable(_workspaceRoot, owner) || _toolDockPlacements.ContainsKey(owner))
                    ? owner : tool.HomeDock;
                EnsureToolDockAttached(target);
                dockable.OriginalOwner = target;
                RestoreDockable(dockable);
            }
            else
            {
                EnsureToolDockAttached(tool.HomeDock);
                AddDockable(tool.HomeDock, dockable);
            }
            SetActiveDockable(dockable);
        }

        tool.NotifyVisibilityChanged();
    }

    private void EnsureToolDockAttached(IDock dock)
    {
        if (ContainsDockable(_workspaceRoot, dock))
            return;

        var placement = _toolDockPlacements[dock];
        var splitter = new ProportionalDockSplitter();
        if (placement.IsLeading)
        {
            InsertDockable(placement.Parent, dock, 0);
            InsertDockable(placement.Parent, splitter, 1);
        }
        else
        {
            AddDockable(placement.Parent, splitter);
            AddDockable(placement.Parent, dock);
        }
    }

    private sealed record ToolDockPlacement(IDock Parent, bool IsLeading = false);

    private void RefreshToolVisibilityAfterLayoutChange()
    {
        if (_toolRefreshPending)
            return;

        _toolRefreshPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _toolRefreshPending = false;
            foreach (var tool in WorkspaceTools)
                tool.NotifyVisibilityChanged();
        });
    }

    private static bool ContainsDockable(IDockable? root, IDockable? dockable) =>
        root is not null && dockable is not null && (ReferenceEquals(root, dockable) ||
            (root is IDock dock && dock.VisibleDockables?.Any(child => ContainsDockable(child, dockable)) == true));

    private static readonly MethodInfo? s_hostWindowMoveDrag =
        typeof(HostWindow).GetMethod("MoveDrag", BindingFlags.NonPublic | BindingFlags.Instance);

    private const int VkLButton = 0x01;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static HostWindow CreateHostWindow()
    {
        var host = new HostWindow
        {
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            ExtendClientAreaToDecorationsHint = true,
            ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome,
            ExtendClientAreaTitleBarHeightHint = 0
        };

        void SetDraggingVisualState(bool dragging) =>
            host.Classes.Set("pawly-dragging", dragging);

        // Re-assert frameless transparent chrome hints after Dock's ApplyPresentationOptions runs on Open.
        host.Opened += (_, _) =>
        {
            host.Background = Brushes.Transparent;
            host.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
            host.ExtendClientAreaToDecorationsHint = true;
            host.ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
            host.ExtendClientAreaTitleBarHeightHint = 0;
        };

        // Route empty tab-strip and sole-tab pointer presses through Dock's HostWindow.MoveDrag(e),
        // which BOTH moves the window and drives HostWindowState so DockTarget appears on the main window.
        host.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.Handled || !e.GetCurrentPoint(host).Properties.IsLeftButtonPressed)
                return;
            if (e.Source is not Visual source)
                return;
            if (source.FindAncestorOfType<Button>(true) is not null ||
                source.FindAncestorOfType<RepeatButton>(true) is not null)
                return;

            var tabStrip = source.FindAncestorOfType<DocumentTabStrip>(true);
            if (tabStrip is null)
                return;

            var tabItem = source.FindAncestorOfType<DocumentTabStripItem>(true);
            if (tabItem is null || tabStrip.ItemCount <= 1)
            {
                e.Handled = true;
                var startPos = host.Position;
                SetDraggingVisualState(true);
                s_hostWindowMoveDrag?.Invoke(host, new object[] { e });

                // On Win32, BeginMoveDrag's modal SC_MOVE loop eats WM_LBUTTONUP; if the window
                // actually moved and the physical left button is now up, restore opacity immediately.
                if (OperatingSystem.IsWindows() &&
                    host.Position != startPos &&
                    (GetAsyncKeyState(VkLButton) & 0x8000) == 0)
                {
                    SetDraggingVisualState(false);
                }
            }
        }, RoutingStrategies.Tunnel);

        // Do NOT clear pawly-dragging on PointerCaptureLost or Deactivated (SC_MOVE / DockAdornerWindow
        // can change capture/focus during active drag); restore on PointerReleased and Closed.
        void ClearDraggingState(object? _, EventArgs __) => SetDraggingVisualState(false);
        host.AddHandler(InputElement.PointerReleasedEvent, ClearDraggingState, RoutingStrategies.Bubble, handledEventsToo: true);
        host.Closed += ClearDraggingState;

        return host;
    }

    public override IRootDock CreateLayout()
    {
        var documentsTab = new DocumentListToolViewModel(_workspace);
        var editorTab = new SegmentEditorDocumentViewModel(_workspace);
        var inputTab = new SegmentInputDockableViewModel(_workspace);
        var tmTab = new TmMatchesDockableViewModel(_workspace);
        var tbTab = new TbMatchesDockableViewModel(_workspace);

        var leftDocumentsDock = new DocumentDock
        {
            Id = "LeftDocumentsDock",
            Title = Loc.T("Loc.Workspace.Dock.GroupDocuments"),
            Proportion = 0.20,
            MinWidth = 170,
            CanCreateDocument = false,
            CanCloseLastDockable = true,
            TabsLayout = DocumentTabLayout.Top,
            LayoutMode = DocumentLayoutMode.Tabbed,
            CloseButtonShowMode = DocumentCloseButtonShowMode.Active,
            VisibleDockables = CreateList<IDockable>(documentsTab),
            ActiveDockable = documentsTab,
            DefaultDockable = documentsTab
        };

        var centerDocumentDock = new DocumentDock
        {
            Id = "CenterDocumentDock",
            Title = Loc.T("Loc.Workspace.Dock.SegmentEditor"),
            Proportion = 0.62,
            MinHeight = 160,
            CanCreateDocument = false,
            CanCloseLastDockable = false,
            TabsLayout = DocumentTabLayout.Top,
            LayoutMode = DocumentLayoutMode.Tabbed,
            CloseButtonShowMode = DocumentCloseButtonShowMode.Active,
            VisibleDockables = CreateList<IDockable>(editorTab),
            ActiveDockable = editorTab,
            DefaultDockable = editorTab
        };

        var bottomInputDock = new DocumentDock
        {
            Id = "BottomInputDock",
            Title = Loc.T("Loc.Workspace.Dock.SegmentInput"),
            Proportion = 0.38,
            MinHeight = 175,
            CanCreateDocument = false,
            CanCloseLastDockable = true,
            TabsLayout = DocumentTabLayout.Top,
            LayoutMode = DocumentLayoutMode.Tabbed,
            CloseButtonShowMode = DocumentCloseButtonShowMode.Active,
            VisibleDockables = CreateList<IDockable>(inputTab),
            ActiveDockable = inputTab,
            DefaultDockable = inputTab
        };

        var centerVerticalSplit = new ProportionalDock
        {
            Id = "CenterVerticalSplit",
            Orientation = Orientation.Vertical,
            Proportion = 0.56,
            MinWidth = 340,
            IsCollapsable = false,
            VisibleDockables = CreateList<IDockable>(
                centerDocumentDock,
                new ProportionalDockSplitter { Id = "CenterVerticalSplitter" },
                bottomInputDock),
            ActiveDockable = centerDocumentDock,
            DefaultDockable = centerDocumentDock
        };

        var rightToolsDock = new DocumentDock
        {
            Id = "RightToolsDock",
            Title = Loc.T("Loc.Workspace.Dock.GroupTools"),
            Proportion = 0.24,
            MinWidth = 210,
            CanCreateDocument = false,
            CanCloseLastDockable = true,
            TabsLayout = DocumentTabLayout.Top,
            LayoutMode = DocumentLayoutMode.Tabbed,
            CloseButtonShowMode = DocumentCloseButtonShowMode.Active,
            VisibleDockables = CreateList<IDockable>(tmTab, tbTab),
            ActiveDockable = tmTab,
            DefaultDockable = tmTab
        };

        var mainSplit = new ProportionalDock
        {
            Id = "WorkspaceMainSplit",
            Orientation = Orientation.Horizontal,
            IsCollapsable = false,
            VisibleDockables = CreateList<IDockable>(
                leftDocumentsDock,
                new ProportionalDockSplitter { Id = "LeftSplitter" },
                centerVerticalSplit,
                new ProportionalDockSplitter { Id = "RightSplitter" },
                rightToolsDock),
            ActiveDockable = centerVerticalSplit,
            DefaultDockable = centerVerticalSplit
        };

        var rootDock = CreateRootDock();
        rootDock.Id = "WorkspaceRoot";
        rootDock.IsCollapsable = false;
        rootDock.FloatingWindowHostMode = DockFloatingWindowHostMode.Native;
        rootDock.VisibleDockables = CreateList<IDockable>(mainSplit);
        rootDock.ActiveDockable = mainSplit;
        rootDock.DefaultDockable = mainSplit;
        _workspaceRoot = rootDock;
        _toolDockPlacements.Clear();
        _toolDockPlacements[leftDocumentsDock] = new(mainSplit, IsLeading: true);
        _toolDockPlacements[bottomInputDock] = new(centerVerticalSplit);
        _toolDockPlacements[rightToolsDock] = new(mainSplit);
        WorkspaceTools =
        [
            new(this, documentsTab, leftDocumentsDock),
            new(this, inputTab, bottomInputDock),
            new(this, tmTab, rightToolsDock),
            new(this, tbTab, rightToolsDock)
        ];
        return rootDock;
    }

    public static void RefreshDockableTitles(IDockable? root)
    {
        if (root is null)
            return;

        var localizedTitle = root.Id switch
        {
            "DocumentsTool" => Loc.T("Loc.Workspace.Dock.Documents"),
            "SegmentEditorDoc" => Loc.T("Loc.Workspace.Dock.SegmentEditor"),
            "SegmentInputTool" => Loc.T("Loc.Workspace.Dock.SegmentInput"),
            "TmMatchesTool" => Loc.T("Loc.Workspace.Dock.TmMatches"),
            "TbMatchesTool" => Loc.T("Loc.Workspace.Dock.TbMatches"),
            "AgentSlotTool" => Loc.T("Loc.Workspace.Dock.AgentSlot"),
            "LeftDocumentsDock" => Loc.T("Loc.Workspace.Dock.GroupDocuments"),
            "CenterDocumentDock" => Loc.T("Loc.Workspace.Dock.SegmentEditor"),
            "BottomInputDock" => Loc.T("Loc.Workspace.Dock.SegmentInput"),
            "RightToolsDock" => Loc.T("Loc.Workspace.Dock.GroupTools"),
            _ => null
        };

        if (localizedTitle is not null)
            root.Title = localizedTitle;

        if (root is IDock dock)
        {
            if (dock.VisibleDockables is not null)
            {
                foreach (var child in dock.VisibleDockables)
                    RefreshDockableTitles(child);
            }

            if (dock is IRootDock rootDock && rootDock.Windows is not null)
            {
                foreach (var window in rootDock.Windows)
                {
                    if (window.Layout is not null)
                        RefreshDockableTitles(window.Layout);
                }
            }
        }
    }
}
