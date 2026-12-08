using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Controls;

public sealed class LanguagePickerItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private int _usageCount;

    public LanguageOption Option { get; }

    public int UsageCount
    {
        get => _usageCount;
        set
        {
            if (_usageCount == value) return;
            _usageCount = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UsageCount)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountLabel)));
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public string CountLabel => _usageCount > 0 ? Loc.F("Loc.Language.UsageCountFormat", _usageCount) : string.Empty;

    public void NotifyLocalizationChanged()
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountLabel)));

    public event PropertyChangedEventHandler? PropertyChanged;

    public LanguagePickerItem(LanguageOption option, int usageCount = 0, bool isSelected = false)
    {
        Option = option;
        _usageCount = usageCount;
        _isSelected = isSelected;
    }
}

public partial class LanguagePicker : UserControl
{
    public static readonly StyledProperty<LanguageOption?> SelectedLanguageProperty =
        AvaloniaProperty.Register<LanguagePicker, LanguageOption?>(
            nameof(SelectedLanguage),
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<bool> IncludeUnspecifiedProperty =
        AvaloniaProperty.Register<LanguagePicker, bool>(nameof(IncludeUnspecified));

    public static readonly StyledProperty<LanguageUsageScope> UsageScopeProperty =
        AvaloniaProperty.Register<LanguagePicker, LanguageUsageScope>(nameof(UsageScope));

    public static readonly DirectProperty<LanguagePicker, bool> IsDropdownOpenProperty =
        AvaloniaProperty.RegisterDirect<LanguagePicker, bool>(
            nameof(IsDropdownOpen),
            o => o.IsDropdownOpen,
            (o, v) => o.IsDropdownOpen = v);

    public static readonly DirectProperty<LanguagePicker, string> SearchQueryProperty =
        AvaloniaProperty.RegisterDirect<LanguagePicker, string>(
            nameof(SearchQuery),
            o => o.SearchQuery,
            (o, v) => o.SearchQuery = v);

    public static readonly DirectProperty<LanguagePicker, bool> HasSearchQueryProperty =
        AvaloniaProperty.RegisterDirect<LanguagePicker, bool>(nameof(HasSearchQuery), o => o.HasSearchQuery);

    public static readonly DirectProperty<LanguagePicker, bool> ShowUnspecifiedRowProperty =
        AvaloniaProperty.RegisterDirect<LanguagePicker, bool>(nameof(ShowUnspecifiedRow), o => o.ShowUnspecifiedRow);

    public static readonly DirectProperty<LanguagePicker, bool> IsUnspecifiedSelectedProperty =
        AvaloniaProperty.RegisterDirect<LanguagePicker, bool>(nameof(IsUnspecifiedSelected), o => o.IsUnspecifiedSelected);

    public static readonly DirectProperty<LanguagePicker, bool> HasFrequentItemsProperty =
        AvaloniaProperty.RegisterDirect<LanguagePicker, bool>(nameof(HasFrequentItems), o => o.HasFrequentItems);

    public static readonly DirectProperty<LanguagePicker, bool> HasAllItemsProperty =
        AvaloniaProperty.RegisterDirect<LanguagePicker, bool>(nameof(HasAllItems), o => o.HasAllItems);

    public static readonly DirectProperty<LanguagePicker, bool> HasNoResultsProperty =
        AvaloniaProperty.RegisterDirect<LanguagePicker, bool>(nameof(HasNoResults), o => o.HasNoResults);

    public static readonly DirectProperty<LanguagePicker, IReadOnlyList<LanguagePickerItem>> FrequentItemsProperty =
        AvaloniaProperty.RegisterDirect<LanguagePicker, IReadOnlyList<LanguagePickerItem>>(
            nameof(FrequentItems),
            o => o.FrequentItems);

    public static readonly DirectProperty<LanguagePicker, IReadOnlyList<LanguagePickerItem>> FilteredAllItemsProperty =
        AvaloniaProperty.RegisterDirect<LanguagePicker, IReadOnlyList<LanguagePickerItem>>(
            nameof(FilteredAllItems),
            o => o.FilteredAllItems);

    // 静态共享快照基础数据（仅生成一次，零重复分配）
    private readonly List<LanguagePickerItem> _allSnapshot;
    private readonly Dictionary<string, LanguagePickerItem> _byCode;
    private LanguagePickerItem? _currentSelectedEntry;
    private int _syncedUsageVersion = -1;
    private IReadOnlyList<LanguagePickerItem> _frequentSnapshot = [];
    private IReadOnlyList<LanguagePickerItem> _frequentItems = [];
    private IReadOnlyList<LanguagePickerItem> _filteredAllItems = [];

    private bool _isDropdownOpen;
    private string _searchQuery = string.Empty;
    private bool _hasSearchQuery;
    private bool _showUnspecifiedRow;
    private bool _isUnspecifiedSelected;
    private bool _hasFrequentItems;
    private bool _hasAllItems;
    private bool _hasNoResults;

    public LanguageOption? SelectedLanguage
    {
        get => GetValue(SelectedLanguageProperty);
        set => SetValue(SelectedLanguageProperty, value);
    }

    public bool IncludeUnspecified
    {
        get => GetValue(IncludeUnspecifiedProperty);
        set => SetValue(IncludeUnspecifiedProperty, value);
    }

    public LanguageUsageScope UsageScope
    {
        get => GetValue(UsageScopeProperty);
        set => SetValue(UsageScopeProperty, value);
    }

    public bool IsDropdownOpen
    {
        get => _isDropdownOpen;
        set => SetAndRaise(IsDropdownOpenProperty, ref _isDropdownOpen, value);
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetAndRaise(SearchQueryProperty, ref _searchQuery, value))
            {
                SetAndRaise(HasSearchQueryProperty, ref _hasSearchQuery, !string.IsNullOrWhiteSpace(value));
                ApplyFilter(value);
            }
        }
    }

    public bool HasSearchQuery => _hasSearchQuery;
    public bool ShowUnspecifiedRow => _showUnspecifiedRow;
    public bool IsUnspecifiedSelected => _isUnspecifiedSelected;
    public bool HasFrequentItems => _hasFrequentItems;
    public bool HasAllItems => _hasAllItems;
    public bool HasNoResults => _hasNoResults;
    public IReadOnlyList<LanguagePickerItem> FrequentItems => _frequentItems;
    public IReadOnlyList<LanguagePickerItem> FilteredAllItems => _filteredAllItems;

    static LanguagePicker()
    {
        SelectedLanguageProperty.Changed.AddClassHandler<LanguagePicker>((picker, e) =>
            picker.SyncSelectedMarker(e.NewValue as LanguageOption));
        IncludeUnspecifiedProperty.Changed.AddClassHandler<LanguagePicker>((picker, _) =>
            picker.UpdateUnspecifiedState(picker._searchQuery.Trim()));
        UsageScopeProperty.Changed.AddClassHandler<LanguagePicker>((picker, _) =>
            picker._syncedUsageVersion = -1);
    }

    public LanguagePicker()
    {
        _allSnapshot = new List<LanguagePickerItem>(LanguageCatalog.AllLanguages.Count);
        _byCode = new Dictionary<string, LanguagePickerItem>(LanguageCatalog.AllLanguages.Count, StringComparer.OrdinalIgnoreCase);

        foreach (var lang in LanguageCatalog.AllLanguages)
        {
            var entry = new LanguagePickerItem(lang);
            _allSnapshot.Add(entry);
            if (!string.IsNullOrEmpty(lang.Code))
                _byCode[lang.Code] = entry;
        }

        _filteredAllItems = _allSnapshot;
        _hasAllItems = _allSnapshot.Count > 0;
        InitializeComponent();
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        RefreshLocalizedLabels();
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, string e) => RefreshLocalizedLabels();

    private void RefreshLocalizedLabels()
    {
        foreach (var item in _frequentSnapshot)
            item.NotifyLocalizationChanged();
        UpdateUnspecifiedState(_searchQuery.Trim());
    }

    private void OnTriggerClicked(object? sender, RoutedEventArgs e)
    {
        IsDropdownOpen = !IsDropdownOpen;
    }

    private void OnPopupOpened(object? sender, EventArgs e)
    {
        SyncFrequentSnapshotIfNeeded();
        if (!ReferenceEquals(_filteredAllItems, _allSnapshot) || !ReferenceEquals(_frequentItems, _frequentSnapshot))
            ApplyFilter(_searchQuery);
        else
            UpdateUnspecifiedState(_searchQuery.Trim());

        Dispatcher.UIThread.Post(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void OnPopupClosed(object? sender, EventArgs e)
    {
        if (!string.IsNullOrEmpty(_searchQuery))
        {
            _searchQuery = string.Empty;
            RaisePropertyChanged(SearchQueryProperty, _searchQuery, string.Empty);
            SetAndRaise(HasSearchQueryProperty, ref _hasSearchQuery, false);
            ApplyFilter(string.Empty);
        }
    }

    private void OnClearSearchClicked(object? sender, RoutedEventArgs e)
    {
        SearchQuery = string.Empty;
        SearchBox.Focus();
    }

    private void OnSearchBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            IsDropdownOpen = false;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            var first = _frequentItems.FirstOrDefault() ?? _filteredAllItems.FirstOrDefault();
            if (first is not null)
            {
                CommitSelection(first.Option);
                e.Handled = true;
            }
        }
    }

    private void OnUnspecifiedClicked(object? sender, RoutedEventArgs e)
    {
        SelectedLanguage = LanguageCatalog.UnspecifiedOption;
        IsDropdownOpen = false;
    }

    private void OnLanguageItemClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: LanguageOption option })
            CommitSelection(option);
    }

    private void CommitSelection(LanguageOption option)
    {
        SelectedLanguage = option;
        IsDropdownOpen = false;
    }

    private void SyncSelectedMarker(LanguageOption? selected)
    {
        if (_currentSelectedEntry is not null)
        {
            _currentSelectedEntry.IsSelected = false;
            _currentSelectedEntry = null;
        }

        var code = selected?.Code;
        if (!string.IsNullOrEmpty(code) && _byCode.TryGetValue(code, out var match))
        {
            match.IsSelected = true;
            _currentSelectedEntry = match;
        }

        foreach (var item in _frequentSnapshot)
            item.IsSelected = !string.IsNullOrEmpty(code)
                && string.Equals(item.Option.Code, code, StringComparison.OrdinalIgnoreCase);

        UpdateUnspecifiedState(_searchQuery.Trim());
    }

    private void SyncFrequentSnapshotIfNeeded()
    {
        var scope = UsageScope;
        if (scope == LanguageUsageScope.None)
        {
            if (_frequentSnapshot.Count > 0)
            {
                _frequentSnapshot = [];
                SetAndRaise(FrequentItemsProperty, ref _frequentItems, _frequentSnapshot);
                SetAndRaise(HasFrequentItemsProperty, ref _hasFrequentItems, false);
            }
            return;
        }

        var settings = DesktopSettingsService.Shared;
        var currentVersion = settings?.GetUsageVersion(scope) ?? 0;
        if (_syncedUsageVersion == currentVersion)
            return;

        _syncedUsageVersion = currentVersion;
        var frequent = settings?.GetFrequentLanguages(scope, 5) ?? [];
        var selectedCode = SelectedLanguage?.Code;
        var next = new List<LanguagePickerItem>(frequent.Count);
        foreach (var (lang, count) in frequent)
        {
            var isSel = !string.IsNullOrEmpty(selectedCode)
                && string.Equals(lang.Code, selectedCode, StringComparison.OrdinalIgnoreCase);
            next.Add(new LanguagePickerItem(lang, count, isSel));
        }

        _frequentSnapshot = next;
        if (string.IsNullOrWhiteSpace(_searchQuery))
        {
            SetAndRaise(FrequentItemsProperty, ref _frequentItems, _frequentSnapshot);
            SetAndRaise(HasFrequentItemsProperty, ref _hasFrequentItems, _frequentItems.Count > 0);
        }
    }

    private void ApplyFilter(string rawQuery)
    {
        var query = rawQuery.Trim();
        UpdateUnspecifiedState(query);

        if (string.IsNullOrEmpty(query))
        {
            if (!ReferenceEquals(_frequentItems, _frequentSnapshot))
                SetAndRaise(FrequentItemsProperty, ref _frequentItems, _frequentSnapshot);
            if (!ReferenceEquals(_filteredAllItems, _allSnapshot))
                SetAndRaise(FilteredAllItemsProperty, ref _filteredAllItems, _allSnapshot);
        }
        else
        {
            var freqFiltered = _frequentSnapshot.Where(x => MatchesQuery(x.Option, query)).ToList();
            var allFiltered = _allSnapshot.Where(x => MatchesQuery(x.Option, query)).ToList();
            SetAndRaise(FrequentItemsProperty, ref _frequentItems, freqFiltered);
            SetAndRaise(FilteredAllItemsProperty, ref _filteredAllItems, allFiltered);
        }

        SetAndRaise(HasFrequentItemsProperty, ref _hasFrequentItems, _frequentItems.Count > 0);
        SetAndRaise(HasAllItemsProperty, ref _hasAllItems, _filteredAllItems.Count > 0);
        SetAndRaise(HasNoResultsProperty, ref _hasNoResults, !_showUnspecifiedRow && _frequentItems.Count == 0 && _filteredAllItems.Count == 0);
    }

    private void UpdateUnspecifiedState(string query)
    {
        var currentUnspecified = Loc.T("Loc.Language.Unspecified");
        var show = IncludeUnspecified
            && (string.IsNullOrEmpty(query)
                || currentUnspecified.Contains(query, StringComparison.OrdinalIgnoreCase)
                || LanguageCatalog.UnspecifiedOption.ZhName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || LanguageCatalog.UnspecifiedOption.EnName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || LanguageCatalog.UnspecifiedOption.EsName.Contains(query, StringComparison.OrdinalIgnoreCase));
        SetAndRaise(ShowUnspecifiedRowProperty, ref _showUnspecifiedRow, show);
        SetAndRaise(IsUnspecifiedSelectedProperty, ref _isUnspecifiedSelected, IncludeUnspecified && string.IsNullOrEmpty(SelectedLanguage?.Code));
    }

    private static bool MatchesQuery(LanguageOption option, string query)
    {
        return option.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || option.ZhName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || option.EnName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || option.EsName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(option.Code) && option.Code.Contains(query, StringComparison.OrdinalIgnoreCase))
            || option.DisplayText.Contains(query, StringComparison.OrdinalIgnoreCase);
    }
}
