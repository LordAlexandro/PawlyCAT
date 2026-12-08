using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Xml;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;

namespace PawlyCAT.LibraryConverter.Desktop;

public sealed partial class ConverterWindow : Window
{
    private CancellationTokenSource? operation;
    private ConversionResult? preview;
    private string? previewPath;
    private FileStamp previewStamp;
    private IReadOnlyList<ConflictChoice> choices = [];
    private int unresolved;
    private int unresolvedAtPreview;
    private bool initialized;
    private bool updating;
    private bool stale;
    private bool mappingDirty;
    private bool needsRefresh;
    private bool pickerOpen;
    private bool reportDirty;

    public ConverterWindow()
    {
        InitializeComponent();
        DragDrop.AddDragOverHandler(this, DragOver);
        DragDrop.AddDragLeaveHandler(this, DragLeft);
        DragDrop.AddDropHandler(this, FileDropped);
        ActualThemeVariantChanged += (_, _) => UpdateThemeButton();
        initialized = true;
        UpdateThemeButton();
        UpdateControls();
    }

    private async void BrowseClicked(object? sender, RoutedEventArgs e)
    {
        await RunAsync(null, async token =>
        {
            using var folder = previewPath is { } current
                ? await StorageProvider.TryGetFolderFromPathAsync(Path.GetDirectoryName(current)!)
                : null;
            pickerOpen = true;
            UpdateControls();
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiText.Get("BrowseTitle"),
                AllowMultiple = false,
                SuggestedStartLocation = folder,
                FileTypeFilter =
                [
                    new(UiText.Get("ResourceFiles")) { Patterns = ["*.tmx", "*.xml", "*.mtf", "*.sdltm", "*.sdltb", "*.mtm", "*.mtb"] },
                    FilePickerFileTypes.All
                ]
            });
            if (files.Count == 0)
                return;
            using var file = files[0];
            if (file.TryGetLocalPath() is not { } path)
            {
                SetStatus("InputNotLocal");
                return;
            }
            pickerOpen = false;
            await LoadFileAsync(path, token);
        });
    }

    private async void InspectClicked(object? sender, RoutedEventArgs e) =>
        await RunAsync("Inspecting", token => InspectAsync(token, preserveChoices: mappingDirty));

    private async void RefreshClicked(object? sender, RoutedEventArgs e) =>
        await RunAsync("Inspecting", token => LoadFileAsync(InputPath.Text!, token));

    private async void InputPathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        await RunAsync("Inspecting", token => InspectAsync(token));
    }

    private void DragOver(object? sender, DragEventArgs e)
    {
        var hasFiles = e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = operation is null && hasFiles ? DragDropEffects.Copy : DragDropEffects.None;
        SetDragHighlight(e.DragEffects == DragDropEffects.Copy);
        e.Handled = true;
    }

    private void DragLeft(object? sender, DragEventArgs e) => SetDragHighlight(false);

    private async void FileDropped(object? sender, DragEventArgs e)
    {
        SetDragHighlight(false);
        e.Handled = true;
        if (operation is not null)
            return;
        if (e.DataTransfer.TryGetFiles() is not { Length: 1 } files || files[0] is not IStorageFile
            || files[0].TryGetLocalPath() is not { } path)
        {
            SetStatus("DragOneFile");
            return;
        }
        await RunAsync("Inspecting", token => LoadFileAsync(path, token));
    }

    private void SetDragHighlight(bool active)
    {
        StartDropTarget.Classes.Set("drag-over", active);
        FileBar.Classes.Set("drag-over", active);
    }

    private Task LoadFileAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ResetPreview();
        InputPath.Text = path;
        SetStatus("Inspecting");
        UpdateControls();
        return InspectAsync(token);
    }

    private async Task InspectAsync(CancellationToken token, bool preserveChoices = false)
    {
        if (!TryGetSettings(out var settings))
            return;

        if (preserveChoices && ChangedSincePreview(settings.Path))
            return;
        var accepted = preserveChoices ? SelectedTranslations() : new Dictionary<string, string>();
        var allowSkips = preserveChoices && AllowSkips.IsChecked == true;
        var (result, stamp) = await ReadAsync(settings, accepted, allowSkips, token);
        Render(result, settings.Path, stamp, preserveApproval: preserveChoices);
        UpdateReviewStatus();
    }

    private async void ExportClicked(object? sender, RoutedEventArgs e)
    {
        if (!CanExport() || !TryGetSettings(out var settings))
            return;
        var accepted = SelectedTranslations();
        var allowSkips = AllowSkips.IsChecked == true;
        await RunAsync("PreparingExport", async token =>
        {
            if (ChangedSincePreview(settings.Path))
                return;
            var (result, stamp) = await ReadAsync(settings, accepted, allowSkips, token);
            Render(result, settings.Path, stamp, preserveApproval: true);
            if (result.Report.Status != "ready")
            {
                UpdateReviewStatus();
                return;
            }

            var extension = FileConversion.OutputExtension(result.Format);
            var path = await PickOutputAsync(settings.Path, UiText.Get("SavePackageTitle"),
                Path.GetFileNameWithoutExtension(settings.Path) + extension, extension, UiText.Get("PackageFiles"));
            if (path is null)
                return;
            token.ThrowIfCancellationRequested();
            if (ChangedSincePreview(settings.Path))
                return;
            if (!path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("RequireOutputExtension", extension);
                return;
            }

            SetStatus("Saving");
            await Task.Run(() => FileConversion.WriteAsync(settings.Path, path, true, result, token), token);
            SetStatus("PackageSaved", Path.GetFileName(path));
            ToolTip.SetTip(StatusText, path);
        });
    }

    private async void SaveReportClicked(object? sender, RoutedEventArgs e)
    {
        if (preview is not { } result || previewPath is not { } sourcePath || stale)
            return;
        await RunAsync(null, async token =>
        {
            if (ChangedSincePreview(sourcePath))
                return;
            if (!TryGetSettings(out var settings))
                return;
            var report = result.Report;
            if (report.SourceLanguage is not null && (report.Status != "written" || reportDirty))
            {
                var (updated, stamp) = await ReadAsync(settings, SelectedTranslations(), AllowSkips.IsChecked == true, token);
                Render(updated, sourcePath, stamp, preserveApproval: true);
                report = updated.Report;
            }
            var path = await PickOutputAsync(sourcePath, UiText.Get("SaveReportTitle"),
                Path.GetFileNameWithoutExtension(sourcePath) + ".conversion.json", ".json", UiText.Get("JsonFiles"));
            if (path is null)
                return;
            if (FileConversion.SamePath(path, sourcePath))
            {
                SetStatus("ReportWouldReplaceInput");
                return;
            }
            var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".pawlycat-{Guid.NewGuid():N}.tmp");
            await Task.Run(async () =>
            {
                try
                {
                    await File.WriteAllTextAsync(temporary, FileConversion.ReportJson(report), token);
                    token.ThrowIfCancellationRequested();
                    File.Move(temporary, path, overwrite: true);
                }
                finally { File.Delete(temporary); }
            }, token);
            SetStatus("ReportSaved", path);
        });
    }

    private Dictionary<string, string> SelectedTranslations() => choices.Where(choice => choice.Selected is not null)
        .ToDictionary(choice => choice.Id, choice => choice.Selected!.Target, StringComparer.Ordinal);

    private async Task<string?> PickOutputAsync(string input, string title, string name, string extension, string label)
    {
        using var folder = await StorageProvider.TryGetFolderFromPathAsync(Path.GetDirectoryName(Path.GetFullPath(input))!);
        pickerOpen = true;
        UpdateControls();
        using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = name,
            SuggestedStartLocation = folder,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [new(label) { Patterns = [$"*{extension}"] }]
        });
        pickerOpen = false;
        UpdateControls();
        if (file is null)
        {
            UpdateReviewStatus();
            return null;
        }
        var path = file.TryGetLocalPath();
        if (path is null)
            SetStatus("OutputNotLocal");
        return path;
    }

    private bool TryGetSettings(out Settings settings)
    {
        settings = default!;
        if (string.IsNullOrWhiteSpace(InputPath.Text))
        {
            SetStatus("NeedInput");
            return false;
        }
        var source = (SourceLanguage.SelectedItem as LanguageOption)?.Code;
        var target = (TargetLanguage.SelectedItem as LanguageOption)?.Code;
        if ((source is null) != (target is null) || (source is not null && source == target))
        {
            SetStatus("NeedPair");
            return false;
        }
        var outputSource = LanguageCode.Normalize(OutputSource.Text);
        var outputTarget = LanguageCode.Normalize(OutputTarget.Text);
        if ((outputSource is null && !string.IsNullOrWhiteSpace(OutputSource.Text))
            || (outputTarget is null && !string.IsNullOrWhiteSpace(OutputTarget.Text)))
        {
            SetStatus("InvalidOutputLanguage");
            return false;
        }
        settings = new(InputPath.Text.Trim().Trim('"'), source is null ? null : new(source, target!), outputSource, outputTarget);
        return true;
    }

    private static Task<(ConversionResult Result, FileStamp Stamp)> ReadAsync(
        Settings settings, IReadOnlyDictionary<string, string> accepted, bool allowSkips, CancellationToken token) => Task.Run(() =>
    {
        var before = FileStamp.Read(settings.Path);
        var result = FileConversion.Prepare(settings.Path, settings.Pair, settings.OutputSource,
            settings.OutputTarget, accepted, allowSkips, token);
        var after = FileStamp.Read(settings.Path);
        if (before != after)
            throw new InputChangedException();
        return (result, after);
    }, token);

    private bool ChangedSincePreview(string path)
    {
        if (FileStamp.Read(path) == previewStamp)
            return false;
        stale = true;
        needsRefresh = true;
        UpdateReview();
        SetStatus("InputChanged");
        return true;
    }

    private void Render(ConversionResult result, string path, FileStamp stamp, bool preserveApproval)
    {
        updating = true;
        try
        {
            preview = result;
            previewPath = Path.GetFullPath(path);
            previewStamp = stamp;
            stale = false;
            mappingDirty = false;
            needsRefresh = false;
            reportDirty = false;
            PathExpander.IsExpanded = false;
            var report = result.Report;
            var languages = report.Languages.Select(LanguageOption.Create).ToArray();
            SourceLanguage.ItemsSource = languages;
            TargetLanguage.ItemsSource = languages;
            SourceLanguage.SelectedItem = languages.FirstOrDefault(language => language.Code == report.SourceLanguage);
            TargetLanguage.SelectedItem = languages.FirstOrDefault(language => language.Code == report.TargetLanguage);

            var isMemory = result.Format == ResourceFormat.Tmx;
            FileName.Text = Path.GetFileName(path);
            ToolTip.SetTip(FileName, previewPath);
            DetectedFormat.Text = isMemory ? "TMX → .pawlytm.json" : "MultiTerm XML → .pawlytb.json";
            DestinationText.Text = UiText.Get(isMemory ? "OutputToTm" : "OutputToTb");
            ExportButton.Content = UiText.Get(isMemory ? "ExportTm" : "ExportTb");
            choices = report.Conflicts.Select(conflict => new ConflictChoice(conflict, ChoiceChanged)).ToArray();
            unresolvedAtPreview = unresolved = choices.Count(choice => choice.Selected is null);
            ConflictList.ItemsSource = choices;
            ConflictList.IsVisible = choices.Count != 0;
            ConflictHeader.IsVisible = ConflictList.IsVisible;
            NoConflicts.IsVisible = !ConflictList.IsVisible;

            IssueList.ItemsSource = report.Issues.Select(issue => new IssueRow(
                UiText.Format("IssueSummary", IssueLabel(issue.Code), Count(issue.Count)),
                string.Join(" · ", issue.Records))).ToArray();
            IssueList.IsVisible = report.Issues.Count != 0;
            NoIssues.IsVisible = !IssueList.IsVisible;
            if (!preserveApproval || report.SkippedCount == 0)
                AllowSkips.IsChecked = false;
            if (!preserveApproval)
                ReviewTabs.SelectedItem = unresolved != 0 ? ConflictTab : IssueTab;
            UpdateReview();
        }
        finally { updating = false; }
    }

    private static string IssueLabel(string code) =>
        UiText.Strings.TryGetValue("Issue." + code, out var label) ? label : code;

    private void ChoiceChanged(int difference)
    {
        if (updating || preview is null)
            return;
        unresolved += difference;
        reportDirty = true;
        if (unresolved == 0 && preview.Report.SkippedCount > 0 && AllowSkips.IsChecked != true)
            ReviewTabs.SelectedItem = IssueTab;
        UpdateReview();
        UpdateControls();
        UpdateReviewStatus();
    }

    private void InputPathChanged(object? sender, TextChangedEventArgs e)
    {
        if (!initialized || updating)
            return;
        ResetPreview();
        SetStatus(string.IsNullOrWhiteSpace(InputPath.Text) ? "InitialOutput" : "RefreshReview");
        UpdateControls();
    }

    private async void LanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!initialized || updating || preview is null)
            return;
        stale = true;
        needsRefresh = false;
        UpdateReview();
        SetStatus("NeedPair");
        UpdateControls();
        if (SourceLanguage.SelectedItem is not LanguageOption source || TargetLanguage.SelectedItem is not LanguageOption target
            || source.Code == target.Code)
            return;
        await RunAsync("InspectingPair", token => InspectAsync(token));
    }

    private void MappingChanged(object? sender, TextChangedEventArgs e)
    {
        if (!initialized || updating || preview is null)
            return;
        mappingDirty = true;
        stale = true;
        UpdateReview();
        SetStatus("MappingChanged");
        UpdateControls();
    }

    private void SkipApprovalChanged(object? sender, RoutedEventArgs e)
    {
        if (!initialized || updating)
            return;
        reportDirty = true;
        UpdateReview();
        UpdateControls();
        UpdateReviewStatus();
    }

    private void ResetPreview()
    {
        updating = true;
        try
        {
            preview = null;
            previewPath = null;
            stale = false;
            mappingDirty = false;
            needsRefresh = false;
            choices = [];
            unresolvedAtPreview = unresolved = 0;
            reportDirty = false;
            SourceLanguage.ItemsSource = null;
            TargetLanguage.ItemsSource = null;
            OutputSource.Text = "";
            OutputTarget.Text = "";
            ConflictList.ItemsSource = null;
            ConflictList.IsVisible = false;
            NoConflicts.IsVisible = true;
            IssueList.ItemsSource = null;
            IssueList.IsVisible = false;
            NoIssues.IsVisible = true;
            AllowSkips.IsChecked = false;
            MappingExpander.IsExpanded = false;
        }
        finally { updating = false; }
    }

    private void UpdateReviewStatus()
    {
        if (stale || preview is not { } result)
            return;
        var report = result.Report;
        var status = report.SourceLanguage is null ? "NeedPair"
            : unresolved != 0 ? "ResolveConflicts"
            : report.SkippedCount != 0 && AllowSkips.IsChecked != true ? "SkipReviewRequired"
            : report.EntryCount == 0 && choices.Count == 0 ? "EmptyEntries" : "Ready";
        SetStatus(status);
    }

    private void UpdateReview()
    {
        if (preview is not { } result)
            return;
        var report = result.Report;
        var hasPair = !stale && report.SourceLanguage is not null;
        var displayedCount = report.EntryCount + unresolvedAtPreview - unresolved;
        var needsSkipApproval = report.SkippedCount > 0 && AllowSkips.IsChecked != true;
        var requiresAttention = unresolved > 0 || needsSkipApproval;
        ReviewHeading.Text = UiText.Get(!hasPair || displayedCount == 0 && !requiresAttention ? "ReviewTitle"
            : requiresAttention ? "ReviewNeedsAttention" : "ReviewReadyTitle");
        ReviewPrompt.Text = UiText.Get(!hasPair ? "ReviewWaiting" : displayedCount == 0 && !requiresAttention ? "EmptyEntries"
            : needsSkipApproval ? "SkipReviewRequired" : "ReviewReadyDescription");
        if (hasPair && unresolved > 0)
            ReviewPrompt.Text = UiText.Format("UnresolvedConflicts", Count(unresolved));
        ReviewSummary.IsVisible = hasPair;
        ReviewSummary.Text = report.SkippedCount == 0
            ? UiText.Format("ReadySummary", Count(report.ReadCount), Count(displayedCount))
            : UiText.Format("ReviewSummary", Count(report.ReadCount), Count(displayedCount), Count(report.SkippedCount));
        ReviewTabs.IsVisible = hasPair && (choices.Count > 0 || report.Issues.Count > 0);
        SkipSection.IsVisible = hasPair && report.SkippedCount > 0;
    }

    private bool CanExport() => operation is null && !stale && preview is { } result && result.Report.SourceLanguage is not null
        && unresolved == 0 && (result.Report.EntryCount > 0 || choices.Count > 0)
        && (result.Report.SkippedCount == 0 || AllowSkips.IsChecked == true);

    private void UpdateControls()
    {
        var idle = operation is null;
        StartView.IsVisible = preview is null;
        WorkView.IsVisible = preview is not null;
        ModuleDivider.IsVisible = WorkView.IsVisible;
        ModuleTitle.IsVisible = WorkView.IsVisible;
        BrowseButton.IsEnabled = idle;
        ChangeButton.IsEnabled = idle;
        RefreshButton.IsVisible = needsRefresh;
        RefreshButton.IsEnabled = idle;
        InputPath.IsEnabled = idle;
        Inputs.IsEnabled = idle;
        InspectButton.IsEnabled = idle && !string.IsNullOrWhiteSpace(InputPath.Text);
        ApplyMappingButton.IsEnabled = idle && mappingDirty;
        MappingExpander.IsVisible = preview?.Report.SourceLanguage is not null;
        ConflictList.IsEnabled = idle && !stale;
        AllowSkips.IsEnabled = idle && !stale;
        BusyProgress.IsVisible = !idle && !pickerOpen;
        CancelButton.IsVisible = !idle && !pickerOpen;
        ReportButton.IsVisible = preview is not null;
        ReportButton.IsEnabled = idle && !stale && preview is not null;
        ExportButton.IsVisible = preview is not null;
        ExportButton.IsEnabled = CanExport();
        DestinationText.IsVisible = preview is not null;
    }

    private async Task RunAsync(string? busyStatus, Func<CancellationToken, Task> action)
    {
        if (operation is not null)
            return;
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        UpdateControls();
        if (busyStatus is not null)
            SetStatus(busyStatus);
        try
        {
            await action(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            SetStatus("Canceled");
        }
        catch (InputChangedException)
        {
            stale = true;
            needsRefresh = true;
            UpdateReview();
            SetStatus("InputChanged");
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException
            or XmlException or JsonException or InvalidDataException or NotSupportedException)
        {
            if (exception is InvalidDataException && preview is null && NativeGuidance() is { } guidance)
                SetStatus(guidance);
            else if (preview is null && exception is InvalidDataException)
                SetStatus("UnsupportedInputTip");
            else
            {
                needsRefresh = preview is not null && stale && !mappingDirty;
                SetStatus("Error", exception.Message);
            }
        }
        finally
        {
            operation = null;
            pickerOpen = false;
            UpdateControls();
        }
    }

    private string? NativeGuidance() => Path.GetExtension(InputPath.Text)?.ToLowerInvariant() switch
    {
        ".sdltm" => "ExportTradosTm",
        ".sdltb" => "ExportTradosTb",
        ".mtm" => "ExportMemoqTm",
        ".mtb" => "ExportMemoqTb",
        ".xdt" => "ExportTradosTb",
        _ => null
    };

    private void SetStatus(string key, params object[] values)
    {
        StatusText.Text = values.Length == 0 ? UiText.Get(key) : UiText.Format(key, values);
        StatusText.IsVisible = key != "Ready";
        ToolTip.SetTip(StatusText, StatusText.Text);
    }

    private void ThemeClicked(object? sender, RoutedEventArgs e)
    {
        RequestedThemeVariant = RequestedThemeVariant == ThemeVariant.Light ? ThemeVariant.Dark
            : RequestedThemeVariant == ThemeVariant.Dark ? ThemeVariant.Default : ThemeVariant.Light;
        UpdateThemeButton();
    }

    private void UpdateThemeButton()
    {
        var theme = RequestedThemeVariant == ThemeVariant.Light ? "ThemeLight"
            : RequestedThemeVariant == ThemeVariant.Dark ? "ThemeDark" : "ThemeSystem";
        ThemeName.Text = UiText.Get(theme);
        var description = UiText.Format("ThemeButton", ThemeName.Text);
        ToolTip.SetTip(ThemeButton, description);
        AutomationProperties.SetName(ThemeButton, description);
        if (this.TryFindResource(ActualThemeVariant == ThemeVariant.Dark ? "PawlyIconTheme" : "PawlyIconSun", out var icon))
            ThemeIcon.Data = (Geometry?)icon;
    }

    private void CancelClicked(object? sender, RoutedEventArgs e) => operation?.Cancel();

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        operation?.Cancel();
        base.OnClosing(e);
    }

    private static string Count(int value) => value.ToString("N0", CultureInfo.CurrentCulture);

    private sealed record Settings(string Path, LanguagePair? Pair, string? OutputSource, string? OutputTarget);
    private sealed record LanguageOption(string Code, string Label)
    {
        internal static LanguageOption Create(string code)
        {
            try
            {
                var name = CultureInfo.GetCultureInfo(code).DisplayName;
                if (!string.Equals(code, name, StringComparison.OrdinalIgnoreCase))
                    return new(code, $"{name} ({code})");
            }
            catch (CultureNotFoundException) { }
            return new(code, code);
        }

        public override string ToString() => Label;
    }

    private sealed record IssueRow(string Summary, string Records)
    {
        public override string ToString() => Summary;
    }
    private sealed class InputChangedException : Exception;

    private readonly record struct FileStamp(long Length, DateTime LastWrite)
    {
        internal static FileStamp Read(string path)
        {
            var file = new FileInfo(path);
            return file.Exists ? new(file.Length, file.LastWriteTimeUtc) : new(-1, default);
        }
    }

    private sealed class ConflictChoice(EntryConflict conflict, Action<int> changed) : INotifyPropertyChanged
    {
        private CandidateOption? selected = conflict.SelectedTarget is { } target
            ? new(conflict.Candidates.Single(candidate => candidate.Target == target)) : null;

        public string Id => conflict.Id;
        public string Source => conflict.Source;
        public IReadOnlyList<CandidateOption> Candidates { get; } = conflict.Candidates.Select(candidate => new CandidateOption(candidate)).ToArray();
        public CandidateOption? Selected
        {
            get => selected;
            set
            {
                if (value == selected)
                    return;
                var difference = value is null ? 1 : selected is null ? -1 : 0;
                selected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Selected)));
                changed(difference);
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public override string ToString() => Source;
    }

    private sealed record CandidateOption(ConflictCandidate Candidate)
    {
        public string Target => Candidate.Target;
        public string RecordLabels => string.Join(" · ", Candidate.Records);

        public override string ToString() => Target;
    }
}
