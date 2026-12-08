using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase, IDisposable
{
    private readonly DesktopSettingsService _settingsService;
    private readonly Action<EditorWindowMode> _onEditorWindowModeChanged;
    private readonly List<FormatPreferenceListItemViewModel> _allFormatItems;

    [ObservableProperty]
    private EditorWindowMode _editorWindowMode;

    [ObservableProperty]
    private string _uiLanguage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnsavedUserNameChanges))]
    private string _userNameInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFormatSearchQuery))]
    private string _formatSearchQuery = string.Empty;

    public ObservableCollection<FormatPreferenceListItemViewModel> FilteredFormatItems { get; } = [];
    public FormatPreferenceModalViewModel FormatModal { get; }
    public AccountViewModel Account { get; }
    public UpdateViewModel Updates { get; }
    internal DesktopSettingsService DataSettings => _settingsService;
    public string ProfileCategoryLabel => Loc.T(Account.IsAvailable ? "Loc.Account.ProfileCategory" : "Loc.Settings.Category.Profile");

    [ObservableProperty]
    private int _selectedCategory;

    public bool HasFormatSearchQuery => !string.IsNullOrWhiteSpace(FormatSearchQuery);
    public bool HasMatchingFormatItems => FilteredFormatItems.Count > 0;
    public bool ShowEmptyFormatSearchState => FilteredFormatItems.Count == 0;

    public bool IsEmbeddedMode => EditorWindowMode == EditorWindowMode.Embedded;
    public bool IsStandaloneMode => EditorWindowMode == EditorWindowMode.StandaloneWindow;

    public bool IsZhCn => string.Equals(UiLanguage, LocalizationService.ZhCn, StringComparison.Ordinal);
    public bool IsEnUs => string.Equals(UiLanguage, LocalizationService.EnUs, StringComparison.Ordinal);
    public bool IsEsEs => string.Equals(UiLanguage, LocalizationService.EsEs, StringComparison.Ordinal);

    public bool HasUnsavedUserNameChanges =>
        !string.Equals((UserNameInput ?? string.Empty).Trim(), _settingsService.UserName, StringComparison.Ordinal);
    public bool HasConfiguredUserName => !string.IsNullOrWhiteSpace(_settingsService.UserName);
    public string EffectiveUserNamePreview
    {
        get
        {
            var effectiveName = !string.IsNullOrWhiteSpace(_settingsService.UserName)
                ? _settingsService.UserName
                : !string.IsNullOrWhiteSpace(Environment.UserName)
                    ? Environment.UserName
                    : Loc.T("Loc.Home.Greeting.DefaultUserName");
            return Loc.F("Loc.Settings.Profile.PreviewFormat", effectiveName);
        }
    }

    public string ExternalLocalesHint => Loc.F(
        "Loc.Settings.Language.ExternalOverrideHint",
        LocalizationService.Instance.ExternalLocalesDirectory);

    internal SettingsViewModel(
        DesktopSettingsService settingsService,
        Action<EditorWindowMode> onEditorWindowModeChanged,
        AccountViewModel account,
        UpdateViewModel updates)
    {
        _settingsService = settingsService;
        _onEditorWindowModeChanged = onEditorWindowModeChanged;
        Account = account;
        Updates = updates;
        _editorWindowMode = settingsService.EditorWindowMode;
        _uiLanguage = settingsService.UiLanguage;
        _userNameInput = settingsService.UserName;

        FormatModal = new FormatPreferenceModalViewModel(
            _settingsService.GetFormatPreferencesSnapshot,
            _settingsService.UpdateFormatPreferences);

        _allFormatItems = Enum.GetValues<DocumentFormatKind>()
            .Select(kind => new FormatPreferenceListItemViewModel(kind, OpenFormatModalCommand))
            .ToList();

        _settingsService.FormatPreferencesChanged += OnFormatPreferencesChanged;
        _settingsService.UserProfileChanged += OnUserProfileChanged;
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;

        RefreshFormatItems();
    }

    partial void OnEditorWindowModeChanged(EditorWindowMode value)
    {
        OnPropertyChanged(nameof(IsEmbeddedMode));
        OnPropertyChanged(nameof(IsStandaloneMode));
        _settingsService.EditorWindowMode = value;
        _onEditorWindowModeChanged(value);
    }

    partial void OnUiLanguageChanged(string value)
    {
        var normalized = LocalizationService.NormalizeLanguageCode(value);
        if (!string.Equals(value, normalized, StringComparison.Ordinal))
        {
            UiLanguage = normalized;
            return;
        }

        OnPropertyChanged(nameof(IsZhCn));
        OnPropertyChanged(nameof(IsEnUs));
        OnPropertyChanged(nameof(IsEsEs));
        _settingsService.UiLanguage = normalized;
        LocalizationService.Instance.SetLanguage(normalized);
        OnPropertyChanged(nameof(ExternalLocalesHint));
    }

    partial void OnFormatSearchQueryChanged(string value)
    {
        ApplyFormatFilter();
    }

    partial void OnSelectedCategoryChanged(int value)
    {
        if (value == 0)
            _ = Account.RefreshProfileIfDueAsync();
        else
            Account.LeaveAccountPanel();
    }

    [RelayCommand]
    private void SelectEmbeddedMode() => EditorWindowMode = EditorWindowMode.Embedded;

    [RelayCommand]
    private void SelectStandaloneMode() => EditorWindowMode = EditorWindowMode.StandaloneWindow;

    [RelayCommand]
    private void SelectZhCn() => UiLanguage = LocalizationService.ZhCn;

    [RelayCommand]
    private void SelectEnUs() => UiLanguage = LocalizationService.EnUs;

    [RelayCommand]
    private void SelectEsEs() => UiLanguage = LocalizationService.EsEs;

    [RelayCommand]
    private void SaveUserName()
    {
        _settingsService.UserName = UserNameInput ?? string.Empty;
        UserNameInput = _settingsService.UserName;
        NotifyUserProfileProperties();
        PawlyCAT.Desktop.Services.AppToastService.Instance.ShowSuccess(Loc.T("Loc.Settings.Profile.SavedToast"));
    }

    [RelayCommand]
    private void ClearUserName()
    {
        _settingsService.UserName = string.Empty;
        UserNameInput = string.Empty;
        NotifyUserProfileProperties();
        PawlyCAT.Desktop.Services.AppToastService.Instance.ShowInfo(Loc.T("Loc.Settings.Profile.ClearedToast"));
    }

    [RelayCommand]
    private void OpenFormatModal(FormatPreferenceListItemViewModel? item)
    {
        if (item is null)
            return;

        FormatModal.OpenForFormat(item.Kind);
    }

    [RelayCommand]
    private void ClearFormatSearch()
    {
        FormatSearchQuery = string.Empty;
    }

    private void OnFormatPreferencesChanged(object? sender, EventArgs e)
    {
        RefreshFormatItems();
    }

    private void OnUserProfileChanged(object? sender, EventArgs e)
    {
        UserNameInput = _settingsService.UserName;
        NotifyUserProfileProperties();
    }

    private void OnLanguageChanged(object? sender, string languageCode)
    {
        OnPropertyChanged(nameof(ExternalLocalesHint));
        OnPropertyChanged(nameof(EffectiveUserNamePreview));
        OnPropertyChanged(nameof(ProfileCategoryLabel));
        FormatModal.RefreshLocalization();
        RefreshFormatItems();
    }

    private void NotifyUserProfileProperties()
    {
        OnPropertyChanged(nameof(HasUnsavedUserNameChanges));
        OnPropertyChanged(nameof(HasConfiguredUserName));
        OnPropertyChanged(nameof(EffectiveUserNamePreview));
    }

    private void RefreshFormatItems()
    {
        var snapshot = _settingsService.GetFormatPreferencesSnapshot();
        foreach (var item in _allFormatItems)
            item.Refresh(snapshot);

        ApplyFormatFilter();
    }

    private void ApplyFormatFilter()
    {
        FilteredFormatItems.Clear();
        foreach (var item in _allFormatItems)
        {
            if (item.MatchesQuery(FormatSearchQuery))
                FilteredFormatItems.Add(item);
        }

        OnPropertyChanged(nameof(HasMatchingFormatItems));
        OnPropertyChanged(nameof(ShowEmptyFormatSearchState));
    }

    public void Dispose()
    {
        _settingsService.FormatPreferencesChanged -= OnFormatPreferencesChanged;
        _settingsService.UserProfileChanged -= OnUserProfileChanged;
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        Account.Dispose();
        Updates.Dispose();
    }
}
