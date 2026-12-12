using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core.Accounts;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class AccountViewModel
{
    private bool _emailBindingAvailable;
    private bool _readingEmailCapabilities;

    [ObservableProperty] private string _emailAddress = string.Empty;
    [ObservableProperty] private string _emailCode = string.Empty;

    public bool ShowEmailBinding => IsOnline && _emailBindingAvailable && _snapshot.Profile is { EmailVerified: false };

    private async Task RefreshEmailCapabilitiesAsync()
    {
        if (!IsOnline || _readingEmailCapabilities || _lifetime.IsCancellationRequested)
            return;
        _readingEmailCapabilities = true;
        var token = _lifetime.Token;
        try
        {
            var capabilities = await _account.GetCapabilitiesAsync(token);
            if (token.IsCancellationRequested || _emailBindingAvailable == capabilities.EmailBindingAvailable)
                return;
            _emailBindingAvailable = capabilities.EmailBindingAvailable;
            OnPropertyChanged(nameof(ShowEmailBinding));
        }
        catch (Exception exception) when (exception is HttpRequestException or AccountRequestException or
            OperationCanceledException or JsonException or IOException or ObjectDisposedException)
        {
            // An older server can omit the capability endpoint.
        }
        finally
        {
            _readingEmailCapabilities = false;
        }
    }

    [RelayCommand]
    private Task RequestEmailBindingCodeAsync()
    {
        if (!ShowEmailBinding || IsBusy || ProfileId is not { } accountId)
            return Task.CompletedTask;
        var email = EmailAddress.Trim();
        if (email.Length == 0)
        {
            SetFeedback("Loc.Account.InvalidEmail", isError: true);
            return Task.CompletedTask;
        }
        return RunAsync(async ct =>
        {
            EmailCode = string.Empty;
            await _account.RequestEmailBindingCodeAsync(accountId, email, ct);
            if (ShowEmailBinding)
                SetFeedback("Loc.Account.EmailCodeSent");
        }, "Loc.Account.SendingEmailCode");
    }

    [RelayCommand]
    private Task ConfirmEmailBindingAsync()
    {
        if (!ShowEmailBinding || IsBusy || ProfileId is not { } accountId)
            return Task.CompletedTask;
        var email = EmailAddress.Trim();
        var code = EmailCode.Trim();
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            SetFeedback("Loc.Account.InvalidEmailCode", isError: true);
            return Task.CompletedTask;
        }
        return RunAsync(async ct =>
        {
            await _account.ConfirmEmailBindingAsync(accountId, email, code, ct);
            ClearEmailBindingInput();
            SetSnapshot(await _account.RefreshProfileAsync(ct));
            SetFeedback("Loc.Account.EmailBound");
        }, "Loc.Account.VerifyingEmail");
    }

    private void ClearEmailBindingInput()
    {
        EmailAddress = string.Empty;
        EmailCode = string.Empty;
    }
}
