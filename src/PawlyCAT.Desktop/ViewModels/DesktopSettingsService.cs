using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Accounts;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Services;
using PawlyCAT.Desktop.Skins;

namespace PawlyCAT.Desktop.ViewModels;

public enum EditorWindowMode
{
    Embedded = 0,
    StandaloneWindow = 1
}

public enum LanguageUsageScope
{
    None = 0,
    Source = 1,
    Target = 2
}

public sealed class DesktopSettingsData
{
    public bool AutoCheckUpdates { get; set; } = true;
    public bool OfflineMode { get; set; }
    public string UiLanguage { get; set; } = LocalizationService.ZhCn;
    public string UserName { get; set; } = string.Empty;
    public EditorWindowMode EditorWindowMode { get; set; } = EditorWindowMode.Embedded;
    public string AgentBaseUrl { get; set; } = string.Empty;

    [JsonIgnore]
    public string AgentApiKey { get; set; } = string.Empty;

    public string AgentModel { get; set; } = string.Empty;
    public string AgentThinkingLevel { get; set; } = "off";
    public string? AgentVerifiedConfigSignature { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<AgentAuthorizationLevel>))]
    public AgentAuthorizationLevel AgentAuthorizationLevel { get; set; } = AgentAuthorizationLevel.ManualApproval;

    public Dictionary<string, int> SourceLanguageUsageCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> TargetLanguageUsageCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? LastProjectSourceLang { get; set; }
    public string? LastProjectTargetLang { get; set; }
    public bool OpenWorkspaceAfterCreate { get; set; } = true;
    public FormatPreferencesData FormatPreferences { get; set; } = new();
}

internal sealed record PortableDesktopSettings(
    bool AutoCheckUpdates,
    string UiLanguage,
    string UserName,
    EditorWindowMode EditorWindowMode,
    bool OpenWorkspaceAfterCreate,
    FormatPreferencesData FormatPreferences);

public sealed class DesktopSettingsService
{
    private const string UnsupportedPlatformMessage =
        "Encrypted credential persistence requires Windows user DPAPI and is not supported on this platform.";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _settingsPath;
    private readonly IDesktopSecretProtector _secretProtector;
    private readonly object _stateLock = new();
    private readonly object _saveLock = new();
    private readonly object _asyncSaveScheduleLock = new();

    private IReadOnlyList<(LanguageOption Language, int Count)> _sourceFrequentSnapshot = [];
    private IReadOnlyList<(LanguageOption Language, int Count)> _targetFrequentSnapshot = [];
    private int _sourceUsageVersion;
    private int _targetUsageVersion;

    private long _stateVersion;
    private long _lastPersistedVersion;
    private long _secretVersion;
    private long _persistedSecretVersion;
    private string? _persistedProtectedApiKey;
    private bool _legacyPlaintextKeyOnDisk;
    private bool _hasUnreadableProtectedApiKey;
    private bool _explicitlyClearedSecret;
    private bool _hasUnpersistedAgentApiKey;
    private string? _lastSecretPersistenceError;
    private string? _cloudDisplayName;

    private Task _pendingAsyncSave = Task.CompletedTask;
    private bool _asyncSaveQueued;

    public static DesktopSettingsService? Shared { get; private set; }

    public static readonly IReadOnlyList<string> SupportedThinkingLevels =
        ["off", "minimal", "low", "medium", "high"];

    public event EventHandler? AgentSettingsChanged;
    internal event EventHandler? AgentApiConfigurationRestored;
    public event EventHandler? FormatPreferencesChanged;
    public event EventHandler? UserProfileChanged;
    internal event EventHandler? EffectiveUserNameChanged;

    public DesktopSettingsData Current { get; private set; }

    internal string DataDirectory => Path.GetDirectoryName(_settingsPath)!;

    internal PortableDesktopSettings GetPortableSettings()
    {
        lock (_stateLock)
            return new(Current.AutoCheckUpdates, Current.UiLanguage, Current.UserName, Current.EditorWindowMode,
                Current.OpenWorkspaceAfterCreate, FormatPreferencesData.Normalize(Current.FormatPreferences));
    }

    public bool IsSecretPersistenceSupported => _secretProtector.IsSupported;

    public bool HasUnpersistedAgentApiKey
    {
        get
        {
            lock (_stateLock)
                return _hasUnpersistedAgentApiKey;
        }
    }

    public bool HasPendingLegacyKeyMigration
    {
        get
        {
            lock (_stateLock)
                return _legacyPlaintextKeyOnDisk;
        }
    }

    public string? LastSecretPersistenceError
    {
        get
        {
            lock (_stateLock)
                return _lastSecretPersistenceError;
        }
    }

    public DesktopSettingsService(string databasePath)
        : this(databasePath, DesktopSecretProtectors.AgentApiKey, setAsShared: true)
    {
    }

    public DesktopSettingsService(
        string databasePath,
        IDesktopSecretProtector secretProtector,
        bool setAsShared = true)
    {
        _secretProtector = secretProtector ?? throw new ArgumentNullException(nameof(secretProtector));
        var directory = Path.GetDirectoryName(databasePath) ?? AppContext.BaseDirectory;
        _settingsPath = Path.Combine(directory, "desktop-settings.json");

        var (loaded, needsMigrationSave) = Load();
        Current = loaded;
        _sourceFrequentSnapshot = BuildTopSnapshot(Current.SourceLanguageUsageCounts);
        _targetFrequentSnapshot = BuildTopSnapshot(Current.TargetLanguageUsageCounts);

        if (needsMigrationSave)
            PersistLatest();

        if (setAsShared)
            Shared = this;
    }

    public bool AutoCheckUpdates
    {
        get
        {
            lock (_stateLock)
                return Current.AutoCheckUpdates;
        }
        set
        {
            lock (_stateLock)
            {
                if (Current.AutoCheckUpdates == value)
                    return;

                Current.AutoCheckUpdates = value;
                _stateVersion++;
            }

            PersistLatest();
        }
    }

    public bool OfflineMode
    {
        get { lock (_stateLock) return Current.OfflineMode; }
        set
        {
            lock (_stateLock)
            {
                if (Current.OfflineMode == value) return;
                Current.OfflineMode = value;
                _stateVersion++;
            }
            PersistLatest();
        }
    }

    public string UiLanguage
    {
        get
        {
            lock (_stateLock)
                return LocalizationService.NormalizeLanguageCode(Current.UiLanguage);
        }
        set
        {
            var normalized = LocalizationService.NormalizeLanguageCode(value);
            lock (_stateLock)
            {
                if (string.Equals(Current.UiLanguage, normalized, StringComparison.Ordinal))
                    return;

                Current.UiLanguage = normalized;
                _stateVersion++;
            }

            PersistLatest();
        }
    }

    public string UserName
    {
        get
        {
            lock (_stateLock)
                return NormalizeUserName(Current.UserName);
        }
        set
        {
            var normalized = NormalizeUserName(value);
            lock (_stateLock)
            {
                if (string.Equals(NormalizeUserName(Current.UserName), normalized, StringComparison.Ordinal))
                    return;

                Current.UserName = normalized;
                _stateVersion++;
            }

            PersistLatest();
            UserProfileChanged?.Invoke(this, EventArgs.Empty);
            EffectiveUserNameChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal string EffectiveUserName
    {
        get
        {
            lock (_stateLock)
                return _cloudDisplayName ?? NormalizeUserName(Current.UserName);
        }
    }

    internal void SetCloudDisplayName(string? name)
    {
        lock (_stateLock)
        {
            if (string.Equals(_cloudDisplayName, name, StringComparison.Ordinal))
                return;

            _cloudDisplayName = name;
        }
        EffectiveUserNameChanged?.Invoke(this, EventArgs.Empty);
    }

    public EditorWindowMode EditorWindowMode
    {
        get
        {
            lock (_stateLock)
                return Current.EditorWindowMode;
        }
        set
        {
            lock (_stateLock)
            {
                if (Current.EditorWindowMode == value)
                    return;

                Current.EditorWindowMode = value;
                _stateVersion++;
            }

            PersistLatest();
        }
    }

    public FormatPreferencesData GetFormatPreferencesSnapshot()
    {
        lock (_stateLock)
            return FormatPreferencesData.Normalize(Current.FormatPreferences);
    }

    public void UpdateFormatPreferences(FormatPreferencesData updated)
    {
        var normalized = FormatPreferencesData.Normalize(updated);
        lock (_stateLock)
        {
            if (FormatPreferencesData.Normalize(Current.FormatPreferences).ValueEquals(normalized))
                return;

            Current.FormatPreferences = normalized;
            _stateVersion++;
        }

        PersistLatest();
        FormatPreferencesChanged?.Invoke(this, EventArgs.Empty);
    }

    public PawlyCAT.Core.Documents.OfficeImportOptions BuildOfficeImportOptions()
    {
        lock (_stateLock)
            return FormatPreferencesData.Normalize(Current.FormatPreferences).BuildOfficeImportOptions();
    }

    public PawlyCAT.Core.Documents.MarkdownImportOptions BuildMarkdownImportOptions()
    {
        lock (_stateLock)
            return FormatPreferencesData.Normalize(Current.FormatPreferences).BuildMarkdownImportOptions();
    }

    public PawlyCAT.Core.Documents.HtmlImportOptions BuildHtmlImportOptions()
    {
        lock (_stateLock)
            return FormatPreferencesData.Normalize(Current.FormatPreferences).BuildHtmlImportOptions();
    }

    public PawlyCAT.Core.Documents.CsvImportOptions BuildCsvImportOptions()
    {
        lock (_stateLock)
            return FormatPreferencesData.Normalize(Current.FormatPreferences).BuildCsvImportOptions();
    }

    public PawlyCAT.Core.Documents.LocalizationImportOptions BuildLocalizationImportOptions(string? filePathOrFormat)
    {
        lock (_stateLock)
            return FormatPreferencesData.Normalize(Current.FormatPreferences).BuildLocalizationImportOptions(filePathOrFormat);
    }

    internal LlmApiConfiguration GetLlmApiConfiguration()
    {
        lock (_stateLock)
            return new(Current.AgentBaseUrl, Current.AgentModel, Current.AgentApiKey);
    }

    internal void RestoreLlmApiConfiguration(LlmApiConfiguration configuration)
    {
        if (!configuration.IsValid)
            throw new InvalidDataException("The model configuration is invalid.");
        lock (_stateLock)
        {
            if (Current.AgentApiKey != configuration.ApiKey)
                _secretVersion++;

            Current.AgentBaseUrl = configuration.Endpoint;
            Current.AgentModel = configuration.Model;
            Current.AgentApiKey = configuration.ApiKey;
            Current.AgentVerifiedConfigSignature = string.Empty;
            _explicitlyClearedSecret = false;
            _stateVersion++;
            DesktopAiContentClient.Shared.Revoke();
        }

        PersistLatest();
        AgentApiConfigurationRestored?.Invoke(this, EventArgs.Empty);
        AgentSettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public string AgentBaseUrl
    {
        get
        {
            lock (_stateLock)
                return Current.AgentBaseUrl ?? string.Empty;
        }
        set
        {
            var normalized = (value ?? string.Empty).Trim();
            lock (_stateLock)
            {
                if (string.Equals(Current.AgentBaseUrl, normalized, StringComparison.Ordinal))
                    return;

                Current.AgentBaseUrl = normalized;
                DesktopAiContentClient.Shared.Revoke();
                _stateVersion++;
            }

            PersistLatest();
            AgentSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string AgentApiKey
    {
        get
        {
            lock (_stateLock)
                return Current.AgentApiKey ?? string.Empty;
        }
        set
        {
            var normalized = value ?? string.Empty;
            lock (_stateLock)
            {
                if (string.Equals(Current.AgentApiKey, normalized, StringComparison.Ordinal))
                    return;

                Current.AgentApiKey = normalized;
                _secretVersion++;
                _stateVersion++;
                _explicitlyClearedSecret = string.IsNullOrEmpty(normalized);
            }

            PersistLatest();
            AgentSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string AgentModel
    {
        get
        {
            lock (_stateLock)
                return Current.AgentModel ?? string.Empty;
        }
        set
        {
            var normalized = (value ?? string.Empty).Trim();
            lock (_stateLock)
            {
                if (string.Equals(Current.AgentModel, normalized, StringComparison.Ordinal))
                    return;

                Current.AgentModel = normalized;
                DesktopAiContentClient.Shared.Revoke();
                _stateVersion++;
            }

            PersistLatest();
            AgentSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string AgentThinkingLevel
    {
        get
        {
            lock (_stateLock)
                return NormalizeThinkingLevel(Current.AgentThinkingLevel);
        }
        set
        {
            var normalized = NormalizeThinkingLevel(value);
            lock (_stateLock)
            {
                if (string.Equals(Current.AgentThinkingLevel, normalized, StringComparison.Ordinal))
                    return;

                Current.AgentThinkingLevel = normalized;
                _stateVersion++;
            }

            PersistLatest();
            AgentSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public AgentAuthorizationLevel AgentAuthorizationLevel
    {
        get
        {
            lock (_stateLock)
                return NormalizeAuthorizationLevel(Current.AgentAuthorizationLevel);
        }
        set
        {
            var normalized = NormalizeAuthorizationLevel(value);
            lock (_stateLock)
            {
                if (Current.AgentAuthorizationLevel == normalized)
                    return;

                Current.AgentAuthorizationLevel = normalized;
                _stateVersion++;
            }

            PersistLatest();
            AgentSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string? AgentVerifiedConfigSignature
    {
        get
        {
            lock (_stateLock)
                return NormalizeVerifiedConfigSignature(Current.AgentVerifiedConfigSignature);
        }
        set
        {
            var normalized = NormalizeVerifiedConfigSignature(value);
            lock (_stateLock)
            {
                if (string.Equals(Current.AgentVerifiedConfigSignature, normalized, StringComparison.Ordinal))
                    return;

                Current.AgentVerifiedConfigSignature = normalized;
                _stateVersion++;
            }

            PersistLatest();
            AgentSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsAgentConnectionVerified
    {
        get
        {
            var verifiedSig = AgentVerifiedConfigSignature;
            if (string.IsNullOrEmpty(verifiedSig))
                return false;

            if (NormalizeOpenAiApiBaseUrl(AgentBaseUrl) is null ||
                string.IsNullOrWhiteSpace(AgentModel))
                return false;

            return string.Equals(verifiedSig, ComputeAgentModelConfigSignature(), StringComparison.Ordinal);
        }
    }

    public string ComputeAgentModelConfigSignature()
    {
        var rawBaseUrl = (AgentBaseUrl ?? string.Empty).Trim();
        var normalizedBaseUrl = NormalizeOpenAiApiBaseUrl(rawBaseUrl) ?? rawBaseUrl;
        var apiKey = AgentApiKey ?? string.Empty;
        var model = (AgentModel ?? string.Empty).Trim();
        var payload = $"{normalizedBaseUrl}\0{apiKey}\0{model}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash);
    }

    private static string? NormalizeVerifiedConfigSignature(string? signature)
    {
        var trimmed = signature?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    public static AgentAuthorizationLevel NormalizeAuthorizationLevel(AgentAuthorizationLevel level)
    {
        return Enum.IsDefined(level) ? level : AgentAuthorizationLevel.ManualApproval;
    }

    public Task FlushPendingSavesAsync()
    {
        lock (_asyncSaveScheduleLock)
            return _pendingAsyncSave;
    }

    public static Uri? BuildOpenAiModelsUri(string? baseUrl)
    {
        var apiBase = NormalizeOpenAiApiBaseUrl(baseUrl);
        if (apiBase is null)
            return null;

        return Uri.TryCreate($"{apiBase}/models", UriKind.Absolute, out var modelsUri)
            ? modelsUri
            : null;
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

    public static string NormalizeThinkingLevel(string? level)
    {
        if (string.IsNullOrWhiteSpace(level))
            return "off";

        return level.Trim().ToLowerInvariant() switch
        {
            "off" => "off",
            "minimal" => "minimal",
            "low" => "low",
            "medium" => "medium",
            "high" => "high",
            "xhigh" => "xhigh",
            "max" => "max",
            _ => "off"
        };
    }

    public int GetUsageVersion(LanguageUsageScope scope)
    {
        lock (_stateLock)
        {
            return scope switch
            {
                LanguageUsageScope.Source => _sourceUsageVersion,
                LanguageUsageScope.Target => _targetUsageVersion,
                _ => 0
            };
        }
    }

    public IReadOnlyList<(LanguageOption Language, int Count)> GetFrequentLanguages(LanguageUsageScope scope, int limit = 5)
    {
        IReadOnlyList<(LanguageOption Language, int Count)> snapshot;
        lock (_stateLock)
        {
            snapshot = scope switch
            {
                LanguageUsageScope.Source => _sourceFrequentSnapshot,
                LanguageUsageScope.Target => _targetFrequentSnapshot,
                _ => []
            };
        }

        return limit == 5 ? snapshot : snapshot.Take(limit).ToList();
    }

    public bool OpenWorkspaceAfterCreate
    {
        get
        {
            lock (_stateLock)
                return Current.OpenWorkspaceAfterCreate;
        }
        set
        {
            var changed = false;
            lock (_stateLock)
            {
                if (Current.OpenWorkspaceAfterCreate != value)
                {
                    Current.OpenWorkspaceAfterCreate = value;
                    _stateVersion++;
                    changed = true;
                }
            }

            if (changed)
                ScheduleSaveAsync();
        }
    }

    public (LanguageOption Source, LanguageOption Target) GetLastProjectLanguages()
    {
        string? srcCode;
        string? tgtCode;
        lock (_stateLock)
        {
            srcCode = Current.LastProjectSourceLang;
            tgtCode = Current.LastProjectTargetLang;
        }

        var resolvedSource = LanguageCatalog.ResolveOptional(srcCode);
        var resolvedTarget = LanguageCatalog.ResolveOptional(tgtCode);
        var source = resolvedSource.IsUnspecified ? LanguageCatalog.DefaultSourceLanguage : resolvedSource;
        var target = resolvedTarget.IsUnspecified ? LanguageCatalog.DefaultTargetLanguage : resolvedTarget;
        return (source, target);
    }

    public void RecordProjectLanguagesCreated(string? sourceCode, string? targetCode)
    {
        var changed = false;

        lock (_stateLock)
        {
            var normSource = LanguageCatalog.NormalizeIso6391(sourceCode);
            if (!string.IsNullOrEmpty(normSource))
            {
                Current.SourceLanguageUsageCounts.TryGetValue(normSource, out var srcCount);
                Current.SourceLanguageUsageCounts[normSource] = srcCount + 1;
                Current.LastProjectSourceLang = normSource;
                _sourceFrequentSnapshot = BuildTopSnapshot(Current.SourceLanguageUsageCounts);
                _sourceUsageVersion++;
                changed = true;
            }

            var normTarget = LanguageCatalog.NormalizeIso6391(targetCode);
            if (!string.IsNullOrEmpty(normTarget))
            {
                Current.TargetLanguageUsageCounts.TryGetValue(normTarget, out var tgtCount);
                Current.TargetLanguageUsageCounts[normTarget] = tgtCount + 1;
                Current.LastProjectTargetLang = normTarget;
                _targetFrequentSnapshot = BuildTopSnapshot(Current.TargetLanguageUsageCounts);
                _targetUsageVersion++;
                changed = true;
            }

            if (changed)
                _stateVersion++;
        }

        if (changed)
            ScheduleSaveAsync();
    }

    private static IReadOnlyList<(LanguageOption Language, int Count)> BuildTopSnapshot(Dictionary<string, int> counts)
    {
        if (counts.Count == 0)
            return [];

        return counts
            .Where(kv => kv.Value > 0 && !string.IsNullOrWhiteSpace(kv.Key))
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .Select(kv => (LanguageCatalog.Resolve(kv.Key), kv.Value))
            .Where(x => !x.Item1.IsUnspecified)
            .ToList();
    }

    private void ScheduleSaveAsync()
    {
        lock (_asyncSaveScheduleLock)
        {
            if (_asyncSaveQueued)
                return;

            _asyncSaveQueued = true;
            _pendingAsyncSave = _pendingAsyncSave.ContinueWith(
                static (_, state) => ((DesktopSettingsService)state!).RunAsyncSaveWorker(),
                this,
                CancellationToken.None,
                TaskContinuationOptions.RunContinuationsAsynchronously,
                TaskScheduler.Default);
        }
    }

    private void RunAsyncSaveWorker()
    {
        lock (_asyncSaveScheduleLock)
        {
            _asyncSaveQueued = false;
        }

        PersistLatest();
    }

    private (DesktopSettingsData Data, bool NeedsMigrationSave) Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return (new DesktopSettingsData(), false);

            var json = File.ReadAllText(_settingsPath, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<LoadedDesktopSettings>(json, JsonOptions);
            if (loaded is null)
                return (new DesktopSettingsData(), false);

            var data = new DesktopSettingsData
            {
                AutoCheckUpdates = loaded.AutoCheckUpdates ?? true,
                OfflineMode = loaded.OfflineMode,
                UiLanguage = LocalizationService.NormalizeLanguageCode(loaded.UiLanguage),
                UserName = NormalizeUserName(loaded.UserName),
                EditorWindowMode = loaded.EditorWindowMode,
                AgentBaseUrl = (loaded.AgentBaseUrl ?? string.Empty).Trim(),
                AgentApiKey = string.Empty,
                AgentModel = (loaded.AgentModel ?? string.Empty).Trim(),
                AgentThinkingLevel = NormalizeThinkingLevel(loaded.AgentThinkingLevel),
                AgentVerifiedConfigSignature = NormalizeVerifiedConfigSignature(loaded.AgentVerifiedConfigSignature),
                AgentAuthorizationLevel = NormalizeAuthorizationLevel(loaded.AgentAuthorizationLevel),
                SourceLanguageUsageCounts = new Dictionary<string, int>(
                    loaded.SourceLanguageUsageCounts ?? [],
                    StringComparer.OrdinalIgnoreCase),
                TargetLanguageUsageCounts = new Dictionary<string, int>(
                    loaded.TargetLanguageUsageCounts ?? [],
                    StringComparer.OrdinalIgnoreCase),
                LastProjectSourceLang = LanguageCatalog.NormalizeIso6391(loaded.LastProjectSourceLang),
                LastProjectTargetLang = LanguageCatalog.NormalizeIso6391(loaded.LastProjectTargetLang),
                OpenWorkspaceAfterCreate = loaded.OpenWorkspaceAfterCreate ?? true,
                FormatPreferences = FormatPreferencesData.Normalize(loaded.FormatPreferences)
            };

            var legacyPlaintext = loaded.AgentApiKey;
            var hasLegacyPlaintext = !string.IsNullOrEmpty(legacyPlaintext);
            var protectedBlob = loaded.AgentApiKeyProtected;
            var hasProtected = !string.IsNullOrWhiteSpace(protectedBlob);

            if (hasProtected)
            {
                if (_secretProtector.TryUnprotect(protectedBlob!, out var unprotected, out var unprotectError))
                {
                    data.AgentApiKey = unprotected ?? string.Empty;
                    _persistedProtectedApiKey = protectedBlob;
                    _persistedSecretVersion = _secretVersion;
                    _hasUnreadableProtectedApiKey = false;
                    _lastSecretPersistenceError = null;

                    if (hasLegacyPlaintext)
                    {
                        _legacyPlaintextKeyOnDisk = true;
                        _stateVersion++;
                        return (data, true);
                    }

                    return (data, false);
                }

                _lastSecretPersistenceError = unprotectError;

                if (hasLegacyPlaintext)
                {
                    _legacyPlaintextKeyOnDisk = true;
                    _persistedProtectedApiKey = protectedBlob;

                    if (_secretProtector.IsSupported)
                    {
                        data.AgentApiKey = legacyPlaintext!;
                        _secretVersion++;
                        _stateVersion++;
                        return (data, true);
                    }

                    // Do not substitute a legacy plaintext credential when protected key retrieval is unavailable.
                    _hasUnreadableProtectedApiKey = true;
                    return (data, false);
                }

                // Protected blob could not be decrypted; fail closed without wiping the existing blob on disk.
                _persistedProtectedApiKey = protectedBlob;
                _hasUnreadableProtectedApiKey = true;
                return (data, false);
            }

            if (hasLegacyPlaintext)
            {
                _legacyPlaintextKeyOnDisk = true;

                if (_secretProtector.IsSupported)
                {
                    data.AgentApiKey = legacyPlaintext!;
                    _secretVersion++;
                    _stateVersion++;
                    return (data, true);
                }

                // Preserve the existing file when encrypted storage is unavailable.
                _lastSecretPersistenceError = UnsupportedPlatformMessage;
                return (data, false);
            }

            return (data, false);
        }
        catch
        {
            return (new DesktopSettingsData(), false);
        }
    }

    private void PersistLatest()
    {
        lock (_saveLock)
        {
            PersistSnapshot snapshot;
            lock (_stateLock)
            {
                if (_stateVersion <= _lastPersistedVersion)
                    return;

                snapshot = new PersistSnapshot(
                    Version: _stateVersion,
                    SecretVersion: _secretVersion,
                    AutoCheckUpdates: Current.AutoCheckUpdates,
                    OfflineMode: Current.OfflineMode,
                    UiLanguage: LocalizationService.NormalizeLanguageCode(Current.UiLanguage),
                    UserName: NormalizeUserName(Current.UserName),
                    EditorWindowMode: Current.EditorWindowMode,
                    AgentBaseUrl: (Current.AgentBaseUrl ?? string.Empty).Trim(),
                    AgentApiKey: Current.AgentApiKey ?? string.Empty,
                    AgentModel: (Current.AgentModel ?? string.Empty).Trim(),
                    AgentThinkingLevel: NormalizeThinkingLevel(Current.AgentThinkingLevel),
                    AgentVerifiedConfigSignature: NormalizeVerifiedConfigSignature(Current.AgentVerifiedConfigSignature),
                    AgentAuthorizationLevel: NormalizeAuthorizationLevel(Current.AgentAuthorizationLevel),
                    SourceLanguageUsageCounts: new Dictionary<string, int>(
                        Current.SourceLanguageUsageCounts,
                        StringComparer.OrdinalIgnoreCase),
                    TargetLanguageUsageCounts: new Dictionary<string, int>(
                        Current.TargetLanguageUsageCounts,
                        StringComparer.OrdinalIgnoreCase),
                    LastProjectSourceLang: Current.LastProjectSourceLang,
                    LastProjectTargetLang: Current.LastProjectTargetLang,
                    OpenWorkspaceAfterCreate: Current.OpenWorkspaceAfterCreate,
                    FormatPreferences: FormatPreferencesData.Normalize(Current.FormatPreferences),
                    ExistingProtectedBlob: _persistedProtectedApiKey,
                    IsCurrentSecretAlreadyProtected: _persistedSecretVersion == _secretVersion &&
                                                     !string.IsNullOrEmpty(_persistedProtectedApiKey),
                    LegacyPlaintextKeyOnDisk: _legacyPlaintextKeyOnDisk,
                    HasUnreadableProtectedApiKey: _hasUnreadableProtectedApiKey,
                    ExplicitlyClearedSecret: _explicitlyClearedSecret);
            }

            string? protectedBlobToWrite = null;
            var protectedNewSecret = false;
            var clearingSecret = false;
            string? secretProtectionError = null;
            var hasUnpersistedSecret = false;

            if (!string.IsNullOrEmpty(snapshot.AgentApiKey))
            {
                if (snapshot.IsCurrentSecretAlreadyProtected)
                {
                    protectedBlobToWrite = snapshot.ExistingProtectedBlob;
                }
                else if (_secretProtector.TryProtect(snapshot.AgentApiKey, out var newlyProtected, out var protectError))
                {
                    protectedBlobToWrite = newlyProtected;
                    protectedNewSecret = true;
                }
                else
                {
                    secretProtectionError = protectError ?? UnsupportedPlatformMessage;
                    hasUnpersistedSecret = true;

                    // Do not silently delete a legacy plaintext key when protection/migration fails.
                    if (snapshot.LegacyPlaintextKeyOnDisk)
                    {
                        lock (_stateLock)
                        {
                            if (_secretVersion == snapshot.SecretVersion)
                            {
                                _hasUnpersistedAgentApiKey = true;
                                _lastSecretPersistenceError = secretProtectionError;
                            }
                        }

                        return;
                    }

                    // Fail closed: never persist plaintext; preserve any existing protected blob on disk.
                    protectedBlobToWrite = snapshot.ExistingProtectedBlob;
                }
            }
            else
            {
                if (snapshot.LegacyPlaintextKeyOnDisk && !snapshot.ExplicitlyClearedSecret)
                {
                    // A legacy plaintext key could not be migrated to encrypted storage.
                    // Preserve the existing file until the key can be protected or explicitly cleared.
                    return;
                }

                if (snapshot.HasUnreadableProtectedApiKey && !snapshot.ExplicitlyClearedSecret)
                {
                    protectedBlobToWrite = snapshot.ExistingProtectedBlob;
                }
                else
                {
                    protectedBlobToWrite = null;
                    clearingSecret = true;
                }
            }

            var dto = new SavedDesktopSettings
            {
                AutoCheckUpdates = snapshot.AutoCheckUpdates,
                OfflineMode = snapshot.OfflineMode,
                UiLanguage = snapshot.UiLanguage,
                UserName = snapshot.UserName,
                EditorWindowMode = snapshot.EditorWindowMode,
                AgentBaseUrl = snapshot.AgentBaseUrl,
                AgentApiKeyProtected = protectedBlobToWrite,
                AgentModel = snapshot.AgentModel,
                AgentThinkingLevel = snapshot.AgentThinkingLevel,
                AgentVerifiedConfigSignature = snapshot.AgentVerifiedConfigSignature,
                AgentAuthorizationLevel = snapshot.AgentAuthorizationLevel,
                SourceLanguageUsageCounts = snapshot.SourceLanguageUsageCounts,
                TargetLanguageUsageCounts = snapshot.TargetLanguageUsageCounts,
                LastProjectSourceLang = string.IsNullOrWhiteSpace(snapshot.LastProjectSourceLang) ? null : snapshot.LastProjectSourceLang,
                LastProjectTargetLang = string.IsNullOrWhiteSpace(snapshot.LastProjectTargetLang) ? null : snapshot.LastProjectTargetLang,
                OpenWorkspaceAfterCreate = snapshot.OpenWorkspaceAfterCreate,
                FormatPreferences = snapshot.FormatPreferences
            };

            if (!TryWriteSettingsAtomically(dto, out var writeError))
            {
                lock (_stateLock)
                {
                    if (_secretVersion == snapshot.SecretVersion)
                    {
                        _lastSecretPersistenceError = secretProtectionError ?? writeError;
                        if (!string.IsNullOrEmpty(snapshot.AgentApiKey) && !snapshot.IsCurrentSecretAlreadyProtected)
                            _hasUnpersistedAgentApiKey = true;
                    }
                }

                return;
            }

            lock (_stateLock)
            {
                if (snapshot.Version > _lastPersistedVersion)
                    _lastPersistedVersion = snapshot.Version;

                if (_secretVersion == snapshot.SecretVersion)
                {
                    if (protectedNewSecret)
                    {
                        _persistedProtectedApiKey = protectedBlobToWrite;
                        _persistedSecretVersion = snapshot.SecretVersion;
                        _legacyPlaintextKeyOnDisk = false;
                        _hasUnreadableProtectedApiKey = false;
                        _explicitlyClearedSecret = false;
                        _hasUnpersistedAgentApiKey = false;
                        _lastSecretPersistenceError = null;
                    }
                    else if (snapshot.IsCurrentSecretAlreadyProtected && snapshot.LegacyPlaintextKeyOnDisk)
                    {
                        _legacyPlaintextKeyOnDisk = false;
                        _hasUnpersistedAgentApiKey = false;
                        _lastSecretPersistenceError = null;
                    }
                    else if (clearingSecret)
                    {
                        _persistedProtectedApiKey = null;
                        _persistedSecretVersion = snapshot.SecretVersion;
                        _legacyPlaintextKeyOnDisk = false;
                        _hasUnreadableProtectedApiKey = false;
                        _explicitlyClearedSecret = false;
                        _hasUnpersistedAgentApiKey = false;
                        _lastSecretPersistenceError = null;
                    }
                    else if (hasUnpersistedSecret)
                    {
                        _hasUnpersistedAgentApiKey = true;
                        _lastSecretPersistenceError = secretProtectionError;
                    }
                }
            }
        }
    }

    private bool TryWriteSettingsAtomically(SavedDesktopSettings dto, out string? error)
    {
        error = null;
        string? tempPath = null;
        try
        {
            var directory = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            var targetDirectory = string.IsNullOrWhiteSpace(directory)
                ? AppContext.BaseDirectory
                : directory;
            tempPath = Path.Combine(targetDirectory, $".desktop-settings.{Guid.NewGuid():N}.tmp");

            var json = JsonSerializer.Serialize(dto, JsonOptions);
            File.WriteAllText(tempPath, json, Utf8NoBom);
            File.Move(tempPath, _settingsPath, overwrite: true);
            tempPath = null;
            return true;
        }
        catch
        {
            error = "Failed to persist desktop settings.";
            return false;
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                    // Ignore temp file cleanup failures.
                }
            }
        }
    }

    private sealed record PersistSnapshot(
        long Version,
        long SecretVersion,
        bool AutoCheckUpdates,
        bool OfflineMode,
        string UiLanguage,
        string UserName,
        EditorWindowMode EditorWindowMode,
        string AgentBaseUrl,
        string AgentApiKey,
        string AgentModel,
        string AgentThinkingLevel,
        string? AgentVerifiedConfigSignature,
        AgentAuthorizationLevel AgentAuthorizationLevel,
        Dictionary<string, int> SourceLanguageUsageCounts,
        Dictionary<string, int> TargetLanguageUsageCounts,
        string? LastProjectSourceLang,
        string? LastProjectTargetLang,
        bool OpenWorkspaceAfterCreate,
        FormatPreferencesData FormatPreferences,
        string? ExistingProtectedBlob,
        bool IsCurrentSecretAlreadyProtected,
        bool LegacyPlaintextKeyOnDisk,
        bool HasUnreadableProtectedApiKey,
        bool ExplicitlyClearedSecret);

    private sealed class LoadedDesktopSettings
    {
        public bool? AutoCheckUpdates { get; set; }
        public bool OfflineMode { get; set; }
        public string UiLanguage { get; set; } = LocalizationService.ZhCn;
        public string? UserName { get; set; }
        public EditorWindowMode EditorWindowMode { get; set; } = EditorWindowMode.Embedded;
        public string AgentBaseUrl { get; set; } = string.Empty;
        public string? AgentApiKey { get; set; }
        public string? AgentApiKeyProtected { get; set; }
        public string AgentModel { get; set; } = string.Empty;
        public string AgentThinkingLevel { get; set; } = "off";
        public string? AgentVerifiedConfigSignature { get; set; }

        [JsonConverter(typeof(JsonStringEnumConverter<AgentAuthorizationLevel>))]
        public AgentAuthorizationLevel AgentAuthorizationLevel { get; set; } = AgentAuthorizationLevel.ManualApproval;

        public Dictionary<string, int>? SourceLanguageUsageCounts { get; set; }
        public Dictionary<string, int>? TargetLanguageUsageCounts { get; set; }
        public string? LastProjectSourceLang { get; set; }
        public string? LastProjectTargetLang { get; set; }
        public bool? OpenWorkspaceAfterCreate { get; set; }
        public FormatPreferencesData? FormatPreferences { get; set; }
    }

    private sealed class SavedDesktopSettings
    {
        public bool AutoCheckUpdates { get; set; } = true;
        public bool OfflineMode { get; set; }
        public string UiLanguage { get; set; } = LocalizationService.ZhCn;
        public string UserName { get; set; } = string.Empty;
        public EditorWindowMode EditorWindowMode { get; set; } = EditorWindowMode.Embedded;
        public string AgentBaseUrl { get; set; } = string.Empty;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? AgentApiKeyProtected { get; set; }

        public string AgentModel { get; set; } = string.Empty;
        public string AgentThinkingLevel { get; set; } = "off";

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? AgentVerifiedConfigSignature { get; set; }

        [JsonConverter(typeof(JsonStringEnumConverter<AgentAuthorizationLevel>))]
        public AgentAuthorizationLevel AgentAuthorizationLevel { get; set; } = AgentAuthorizationLevel.ManualApproval;

        public Dictionary<string, int> SourceLanguageUsageCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> TargetLanguageUsageCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LastProjectSourceLang { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LastProjectTargetLang { get; set; }

        public bool OpenWorkspaceAfterCreate { get; set; } = true;
        public FormatPreferencesData FormatPreferences { get; set; } = new();
    }

    private static string NormalizeUserName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var singleLine = value.Replace("\r\n", " ", StringComparison.Ordinal)
                              .Replace('\r', ' ')
                              .Replace('\n', ' ')
                              .Trim();
        return singleLine.Length <= 48 ? singleLine : singleLine[..48].TrimEnd();
    }
}
