using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core.Agent;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Skins;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class GlobalAgentChatViewModel : ViewModelBase, IDisposable
{
    private readonly DesktopSettingsService _settingsService;
    private readonly AgentRuntimeService? _runtime;
    private readonly AgentSettingsViewModel? _modelConfig;
    private readonly Action? _openModelConfig;
    private readonly StringBuilder _outputBuilder = new();

    private AgentChatMessageItem? _activeAssistantMessage;
    private string? _transientError;
    private bool _awaitingFirstAssistantChunk;
    private bool _isGlobalPromptActive;
    private bool _syncingAuthSelection;
    private bool _disposed;

    public AgentSettingsViewModel? ModelConfig => _modelConfig;

    public ObservableCollection<AgentChatMessageItem> Messages { get; } = [];

    public event EventHandler? ScrollToBottomRequested;

    [ObservableProperty]
    private IReadOnlyList<AgentAuthorizationOption> _authorizationOptions = AgentRuntimeService.BuildAuthorizationOptions();

    [ObservableProperty]
    private AgentAuthorizationOption? _selectedAuthorizationOption;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendPromptCommand))]
    [NotifyPropertyChangedFor(nameof(CanSendPrompt))]
    private string _promptInput = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearOutputCommand))]
    [NotifyPropertyChangedFor(nameof(HasOutput))]
    [NotifyPropertyChangedFor(nameof(IsEmptyOutput))]
    [NotifyPropertyChangedFor(nameof(CanClearOutput))]
    private string _streamingOutput = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendPromptCommand))]
    [NotifyPropertyChangedFor(nameof(CanSendPrompt))]
    private bool _isModelConfigOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRuntimeCheckNotice))]
    [NotifyPropertyChangedFor(nameof(HasAnyNoticeBanner))]
    [NotifyPropertyChangedFor(nameof(HasHeaderAlertsOrApproval))]
    private bool _showRuntimeCheckNotice;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApproveWriteApprovalCommand))]
    [NotifyCanExecuteChangedFor(nameof(DenyWriteApprovalCommand))]
    [NotifyPropertyChangedFor(nameof(HasPendingWriteApproval))]
    [NotifyPropertyChangedFor(nameof(HasHeaderAlertsOrApproval))]
    [NotifyPropertyChangedFor(nameof(PendingApprovalCommand))]
    [NotifyPropertyChangedFor(nameof(PendingApprovalInputJson))]
    [NotifyPropertyChangedFor(nameof(PendingApprovalRiskLabel))]
    [NotifyPropertyChangedFor(nameof(IsPendingApprovalHighRisk))]
    [NotifyPropertyChangedFor(nameof(IsPendingApprovalLowRisk))]
    [NotifyPropertyChangedFor(nameof(PendingApprovalTimeoutHint))]
    private AgentWriteApprovalRequest? _pendingWriteApproval;

    public bool HasOutput => Messages.Count > 0 || !string.IsNullOrEmpty(StreamingOutput);
    public bool IsEmptyOutput => !HasOutput;
    public bool HasPendingWriteApproval => PendingWriteApproval is not null;
    public bool HasHeaderAlertsOrApproval => HasAnyNoticeBanner || HasPendingWriteApproval;
    public string PendingApprovalCommand => PendingWriteApproval?.Command ?? string.Empty;
    public string PendingApprovalInputJson => PendingWriteApproval?.FormattedInputJson ?? string.Empty;
    public bool IsPendingApprovalHighRisk => PendingWriteApproval?.RiskLevel == AgentToolRiskLevel.HighRiskWrite;
    public bool IsPendingApprovalLowRisk => PendingWriteApproval?.RiskLevel == AgentToolRiskLevel.LowRiskWrite;
    public string PendingApprovalRiskLabel => PendingWriteApproval is null
        ? string.Empty
        : PendingWriteApproval.RiskLevel == AgentToolRiskLevel.HighRiskWrite
            ? Loc.T("Loc.AgentApproval.RiskHigh")
            : Loc.T("Loc.AgentApproval.RiskLow");
    public string PendingApprovalTimeoutHint => PendingWriteApproval is null
        ? string.Empty
        : Loc.T("Loc.AgentPanel.WriteApprovalTimeoutHint");

    public AgentRuntimeState RuntimeState => _runtime?.State ?? AgentRuntimeState.Stopped;
    public bool IsRunning => _runtime?.IsRunning == true;
    public bool IsStreaming => _runtime?.IsStreaming == true;
    public bool IsStateReady => !IsStateRunning && IsModelConnectionVerified && RuntimeState == AgentRuntimeState.Ready;
    public bool IsStateRunning => RuntimeState is AgentRuntimeState.Starting or AgentRuntimeState.Running or AgentRuntimeState.Stopping;
    public bool IsStateError => RuntimeState == AgentRuntimeState.Error;
    public bool IsStateStopped => !IsStateRunning && !IsStateReady && !IsStateError;

    public bool IsModelConnectionVerified => _modelConfig?.IsConnectionVerified ?? true;
    public bool IsModelVerificationRequired => _modelConfig is not null && !_modelConfig.IsConnectionVerified;

    public string ModelVerificationNoticeText => _modelConfig?.IsAgentConnectionFailure == true
        ? Loc.T("Loc.GlobalAgent.ModelVerificationFailedNotice")
        : Loc.T("Loc.GlobalAgent.ModelVerificationRequiredNotice");

    public bool HasRuntimeCheckNotice =>
        ShowRuntimeCheckNotice &&
        _modelConfig is not null &&
        _modelConfig.HasRuntimeCheckStatus;

    public bool HasAnyNoticeBanner =>
        IsModelVerificationRequired || HasErrorDetail;

    public string RuntimeCheckNoticeText => _modelConfig?.RuntimeCheckStatusText ?? string.Empty;
    public bool IsRuntimeCheckReady => _modelConfig?.IsRuntimeCheckReady == true;
    public bool IsRuntimeCheckInfo => _modelConfig?.IsRuntimeCheckInfo == true;
    public bool IsRuntimeCheckWarning => _modelConfig?.IsRuntimeCheckWarning == true;
    public bool IsRuntimeCheckError => _modelConfig?.IsRuntimeCheckError == true;

    public bool CanSendPrompt =>
        _runtime is not null &&
        IsModelConnectionVerified &&
        !IsModelConfigOpen &&
        !_isGlobalPromptActive &&
        !string.IsNullOrWhiteSpace(PromptInput) &&
        _runtime.State is not (AgentRuntimeState.Starting or AgentRuntimeState.Stopping);

    public bool CanAbortRun => _runtime is not null && _isGlobalPromptActive;
    public bool ShowSendButton => !CanAbortRun;
    public bool CanClearOutput => HasOutput;
    public bool CanOpenModelConfig => _modelConfig is not null || _openModelConfig is not null;
    public bool CanCheckRuntimeStatus => _modelConfig is not null;

    public bool IsAuthDenyAll => _settingsService.AgentAuthorizationLevel == AgentAuthorizationLevel.DenyAll;
    public bool IsAuthManualApproval => _settingsService.AgentAuthorizationLevel == AgentAuthorizationLevel.ManualApproval;
    public bool IsAuthSmartApproval => _settingsService.AgentAuthorizationLevel == AgentAuthorizationLevel.SmartApproval;
    public bool IsAuthFullAccess => _settingsService.AgentAuthorizationLevel == AgentAuthorizationLevel.FullAccess;

    public string RuntimeStatusLabel => RuntimeState switch
    {
        AgentRuntimeState.Starting => Loc.T("Loc.AgentRuntime.State.Starting"),
        AgentRuntimeState.Ready when !IsModelConnectionVerified => Loc.T("Loc.AgentPanel.StateNotReady"),
        AgentRuntimeState.Ready => Loc.T("Loc.AgentRuntime.State.Ready"),
        AgentRuntimeState.Running => Loc.T("Loc.AgentRuntime.State.Running"),
        AgentRuntimeState.Stopping => Loc.T("Loc.AgentRuntime.State.Stopping"),
        AgentRuntimeState.Error => Loc.T("Loc.AgentRuntime.State.Error"),
        _ => Loc.T("Loc.AgentRuntime.State.Stopped")
    };

    public string CurrentModelLabel
    {
        get
        {
            var model = _settingsService.AgentModel;
            return string.IsNullOrWhiteSpace(model)
                ? Loc.T("Loc.AgentPanel.NotConfiguredHint")
                : Loc.F("Loc.AgentPanel.ModelFormat", model);
        }
    }

    public string AuthorizationBadgeLabel =>
        AgentRuntimeService.GetAuthorizationLabel(_settingsService.AgentAuthorizationLevel);

    public string StatusDetail =>
        AgentRuntimeService.GetAuthorizationDescription(_settingsService.AgentAuthorizationLevel);

    public string ErrorDetail => _transientError ?? _runtime?.LastError ?? string.Empty;
    public bool HasErrorDetail => !string.IsNullOrWhiteSpace(ErrorDetail);
    public double ChatFlowMaxWidth => 780;

    public GlobalAgentChatViewModel(
        DesktopSettingsService settingsService,
        Action? openModelConfig = null,
        AgentRuntimeService? agentRuntimeService = null,
        AgentSettingsViewModel? modelConfig = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _openModelConfig = openModelConfig;
        _runtime = agentRuntimeService ?? AgentRuntimeService.Shared;
        _modelConfig = modelConfig;

        SyncAuthorizationOptionFromSettings();

        if (_runtime is not null)
        {
            _runtime.RegisterApprovalHost(this, workspace: null);
            _pendingWriteApproval = _runtime.GetPendingWriteApprovalForGlobal();

            _runtime.StateChanged += OnRuntimeStateChanged;
            _runtime.TextDeltaReceived += OnTextDeltaReceived;
            _runtime.ToolExecutionChanged += OnToolExecutionChanged;
            _runtime.PendingWriteApprovalChanged += OnPendingWriteApprovalChanged;
            _runtime.WriteApprovalResolved += OnWriteApprovalResolved;
            _runtime.RunSettled += OnRunSettled;
            _runtime.ErrorOccurred += OnErrorOccurred;
        }

        if (_modelConfig is not null)
        {
            _modelConfig.PropertyChanged += OnModelConfigPropertyChanged;
            _modelConfig.ConnectionTestSucceeded += OnModelConfigConnectionTestSucceeded;
        }

        _settingsService.AgentSettingsChanged += OnAgentSettingsChanged;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    partial void OnSelectedAuthorizationOptionChanged(AgentAuthorizationOption? value)
    {
        if (_syncingAuthSelection || value is null)
            return;

        _settingsService.AgentAuthorizationLevel = value.Level;
        RefreshAuthorizationBindings();
    }

    [RelayCommand]
    private void SelectAuthDenyAll() => SetAuthorizationLevel(AgentAuthorizationLevel.DenyAll);

    [RelayCommand]
    private void SelectAuthManualApproval() => SetAuthorizationLevel(AgentAuthorizationLevel.ManualApproval);

    [RelayCommand]
    private void SelectAuthSmartApproval() => SetAuthorizationLevel(AgentAuthorizationLevel.SmartApproval);

    [RelayCommand]
    private void SelectAuthFullAccess() => SetAuthorizationLevel(AgentAuthorizationLevel.FullAccess);

    private void SetAuthorizationLevel(AgentAuthorizationLevel level)
    {
        if (_settingsService.AgentAuthorizationLevel != level)
            _settingsService.AgentAuthorizationLevel = level;

        SyncAuthorizationOptionFromSettings();
        RefreshAuthorizationBindings();
    }

    [RelayCommand(CanExecute = nameof(CanOpenModelConfig))]
    private void OpenModelConfig()
    {
        if (_modelConfig is not null)
        {
            _modelConfig.IsModalMode = true;
            IsModelConfigOpen = true;
            return;
        }

        _openModelConfig?.Invoke();
    }

    [RelayCommand]
    public void CloseModelConfig()
    {
        _modelConfig?.CancelInFlightRequests();
        if (IsModelConfigOpen)
            IsModelConfigOpen = false;
    }

    [RelayCommand(CanExecute = nameof(CanCheckRuntimeStatus))]
    private void CheckRuntimeStatus()
    {
        if (_modelConfig is null)
            return;

        _modelConfig.CheckRuntimeStatus();
        ShowRuntimeCheckNotice = true;
        RefreshRuntimeCheckBindings();
    }

    [RelayCommand]
    private void DismissRuntimeCheckNotice()
    {
        ShowRuntimeCheckNotice = false;
    }

    [RelayCommand(CanExecute = nameof(CanAbortRun))]
    private async Task AbortRunAsync()
    {
        if (_runtime is null)
            return;

        try
        {
            await _runtime.AbortRunAsync(AgentRuntimeService.GlobalSessionId).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _transientError = ex.Message;
            RefreshRuntimeBindings();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSendPrompt))]
    private async Task SendPromptAsync()
    {
        if (_runtime is null || !IsModelConnectionVerified || IsModelConfigOpen || _isGlobalPromptActive)
            return;

        var prompt = PromptInput.Trim();
        if (string.IsNullOrEmpty(prompt))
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
        _isGlobalPromptActive = true;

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
            var formatPrefs = _settingsService.GetFormatPreferencesSnapshot();
            var context = new AgentTurnContext(
                SessionId: AgentRuntimeService.GlobalSessionId,
                CallerScope: AgentCallerScope.BuiltInGlobal,
                OfficeTagVisibility: formatPrefs.BuildAgentTagVisibility());
            await _runtime.PromptAsync(prompt, context, ownerWorkspace: null).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _isGlobalPromptActive = false;
            _transientError = OpenAiCompatibleLlmClient.SanitizeErrorText(ex.Message, _settingsService.AgentApiKey);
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

    [RelayCommand(CanExecute = nameof(CanClearOutput))]
    private void ClearOutput()
    {
        _outputBuilder.Clear();
        _activeAssistantMessage = null;
        Messages.Clear();
        _transientError = null;
        StreamingOutput = string.Empty;
        _runtime?.ClearSession(AgentRuntimeService.GlobalSessionId);
        NotifyOutputPresenceChanged();
        RefreshRuntimeBindings();
    }

    [RelayCommand(CanExecute = nameof(HasPendingWriteApproval))]
    private void ApproveWriteApproval()
    {
        var request = PendingWriteApproval;
        if (request is null || _runtime is null)
            return;

        _runtime.ResolveWriteApproval(request.RequestId, approved: true, callerWorkspace: null);
    }

    [RelayCommand(CanExecute = nameof(HasPendingWriteApproval))]
    private void DenyWriteApproval()
    {
        var request = PendingWriteApproval;
        if (request is null || _runtime is null)
            return;

        _runtime.ResolveWriteApproval(request.RequestId, approved: false, callerWorkspace: null);
    }

    private void OnModelConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is
            nameof(AgentSettingsViewModel.IsConnectionVerified) or
            nameof(AgentSettingsViewModel.IsAgentConnectionFailure) or
            nameof(AgentSettingsViewModel.AgentConnectionTestSucceeded) or
            nameof(AgentSettingsViewModel.RuntimeCheckStatusText) or
            nameof(AgentSettingsViewModel.RuntimeCheckSeverity))
        {
            RunOnUiThread(() =>
            {
                RefreshModelVerificationBindings();
                RefreshRuntimeCheckBindings();
                OnPropertyChanged(nameof(HasAnyNoticeBanner));
                OnPropertyChanged(nameof(HasHeaderAlertsOrApproval));
            });
        }
    }

    private void OnModelConfigConnectionTestSucceeded(object? sender, EventArgs e)
    {
        RunOnUiThread(() =>
        {
            RefreshModelVerificationBindings();
            if (IsModelConfigOpen)
                IsModelConfigOpen = false;
        });
    }

    private void OnRuntimeStateChanged(object? sender, AgentRuntimeState state) =>
        RunOnUiThread(RefreshRuntimeBindings);

    private void OnTextDeltaReceived(object? sender, AgentTextDeltaEvent evt)
    {
        if (!string.Equals(evt.SessionId, AgentRuntimeService.GlobalSessionId, StringComparison.Ordinal))
            return;

        RunOnUiThread(() =>
        {
            _awaitingFirstAssistantChunk = false;
            _outputBuilder.Append(evt.Delta);

            if (_activeAssistantMessage is null)
            {
                _activeAssistantMessage = AgentChatMessageItem.CreateAssistant(isStreaming: true);
                Messages.Add(_activeAssistantMessage);
                NotifyOutputPresenceChanged();
            }

            _activeAssistantMessage.AppendDelta(evt.Delta);
            StreamingOutput = _outputBuilder.ToString();
            RequestScrollToBottom();
        });
    }

    private void OnToolExecutionChanged(object? sender, AgentToolExecutionEvent toolEvent)
    {
        if (!string.Equals(toolEvent.SessionId, AgentRuntimeService.GlobalSessionId, StringComparison.Ordinal))
            return;

        RunOnUiThread(() =>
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
        });
    }

    private void OnPendingWriteApprovalChanged(object? sender, AgentWriteApprovalRequest? request)
    {
        RunOnUiThread(() =>
        {
            if (_runtime is null)
            {
                PendingWriteApproval = null;
                return;
            }

            PendingWriteApproval = request is not null && _runtime.IsWriteApprovalOwnedBy(request.RequestId, workspace: null)
                ? request
                : null;
        });
    }

    private void OnWriteApprovalResolved(object? sender, AgentWriteApprovalResolutionEvent resolution) =>
        RunOnUiThread(() =>
        {
            if (resolution.OwnerWorkspace is not null)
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
        });

    private void OnErrorOccurred(object? sender, AgentErrorEvent evt)
    {
        if (!string.Equals(evt.SessionId, AgentRuntimeService.GlobalSessionId, StringComparison.Ordinal))
            return;

        RunOnUiThread(() =>
        {
            _transientError = evt.ErrorMessage;
            FinalizeActiveAssistantMessage(removeIfEmpty: true);
            if (!string.IsNullOrWhiteSpace(evt.ErrorMessage))
            {
                Messages.Add(AgentChatMessageItem.CreateNotice(AgentChatNoticeTone.Error, evt.ErrorMessage));
            }

            if (_outputBuilder.Length > 0)
            {
                if (_outputBuilder[^1] != '\n')
                    _outputBuilder.Append('\n');
                _outputBuilder.Append('[');
                _outputBuilder.Append(Loc.T("Loc.AgentPanel.ErrorPrefix"));
                _outputBuilder.Append("] ");
                _outputBuilder.AppendLine(evt.ErrorMessage);
                StreamingOutput = _outputBuilder.ToString();
            }

            NotifyOutputPresenceChanged();
            RequestScrollToBottom();
            RefreshRuntimeBindings();
        });
    }

    private void OnRunSettled(object? sender, AgentRunSettledEvent evt)
    {
        if (!string.Equals(evt.SessionId, AgentRuntimeService.GlobalSessionId, StringComparison.Ordinal))
            return;

        RunOnUiThread(() =>
        {
            _isGlobalPromptActive = false;
            FinalizeActiveAssistantMessage(removeIfEmpty: true);

            if (evt.WasAborted)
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
        });
    }

    private void OnAgentSettingsChanged(object? sender, EventArgs e) =>
        RunOnUiThread(() =>
        {
            SyncAuthorizationOptionFromSettings();
            RefreshAuthorizationBindings();
            RefreshRuntimeBindings();
        });

    private void OnLanguageChanged(object? sender, string languageCode) =>
        RunOnUiThread(() =>
        {
            AuthorizationOptions = AgentRuntimeService.BuildAuthorizationOptions();
            SyncAuthorizationOptionFromSettings();
            RefreshAuthorizationBindings();
            RefreshRuntimeBindings();
            RefreshModelVerificationBindings();
            RefreshRuntimeCheckBindings();
            foreach (var message in Messages)
                message.NotifyLocalizationChanged();
            OnPropertyChanged(nameof(PendingApprovalRiskLabel));
            OnPropertyChanged(nameof(PendingApprovalTimeoutHint));
        });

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
        OnPropertyChanged(nameof(CanClearOutput));
        ClearOutputCommand.NotifyCanExecuteChanged();
    }

    private void RequestScrollToBottom() =>
        ScrollToBottomRequested?.Invoke(this, EventArgs.Empty);

    private void SyncAuthorizationOptionFromSettings()
    {
        _syncingAuthSelection = true;
        try
        {
            var level = _settingsService.AgentAuthorizationLevel;
            SelectedAuthorizationOption = AuthorizationOptions.FirstOrDefault(o => o.Level == level)
                ?? AuthorizationOptions.FirstOrDefault();
        }
        finally
        {
            _syncingAuthSelection = false;
        }
    }

    private void RefreshAuthorizationBindings()
    {
        OnPropertyChanged(nameof(AuthorizationBadgeLabel));
        OnPropertyChanged(nameof(StatusDetail));
        OnPropertyChanged(nameof(IsAuthDenyAll));
        OnPropertyChanged(nameof(IsAuthManualApproval));
        OnPropertyChanged(nameof(IsAuthSmartApproval));
        OnPropertyChanged(nameof(IsAuthFullAccess));
    }

    private void RefreshModelVerificationBindings()
    {
        OnPropertyChanged(nameof(IsModelConnectionVerified));
        OnPropertyChanged(nameof(IsModelVerificationRequired));
        OnPropertyChanged(nameof(ModelVerificationNoticeText));
        OnPropertyChanged(nameof(HasAnyNoticeBanner));
        OnPropertyChanged(nameof(HasHeaderAlertsOrApproval));
        OnPropertyChanged(nameof(IsStateReady));
        OnPropertyChanged(nameof(IsStateStopped));
        OnPropertyChanged(nameof(RuntimeStatusLabel));
        OnPropertyChanged(nameof(CanSendPrompt));
        SendPromptCommand.NotifyCanExecuteChanged();
    }

    private void RefreshRuntimeCheckBindings()
    {
        OnPropertyChanged(nameof(HasRuntimeCheckNotice));
        OnPropertyChanged(nameof(HasAnyNoticeBanner));
        OnPropertyChanged(nameof(HasHeaderAlertsOrApproval));
        OnPropertyChanged(nameof(RuntimeCheckNoticeText));
        OnPropertyChanged(nameof(IsRuntimeCheckReady));
        OnPropertyChanged(nameof(IsRuntimeCheckInfo));
        OnPropertyChanged(nameof(IsRuntimeCheckWarning));
        OnPropertyChanged(nameof(IsRuntimeCheckError));

        if (HasRuntimeCheckNotice)
        {
            var severity = IsRuntimeCheckError
                ? PawlyCAT.Desktop.Services.ToastSeverity.Error
                : IsRuntimeCheckWarning
                    ? PawlyCAT.Desktop.Services.ToastSeverity.Warning
                    : IsRuntimeCheckReady
                        ? PawlyCAT.Desktop.Services.ToastSeverity.Success
                        : PawlyCAT.Desktop.Services.ToastSeverity.Info;
            PawlyCAT.Desktop.Services.AppToastService.Instance.Show(RuntimeCheckNoticeText, severity);
        }
    }

    private void RefreshRuntimeBindings()
    {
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
        OnPropertyChanged(nameof(CurrentModelLabel));
        OnPropertyChanged(nameof(StatusDetail));
        OnPropertyChanged(nameof(AuthorizationBadgeLabel));
        OnPropertyChanged(nameof(ErrorDetail));
        OnPropertyChanged(nameof(HasErrorDetail));
        OnPropertyChanged(nameof(HasAnyNoticeBanner));
        OnPropertyChanged(nameof(HasHeaderAlertsOrApproval));
        RefreshModelVerificationBindings();
        RefreshRuntimeCheckBindings();

        AbortRunCommand.NotifyCanExecuteChanged();
        SendPromptCommand.NotifyCanExecuteChanged();
        ClearOutputCommand.NotifyCanExecuteChanged();
    }

    private void RunOnUiThread(Action action)
    {
        if (_disposed)
            return;

        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_runtime is not null)
        {
            _runtime.UnregisterApprovalHost(this, denyIfOwnerOrLast: true);
            _runtime.StateChanged -= OnRuntimeStateChanged;
            _runtime.TextDeltaReceived -= OnTextDeltaReceived;
            _runtime.ToolExecutionChanged -= OnToolExecutionChanged;
            _runtime.PendingWriteApprovalChanged -= OnPendingWriteApprovalChanged;
            _runtime.WriteApprovalResolved -= OnWriteApprovalResolved;
            _runtime.RunSettled -= OnRunSettled;
            _runtime.ErrorOccurred -= OnErrorOccurred;
        }

        if (_modelConfig is not null)
        {
            _modelConfig.PropertyChanged -= OnModelConfigPropertyChanged;
            _modelConfig.ConnectionTestSucceeded -= OnModelConfigConnectionTestSucceeded;
        }

        _settingsService.AgentSettingsChanged -= OnAgentSettingsChanged;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
    }
}
