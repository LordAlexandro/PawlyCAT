using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core;
using PawlyCAT.Core.Accounts;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class AccountViewModel : ViewModelBase, IDisposable
{
    private readonly AccountService _account;
    private readonly DesktopSettingsService _settings;
    private readonly CancellationTokenSource _lifetime = new();
    private static readonly TimeSpan ProfileRefreshInterval = TimeSpan.FromSeconds(30);
    private const string RegistrationUrl = "https://pawlycat.top/account.html?mode=register";
    private AccountSnapshot _snapshot = new(AccountState.SignedOut);
    private long? _lastProfileRead;
    private string? _feedbackKey;
    private string? _busyKey;
    private bool _validateInput;
    private bool _refreshingProfile;

    internal AccountViewModel(AccountService account, DesktopSettingsService settings, PawlyCATRuntime runtime)
    {
        _account = account;
        _settings = settings;
        _runtime = runtime;
        _workloadStore = new(settings.DataDirectory);
        InitializeCloudStorage();
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
    }

    [ObservableProperty]
    private string _username = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    private bool _isPasswordVisible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveName))]
    private string _displayNameInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmitCredentials), nameof(CanSaveName), nameof(ShowBusyStatus),
        nameof(CanUseCloudStorage), nameof(CanDeleteCloudWorkload), nameof(CanDeleteCloudVault), nameof(CanEditProfile))]
    private bool _isBusy;

    public bool IsAvailable => _account.IsConfigured;
    public bool HasProfile => _snapshot.Profile is not null;
    public bool IsOffline => _snapshot.State == AccountState.Offline;
    public bool IsOnline => _snapshot.State == AccountState.Online;
    public bool NeedsReauthentication => _snapshot.State == AccountState.ReauthenticationRequired;
    public bool NeedsSignIn => !HasProfile;
    public bool CanSignOut => HasProfile || NeedsReauthentication;
    public string? ProfileUsername => _snapshot.Profile?.Username;
    public string? ProfileName => _snapshot.Profile?.DisplayName;
    public string ProfileInitial => ProfileName is { Length: > 0 } name ? StringInfo.GetNextTextElement(name) : string.Empty;
    public string HeaderText => _snapshot.Profile?.DisplayName ?? Loc.T("Loc.Account.SignIn");
    public string AccountStatus => Loc.T(_snapshot.State switch
    {
        AccountState.Online => "Loc.Account.Online",
        AccountState.Offline => "Loc.Account.Offline",
        AccountState.ReauthenticationRequired => "Loc.Account.SignInAgain",
        _ => "Loc.Account.Optional"
    });
    public string? Feedback => _feedbackKey is null ? null : Loc.T(_feedbackKey);
    public bool HasFeedback => _feedbackKey is not null;
    public bool HasFeedbackError { get; private set; }
    public bool ShowBusyStatus => IsBusy && _busyKey is not null;
    public string? BusyStatus => _busyKey is null ? null : Loc.T(_busyKey);
    public bool CanSubmitCredentials => IsAvailable && NeedsSignIn && !IsBusy;
    public bool HasUsernameError => _validateInput && UsernameErrorKey is not null;
    public bool HasPasswordError => _validateInput && PasswordErrorKey is not null;
    public string? UsernameError => HasUsernameError ? Loc.T(UsernameErrorKey!) : null;
    public string? PasswordError => HasPasswordError ? Loc.T(PasswordErrorKey!) : null;
    public bool CanSaveName => IsEditingProfile && !IsBusy && IsOnline &&
                               DisplayNameInput?.Trim() is { Length: > 0 and <= 128 } name &&
                               name.EnumerateRunes().Count() <= 64 && !name.Any(char.IsControl) &&
                               (!string.Equals(name, ProfileName, StringComparison.Ordinal) || HasAvatarChange);

    private string? UsernameErrorKey => Username switch
    {
        null or "" => "Loc.Account.EnterUsername",
        { Length: >= 3 and <= 32 } name when name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_') => null,
        _ => "Loc.Account.UsernameRule"
    };

    private string? PasswordErrorKey => Password switch
    {
        null or "" => "Loc.Account.EnterPassword",
        { Length: >= 15 and <= 256 } password when password.EnumerateRunes().Count() is >= 15 and <= 128 => null,
        _ => "Loc.Account.PasswordRule"
    };

    partial void OnUsernameChanged(string value) => NotifyFieldErrors();
    partial void OnPasswordChanged(string value) => NotifyFieldErrors();

    internal Task RestoreAsync() => IsAvailable
        ? RunAsync(async token => SetSnapshot(await _account.RestoreAsync(token)), "Loc.Account.RestoringSession")
        : Task.CompletedTask;

    internal async Task RefreshProfileIfDueAsync()
    {
        if (!HasProfile || IsBusy || _refreshingProfile || _lifetime.IsCancellationRequested ||
            (_lastProfileRead is long lastRead && Stopwatch.GetElapsedTime(lastRead) < ProfileRefreshInterval))
            return;

        var previous = _snapshot;
        var token = _lifetime.Token;
        _lastProfileRead = Stopwatch.GetTimestamp();
        _refreshingProfile = true;
        try
        {
            var snapshot = await _account.RefreshProfileAsync(token);
            if (!token.IsCancellationRequested && !IsBusy && ReferenceEquals(_snapshot, previous))
                SetSnapshot(snapshot, preserveNameEdit: true);
        }
        catch (Exception exception) when (exception is AccountRequestException or HttpRequestException or
            JsonException or IOException or InvalidDataException or UnauthorizedAccessException or
            OperationCanceledException or ObjectDisposedException)
        {
            // Keep the last displayed profile when a background read cannot complete.
        }
        finally
        {
            _refreshingProfile = false;
        }
    }

    [RelayCommand]
    private void OpenRegistrationPage()
    {
        if (IsBusy)
            return;

        ClearPassword();
        SetFeedback(null);
        try
        {
            Process.Start(new ProcessStartInfo(RegistrationUrl) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            SetFeedback("Loc.Account.OpenRegistrationFailed", isError: true);
        }
    }

    [RelayCommand]
    private Task SubmitCredentialsAsync()
    {
        if (!CanSubmitCredentials)
            return Task.CompletedTask;

        _validateInput = true;
        NotifyFieldErrors();
        SetFeedback(null);
        if (HasUsernameError || HasPasswordError)
            return Task.CompletedTask;

        var username = Username;
        var password = Password;
        ClearPassword();
        return RunAsync(async token => SetSnapshot(await _account.LoginAsync(username, password, token)),
            "Loc.Account.SigningIn");
    }

    internal void LeaveAccountPanel()
    {
        ClearPassword();
        CloseProfileEditor();
        LeaveCloudStoragePanel();
    }

    private void ClearPassword()
    {
        _validateInput = false;
        IsPasswordVisible = false;
        Password = string.Empty;
        NotifyFieldErrors();
    }

    private void NotifyFieldErrors()
    {
        OnPropertyChanged(nameof(HasUsernameError));
        OnPropertyChanged(nameof(HasPasswordError));
        OnPropertyChanged(nameof(UsernameError));
        OnPropertyChanged(nameof(PasswordError));
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        if (CanSaveName && _snapshot.Profile is { } profile)
        {
            await RunAsync(async token =>
            {
                var updated = await _account.UpdateProfileAsync(profile.Id, DisplayNameInput.Trim(), _draftAvatarRgb, token);
                SetSnapshot(updated);
                if (IsOnline)
                {
                    CloseProfileEditor();
                    SetFeedback("Loc.Account.ProfileSaved");
                }
            }, "Loc.Account.SavingProfile");
        }
    }

    [RelayCommand]
    private Task SignOutAsync() => !CanSignOut ? Task.CompletedTask : RunAsync(async token =>
    {
        var localOnly = !IsOnline;
        AccountSnapshot snapshot;
        try
        {
            snapshot = await _account.LogoutAsync(allDevices: false, localOnly, token);
            localOnly |= snapshot.State == AccountState.Offline;
        }
        catch (Exception exception) when (!token.IsCancellationRequested &&
            exception is HttpRequestException or OperationCanceledException)
        {
            localOnly = true;
            snapshot = new(AccountState.Offline);
        }
        if (snapshot.State == AccountState.Offline)
            snapshot = await _account.LogoutAsync(allDevices: false, localOnly: true, token);

        SetSnapshot(snapshot);
        if (snapshot.State is AccountState.SignedOut or AccountState.ReauthenticationRequired)
            SetFeedback(localOnly ? "Loc.Account.LocalSessionCleared" : "Loc.Account.SignedOut");
    }, "Loc.Account.SigningOut");

    private async Task RunAsync(Func<CancellationToken, Task> action, string busyKey)
    {
        if (IsBusy || _lifetime.IsCancellationRequested)
            return;

        var token = _lifetime.Token;
        _busyKey = busyKey;
        OnPropertyChanged(nameof(BusyStatus));
        IsBusy = true;
        SetFeedback(null);
        try
        {
            await action(token);
        }
        catch (AccountRequestException exception)
        {
            if (exception.Code == "profile_account_changed")
                CloseProfileEditor();
            SetFeedback(exception.Code switch
            {
                "invalid_credentials" => "Loc.Account.InvalidCredentials",
                "rate_limited" => "Loc.Account.RateLimited",
                "profile_account_changed" => "Loc.Account.ProfileAccountChanged",
                _ => "Loc.Account.RequestFailed"
            }, isError: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Desktop shutdown cancels pending network requests.
        }
        catch (ObjectDisposedException) when (token.IsCancellationRequested)
        {
            // A transport closed during desktop shutdown needs no account notification.
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or
            IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException)
        {
            SetFeedback("Loc.Account.RequestFailed", isError: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SetSnapshot(AccountSnapshot snapshot, bool preserveNameEdit = false)
    {
        if (snapshot.Profile is not null)
            _lastProfileRead = Stopwatch.GetTimestamp();
        if (snapshot == _snapshot)
            return;

        var accountChanged = _snapshot.Profile?.Id != snapshot.Profile?.Id;
        _snapshot = snapshot;
        if (accountChanged)
        {
            CloseProfileEditor();
            SetCloudStatus(null);
            SetCloudFeedback(null);
            WorkloadChanged?.Invoke(this, EventArgs.Empty);
        }
        UpdateProfileAvatar(snapshot.Profile?.AvatarRgb);
        OnPropertyChanged(nameof(CanUseCloudStorage));
        OnPropertyChanged(nameof(CanDeleteCloudWorkload));
        OnPropertyChanged(nameof(CanDeleteCloudVault));
        if (!preserveNameEdit || !IsEditingProfile)
            DisplayNameInput = ProfileName ?? string.Empty;
        _settings.SetCloudDisplayName(ProfileName);
        OnPropertyChanged(nameof(HasProfile));
        OnPropertyChanged(nameof(NeedsSignIn));
        OnPropertyChanged(nameof(IsOffline));
        OnPropertyChanged(nameof(IsOnline));
        OnPropertyChanged(nameof(NeedsReauthentication));
        OnPropertyChanged(nameof(CanSignOut));
        if (snapshot.Profile is not null)
            ClearPassword();
        OnPropertyChanged(nameof(ProfileUsername));
        OnPropertyChanged(nameof(ProfileName));
        OnPropertyChanged(nameof(ProfileInitial));
        OnPropertyChanged(nameof(CanSaveName));
        OnPropertyChanged(nameof(CanEditProfile));
        OnPropertyChanged(nameof(CanSubmitCredentials));
        OnLanguageChanged(null, LocalizationService.Instance.CurrentLanguage);
    }

    private void SetFeedback(string? key, bool isError = false)
    {
        _feedbackKey = key;
        HasFeedbackError = isError;
        OnPropertyChanged(nameof(Feedback));
        OnPropertyChanged(nameof(HasFeedback));
        OnPropertyChanged(nameof(HasFeedbackError));
    }

    private void OnLanguageChanged(object? sender, string language)
    {
        OnPropertyChanged(nameof(HeaderText));
        OnPropertyChanged(nameof(AccountStatus));
        OnPropertyChanged(nameof(BusyStatus));
        OnPropertyChanged(nameof(Feedback));
        NotifyFieldErrors();
        NotifyCloudStorageDisplay();
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        ClearPassword();
        CloseProfileEditor();
        UpdateProfileAvatar(null);
        DisposeCloudStorage();
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
        _account.Dispose();
        _lifetime.Dispose();
    }
}
