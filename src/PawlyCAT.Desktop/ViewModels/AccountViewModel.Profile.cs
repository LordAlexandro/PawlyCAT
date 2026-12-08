using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Desktop.Services;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class AccountViewModel
{
    private string? _profileAvatarRgb;
    private string? _draftAvatarRgb;
    private Bitmap? _profileAvatar;
    private Bitmap? _draftAvatar;
    private bool _isEditingProfile;
    private int _profileEditorRevision;

    public bool IsEditingProfile => _isEditingProfile;
    public bool CanEditProfile => IsOnline && !IsBusy;
    public Bitmap? ProfileAvatar => _profileAvatar;
    public Bitmap? ProfileEditorAvatar => _draftAvatar ?? _profileAvatar;
    public bool HasProfileAvatar => ProfileAvatar is not null;
    public bool HasProfileEditorAvatar => ProfileEditorAvatar is not null;
    internal int ProfileEditorRevision => _profileEditorRevision;
    private bool HasAvatarChange => _draftAvatarRgb is not null && _draftAvatarRgb != _profileAvatarRgb;

    [RelayCommand]
    private void EditProfile()
    {
        if (!CanEditProfile || IsEditingProfile)
            return;

        SetFeedback(null);
        DisplayNameInput = ProfileName ?? string.Empty;
        SetProfileEditor(true);
    }

    [RelayCommand]
    private void CancelProfileEdit()
    {
        if (IsBusy)
            return;

        CloseProfileEditor();
        SetFeedback(null);
    }

    internal async Task ChooseProfileAvatarAsync(Stream source, int revision)
    {
        if (revision != _profileEditorRevision || !IsEditingProfile || !CanEditProfile)
            return;

        try
        {
            var token = _lifetime.Token;
            var encoded = await Task.Run(() => DesktopAccountAvatar.EncodeAsync(source, token), token);
            if (revision != _profileEditorRevision || !CanEditProfile)
                return;

            var next = DesktopAccountAvatar.Decode(encoded);
            if (next is null)
                throw new InvalidDataException("The prepared avatar is invalid.");
            var previous = _draftAvatar;
            _draftAvatarRgb = encoded;
            _draftAvatar = next;
            NotifyEditorAvatar();
            previous?.Dispose();
            SetFeedback(null);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            if (revision == _profileEditorRevision)
                SetFeedback("Loc.Account.AvatarInvalid", isError: true);
        }
    }

    internal void ReportAvatarPickerFailure(int revision)
    {
        if (revision == _profileEditorRevision)
            SetFeedback("Loc.Account.AvatarInvalid", isError: true);
    }

    private void CloseProfileEditor()
    {
        var previous = _draftAvatar;
        _draftAvatar = null;
        _draftAvatarRgb = null;
        SetProfileEditor(false);
        DisplayNameInput = ProfileName ?? string.Empty;
        NotifyEditorAvatar();
        previous?.Dispose();
    }

    private void SetProfileEditor(bool open)
    {
        if (_isEditingProfile == open)
            return;
        _isEditingProfile = open;
        _profileEditorRevision++;
        OnPropertyChanged(nameof(IsEditingProfile));
        OnPropertyChanged(nameof(CanSaveName));
    }

    private void UpdateProfileAvatar(string? encoded)
    {
        if (string.Equals(encoded, _profileAvatarRgb, StringComparison.Ordinal))
            return;
        var previous = _profileAvatar;
        _profileAvatarRgb = encoded;
        _profileAvatar = DesktopAccountAvatar.Decode(encoded);
        OnPropertyChanged(nameof(ProfileAvatar));
        OnPropertyChanged(nameof(HasProfileAvatar));
        NotifyEditorAvatar();
        previous?.Dispose();
    }

    private void NotifyEditorAvatar()
    {
        OnPropertyChanged(nameof(ProfileEditorAvatar));
        OnPropertyChanged(nameof(HasProfileEditorAvatar));
        OnPropertyChanged(nameof(CanSaveName));
    }
}
