using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using Dock.Model.Core;
using PawlyCAT.Core;
using PawlyCAT.Core.Agent;
using PawlyCAT.Core.Documents;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.Segments;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class ProjectWorkspaceViewModel
{
    [RelayCommand]
    private async Task ExportDocumentAsync(DocumentItemViewModel? targetDocument)
    {
        var doc = targetDocument ?? SelectedDocument;
        if (doc is null || IsBusyFileOperation || _disposed)
        {
            return;
        }

        if (TryBlockActionForPendingHiddenDraft())
        {
            return;
        }

        if (SelectedSegment is not null && SelectedSegment.NeedsTargetTextPersistence)
        {
            await SaveSegmentEditAsync(SelectedSegment);
            if (SelectedSegment.NeedsTargetTextPersistence)
            {
                ErrorMessage ??= Loc.T("Loc.Workspace.UnsavedBeforeExport");
                return;
            }
        }

        var storageProvider = GetActiveStorageProvider();
        if (storageProvider is null)
        {
            ErrorMessage = Loc.T("Loc.Common.CannotOpenSaveFileDialog");
            return;
        }

        var extension = doc.Format.ToLowerInvariant();
        var suggestedName = BuildSuggestedExportFileName(doc.Name, extension);
        var savedFile = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.F("Loc.Workspace.ExportDialogTitleFormat", doc.FormatBadge),
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            ShowOverwritePrompt = true,
            FileTypeChoices = [DocumentFilePickerFactory.CreateDocumentFileType(extension)]
        });

        var outputPath = savedFile?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return;
        }

        var exportedFormat = DocumentCodecRegistry.NormalizeFormat(Path.GetExtension(outputPath));
        if (!string.Equals(exportedFormat, extension, StringComparison.OrdinalIgnoreCase))
        {
            ErrorMessage = Loc.F("Loc.Workspace.ExportInvalidExtensionFormat", extension);
            return;
        }

        await RunExportWithPreflightAsync(doc, outputPath);
    }

    public async Task RunExportWithPreflightAsync(DocumentItemViewModel doc, string outputPath)
    {
        if (IsBusyFileOperation || _disposed)
            return;

        if (TryBlockActionForPendingHiddenDraft())
            return;

        IsBusyFileOperation = true;
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            var preflightResult = await _runtime.Commands.ExecuteAsync<ExportDocumentPreflightInput, ExportDocumentPreflightResult>(
                ExportPreflightCommandName,
                new ExportDocumentPreflightInput(doc.Id));

            if (preflightResult.Success && preflightResult.Data is { } preflight)
            {
                if (preflight.ProtectedContentRiskCount > 0)
                {
                    OpenExportPreflightDialog(doc.Id, outputPath, preflight.FormatLossCount, preflight.ProtectedContentRiskCount, blocked: true);
                    return;
                }

                if (preflight.FormatLossCount > 0)
                {
                    OpenExportPreflightDialog(doc.Id, outputPath, preflight.FormatLossCount, 0, blocked: false);
                    return;
                }
            }
            else if (!doc.IsTxt)
            {
                // Never silently bypass Office preflight or set AllowFormatLoss=true.
                ErrorMessage = preflightResult.Error?.Message ?? Loc.T("Loc.Workspace.ExportPreflight.UnavailableError");
                return;
            }

            await ExecuteDocumentExportCoreAsync(doc.Id, outputPath, allowFormatLoss: false);
        }
        finally
        {
            IsBusyFileOperation = false;
        }
    }

    private void OpenExportPreflightDialog(
        string documentId,
        string outputPath,
        int formatLossCount,
        int protectedRiskCount,
        bool blocked)
    {
        _pendingExportDocumentId = documentId;
        _pendingExportOutputPath = outputPath;
        ExportPreflightFormatLossCount = formatLossCount;
        ExportPreflightProtectedRiskCount = protectedRiskCount;
        IsExportPreflightBlocked = blocked;
        OnPropertyChanged(nameof(CanConfirmExportWithFormatLoss));
        OnPropertyChanged(nameof(ExportPreflightTitle));
        OnPropertyChanged(nameof(ExportPreflightBody));
        OnPropertyChanged(nameof(ExportPreflightHint));
        IsExportPreflightDialogOpen = true;
    }

    [RelayCommand]
    public void CancelExportPreflight()
    {
        IsExportPreflightDialogOpen = false;
        _pendingExportDocumentId = null;
        _pendingExportOutputPath = null;
    }

    [RelayCommand]
    public void ShowTagsAndCloseExportPreflight()
    {
        CancelExportPreflight();
        ShowFormatTagsTemporarily();
    }

    [RelayCommand]
    public async Task ConfirmExportWithFormatLossAsync()
    {
        if (IsExportPreflightBlocked
            || IsBusyFileOperation
            || _disposed
            || string.IsNullOrWhiteSpace(_pendingExportDocumentId)
            || string.IsNullOrWhiteSpace(_pendingExportOutputPath))
        {
            return;
        }

        var docId = _pendingExportDocumentId;
        var outputPath = _pendingExportOutputPath;
        CancelExportPreflight();

        IsBusyFileOperation = true;
        ErrorMessage = null;
        StatusMessage = null;
        try
        {
            await ExecuteDocumentExportCoreAsync(docId, outputPath, allowFormatLoss: true);
        }
        finally
        {
            IsBusyFileOperation = false;
        }
    }

    private async Task ExecuteDocumentExportCoreAsync(string documentId, string outputPath, bool allowFormatLoss)
    {
        var result = await _runtime.Commands.ExecuteAsync<ExportDocumentInput, ExportDocumentResult>(
            DocumentCommandNames.Export,
            new ExportDocumentInput(documentId, outputPath, AllowFormatLoss: allowFormatLoss));

        if (!result.Success || result.Data is null)
        {
            ErrorMessage = result.Error?.Message ?? Loc.T("Loc.Workspace.ExportFailed");
            return;
        }

        StatusMessage = Loc.F("Loc.Workspace.ExportSuccessFormat", result.Data.OutputPath, result.Data.ExportedSegmentCount);
    }

    private static string BuildSuggestedExportFileName(string documentName, string extension)
    {
        var stem = Path.GetFileNameWithoutExtension(documentName);
        return string.IsNullOrWhiteSpace(stem)
            ? $"translated.{extension}"
            : $"{stem}.translated.{extension}";
    }
}
