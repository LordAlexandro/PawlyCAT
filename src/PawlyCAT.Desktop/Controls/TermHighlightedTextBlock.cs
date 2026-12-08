using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Controls;

public sealed class TermHighlightedTextBlock : SelectableTextBlock
{
    public static readonly StyledProperty<IReadOnlyList<SourceTextRun>?> HighlightedRunsProperty =
        AvaloniaProperty.Register<TermHighlightedTextBlock, IReadOnlyList<SourceTextRun>?>(nameof(HighlightedRuns));

    private SourceTextRun? _activeTooltipRun;

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    public IReadOnlyList<SourceTextRun>? HighlightedRuns
    {
        get => GetValue(HighlightedRunsProperty);
        set => SetValue(HighlightedRunsProperty, value);
    }

    static TermHighlightedTextBlock()
    {
        HighlightedRunsProperty.Changed.AddClassHandler<TermHighlightedTextBlock>((control, _) => control.RebuildInlines());
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        RebuildInlines();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        ClearHoverTooltip();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
        => RebuildInlines();

    private void RebuildInlines()
    {
        ClearHoverTooltip();

        var inlines = Inlines ??= new InlineCollection();
        inlines.Clear();

        var runs = HighlightedRuns;
        if (runs is null || runs.Count == 0)
        {
            return;
        }

        var highlightBg = ResolveBrush("PawlyTbHighlightBackground", Color.FromArgb(0x38, 0xF5, 0x9E, 0x0B));
        var underlineBrush = ResolveBrush("PawlyTbHighlightUnderline", Color.FromRgb(0xD9, 0x77, 0x06));
        var decorations = new TextDecorationCollection
        {
            new TextDecoration
            {
                Location = TextDecorationLocation.Underline,
                Stroke = underlineBrush,
                StrokeThickness = 1.6,
                StrokeThicknessUnit = TextDecorationUnit.Pixel,
                StrokeDashArray = new AvaloniaList<double> { 3, 2 },
                StrokeOffset = 2,
                StrokeOffsetUnit = TextDecorationUnit.Pixel
            }
        };

        foreach (var run in runs)
        {
            if (string.IsNullOrEmpty(run.Text))
            {
                continue;
            }

            if (run.IsHighlighted)
            {
                inlines.Add(new Run(run.Text)
                {
                    Background = highlightBg,
                    FontWeight = FontWeight.Medium,
                    TextDecorations = decorations
                });
            }
            else
            {
                inlines.Add(new Run(run.Text));
            }
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var runs = HighlightedRuns;
        if (runs is null || runs.Count == 0 || !runs.Any(r => r.IsHighlighted))
        {
            ClearHoverTooltip();
            return;
        }

        var pos = e.GetPosition(this);
        var adjusted = new Point(pos.X - Padding.Left, pos.Y - Padding.Top);
        var hit = TextLayout.HitTestPoint(adjusted);
        if (!hit.IsInside)
        {
            ClearHoverTooltip();
            return;
        }

        var charIndex = hit.CharacterHit.FirstCharacterIndex;
        var matchedRun = runs.FirstOrDefault(r => r.IsHighlighted && charIndex >= r.Start && charIndex < r.End);
        if (matchedRun is null || string.IsNullOrWhiteSpace(matchedRun.TooltipText))
        {
            ClearHoverTooltip();
            return;
        }

        if (!ReferenceEquals(_activeTooltipRun, matchedRun))
        {
            _activeTooltipRun = matchedRun;
            ToolTip.SetTip(this, matchedRun.TooltipText);
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        ClearHoverTooltip();
    }

    private void ClearHoverTooltip()
    {
        if (_activeTooltipRun is not null || ToolTip.GetTip(this) is not null)
        {
            _activeTooltipRun = null;
            ToolTip.SetIsOpen(this, false);
            ToolTip.SetTip(this, null);
        }
    }

    private IBrush ResolveBrush(string resourceKey, Color fallback)
    {
        if (this.TryFindResource(resourceKey, ActualThemeVariant, out var value) && value is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(fallback);
    }
}
