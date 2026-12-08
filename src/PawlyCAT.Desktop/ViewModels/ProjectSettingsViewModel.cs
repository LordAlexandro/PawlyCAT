using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PawlyCAT.Core;
using PawlyCAT.Core.Projects;
using PawlyCAT.Core.TermBase;
using PawlyCAT.Core.TranslationMemory;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.ViewModels;

public sealed partial class TmMountOptionViewModel : ViewModelBase
{
    public string LibraryId { get; }
    public string Name { get; }
    public string? SourceLang { get; }
    public string? TargetLang { get; }
    public long EntryCount { get; }

    public LanguageOption SourceLanguageOption => LanguageCatalog.ResolveOptional(SourceLang);
    public LanguageOption TargetLanguageOption => LanguageCatalog.ResolveOptional(TargetLang);
    public string LanguagePairText => LanguageCatalog.FormatPairText(SourceLang, TargetLang);
    public string EntryCountText => Loc.F("Loc.Common.EntryCountFormat", EntryCount);

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(LanguagePairText));
        OnPropertyChanged(nameof(EntryCountText));
    }

    [ObservableProperty] private bool _isMounted;
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private bool _syncOnConfirm = true;
    [ObservableProperty] private int _priority;

    public TmMountOptionViewModel(
        TmLibraryDto library,
        bool isMounted,
        bool isEnabled = true,
        bool syncOnConfirm = true,
        int priority = 0)
    {
        LibraryId = library.Id;
        Name = library.Name;
        SourceLang = library.SourceLang;
        TargetLang = library.TargetLang;
        EntryCount = library.EntryCount;
        _isMounted = isMounted;
        _isEnabled = isEnabled;
        _syncOnConfirm = syncOnConfirm;
        _priority = priority;
    }

    [RelayCommand]
    private void DecreasePriority()
    {
        if (Priority > 0)
        {
            Priority--;
        }
    }

    [RelayCommand]
    private void IncreasePriority() => Priority++;

    public ProjectTmMountInput ToInput() => new(LibraryId, IsEnabled, SyncOnConfirm, Priority);
}

public sealed partial class TbMountOptionViewModel : ViewModelBase
{
    public string LibraryId { get; }
    public string Name { get; }
    public string? SourceLang { get; }
    public string? TargetLang { get; }
    public long EntryCount { get; }

    public LanguageOption SourceLanguageOption => LanguageCatalog.ResolveOptional(SourceLang);
    public LanguageOption TargetLanguageOption => LanguageCatalog.ResolveOptional(TargetLang);
    public string LanguagePairText => LanguageCatalog.FormatPairText(SourceLang, TargetLang);
    public string EntryCountText => Loc.F("Loc.Common.EntryCountFormat", EntryCount);

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(LanguagePairText));
        OnPropertyChanged(nameof(EntryCountText));
    }

    [ObservableProperty] private bool _isMounted;
    [ObservableProperty] private bool _isEnabled = true;
    [ObservableProperty] private bool _autoSync = true;
    [ObservableProperty] private int _priority;

    public TbMountOptionViewModel(
        TbLibraryDto library,
        bool isMounted,
        bool isEnabled = true,
        bool autoSync = true,
        int priority = 0)
    {
        LibraryId = library.Id;
        Name = library.Name;
        SourceLang = library.SourceLang;
        TargetLang = library.TargetLang;
        EntryCount = library.EntryCount;
        _isMounted = isMounted;
        _isEnabled = isEnabled;
        _autoSync = autoSync;
        _priority = priority;
    }

    [RelayCommand]
    private void DecreasePriority()
    {
        if (Priority > 0)
        {
            Priority--;
        }
    }

    [RelayCommand]
    private void IncreasePriority() => Priority++;

    public ProjectTbMountInput ToInput() => new(LibraryId, IsEnabled, AutoSync, Priority);
}

public sealed partial class ProjectSettingsViewModel : ViewModelBase
{
    private readonly PawlyCATRuntime _runtime;
    private readonly Action<ProjectSettingsDto>? _onSaved;

    public ObservableCollection<TmMountOptionViewModel> TmMounts { get; } = [];
    public ObservableCollection<TbMountOptionViewModel> TbMounts { get; } = [];

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private string? _errorMessage;

    [ObservableProperty] private string _projectId = string.Empty;
    [ObservableProperty] private string _projectName = string.Empty;
    [ObservableProperty] private string _languagePairText = string.Empty;
    [ObservableProperty] private LanguageOption? _sourceLanguageOption;
    [ObservableProperty] private LanguageOption? _targetLanguageOption;
    [ObservableProperty] private string _description = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public bool HasTmMounts => TmMounts.Count > 0;
    public bool HasTbMounts => TbMounts.Count > 0;

    public ProjectSettingsViewModel(PawlyCATRuntime runtime, Action<ProjectSettingsDto>? onSaved = null)
    {
        _runtime = runtime;
        _onSaved = onSaved;
    }

    partial void OnErrorMessageChanged(string? value)
        => OnPropertyChanged(nameof(HasError));

    public async Task OpenAsync(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            return;
        }

        ProjectId = projectId;
        ProjectName = string.Empty;
        LanguagePairText = string.Empty;
        SourceLanguageOption = null;
        TargetLanguageOption = null;
        Description = string.Empty;
        ErrorMessage = null;
        TmMounts.Clear();
        TbMounts.Clear();
        OnPropertyChanged(nameof(HasTmMounts));
        OnPropertyChanged(nameof(HasTbMounts));
        IsOpen = true;
        IsLoading = true;

        try
        {
            var settingsTask = _runtime.Commands.ExecuteAsync<GetProjectSettingsInput, ProjectSettingsDto>(
                ProjectCommandNames.GetSettings,
                new GetProjectSettingsInput(projectId));
            var tmTask = _runtime.Commands.ExecuteAsync<ListTmLibrariesInput, IReadOnlyList<TmLibraryDto>>(
                TmCommandNames.LibraryList,
                new ListTmLibrariesInput());
            var tbTask = _runtime.Commands.ExecuteAsync<ListTbLibrariesInput, IReadOnlyList<TbLibraryDto>>(
                TbCommandNames.LibraryList,
                new ListTbLibrariesInput());

            await Task.WhenAll(settingsTask, tmTask, tbTask);

            var settingsResult = await settingsTask;
            if (!settingsResult.Success || settingsResult.Data is null)
            {
                ErrorMessage = settingsResult.Error?.Message ?? Loc.T("Loc.ProjectSettings.LoadFailed");
                return;
            }

            var settings = settingsResult.Data;
            ProjectName = settings.Project.Name;
            SourceLanguageOption = LanguageCatalog.Resolve(settings.Project.SourceLang);
            TargetLanguageOption = LanguageCatalog.Resolve(settings.Project.TargetLang);
            LanguagePairText = LanguageCatalog.FormatPairText(settings.Project.SourceLang, settings.Project.TargetLang);
            Description = settings.Project.Description ?? string.Empty;

            var tmMountById = settings.TmMounts.ToDictionary(m => m.LibraryId, StringComparer.Ordinal);
            var tmLibraries = (await tmTask).Data ?? [];
            var tmList = new List<TmMountOptionViewModel>();
            var defaultPriority = 0;
            foreach (var lib in tmLibraries)
            {
                if (tmMountById.TryGetValue(lib.Id, out var existing))
                {
                    tmList.Add(new TmMountOptionViewModel(lib, true, existing.IsEnabled, existing.SyncOnConfirm, existing.Priority));
                }
                else
                {
                    tmList.Add(new TmMountOptionViewModel(lib, false, true, true, defaultPriority));
                }
                defaultPriority++;
            }

            foreach (var option in tmList.OrderByDescending(m => m.IsMounted).ThenBy(m => m.Priority).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            {
                TmMounts.Add(option);
            }

            var tbMountById = settings.TbMounts.ToDictionary(m => m.LibraryId, StringComparer.Ordinal);
            var tbLibraries = (await tbTask).Data ?? [];
            var tbList = new List<TbMountOptionViewModel>();
            defaultPriority = 0;
            foreach (var lib in tbLibraries)
            {
                if (tbMountById.TryGetValue(lib.Id, out var existing))
                {
                    tbList.Add(new TbMountOptionViewModel(lib, true, existing.IsEnabled, existing.AutoSync, existing.Priority));
                }
                else
                {
                    tbList.Add(new TbMountOptionViewModel(lib, false, true, true, defaultPriority));
                }
                defaultPriority++;
            }

            foreach (var option in tbList.OrderByDescending(m => m.IsMounted).ThenBy(m => m.Priority).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            {
                TbMounts.Add(option);
            }

            OnPropertyChanged(nameof(HasTmMounts));
            OnPropertyChanged(nameof(HasTbMounts));
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void Close()
    {
        if (!IsSaving)
        {
            IsOpen = false;
            ErrorMessage = null;
        }
    }

    [RelayCommand]
    private void SelectAllTm()
    {
        foreach (var mount in TmMounts)
        {
            mount.IsMounted = true;
        }
    }

    [RelayCommand]
    private void ClearAllTm()
    {
        foreach (var mount in TmMounts)
        {
            mount.IsMounted = false;
        }
    }

    [RelayCommand]
    private void SelectAllTb()
    {
        foreach (var mount in TbMounts)
        {
            mount.IsMounted = true;
        }
    }

    [RelayCommand]
    private void ClearAllTb()
    {
        foreach (var mount in TbMounts)
        {
            mount.IsMounted = false;
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsSaving || IsLoading)
        {
            return;
        }

        var name = ProjectName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ErrorMessage = Loc.T("Loc.Home.ErrorNameRequired");
            return;
        }

        IsSaving = true;
        ErrorMessage = null;

        try
        {
            var tmInputs = TmMounts
                .Where(m => m.IsMounted)
                .OrderBy(m => m.Priority)
                .Select(m => m.ToInput())
                .ToArray();

            var tbInputs = TbMounts
                .Where(m => m.IsMounted)
                .OrderBy(m => m.Priority)
                .Select(m => m.ToInput())
                .ToArray();

            var description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();

            var result = await _runtime.Commands.ExecuteAsync<UpdateProjectSettingsInput, ProjectSettingsDto>(
                ProjectCommandNames.UpdateSettings,
                new UpdateProjectSettingsInput(ProjectId, name, description, tmInputs, tbInputs));

            if (!result.Success || result.Data is null)
            {
                ErrorMessage = result.Error?.Message ?? Loc.T("Loc.ProjectSettings.SaveFailed");
                return;
            }

            IsOpen = false;
            _onSaved?.Invoke(result.Data);
        }
        finally
        {
            IsSaving = false;
        }
    }

    public void RefreshLocalization()
    {
        if (SourceLanguageOption is not null && TargetLanguageOption is not null)
        {
            LanguagePairText = LanguageCatalog.FormatPairText(SourceLanguageOption.Code, TargetLanguageOption.Code);
        }
        foreach (var mount in TmMounts)
            mount.RefreshLocalization();
        foreach (var mount in TbMounts)
            mount.RefreshLocalization();
    }
}
