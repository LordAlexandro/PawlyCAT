using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using PawlyCAT.Desktop.ViewModels;
using Semi.Avalonia;

namespace PawlyCAT.Desktop.Localization;

public static class Loc
{
    public static string CurrentLanguage => LocalizationService.Instance.CurrentLanguage;

    public static string T(string key) => LocalizationService.Instance.GetString(key);

    public static string F(string key, params object?[] args) => LocalizationService.Instance.Format(key, args);
}

public sealed class LocalizationService
{
    public const string ZhCn = "zh-CN";
    public const string EnUs = "en-US";
    public const string EsEs = "es-ES";

    private static readonly IReadOnlyDictionary<string, string> DockResourceKeyMap = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["DocumentTabStripItemFloatString"] = "Loc.Dock.FloatWindow",
        ["DocumentTabStripItemFloatAllString"] = "Loc.Dock.FloatAll",
        ["DocumentTabStripItemCloseString"] = "Loc.Dock.Close",
        ["DocumentTabStripItemCloseOtherTabsString"] = "Loc.Dock.CloseOtherTabs",
        ["DocumentTabStripItemCloseAllTabsString"] = "Loc.Dock.CloseAllTabs",
        ["DocumentTabStripItemCloseTabsLeftString"] = "Loc.Dock.CloseTabsLeft",
        ["DocumentTabStripItemCloseTabsRightString"] = "Loc.Dock.CloseTabsRight",
        ["DocumentTabStripItemCloseTabsAboveString"] = "Loc.Dock.CloseTabsAbove",
        ["DocumentTabStripItemCloseTabsBelowString"] = "Loc.Dock.CloseTabsBelow",
        ["DocumentTabStripItemNewHorizontalDockString"] = "Loc.Dock.NewHorizontalDock",
        ["DocumentTabStripItemNewVerticalDockString"] = "Loc.Dock.NewVerticalDock",
        ["DocumentTabStripItemTabLayoutString"] = "Loc.Dock.TabLayout",
        ["DocumentTabStripItemTabLayoutTopString"] = "Loc.Dock.TabLayoutTop",
        ["DocumentTabStripItemTabLayoutLeftString"] = "Loc.Dock.TabLayoutLeft",
        ["DocumentTabStripItemTabLayoutRightString"] = "Loc.Dock.TabLayoutRight",
        ["DocumentTabStripItemLayoutModeString"] = "Loc.Dock.LayoutMode",
        ["DocumentTabStripItemLayoutModeTabbedString"] = "Loc.Dock.LayoutModeTabbed",
        ["DocumentTabStripItemLayoutModeMdiString"] = "Loc.Dock.LayoutModeMdi",
        ["DragPreviewControlDockString"] = "Loc.Dock.DragDock",
        ["DragPreviewControlFloatString"] = "Loc.Dock.DragFloat",
        ["DragPreviewControlNoneString"] = "Loc.Dock.DragCancel",
        ["ToolChromeControlAutoHideString"] = "Loc.Dock.AutoHide",
        ["ToolChromeControlCloseString"] = "Loc.Dock.Close",
        ["ToolChromeControlDockAsDocumentString"] = "Loc.Dock.DockAsDocument",
        ["ToolChromeControlDockString"] = "Loc.Dock.Dock",
        ["ToolChromeControlFloatString"] = "Loc.Dock.Float",
        ["ToolPinItemControlCloseString"] = "Loc.Dock.Close",
        ["ToolPinItemControlDockAsDocumentString"] = "Loc.Dock.DockAsDocument",
        ["ToolPinItemControlFloatString"] = "Loc.Dock.Float",
        ["ToolPinItemControlShowString"] = "Loc.Dock.Show",
        ["ToolTabStripItemAutoHideString"] = "Loc.Dock.AutoHide",
        ["ToolTabStripItemCloseString"] = "Loc.Dock.Close",
        ["ToolTabStripItemDockAsDocumentString"] = "Loc.Dock.DockAsDocument",
        ["ToolTabStripItemDockString"] = "Loc.Dock.Dock",
        ["ToolTabStripItemFloatAllString"] = "Loc.Dock.FloatAll",
        ["ToolTabStripItemFloatString"] = "Loc.Dock.Float"
    };

    private readonly object _sync = new();
    private Dictionary<string, string> _activeEntries = new(StringComparer.Ordinal);
    private ResourceDictionary? _attachedDictionary;
    private string _externalLocalesDirectory = Path.Combine(AppContext.BaseDirectory, "locales");

    public static LocalizationService Instance { get; } = new();

    public static IReadOnlyList<string> SupportedLanguages { get; } = [ZhCn, EnUs, EsEs];

    public string CurrentLanguage { get; private set; } = ZhCn;

    public string ExternalLocalesDirectory => _externalLocalesDirectory;

    public event EventHandler<string>? LanguageChanged;

    private LocalizationService()
    {
        LoadEntriesLocked(ZhCn);
    }

    public static string NormalizeLanguageCode(string? rawCode)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
            return ZhCn;

        var trimmed = rawCode.Trim();
        if (trimmed.Equals(ZhCn, StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return ZhCn;

        if (trimmed.Equals(EnUs, StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            return EnUs;

        if (trimmed.Equals(EsEs, StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("es", StringComparison.OrdinalIgnoreCase))
            return EsEs;

        return ZhCn;
    }

    public void Initialize(string? databasePath, string? initialLanguage)
    {
        var baseDir = !string.IsNullOrWhiteSpace(databasePath)
            ? Path.GetDirectoryName(databasePath)
            : null;
        _externalLocalesDirectory = Path.Combine(
            string.IsNullOrWhiteSpace(baseDir) ? AppContext.BaseDirectory : baseDir,
            "locales");

        SetLanguage(initialLanguage ?? ZhCn, forceReload: true);
    }

    public void SetLanguage(string? languageCode, bool forceReload = false)
    {
        var normalized = NormalizeLanguageCode(languageCode);

        lock (_sync)
        {
            if (!forceReload
                && string.Equals(CurrentLanguage, normalized, StringComparison.Ordinal)
                && _attachedDictionary is not null)
            {
                return;
            }

            CurrentLanguage = normalized;
            LoadEntriesLocked(normalized);
            ApplyCultureAndThemeLocked(normalized);
            ApplyApplicationResourcesLocked();
        }

        LanguageCatalog.NotifyLanguageChanged();
        LanguageChanged?.Invoke(this, normalized);
    }

    public string GetString(string key)
    {
        if (string.IsNullOrEmpty(key))
            return string.Empty;

        lock (_sync)
        {
            return _activeEntries.TryGetValue(key, out var value) ? value : key;
        }
    }

    public string Format(string key, params object?[] args)
    {
        var template = GetString(key);
        if (args is null || args.Length == 0)
            return template;

        try
        {
            return string.Format(CultureInfo.CurrentUICulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    private void LoadEntriesLocked(string languageCode)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);

        // Always seed with zh-CN embedded fallback so partial external/locale packs never break.
        MergeEmbeddedLocale(merged, ZhCn);
        if (!string.Equals(languageCode, ZhCn, StringComparison.Ordinal))
            MergeEmbeddedLocale(merged, languageCode);

        MergeExternalLocale(merged, ZhCn);
        if (!string.Equals(languageCode, ZhCn, StringComparison.Ordinal))
            MergeExternalLocale(merged, languageCode);

        _activeEntries = merged;
    }

    private static void MergeEmbeddedLocale(Dictionary<string, string> target, string code)
    {
        try
        {
            var uri = new Uri($"avares://PawlyCAT.Desktop/Assets/Locales/{code}.json");
            if (!AssetLoader.Exists(uri))
                return;

            using var stream = AssetLoader.Open(uri);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            if (parsed is null)
                return;

            foreach (var kv in parsed)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
                    target[kv.Key] = kv.Value;
            }
        }
        catch
        {
            // Ignore malformed embedded asset in fallback path.
        }
    }

    private void MergeExternalLocale(Dictionary<string, string> target, string code)
    {
        try
        {
            var path = Path.Combine(_externalLocalesDirectory, $"{code}.json");
            if (!File.Exists(path))
                return;

            using var stream = File.OpenRead(path);
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            if (parsed is null)
                return;

            foreach (var kv in parsed)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
                    target[kv.Key] = kv.Value;
            }
        }
        catch
        {
            // Ignore malformed external override file to keep desktop startup resilient.
        }
    }

    private static void ApplyCultureAndThemeLocked(string languageCode)
    {
        try
        {
            var culture = new CultureInfo(languageCode);
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;

            if (Application.Current is { } app)
            {
                var semiTheme = app.Styles.OfType<SemiTheme>().FirstOrDefault();
                if (semiTheme is not null)
                    semiTheme.Locale = culture;
            }
        }
        catch
        {
            // Ignore culture errors on minimal environments.
        }
    }

    private void ApplyApplicationResourcesLocked()
    {
        var app = Application.Current;
        if (app is null)
            return;

        var nextDict = new ResourceDictionary();
        foreach (var kv in _activeEntries)
            nextDict[kv.Key] = kv.Value;

        foreach (var dockPair in DockResourceKeyMap)
        {
            if (_activeEntries.TryGetValue(dockPair.Value, out var dockText))
                nextDict[dockPair.Key] = dockText;
        }

        if (_attachedDictionary is not null)
            app.Resources.MergedDictionaries.Remove(_attachedDictionary);

        _attachedDictionary = nextDict;
        app.Resources.MergedDictionaries.Add(nextDict);
    }
}
