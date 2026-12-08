using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class TbMatchViewModel : ViewModelBase
{
    private readonly Func<TbMatchViewModel, Task> _saveInlineEditAsync;
    private readonly Func<TbMatchViewModel, Task> _deleteEntryAsync;

    public TbMatchDto Match { get; }
    public ICommand InsertCommand { get; }

    public TbEntryDto Entry => Match.Entry;
    public string Id => Entry.Id;
    public string SourceTerm => Entry.SourceTerm;
    public string TargetTerm => Entry.TargetTerm;
    public string? Domain => string.IsNullOrWhiteSpace(Entry.Domain) ? null : Entry.Domain.Trim();
    public string? Note => string.IsNullOrWhiteSpace(Entry.Note) ? null : Entry.Note.Trim();
    public bool HasDomain => Domain is not null;
    public bool HasNote => Note is not null;
    public string NoteDisplay => Note is null ? string.Empty : Loc.F("Loc.TbPanel.NotePrefixFormat", Note);
    public bool CaseSensitive => Entry.CaseSensitive;
    public int HitCount => Match.Spans.Count;
    public string HitCountText => Loc.F("Loc.TbPanel.HitCountFormat", HitCount);
    public string ProjectDisplay => string.IsNullOrWhiteSpace(Entry.ProjectId) ? Loc.T("Loc.TbPanel.ScopeGlobal") : Loc.T("Loc.TbPanel.ScopeProject");
    public string LibraryNameDisplay => string.IsNullOrWhiteSpace(Entry.LibraryName) ? Entry.LibraryId : Entry.LibraryName;
    public string TooltipText => TbSpanHelper.FormatEntryTooltip(Entry);

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(HitCountText));
        OnPropertyChanged(nameof(ProjectDisplay));
        OnPropertyChanged(nameof(NoteDisplay));
        OnPropertyChanged(nameof(TooltipText));
    }

    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private bool _isSavingEdit;
    [ObservableProperty] private bool _isConfirmingDelete;
    [ObservableProperty] private bool _isDeleting;
    [ObservableProperty] private string? _inlineErrorMessage;

    [ObservableProperty] private string _editSourceTerm = string.Empty;
    [ObservableProperty] private string _editTargetTerm = string.Empty;
    [ObservableProperty] private string _editDomain = string.Empty;
    [ObservableProperty] private string _editNote = string.Empty;
    [ObservableProperty] private bool _editCaseSensitive;

    public bool HasInlineError => !string.IsNullOrWhiteSpace(InlineErrorMessage);

    public TbMatchViewModel(
        TbMatchDto match,
        ICommand insertCommand,
        Func<TbMatchViewModel, Task> saveInlineEditAsync,
        Func<TbMatchViewModel, Task> deleteEntryAsync)
    {
        Match = match;
        InsertCommand = insertCommand;
        _saveInlineEditAsync = saveInlineEditAsync;
        _deleteEntryAsync = deleteEntryAsync;
        ResetEditFields();
    }

    partial void OnInlineErrorMessageChanged(string? value)
        => OnPropertyChanged(nameof(HasInlineError));

    [RelayCommand]
    private void BeginEdit()
    {
        IsConfirmingDelete = false;
        InlineErrorMessage = null;
        ResetEditFields();
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        if (IsSavingEdit)
        {
            return;
        }

        IsEditing = false;
        InlineErrorMessage = null;
        ResetEditFields();
    }

    [RelayCommand]
    private Task SaveEditAsync() => _saveInlineEditAsync(this);

    [RelayCommand]
    private void RequestDelete()
    {
        IsEditing = false;
        InlineErrorMessage = null;
        IsConfirmingDelete = true;
    }

    [RelayCommand]
    private void CancelDelete()
    {
        if (!IsDeleting)
        {
            IsConfirmingDelete = false;
        }
    }

    [RelayCommand]
    private Task ConfirmDeleteAsync() => _deleteEntryAsync(this);

    private void ResetEditFields()
    {
        EditSourceTerm = Entry.SourceTerm;
        EditTargetTerm = Entry.TargetTerm;
        EditDomain = Entry.Domain ?? string.Empty;
        EditNote = Entry.Note ?? string.Empty;
        EditCaseSensitive = Entry.CaseSensitive;
    }
}
