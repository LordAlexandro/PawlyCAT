using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core.Accounts;
using PawlyCAT.Core.Segments;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.Views;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class ProjectWorkspaceViewModel
{
    private bool IsAccountOnline => _account is { IsOnline: true, ProfileId.Length: > 0 } && _cloudDocuments is not null;
    private string? ActiveAccountId => IsAccountOnline ? _account!.ProfileId : null;

    private void OnAccountStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(AccountViewModel.IsOnline) or nameof(AccountViewModel.ProfileId)))
            return;

        RunOnUiThread(() =>
        {
            if (_disposed)
                return;

            var currentAccountId = ActiveAccountId;
            if (!string.Equals(_lastAccountId, currentAccountId, StringComparison.Ordinal))
            {
                _cloudPasswords.Clear();
                _lastAccountId = currentAccountId;
                if (SelectedDocument is { IsCloud: true })
                {
                    _activeCloudRevision = null;
                    _activeCloudRecords = null;
                }
            }

            var online = IsAccountOnline;
            foreach (var doc in Documents)
                doc.SetAccountOnline(online);

            if (_initialized)
                _ = RefreshDocumentsAsync();
        });
    }

    [RelayCommand]
    private async Task ConvertToCloudAsync(DocumentItemViewModel? document)
    {
        if (document is null || document.IsCloud || IsBusyFileOperation || _disposed)
            return;
        if (ActiveAccountId is not { } accountId || _cloudDocuments is null)
            return;
        if (TryBlockActionForPendingHiddenDraft())
            return;

        if (SelectedSegment is { NeedsTargetTextPersistence: true } dirtyRow && dirtyRow.DocumentId == document.Id)
        {
            await SaveSegmentEditAsync(dirtyRow);
            if (dirtyRow.NeedsTargetTextPersistence)
                return;
        }

        var owner = DesktopStorageHelper.GetActiveWindow();
        if (owner is null)
            return;

        var dialogResult = await CloudDocumentDialog.ShowConvertToCloudAsync(owner, document.Name);
        if (!dialogResult.Confirmed || _disposed)
            return;

        IsBusyFileOperation = true;
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            var result = await _cloudDocuments.ConvertLocalToCloudAsync(
                accountId, document.Id, dialogResult.SecondaryPassword, CancellationToken.None);

            if (!string.IsNullOrEmpty(dialogResult.SecondaryPassword))
                _cloudPasswords[result.Document.Id] = dialogResult.SecondaryPassword;

            await RefreshDocumentsCoreAsync(preferDocumentId: result.Document.Id);
            StatusMessage = Loc.F("Loc.CloudDocs.MovedToCloudSuccess", document.Name);
        }
        catch (Exception ex) when (IsCloudOperationException(ex))
        {
            ErrorMessage = FormatCloudError(ex);
        }
        finally
        {
            IsBusyFileOperation = false;
        }
    }

    [RelayCommand]
    private async Task ConvertToLocalAsync(DocumentItemViewModel? document)
    {
        if (document is null || !document.IsCloud || document.CloudSummary is not { } summary || IsBusyFileOperation || _disposed)
            return;
        if (ActiveAccountId is not { } accountId || _cloudDocuments is null)
            return;
        if (TryBlockActionForPendingHiddenDraft())
            return;

        if (SelectedSegment is { NeedsTargetTextPersistence: true } dirtyRow && dirtyRow.DocumentId == document.Id)
        {
            await SaveSegmentEditAsync(dirtyRow);
            if (dirtyRow.NeedsTargetTextPersistence)
                return;
        }

        string? password = null;
        string? unlockError = null;
        if (summary.IsEncrypted)
        {
            _cloudPasswords.TryGetValue(document.Id, out password);
        }

        IsBusyFileOperation = true;
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            while (true)
            {
                if (summary.IsEncrypted && string.IsNullOrEmpty(password))
                {
                    var owner = DesktopStorageHelper.GetActiveWindow();
                    if (owner is null)
                        return;

                    password = await CloudDocumentDialog.ShowUnlockAsync(owner, document.Name, unlockError);
                    if (password is null || _disposed)
                        return;
                }

                try
                {
                    await _cloudDocuments.ConvertCloudToLocalAsync(accountId, summary, password, CancellationToken.None);
                    _cloudPasswords.Remove(document.Id);
                    if (SelectedDocument?.Id == document.Id)
                    {
                        _activeCloudRevision = null;
                        _activeCloudRecords = null;
                    }

                    await RefreshDocumentsCoreAsync(preferDocumentId: document.Id);
                    StatusMessage = Loc.F("Loc.CloudDocs.MovedToLocalSuccess", document.Name);
                    return;
                }
                catch (CryptographicException) when (summary.IsEncrypted)
                {
                    _cloudPasswords.Remove(document.Id);
                    password = null;
                    unlockError = Loc.T("Loc.CloudStorage.DocUnlockFailed");
                }
            }
        }
        catch (Exception ex) when (IsCloudOperationException(ex))
        {
            ErrorMessage = FormatCloudError(ex);
        }
        finally
        {
            IsBusyFileOperation = false;
        }
    }

    [RelayCommand]
    private async Task ManageCloudPasswordAsync(DocumentItemViewModel? document)
    {
        if (document is null || !document.IsCloud || document.CloudSummary is not { } summary || IsBusyFileOperation || _disposed)
            return;
        if (ActiveAccountId is not { } accountId || _cloudDocuments is null)
            return;
        if (TryBlockActionForPendingHiddenDraft())
            return;

        if (SelectedSegment is { NeedsTargetTextPersistence: true } dirtyRow && dirtyRow.DocumentId == document.Id)
        {
            await SaveSegmentEditAsync(dirtyRow);
            if (dirtyRow.NeedsTargetTextPersistence)
                return;
        }

        var owner = DesktopStorageHelper.GetActiveWindow();
        if (owner is null)
            return;

        IsBusyFileOperation = true;
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            string? unlockError = null;
            while (true)
            {
                var prompt = await CloudDocumentDialog.ShowManagePasswordAsync(owner, document.Name, document.IsEncrypted, unlockError);
                if (!prompt.Confirmed || _disposed)
                    return;

                try
                {
                    var result = await _cloudDocuments.UpdateSecondaryPasswordAsync(
                        accountId, summary, prompt.CurrentPassword, prompt.NewPassword, CancellationToken.None);

                    if (string.IsNullOrEmpty(prompt.NewPassword))
                        _cloudPasswords.Remove(document.Id);
                    else
                        _cloudPasswords[document.Id] = prompt.NewPassword;

                    document.UpdateFrom(result.Document);
                    if (SelectedDocument?.Id == document.Id)
                    {
                        _activeCloudRevision = result.Document.Version;
                        OnPropertyChanged(nameof(IsCurrentDocumentEncrypted));
                    }

                    StatusMessage = string.IsNullOrEmpty(prompt.NewPassword)
                        ? Loc.F("Loc.CloudDocs.PasswordRemovedSuccess", document.Name)
                        : Loc.F("Loc.CloudDocs.PasswordUpdatedSuccess", document.Name);
                    return;
                }
                catch (CryptographicException) when (document.IsEncrypted)
                {
                    unlockError = Loc.T("Loc.CloudStorage.DocUnlockFailed");
                }
            }
        }
        catch (Exception ex) when (IsCloudOperationException(ex))
        {
            ErrorMessage = FormatCloudError(ex);
            if (ex is AccountRequestException { Code: "storage_changed" })
                _ = RefreshDocumentsAsync();
        }
        finally
        {
            IsBusyFileOperation = false;
        }
    }

    private async Task<IReadOnlyList<SegmentDto>?> LoadCloudSegmentsAsync(DocumentItemViewModel document)
    {
        if (ActiveAccountId is not { } accountId || _cloudDocuments is null || document.CloudSummary is not { } summary)
        {
            ErrorMessage = Loc.T("Loc.CloudStorage.Offline");
            return null;
        }

        string? password = null;
        string? unlockError = null;
        if (summary.IsEncrypted)
            _cloudPasswords.TryGetValue(document.Id, out password);

        try
        {
            while (true)
            {
                if (summary.IsEncrypted && string.IsNullOrEmpty(password))
                {
                    var owner = DesktopStorageHelper.GetActiveWindow();
                    if (owner is null)
                        return null;

                    password = await CloudDocumentDialog.ShowUnlockAsync(owner, document.Name, unlockError);
                    if (password is null || _disposed)
                    {
                        if (ReferenceEquals(SelectedDocument, document))
                            SelectedDocument = null;
                        return null;
                    }
                }

                try
                {
                    var session = await _cloudDocuments.OpenCloudDocumentSegmentsAsync(
                        accountId, summary, password, CancellationToken.None);

                    if (SelectedDocument?.Id != document.Id || _disposed)
                        return null;

                    if (summary.IsEncrypted && !string.IsNullOrEmpty(password))
                        _cloudPasswords[document.Id] = password;

                    _activeCloudRevision = session.Version;
                    _activeCloudRecords = session.Records.ToList();
                    return session.Segments;
                }
                catch (CryptographicException) when (summary.IsEncrypted)
                {
                    _cloudPasswords.Remove(document.Id);
                    password = null;
                    unlockError = Loc.T("Loc.CloudStorage.DocUnlockFailed");
                }
            }
        }
        catch (AccountRequestException ex) when (ex.Code == "storage_changed")
        {
            ErrorMessage = Loc.T("Loc.CloudDocs.ConflictChanged");
            _ = RefreshDocumentsAsync();
            return null;
        }
        catch (Exception ex) when (IsCloudOperationException(ex))
        {
            ErrorMessage = FormatCloudError(ex);
            return null;
        }
    }

    private async Task<SegmentDto?> SaveCloudSegmentAsync(
        DocumentItemViewModel doc,
        SegmentRowViewModel row,
        string normalizedTarget,
        bool confirm)
    {
        if (ActiveAccountId is not { } accountId || _cloudDocuments is null)
        {
            ErrorMessage = Loc.T("Loc.CloudStorage.Offline");
            return null;
        }

        await _cloudSaveGate.WaitAsync();
        try
        {
            if (_disposed || SelectedDocument?.Id != doc.Id || _activeCloudRevision is not { } revision)
                return null;

            var newStatus = confirm
                ? SegmentStatus.Confirmed
                : normalizedTarget.Length > 0 ? SegmentStatus.Translated : SegmentStatus.Draft;
            var now = DateTimeOffset.UtcNow;

            CloudDocumentMutationResult result;
            if (!doc.IsEncrypted)
            {
                result = await _cloudDocuments.PatchPlaintextSegmentsAsync(
                    accountId,
                    doc.Id,
                    [new CloudSegmentPatchItem(row.Id, normalizedTarget, newStatus, now)],
                    revision,
                    CancellationToken.None);

                if (_activeCloudRecords is not null)
                {
                    var idx = _activeCloudRecords.FindIndex(r => r.Id == row.Id);
                    if (idx >= 0)
                        _activeCloudRecords[idx] = _activeCloudRecords[idx] with
                        {
                            TargetText = normalizedTarget,
                            Status = newStatus,
                            UpdatedAt = now
                        };
                }
            }
            else
            {
                if (!_cloudPasswords.TryGetValue(doc.Id, out var password) || string.IsNullOrEmpty(password))
                {
                    var owner = DesktopStorageHelper.GetActiveWindow();
                    if (owner is null)
                        return null;

                    password = await CloudDocumentDialog.ShowUnlockAsync(owner, doc.Name);
                    if (password is null)
                        return null;

                    _cloudPasswords[doc.Id] = password;
                }

                if (_activeCloudRecords is null)
                {
                    ErrorMessage = Loc.T("Loc.CloudDocs.ConflictChanged");
                    _ = RefreshDocumentsAsync();
                    return null;
                }

                var updatedRecords = _activeCloudRecords.ToList();
                var idx = updatedRecords.FindIndex(r => r.Id == row.Id);
                if (idx >= 0)
                {
                    updatedRecords[idx] = updatedRecords[idx] with
                    {
                        TargetText = normalizedTarget,
                        Status = newStatus,
                        UpdatedAt = now
                    };
                }

                result = await _cloudDocuments.SaveEncryptedSegmentsAsync(
                    accountId,
                    doc.Id,
                    updatedRecords,
                    password,
                    revision,
                    CancellationToken.None);

                _activeCloudRecords = updatedRecords;
            }

            _activeCloudRevision = result.Document.Version;
            doc.UpdateFrom(result.Document);

            var updatedDto = new SegmentDto(
                row.Id,
                row.DocumentId,
                row.ProjectId,
                row.Seq,
                row.SourceText,
                normalizedTarget,
                newStatus,
                now,
                row.Location,
                row.HasTags);

            if (confirm)
            {
                try
                {
                    await _cloudDocuments.SyncConfirmedSegmentToLocalTmAsync(ProjectId, updatedDto, CancellationToken.None);
                }
                catch (Exception)
                {
                    // Local TM sync failure must not undo an already persisted cloud confirmation.
                }
            }

            return updatedDto;
        }
        catch (AccountRequestException ex) when (ex.Code == "storage_changed")
        {
            ErrorMessage = Loc.T("Loc.CloudDocs.ConflictChanged");
            _ = RefreshDocumentsAsync();
            return null;
        }
        catch (CryptographicException)
        {
            _cloudPasswords.Remove(doc.Id);
            ErrorMessage = Loc.T("Loc.CloudStorage.DocUnlockFailed");
            return null;
        }
        catch (Exception ex) when (IsCloudOperationException(ex))
        {
            ErrorMessage = FormatCloudError(ex);
            return null;
        }
        finally
        {
            _cloudSaveGate.Release();
        }
    }

    private async Task<string?> ResolveCloudPasswordAsync(DocumentItemViewModel doc, string? errorText = null)
    {
        if (!doc.IsEncrypted)
            return null;

        if (string.IsNullOrEmpty(errorText) && _cloudPasswords.TryGetValue(doc.Id, out var cached) && !string.IsNullOrEmpty(cached))
            return cached;

        var owner = DesktopStorageHelper.GetActiveWindow();
        if (owner is null)
            return null;

        var password = await CloudDocumentDialog.ShowUnlockAsync(owner, doc.Name, errorText);
        if (!string.IsNullOrEmpty(password))
            _cloudPasswords[doc.Id] = password;
        return password;
    }

    private static bool IsCloudOperationException(Exception ex) => ex is AccountRequestException
        or CryptographicException
        or HttpRequestException
        or IOException
        or InvalidDataException
        or JsonException
        or UnauthorizedAccessException
        or ArgumentException
        or OperationCanceledException;

    private static string FormatCloudError(Exception ex) => ex switch
    {
        AccountRequestException { Code: "document_size_limit_exceeded" } => Loc.T("Loc.CloudStorage.DocSizeLimitExceeded"),
        AccountRequestException { Code: "storage_quota_exceeded" } => Loc.T("Loc.CloudStorage.QuotaExceeded"),
        AccountRequestException { Code: "storage_changed" or "document_not_found" } => Loc.T("Loc.CloudDocs.ConflictChanged"),
        AccountRequestException { Code: "invalid_access_token" or "storage_account_changed" } => Loc.T("Loc.CloudStorage.AccountChanged"),
        AccountRequestException { Code: "project_not_found" } => Loc.T("Loc.CloudStorage.ProjectNotFound"),
        AccountRequestException { Code: "storage_offline" } => Loc.T("Loc.CloudStorage.Offline"),
        AccountRequestException { Code: "rate_limited" } => Loc.T("Loc.CloudStorage.RateLimited"),
        CryptographicException => Loc.T("Loc.CloudStorage.DocUnlockFailed"),
        _ => Loc.T("Loc.CloudStorage.RequestFailed")
    };
}
