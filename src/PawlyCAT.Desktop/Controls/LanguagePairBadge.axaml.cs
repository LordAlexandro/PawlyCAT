using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Controls;

public partial class LanguagePairBadge : UserControl
{
    public static readonly StyledProperty<LanguageOption?> SourceLanguageProperty =
        AvaloniaProperty.Register<LanguagePairBadge, LanguageOption?>(nameof(SourceLanguage));

    public static readonly StyledProperty<LanguageOption?> TargetLanguageProperty =
        AvaloniaProperty.Register<LanguagePairBadge, LanguageOption?>(nameof(TargetLanguage));

    public static readonly StyledProperty<bool> CompactProperty =
        AvaloniaProperty.Register<LanguagePairBadge, bool>(nameof(Compact));

    public static readonly StyledProperty<bool> ShowTextProperty =
        AvaloniaProperty.Register<LanguagePairBadge, bool>(nameof(ShowText), true);

    public static readonly StyledProperty<double> LabelFontSizeProperty =
        AvaloniaProperty.Register<LanguagePairBadge, double>(nameof(LabelFontSize), 11.5);

    public static readonly StyledProperty<IBrush?> LabelForegroundProperty =
        AvaloniaProperty.Register<LanguagePairBadge, IBrush?>(nameof(LabelForeground));

    public static readonly StyledProperty<IBrush?> ArrowForegroundProperty =
        AvaloniaProperty.Register<LanguagePairBadge, IBrush?>(nameof(ArrowForeground));

    public static readonly StyledProperty<string> FallbackTextProperty =
        AvaloniaProperty.Register<LanguagePairBadge, string>(nameof(FallbackText), string.Empty);

    public static readonly DirectProperty<LanguagePairBadge, string> EffectiveFallbackTextProperty =
        AvaloniaProperty.RegisterDirect<LanguagePairBadge, string>(nameof(EffectiveFallbackText), o => o.EffectiveFallbackText);

    public static readonly DirectProperty<LanguagePairBadge, bool> IsBothUnspecifiedProperty =
        AvaloniaProperty.RegisterDirect<LanguagePairBadge, bool>(nameof(IsBothUnspecified), o => o.IsBothUnspecified);

    private bool _isBothUnspecified;
    private string _effectiveFallbackText = string.Empty;

    public LanguageOption? SourceLanguage
    {
        get => GetValue(SourceLanguageProperty);
        set => SetValue(SourceLanguageProperty, value);
    }

    public LanguageOption? TargetLanguage
    {
        get => GetValue(TargetLanguageProperty);
        set => SetValue(TargetLanguageProperty, value);
    }

    public bool Compact
    {
        get => GetValue(CompactProperty);
        set => SetValue(CompactProperty, value);
    }

    public bool ShowText
    {
        get => GetValue(ShowTextProperty);
        set => SetValue(ShowTextProperty, value);
    }

    public double LabelFontSize
    {
        get => GetValue(LabelFontSizeProperty);
        set => SetValue(LabelFontSizeProperty, value);
    }

    public IBrush? LabelForeground
    {
        get => GetValue(LabelForegroundProperty);
        set => SetValue(LabelForegroundProperty, value);
    }

    public IBrush? ArrowForeground
    {
        get => GetValue(ArrowForegroundProperty);
        set => SetValue(ArrowForegroundProperty, value);
    }

    public string FallbackText
    {
        get => GetValue(FallbackTextProperty);
        set => SetValue(FallbackTextProperty, value);
    }

    public string EffectiveFallbackText
    {
        get => _effectiveFallbackText;
        private set => SetAndRaise(EffectiveFallbackTextProperty, ref _effectiveFallbackText, value);
    }

    public bool IsBothUnspecified
    {
        get => _isBothUnspecified;
        private set => SetAndRaise(IsBothUnspecifiedProperty, ref _isBothUnspecified, value);
    }

    static LanguagePairBadge()
    {
        SourceLanguageProperty.Changed.AddClassHandler<LanguagePairBadge>((c, _) => c.SyncState());
        TargetLanguageProperty.Changed.AddClassHandler<LanguagePairBadge>((c, _) => c.SyncState());
        FallbackTextProperty.Changed.AddClassHandler<LanguagePairBadge>((c, _) => c.SyncState());
    }

    public LanguagePairBadge()
    {
        InitializeComponent();
        SyncState();
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        SyncState();
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, string e) => SyncState();

    private void SyncState()
    {
        var srcEmpty = SourceLanguage is null || SourceLanguage.IsUnspecified;
        var tgtEmpty = TargetLanguage is null || TargetLanguage.IsUnspecified;
        IsBothUnspecified = srcEmpty && tgtEmpty;
        EffectiveFallbackText = string.IsNullOrWhiteSpace(FallbackText)
            ? Loc.T("Loc.Language.UnspecifiedGeneral")
            : FallbackText;
    }
}
