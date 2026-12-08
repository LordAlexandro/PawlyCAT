using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Controls;

public partial class LanguageBadge : UserControl
{
    public static readonly StyledProperty<LanguageOption?> LanguageProperty =
        AvaloniaProperty.Register<LanguageBadge, LanguageOption?>(nameof(Language));

    public static readonly StyledProperty<bool> CompactProperty =
        AvaloniaProperty.Register<LanguageBadge, bool>(nameof(Compact));

    public static readonly StyledProperty<bool> ShowTextProperty =
        AvaloniaProperty.Register<LanguageBadge, bool>(nameof(ShowText), true);

    public static readonly StyledProperty<double> LabelFontSizeProperty =
        AvaloniaProperty.Register<LanguageBadge, double>(nameof(LabelFontSize), 11.5);

    public static readonly StyledProperty<FontWeight> LabelFontWeightProperty =
        AvaloniaProperty.Register<LanguageBadge, FontWeight>(nameof(LabelFontWeight), FontWeight.SemiBold);

    public static readonly StyledProperty<IBrush?> LabelForegroundProperty =
        AvaloniaProperty.Register<LanguageBadge, IBrush?>(nameof(LabelForeground));

    public static readonly DirectProperty<LanguageBadge, Bitmap?> FlagIconProperty =
        AvaloniaProperty.RegisterDirect<LanguageBadge, Bitmap?>(nameof(FlagIcon), o => o.FlagIcon);

    public static readonly DirectProperty<LanguageBadge, bool> ShowFlagProperty =
        AvaloniaProperty.RegisterDirect<LanguageBadge, bool>(nameof(ShowFlag), o => o.ShowFlag);

    public static readonly DirectProperty<LanguageBadge, bool> ShowGlobeProperty =
        AvaloniaProperty.RegisterDirect<LanguageBadge, bool>(nameof(ShowGlobe), o => o.ShowGlobe);

    public static readonly DirectProperty<LanguageBadge, string> LabelTextProperty =
        AvaloniaProperty.RegisterDirect<LanguageBadge, string>(nameof(LabelText), o => o.LabelText);

    private Bitmap? _flagIcon;
    private bool _showFlag;
    private bool _showGlobe;
    private string _labelText = string.Empty;

    public LanguageOption? Language
    {
        get => GetValue(LanguageProperty);
        set => SetValue(LanguageProperty, value);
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

    public FontWeight LabelFontWeight
    {
        get => GetValue(LabelFontWeightProperty);
        set => SetValue(LabelFontWeightProperty, value);
    }

    public IBrush? LabelForeground
    {
        get => GetValue(LabelForegroundProperty);
        set => SetValue(LabelForegroundProperty, value);
    }

    public Bitmap? FlagIcon
    {
        get => _flagIcon;
        private set => SetAndRaise(FlagIconProperty, ref _flagIcon, value);
    }

    public bool ShowFlag
    {
        get => _showFlag;
        private set => SetAndRaise(ShowFlagProperty, ref _showFlag, value);
    }

    public bool ShowGlobe
    {
        get => _showGlobe;
        private set => SetAndRaise(ShowGlobeProperty, ref _showGlobe, value);
    }

    public string LabelText
    {
        get => _labelText;
        private set => SetAndRaise(LabelTextProperty, ref _labelText, value);
    }

    static LanguageBadge()
    {
        LanguageProperty.Changed.AddClassHandler<LanguageBadge>((c, _) => c.SyncDisplay());
        CompactProperty.Changed.AddClassHandler<LanguageBadge>((c, _) => c.SyncDisplay());
    }

    public LanguageBadge()
    {
        InitializeComponent();
        SyncDisplay();
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        SyncDisplay();
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        LocalizationService.Instance.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, string e) => SyncDisplay();

    private void SyncDisplay()
    {
        var lang = Language;
        FlagIcon = lang?.FlagIcon;
        ShowFlag = FlagIcon is not null;
        ShowGlobe = !ShowFlag && (lang is null || lang.IsUnspecified);
        LabelText = lang is null
            ? Loc.T("Loc.Language.Unspecified")
            : Compact
                ? lang.CompactText
                : lang.DisplayText;
    }
}
