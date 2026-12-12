using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public enum RuntimeCheckSeverity
{
    None = 0,
    Ready = 1,
    Info = 2,
    Warning = 3,
    Error = 4
}

public sealed partial class AgentSettingsViewModel : ViewModelBase, IDisposable
{
    private static readonly HttpClient SharedHttpClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private static readonly TimeSpan FetchModelsTimeout = TimeSpan.FromSeconds(15);

    private readonly DesktopSettingsService _settingsService;
    private readonly AgentRuntimeService? _agentRuntimeService;
    private readonly OpenAiModelConnectivityTester _connectivityTester;
    private readonly Action? _returnToChat;
    private readonly Action? _closeModal;
    private CancellationTokenSource? _fetchModelsCts;
    private CancellationTokenSource? _testConnectionCts;
    private string? _verifiedConfigSignature;
    private bool _isUpdatingAvailableModels;
    private bool _hasRunRuntimeCheck;
    private bool _disposed;

    public event EventHandler? ConnectionTestSucceeded;

    [ObservableProperty]
    private string _agentBaseUrl;

    [ObservableProperty]
    private string _agentApiKey;

    [ObservableProperty]
    private string _agentModel;

    [ObservableProperty]
    private string _agentThinkingLevel;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseModalCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReturnToChatCommand))]
    [NotifyPropertyChangedFor(nameof(CanCloseModal))]
    [NotifyPropertyChangedFor(nameof(CanReturnToChat))]
    [NotifyPropertyChangedFor(nameof(ModalCloseButtonText))]
    private bool _isModalMode;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(TestAgentConnectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelTestAgentConnectionCommand))]
    [NotifyPropertyChangedFor(nameof(CanTestAgentConnection))]
    [NotifyPropertyChangedFor(nameof(CanCancelTestConnection))]
    [NotifyPropertyChangedFor(nameof(TestConnectionButtonText))]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(IsConnectionStatusNeutral))]
    [NotifyPropertyChangedFor(nameof(IsAgentConnectionNeutralStatus))]
    private bool _isTestingAgentConnection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAgentConnectionStatus))]
    private string _agentConnectionStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAgentConnectionSuccess))]
    [NotifyPropertyChangedFor(nameof(IsAgentConnectionFailure))]
    [NotifyPropertyChangedFor(nameof(IsAgentConnectionNeutralStatus))]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(IsConnectionStatusNeutral))]
    private bool? _agentConnectionTestSucceeded;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ReturnToChatCommand))]
    [NotifyPropertyChangedFor(nameof(CanReturnToChat))]
    [NotifyPropertyChangedFor(nameof(ConnectionStatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(IsConnectionStatusNeutral))]
    [NotifyPropertyChangedFor(nameof(ModalCloseButtonText))]
    private bool _isConnectionVerified;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FetchAgentModelsCommand))]
    [NotifyPropertyChangedFor(nameof(CanFetchAgentModels))]
    [NotifyPropertyChangedFor(nameof(FetchModelsButtonText))]
    private bool _isFetchingAgentModels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAgentModelsStatus))]
    private string _agentModelsStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFetchModelsSuccess))]
    [NotifyPropertyChangedFor(nameof(IsFetchModelsFailure))]
    private bool? _fetchModelsSucceeded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRuntimeCheckStatus))]
    private string _runtimeCheckStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRuntimeCheckReady))]
    [NotifyPropertyChangedFor(nameof(IsRuntimeCheckInfo))]
    [NotifyPropertyChangedFor(nameof(IsRuntimeCheckWarning))]
    [NotifyPropertyChangedFor(nameof(IsRuntimeCheckError))]
    private RuntimeCheckSeverity _runtimeCheckSeverity = RuntimeCheckSeverity.None;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopRuntimeCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestartRuntimeCommand))]
    [NotifyPropertyChangedFor(nameof(CanStopRuntime))]
    [NotifyPropertyChangedFor(nameof(CanRestartRuntime))]
    private bool _isManagingRuntime;

    public ObservableCollection<string> AgentAvailableModels { get; } = [];

    public IReadOnlyList<string> ThinkingLevels => DesktopSettingsService.SupportedThinkingLevels;

    /// <summary>
    /// Model connectivity testing is completely independent of Pi runtime state.
    /// </summary>
    public bool CanTestAgentConnection => !IsTestingAgentConnection;
    public bool CanCancelTestConnection => IsTestingAgentConnection;
    public bool HasAgentConnectionStatus => !string.IsNullOrWhiteSpace(AgentConnectionStatusText);
    public bool IsAgentConnectionSuccess => AgentConnectionTestSucceeded == true;
    public bool IsAgentConnectionFailure => AgentConnectionTestSucceeded == false;
    public bool IsAgentConnectionNeutralStatus => HasAgentConnectionStatus && AgentConnectionTestSucceeded is null;

    public bool CanCloseModal => IsModalMode && _closeModal is not null;
    public bool CanReturnToChat => !IsModalMode && IsConnectionVerified && _returnToChat is not null;
    public bool IsConnectionStatusNeutral => !IsConnectionVerified && !IsTestingAgentConnection && !IsAgentConnectionFailure;

    public string ModalCloseButtonText => IsConnectionVerified
        ? Loc.T("Loc.AgentSettings.CloseModalBtn")
        : Loc.T("Loc.AgentSettings.CancelModalBtn");

    public string ConnectionStatusBadgeText
    {
        get
        {
            if (IsTestingAgentConnection)
                return Loc.T("Loc.AgentSettings.StatusTesting");
            if (IsConnectionVerified)
                return Loc.T("Loc.AgentSettings.StatusConnected");
            if (IsAgentConnectionFailure)
                return Loc.T("Loc.AgentSettings.StatusFailed");
            return Loc.T("Loc.AgentSettings.StatusNotConnected");
        }
    }

    public AgentRuntimeState RuntimeState => _agentRuntimeService?.State ?? AgentRuntimeState.Stopped;
    public bool IsRuntimeReady => RuntimeState == AgentRuntimeState.Ready;
    public bool IsRuntimeActive => RuntimeState is AgentRuntimeState.Starting or AgentRuntimeState.Running or AgentRuntimeState.Stopping;
    public bool IsRuntimeError => RuntimeState == AgentRuntimeState.Error;
    public bool IsRuntimeStopped => RuntimeState == AgentRuntimeState.Stopped;
    public bool IsRuntimeStreaming => _agentRuntimeService?.IsStreaming == true;

    public bool RequiresRuntimeRestart => false;

    public bool CanStopRuntime =>
        _agentRuntimeService is { IsRunning: true } &&
        _agentRuntimeService.State != AgentRuntimeState.Stopping &&
        !_agentRuntimeService.IsStreaming &&
        !IsManagingRuntime;

    public bool CanRestartRuntime =>
        _agentRuntimeService is { IsRunning: true } &&
        _agentRuntimeService.State != AgentRuntimeState.Stopping &&
        !_agentRuntimeService.IsStreaming &&
        !IsManagingRuntime;

    public string RuntimeStatusBadgeText => RuntimeState switch
    {
        AgentRuntimeState.Starting => Loc.T("Loc.AgentRuntime.State.Starting"),
        AgentRuntimeState.Ready => Loc.T("Loc.AgentRuntime.State.Ready"),
        AgentRuntimeState.Running => Loc.T("Loc.AgentRuntime.State.Running"),
        AgentRuntimeState.Stopping => Loc.T("Loc.AgentRuntime.State.Stopping"),
        AgentRuntimeState.Error => Loc.T("Loc.AgentRuntime.State.Error"),
        _ => Loc.T("Loc.AgentRuntime.State.Stopped")
    };

    public bool HasRuntimeCheckStatus => !string.IsNullOrWhiteSpace(RuntimeCheckStatusText);
    public bool IsRuntimeCheckReady => RuntimeCheckSeverity == RuntimeCheckSeverity.Ready;
    public bool IsRuntimeCheckInfo => RuntimeCheckSeverity == RuntimeCheckSeverity.Info;
    public bool IsRuntimeCheckWarning => RuntimeCheckSeverity == RuntimeCheckSeverity.Warning;
    public bool IsRuntimeCheckError => RuntimeCheckSeverity == RuntimeCheckSeverity.Error;

    public bool CanFetchAgentModels => !IsFetchingAgentModels;
    public bool HasAgentModelsStatus => !string.IsNullOrWhiteSpace(AgentModelsStatusText);
    public bool IsFetchModelsSuccess => FetchModelsSucceeded == true;
    public bool IsFetchModelsFailure => FetchModelsSucceeded == false;

    public string TestConnectionButtonText => IsTestingAgentConnection
        ? Loc.T("Loc.Settings.Agent.TestingButton")
        : Loc.T("Loc.Settings.Agent.TestButton");

    public string FetchModelsButtonText => IsFetchingAgentModels
        ? Loc.T("Loc.Settings.Agent.FetchingModelsButton")
        : Loc.T("Loc.Settings.Agent.FetchModelsButton");

    public string AgentIsolatedDirHint => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PawlyCAT");

    public bool HasApiKeyPersistenceWarning =>
        !_settingsService.IsSecretPersistenceSupported ||
        _settingsService.HasUnpersistedAgentApiKey ||
        _settingsService.HasPendingLegacyKeyMigration ||
        !string.IsNullOrWhiteSpace(_settingsService.LastSecretPersistenceError);

    public string ApiKeyPersistenceWarningTitle => Loc.T("Loc.Settings.Agent.ApiKeyPersistenceWarningTitle");

    public string ApiKeyPersistenceWarningText
    {
        get
        {
            if (!_settingsService.IsSecretPersistenceSupported)
                return Loc.T("Loc.Settings.Agent.ApiKeyPersistenceUnsupported");

            if (_settingsService.HasPendingLegacyKeyMigration)
                return Loc.T("Loc.Settings.Agent.ApiKeyMigrationFailed");

            if (_settingsService.HasUnpersistedAgentApiKey ||
                !string.IsNullOrWhiteSpace(_settingsService.LastSecretPersistenceError))
            {
                return Loc.T("Loc.Settings.Agent.ApiKeyPersistenceFailed");
            }

            return string.Empty;
        }
    }

    public AgentSettingsViewModel(
        DesktopSettingsService settingsService,
        AgentRuntimeService? agentRuntimeService = null,
        Action? returnToChat = null,
        Action? closeModal = null,
        OpenAiModelConnectivityTester? connectivityTester = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _agentRuntimeService = agentRuntimeService ?? AgentRuntimeService.Shared;
        _connectivityTester = connectivityTester ?? OpenAiModelConnectivityTester.Shared;
        _returnToChat = returnToChat;
        _closeModal = closeModal;

        _agentBaseUrl = settingsService.AgentBaseUrl;
        _agentApiKey = settingsService.AgentApiKey;
        _agentModel = settingsService.AgentModel;
        _agentThinkingLevel = settingsService.AgentThinkingLevel;

        _verifiedConfigSignature = settingsService.AgentVerifiedConfigSignature;
        if (!string.IsNullOrWhiteSpace(_agentBaseUrl) &&
            !string.IsNullOrWhiteSpace(_agentModel) &&
            !_settingsService.HasUnpersistedAgentApiKey &&
            string.IsNullOrWhiteSpace(_settingsService.LastSecretPersistenceError) &&
            !string.IsNullOrEmpty(_verifiedConfigSignature) &&
            string.Equals(ComputeModelConfigSignature(), _verifiedConfigSignature, StringComparison.Ordinal))
        {
            _isConnectionVerified = true;
            _agentConnectionTestSucceeded = true;
        }

        _settingsService.AgentSettingsChanged += OnAgentSettingsChanged;
        _settingsService.AgentApiConfigurationRestored += OnAgentApiConfigurationRestored;
        if (_agentRuntimeService is not null)
            _agentRuntimeService.StateChanged += OnRuntimeStateChanged;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(AgentIsolatedDirHint));
        OnPropertyChanged(nameof(TestConnectionButtonText));
        OnPropertyChanged(nameof(FetchModelsButtonText));
        OnPropertyChanged(nameof(ConnectionStatusBadgeText));
        OnPropertyChanged(nameof(RuntimeStatusBadgeText));
        OnPropertyChanged(nameof(ModalCloseButtonText));
        RefreshApiKeyPersistenceWarning();

        if (_hasRunRuntimeCheck)
            EvaluateRuntimeStatusReadOnly();
    }

    public void CancelInFlightRequests()
    {
        CancelPendingConnectionTest();
        CancelPendingModelFetch();
    }

    [RelayCommand(CanExecute = nameof(CanReturnToChat))]
    private void ReturnToChat()
    {
        if (IsConnectionVerified)
            _returnToChat?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanCloseModal))]
    private void CloseModal()
    {
        CancelInFlightRequests();
        _closeModal?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanCancelTestConnection))]
    private void CancelTestAgentConnection()
    {
        CancelPendingConnectionTest();
    }

    /// <summary>
    /// Read-only inspection of the native in-process PawlyAgent runtime state.
    /// Does not invoke any model endpoint and never interrupts active chat.
    /// </summary>
    [RelayCommand]
    public void CheckRuntimeStatus()
    {
        _hasRunRuntimeCheck = true;
        EvaluateRuntimeStatusReadOnly();
    }

    [RelayCommand(CanExecute = nameof(CanStopRuntime))]
    private async Task StopRuntimeAsync()
    {
        if (_agentRuntimeService is null || _agentRuntimeService.IsStreaming)
            return;

        IsManagingRuntime = true;
        try
        {
            await _agentRuntimeService.StopAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _hasRunRuntimeCheck = true;
            RuntimeCheckSeverity = RuntimeCheckSeverity.Error;
            RuntimeCheckStatusText = OpenAiModelConnectivityTester.SanitizeErrorText(ex.Message, AgentApiKey);
        }
        finally
        {
            IsManagingRuntime = false;
            RefreshRuntimeStatusProperties();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRestartRuntime))]
    private async Task RestartRuntimeAsync()
    {
        if (_agentRuntimeService is null || _agentRuntimeService.IsStreaming)
            return;

        IsManagingRuntime = true;
        try
        {
            await _agentRuntimeService.StopAsync().ConfigureAwait(true);
            await _agentRuntimeService.StartAsync().ConfigureAwait(true);
            if (_hasRunRuntimeCheck)
                EvaluateRuntimeStatusReadOnly();
        }
        catch (Exception ex)
        {
            _hasRunRuntimeCheck = true;
            RuntimeCheckSeverity = RuntimeCheckSeverity.Error;
            RuntimeCheckStatusText = OpenAiModelConnectivityTester.SanitizeErrorText(ex.Message, AgentApiKey);
        }
        finally
        {
            IsManagingRuntime = false;
            RefreshRuntimeStatusProperties();
        }
    }

    private void EvaluateRuntimeStatusReadOnly()
    {
        var runtime = _agentRuntimeService ?? AgentRuntimeService.Shared;
        if (runtime is null)
        {
            RuntimeCheckSeverity = RuntimeCheckSeverity.Error;
            RuntimeCheckStatusText = Loc.T("Loc.AgentSettings.RuntimeCheck.ServiceUnavailable");
            return;
        }

        switch (runtime.State)
        {
            case AgentRuntimeState.Running:
                RuntimeCheckSeverity = RuntimeCheckSeverity.Info;
                RuntimeCheckStatusText = Loc.T("Loc.AgentSettings.RuntimeCheck.ActiveConversation");
                return;

            case AgentRuntimeState.Ready:
                RuntimeCheckSeverity = RuntimeCheckSeverity.Ready;
                RuntimeCheckStatusText = Loc.F("Loc.AgentSettings.RuntimeCheck.NativeReadyFormat", runtime.RegisteredToolCount);
                return;

            case AgentRuntimeState.Starting:
            case AgentRuntimeState.Stopping:
                RuntimeCheckSeverity = RuntimeCheckSeverity.Info;
                RuntimeCheckStatusText = Loc.F("Loc.AgentSettings.RuntimeCheck.TransitionalFormat", RuntimeStatusBadgeText);
                return;

            case AgentRuntimeState.Error:
            {
                RuntimeCheckSeverity = RuntimeCheckSeverity.Error;
                var sanitizedError = OpenAiModelConnectivityTester.SanitizeErrorText(runtime.LastError, AgentApiKey);
                RuntimeCheckStatusText = string.IsNullOrWhiteSpace(sanitizedError)
                    ? Loc.T("Loc.AgentSettings.RuntimeCheck.ErrorNoDetail")
                    : Loc.F("Loc.AgentSettings.RuntimeCheck.ErrorWithDetailFormat", sanitizedError);
                return;
            }

            default:
                RuntimeCheckSeverity = RuntimeCheckSeverity.Info;
                RuntimeCheckStatusText = Loc.T("Loc.AgentSettings.RuntimeCheck.NativeStopped");
                return;
        }
    }

    private void RefreshApiKeyPersistenceWarning()
    {
        OnPropertyChanged(nameof(HasApiKeyPersistenceWarning));
        OnPropertyChanged(nameof(ApiKeyPersistenceWarningTitle));
        OnPropertyChanged(nameof(ApiKeyPersistenceWarningText));
    }

    private void RefreshRuntimeStatusProperties()
    {
        OnPropertyChanged(nameof(RuntimeState));
        OnPropertyChanged(nameof(IsRuntimeReady));
        OnPropertyChanged(nameof(IsRuntimeActive));
        OnPropertyChanged(nameof(IsRuntimeError));
        OnPropertyChanged(nameof(IsRuntimeStopped));
        OnPropertyChanged(nameof(IsRuntimeStreaming));
        OnPropertyChanged(nameof(RuntimeStatusBadgeText));
        OnPropertyChanged(nameof(RequiresRuntimeRestart));
        OnPropertyChanged(nameof(CanStopRuntime));
        OnPropertyChanged(nameof(CanRestartRuntime));
        StopRuntimeCommand.NotifyCanExecuteChanged();
        RestartRuntimeCommand.NotifyCanExecuteChanged();

        if (_hasRunRuntimeCheck)
            EvaluateRuntimeStatusReadOnly();
    }

    private void OnAgentApiConfigurationRestored(object? sender, EventArgs e)
    {
        RunOnUiThread(() =>
        {
            var configuration = _settingsService.GetLlmApiConfiguration();
            _verifiedConfigSignature = null;
            AgentBaseUrl = configuration.Endpoint;
            AgentModel = configuration.Model;
            AgentApiKey = configuration.ApiKey;
            SyncVerificationWithCurrentConfig(clearStatusOnMismatch: true);
        });
    }

    private void OnAgentSettingsChanged(object? sender, EventArgs e)
    {
        RunOnUiThread(() =>
        {
            RefreshApiKeyPersistenceWarning();
            OnPropertyChanged(nameof(RequiresRuntimeRestart));
            if (!_isUpdatingAvailableModels)
                SyncVerificationWithCurrentConfig(clearStatusOnMismatch: false);
        });
    }

    private void OnLanguageChanged(object? sender, string languageCode)
    {
        RunOnUiThread(RefreshLocalization);
    }

    private void OnRuntimeStateChanged(object? sender, AgentRuntimeState state)
    {
        RunOnUiThread(RefreshRuntimeStatusProperties);
    }

    partial void OnAgentBaseUrlChanged(string value)
    {
        _settingsService.AgentBaseUrl = value;
        if (!_isUpdatingAvailableModels)
        {
            CancelPendingConnectionTest();
            SyncVerificationWithCurrentConfig(clearStatusOnMismatch: true);
        }

        CancelPendingModelFetch();
        var preservedModel = AgentModel;
        _isUpdatingAvailableModels = true;
        try
        {
            if (AgentAvailableModels.Count > 0)
                AgentAvailableModels.Clear();
            if (!string.Equals(AgentModel, preservedModel, StringComparison.Ordinal))
                AgentModel = preservedModel;
        }
        finally
        {
            _isUpdatingAvailableModels = false;
        }

        FetchModelsSucceeded = null;
        AgentModelsStatusText = string.Empty;
    }

    partial void OnAgentApiKeyChanged(string value)
    {
        _settingsService.AgentApiKey = value;
        if (!_isUpdatingAvailableModels)
        {
            CancelPendingConnectionTest();
            SyncVerificationWithCurrentConfig(clearStatusOnMismatch: true);
        }

        RefreshApiKeyPersistenceWarning();
    }

    partial void OnAgentModelChanged(string value)
    {
        _settingsService.AgentModel = value;
        if (!_isUpdatingAvailableModels)
        {
            CancelPendingConnectionTest();
            SyncVerificationWithCurrentConfig(clearStatusOnMismatch: true);
        }
    }

    partial void OnAgentThinkingLevelChanged(string value)
    {
        var normalized = DesktopSettingsService.NormalizeThinkingLevel(value);
        if (!string.Equals(value, normalized, StringComparison.Ordinal))
        {
            AgentThinkingLevel = normalized;
            return;
        }

        _settingsService.AgentThinkingLevel = normalized;
    }

    private void SyncVerificationWithCurrentConfig(bool clearStatusOnMismatch)
    {
        var currentSignature = ComputeModelConfigSignature();
        var matchesVerified = _verifiedConfigSignature is not null &&
                              string.Equals(_verifiedConfigSignature, currentSignature, StringComparison.Ordinal);

        if (matchesVerified)
        {
            if (!IsConnectionVerified)
                IsConnectionVerified = true;
            return;
        }

        if (IsConnectionVerified)
            IsConnectionVerified = false;

        if (clearStatusOnMismatch)
        {
            if (AgentConnectionTestSucceeded is not null)
                AgentConnectionTestSucceeded = null;
            if (!string.IsNullOrEmpty(AgentConnectionStatusText))
                AgentConnectionStatusText = string.Empty;
        }
    }

    private string ComputeModelConfigSignature()
        => _settingsService.ComputeAgentModelConfigSignature();

    [RelayCommand(CanExecute = nameof(CanFetchAgentModels))]
    private async Task FetchAgentModelsAsync(CancellationToken cancellationToken)
    {
        var baseUrl = (AgentBaseUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            FetchModelsSucceeded = false;
            AgentModelsStatusText = Loc.F(
                "Loc.Settings.Agent.FetchModelsFailedFormat",
                Loc.T("Loc.Settings.Agent.FetchModelsBaseUrlRequired"));
            return;
        }

        var endpointUri = DesktopSettingsService.BuildOpenAiModelsUri(baseUrl);
        if (endpointUri is null || !PawlyCAT.Desktop.Services.DesktopAiContentClient.IsAllowedEndpoint(endpointUri))
        {
            FetchModelsSucceeded = false;
            AgentModelsStatusText = Loc.F(
                "Loc.Settings.Agent.FetchModelsFailedFormat",
                Loc.T("Loc.AgentRuntime.Error.BaseUrlInvalid"));
            return;
        }

        CancelPendingModelFetch();
        var requestCts = new CancellationTokenSource();
        _fetchModelsCts = requestCts;

        using var timeoutCts = new CancellationTokenSource(FetchModelsTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            requestCts.Token,
            timeoutCts.Token);

        var rawApiKey = AgentApiKey ?? string.Empty;
        var apiKey = rawApiKey.Trim();
        var previousModel = (AgentModel ?? string.Empty).Trim();

        IsFetchingAgentModels = true;
        FetchModelsSucceeded = null;
        AgentModelsStatusText = Loc.T("Loc.Settings.Agent.FetchingModelsStatus");

        try
        {
            using var network = ClientNetworkAccess.BeginRequest(linkedCts.Token);
            using var request = new HttpRequestMessage(HttpMethod.Get, endpointUri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (!string.IsNullOrWhiteSpace(apiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var response = await SharedHttpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, network.Token)
                .ConfigureAwait(true);

            var responseBody = await response.Content
                .ReadAsStringAsync(network.Token)
                .ConfigureAwait(true);

            if (!response.IsSuccessStatusCode)
            {
                FetchModelsSucceeded = false;
                AgentModelsStatusText = Loc.F(
                    "Loc.Settings.Agent.FetchModelsFailedFormat",
                    FormatHttpErrorMessage(response.StatusCode, response.ReasonPhrase, responseBody, rawApiKey, apiKey));
                return;
            }

            if (!TryParseOpenAiModels(responseBody, out var models))
            {
                FetchModelsSucceeded = false;
                AgentModelsStatusText = Loc.F(
                    "Loc.Settings.Agent.FetchModelsFailedFormat",
                    Loc.T("Loc.Settings.Agent.FetchModelsInvalidResponse"));
                return;
            }

            _isUpdatingAvailableModels = true;
            try
            {
                AgentAvailableModels.Clear();
                foreach (var model in models)
                    AgentAvailableModels.Add(model);

                if (models.Count == 0)
                {
                    if (!string.Equals(AgentModel, previousModel, StringComparison.Ordinal))
                        AgentModel = previousModel;

                    FetchModelsSucceeded = false;
                    AgentModelsStatusText = Loc.T("Loc.Settings.Agent.FetchModelsEmpty");
                    return;
                }

                if (string.IsNullOrWhiteSpace(previousModel))
                {
                    AgentModel = models[0];
                }
                else
                {
                    var matched = models.FirstOrDefault(m => string.Equals(m, previousModel, StringComparison.Ordinal))
                        ?? models.FirstOrDefault(m => string.Equals(m, previousModel, StringComparison.OrdinalIgnoreCase));
                    var resolvedModel = matched ?? previousModel;
                    if (!string.Equals(AgentModel, resolvedModel, StringComparison.Ordinal))
                        AgentModel = resolvedModel;
                }
            }
            finally
            {
                _isUpdatingAvailableModels = false;
                SyncVerificationWithCurrentConfig(clearStatusOnMismatch: false);
            }

            FetchModelsSucceeded = true;
            AgentModelsStatusText = Loc.F("Loc.Settings.Agent.FetchModelsSuccessFormat", models.Count);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested && !requestCts.IsCancellationRequested)
        {
            FetchModelsSucceeded = false;
            AgentModelsStatusText = Loc.F(
                "Loc.Settings.Agent.FetchModelsFailedFormat",
                Loc.T("Loc.Settings.Agent.FetchModelsTimeout"));
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_fetchModelsCts, requestCts))
            {
                FetchModelsSucceeded = null;
                AgentModelsStatusText = string.Empty;
            }
        }
        catch (Exception ex)
        {
            FetchModelsSucceeded = false;
            AgentModelsStatusText = Loc.F(
                "Loc.Settings.Agent.FetchModelsFailedFormat",
                OpenAiModelConnectivityTester.SanitizeErrorText(ex.Message, rawApiKey, apiKey));
        }
        finally
        {
            if (ReferenceEquals(_fetchModelsCts, requestCts))
                _fetchModelsCts = null;

            requestCts.Dispose();
            IsFetchingAgentModels = false;
        }
    }

    private void CancelPendingModelFetch()
    {
        var cts = _fetchModelsCts;
        if (cts is null)
            return;

        try
        {
            cts.Cancel();
        }
        catch
        {
            // Ignore cancellation errors.
        }
    }

    private void CancelPendingConnectionTest()
    {
        var cts = _testConnectionCts;
        if (cts is null)
            return;

        try
        {
            cts.Cancel();
        }
        catch
        {
            // Ignore cancellation errors.
        }
    }

    private static bool TryParseOpenAiModels(string json, out List<string> models)
    {
        models = [];
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("data", out var dataElement) ||
                dataElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in dataElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("id", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var id = idElement.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(id))
                    unique.Add(id);
            }

            models = unique.OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ThenBy(id => id, StringComparer.Ordinal)
                .ToList();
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
        if (statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return $"{Loc.T("Loc.Settings.Agent.FetchModelsApiKeyRequired")} (HTTP {(int)statusCode})";

        var statusText = string.IsNullOrWhiteSpace(reasonPhrase)
            ? $"HTTP {(int)statusCode}"
            : $"HTTP {(int)statusCode} {reasonPhrase}";

        var apiErrorDetail = TryExtractApiErrorMessage(responseBody);
        if (string.IsNullOrWhiteSpace(apiErrorDetail))
            return statusText;

        var sanitizedDetail = OpenAiModelConnectivityTester.SanitizeErrorText(apiErrorDetail, rawApiKey, trimmedApiKey);
        if (sanitizedDetail.Length > 160)
            sanitizedDetail = $"{sanitizedDetail[..157]}...";

        return $"{statusText}: {sanitizedDetail}";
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
        }
        catch
        {
            // Ignore non-JSON error bodies.
        }

        return null;
    }

    [RelayCommand(CanExecute = nameof(CanTestAgentConnection))]
    private async Task TestAgentConnectionAsync()
    {
        CancelPendingConnectionTest();
        var requestCts = new CancellationTokenSource();
        _testConnectionCts = requestCts;

        var baseUrl = AgentBaseUrl;
        var apiKey = AgentApiKey;
        var model = AgentModel;
        var testedSignature = ComputeModelConfigSignature();
        var previousStatusText = AgentConnectionStatusText;
        var previousTestSucceeded = AgentConnectionTestSucceeded;

        IsTestingAgentConnection = true;
        AgentConnectionTestSucceeded = null;
        AgentConnectionStatusText = Loc.T("Loc.Settings.Agent.TestingStatus");

        var shouldCloseModal = false;

        try
        {
            var result = await _connectivityTester
                .TestAsync(baseUrl, apiKey, model, requestCts.Token)
                .ConfigureAwait(true);

            var isLatestRequest = ReferenceEquals(_testConnectionCts, requestCts);
            if (!isLatestRequest)
                return;

            var configStillMatches = string.Equals(ComputeModelConfigSignature(), testedSignature, StringComparison.Ordinal);

            switch (result.Outcome)
            {
                case ModelConnectivityOutcome.Succeeded when configStillMatches:
                    _verifiedConfigSignature = testedSignature;
                    _settingsService.AgentVerifiedConfigSignature = testedSignature;
                    AgentConnectionTestSucceeded = true;
                    AgentConnectionStatusText = result.Message;
                    IsConnectionVerified = true;
                    shouldCloseModal = IsModalMode;
                    break;

                case ModelConnectivityOutcome.Succeeded:
                    SyncVerificationWithCurrentConfig(clearStatusOnMismatch: false);
                    AgentConnectionTestSucceeded = null;
                    AgentConnectionStatusText = Loc.T("Loc.Settings.Agent.TestConfigChangedHint");
                    break;

                case ModelConnectivityOutcome.Cancelled:
                    SyncVerificationWithCurrentConfig(clearStatusOnMismatch: false);
                    if (!IsConnectionVerified)
                    {
                        AgentConnectionTestSucceeded = null;
                        AgentConnectionStatusText = configStillMatches
                            ? result.Message
                            : Loc.T("Loc.Settings.Agent.TestConfigChangedHint");
                    }
                    else
                    {
                        AgentConnectionTestSucceeded = previousTestSucceeded;
                        AgentConnectionStatusText = previousStatusText;
                    }
                    break;

                default:
                    if (string.Equals(_verifiedConfigSignature, testedSignature, StringComparison.Ordinal))
                    {
                        _verifiedConfigSignature = null;
                        _settingsService.AgentVerifiedConfigSignature = null;
                    }
                    SyncVerificationWithCurrentConfig(clearStatusOnMismatch: false);
                    AgentConnectionTestSucceeded = false;
                    AgentConnectionStatusText = Loc.F("Loc.Settings.Agent.TestFailedFormat", result.Message);
                    break;
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_testConnectionCts, requestCts))
            {
                if (string.Equals(_verifiedConfigSignature, testedSignature, StringComparison.Ordinal))
                {
                    _verifiedConfigSignature = null;
                    _settingsService.AgentVerifiedConfigSignature = null;
                }
                SyncVerificationWithCurrentConfig(clearStatusOnMismatch: false);
                AgentConnectionTestSucceeded = false;
                AgentConnectionStatusText = Loc.F(
                    "Loc.Settings.Agent.TestFailedFormat",
                    OpenAiModelConnectivityTester.SanitizeErrorText(ex.Message, apiKey));
            }
        }
        finally
        {
            if (ReferenceEquals(_testConnectionCts, requestCts))
            {
                _testConnectionCts = null;
                IsTestingAgentConnection = false;
            }

            requestCts.Dispose();
        }

        if (IsConnectionVerified && AgentConnectionTestSucceeded == true)
        {
            ConnectionTestSucceeded?.Invoke(this, EventArgs.Empty);
            if (shouldCloseModal)
                _closeModal?.Invoke();
        }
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
        _settingsService.AgentSettingsChanged -= OnAgentSettingsChanged;
        _settingsService.AgentApiConfigurationRestored -= OnAgentApiConfigurationRestored;
        if (_agentRuntimeService is not null)
            _agentRuntimeService.StateChanged -= OnRuntimeStateChanged;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        CancelInFlightRequests();
    }
}
