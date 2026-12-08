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
    public async Task RefreshDocumentsAsync()
    {
        if (IsLoadingDocuments || _disposed)
        {
            return;
        }

        if (TryBlockActionForPendingHiddenDraft())
        {
            return;
        }

        IsLoadingDocuments = true;
        ErrorMessage = null;

        try
        {
            var result = await _runtime.Commands.ExecuteAsync<ListDocumentsInput, IReadOnlyList<DocumentDto>>(
                DocumentCommandNames.List,
                new ListDocumentsInput(ProjectId));

            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.Workspace.LoadDocsFailed");
                return;
            }

            var previouslySelectedId = SelectedDocument?.Id;
            Documents.Clear();
            foreach (var dto in result.Data)
            {
                Documents.Add(CreateDocumentItem(dto));
            }

            OnPropertyChanged(nameof(HasDocuments));
            OnPropertyChanged(nameof(ShowEmptyDocumentsState));

            if (Documents.Count == 0)
            {
                SelectedDocument = null;
            }
            else if (previouslySelectedId is not null)
            {
                SelectedDocument = Documents.FirstOrDefault(d => d.Id == previouslySelectedId) ?? Documents[0];
            }
            else
            {
                SelectedDocument = Documents[0];
            }
        }
        finally
        {
            IsLoadingDocuments = false;
        }
    }

    [RelayCommand]
    private void SelectDocument(DocumentItemViewModel? document)
    {
        if (document is not null)
        {
            SelectedDocument = document;
        }
    }

    [RelayCommand]
    private async Task ImportDocumentAsync()
    {
        if (IsBusyFileOperation || _disposed)
        {
            return;
        }

        var storageProvider = GetActiveStorageProvider();
        if (storageProvider is null)
        {
            ErrorMessage = Loc.T("Loc.Common.CannotOpenOpenFileDialog");
            return;
        }

        var pickedFiles = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Loc.Workspace.ImportDialogTitle"),
            AllowMultiple = false,
            FileTypeFilter = DocumentFilePickerFactory.BuildImportFileTypeFilters()
        });

        var localPath = pickedFiles.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(localPath))
        {
            return;
        }

        IsBusyFileOperation = true;
        ErrorMessage = null;
        StatusMessage = null;

        try
        {
            var officeOptions = _settingsService?.BuildOfficeImportOptions() ?? new OfficeImportOptions();
            var markdownOptions = _settingsService?.BuildMarkdownImportOptions() ?? new MarkdownImportOptions();
            var htmlOptions = _settingsService?.BuildHtmlImportOptions() ?? new HtmlImportOptions();
            var csvOptions = _settingsService?.BuildCsvImportOptions() ?? new CsvImportOptions();
            var localizationOptions = _settingsService?.BuildLocalizationImportOptions(localPath) ?? new LocalizationImportOptions();
            var result = await _runtime.Commands.ExecuteAsync<ImportDocumentInput, ImportDocumentResult>(
                DocumentCommandNames.Import,
                new ImportDocumentInput(ProjectId, localPath, officeOptions, markdownOptions, htmlOptions, csvOptions, localizationOptions));

            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.Workspace.ImportFailed");
                return;
            }

            var docItem = UpsertDocument(result.Data.Document);
            if (!HasAnyUnresolvedHiddenDraft)
            {
                SelectedDocument = docItem;
            }
            StatusMessage = Loc.F("Loc.Workspace.ImportSuccessFormat", result.Data.Document.Name, result.Data.SegmentCount);
        }
        finally
        {
            IsBusyFileOperation = false;
        }
    }

    [RelayCommand]
    private void RequestDeleteDocument(DocumentItemViewModel? document)
    {
        if (document is null)
        {
            return;
        }

        if (ReferenceEquals(document, _activeDocumentWithSegments) && TryBlockActionForPendingHiddenDraft())
        {
            return;
        }

        PendingDeleteDocument = document;
        DeleteDocumentErrorMessage = null;
        IsDeleteDocumentDialogOpen = true;
    }

    [RelayCommand]
    private void CancelDeleteDocument()
    {
        if (IsDeletingDocument)
        {
            return;
        }

        IsDeleteDocumentDialogOpen = false;
        PendingDeleteDocument = null;
        DeleteDocumentErrorMessage = null;
    }

    [RelayCommand]
    private async Task ConfirmDeleteDocumentAsync()
    {
        if (IsDeletingDocument || PendingDeleteDocument is null)
        {
            return;
        }

        IsDeletingDocument = true;
        DeleteDocumentErrorMessage = null;

        try
        {
            var docId = PendingDeleteDocument.Id;
            var docName = PendingDeleteDocument.Name;
            var result = await _runtime.Commands.ExecuteAsync<DeleteDocumentInput, DeleteDocumentResult>(
                DocumentCommandNames.Delete,
                new DeleteDocumentInput(docId));

            if (!result.Success)
            {
                DeleteDocumentErrorMessage = result.Error?.Message ?? Loc.T("Loc.Workspace.DeleteDocFailed");
                return;
            }

            RemoveDocumentById(docId);
            IsDeleteDocumentDialogOpen = false;
            PendingDeleteDocument = null;
            StatusMessage = Loc.F("Loc.Workspace.DeleteDocSuccessFormat", docName);
        }
        finally
        {
            IsDeletingDocument = false;
        }
    }

    private void HandleDocumentImported(DocumentImportedEvent evt)
    {
        if (evt.Document.ProjectId != ProjectId)
        {
            return;
        }

        var item = UpsertDocument(evt.Document);
        if (SelectedDocument is null)
        {
            SelectedDocument = item;
        }
    }

    private void HandleDocumentDeleted(DocumentDeletedEvent evt)
    {
        if (evt.ProjectId != ProjectId)
        {
            return;
        }

        RemoveDocumentById(evt.DocumentId);
    }

    private void HandleSegmentUpdated(SegmentUpdatedEvent evt)
    {
        if (evt.Segment.ProjectId != ProjectId)
        {
            return;
        }

        if (SelectedDocument?.Id == evt.Segment.DocumentId)
        {
            var existing = _allSegments.FirstOrDefault(s => s.Id == evt.Segment.Id);
            if (existing is not null)
            {
                existing.ApplyServerUpdate(evt.Segment);
                if (StatusFilter != SegmentStatusFilter.All)
                {
                    ApplySegmentFilter();
                }
                else
                {
                    NotifySegmentStateProperties();
                }
            }

            SyncDocumentProgressFromSegments(evt.Segment.DocumentId);
        }
        else
        {
            _ = RefreshBackgroundDocumentStatsAsync(evt.Segment.DocumentId);
        }
    }

    private async Task RefreshBackgroundDocumentStatsAsync(string documentId)
    {
        if (_disposed)
        {
            return;
        }

        var result = await _runtime.Commands.ExecuteAsync<ListDocumentsInput, IReadOnlyList<DocumentDto>>(
            DocumentCommandNames.List,
            new ListDocumentsInput(ProjectId));

        if (!result.Success || result.Data is null || _disposed)
        {
            return;
        }

        var updated = result.Data.FirstOrDefault(d => d.Id == documentId);
        if (updated is not null)
        {
            RunOnUiThread(() => UpsertDocument(updated));
        }
    }

    private DocumentItemViewModel UpsertDocument(DocumentDto dto)
    {
        var existing = Documents.FirstOrDefault(d => d.Id == dto.Id);
        if (existing is not null)
        {
            existing.UpdateFrom(dto);
            return existing;
        }

        var item = CreateDocumentItem(dto);
        Documents.Insert(0, item);
        OnPropertyChanged(nameof(HasDocuments));
        OnPropertyChanged(nameof(ShowEmptyDocumentsState));
        return item;
    }

    private void RemoveDocumentById(string documentId)
    {
        var existing = Documents.FirstOrDefault(d => d.Id == documentId);
        if (existing is null)
        {
            return;
        }

        var wasSelected = ReferenceEquals(SelectedDocument, existing);
        Documents.Remove(existing);
        OnPropertyChanged(nameof(HasDocuments));
        OnPropertyChanged(nameof(ShowEmptyDocumentsState));

        if (wasSelected)
        {
            SelectedDocument = Documents.FirstOrDefault();
        }
    }

    private DocumentItemViewModel CreateDocumentItem(DocumentDto dto) => new(
        dto,
        SelectDocumentCommand,
        ExportDocumentCommand,
        RequestDeleteDocumentCommand);

    private void SyncDocumentProgressFromSegments(string documentId)
    {
        var doc = Documents.FirstOrDefault(d => d.Id == documentId);
        if (doc is not null && SelectedDocument?.Id == documentId)
        {
            doc.SegmentCount = _allSegments.Count;
            doc.ConfirmedCount = _allSegments.Count(s => s.IsConfirmed);
        }

        NotifySegmentStateProperties();
        if (FindReplace.IsOpen)
        {
            FindReplace.RefreshSearch(preserveCurrentSegment: true);
        }
    }
}
