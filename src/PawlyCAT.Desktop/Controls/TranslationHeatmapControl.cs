using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using PawlyCAT.Core.Analytics;
using PawlyCAT.Desktop.Localization;

namespace PawlyCAT.Desktop.Controls;

public enum TranslationHeatmapMode
{
    Daily = 0,
    Weekly = 1,
    Cumulative = 2
}

public sealed class TranslationHeatmapControl : Control
{
    public static readonly StyledProperty<TranslationActivitySummaryDto?> SummaryProperty =
        AvaloniaProperty.Register<TranslationHeatmapControl, TranslationActivitySummaryDto?>(nameof(Summary));

    public static readonly StyledProperty<TranslationHeatmapMode> ModeProperty =
        AvaloniaProperty.Register<TranslationHeatmapControl, TranslationHeatmapMode>(
            nameof(Mode),
            defaultValue: TranslationHeatmapMode.Daily);

    public static readonly StyledProperty<string?> HoveredDetailTextProperty =
        AvaloniaProperty.Register<TranslationHeatmapControl, string?>(
            nameof(HoveredDetailText),
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<int> LocaleRevisionProperty =
        AvaloniaProperty.Register<TranslationHeatmapControl, int>(nameof(LocaleRevision));

    private TopLevel? _attachedTopLevel;
    private int? _hoveredCol;
    private int? _hoveredRow;

    static TranslationHeatmapControl()
    {
        AffectsRender<TranslationHeatmapControl>(SummaryProperty, ModeProperty, LocaleRevisionProperty);
        AffectsMeasure<TranslationHeatmapControl>(SummaryProperty, ModeProperty);
        ModeProperty.Changed.AddClassHandler<TranslationHeatmapControl>((control, _) => control.ClearHover());
    }

    public TranslationHeatmapControl()
    {
        UseLayoutRounding = true;
        ClipToBounds = true;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    public TranslationActivitySummaryDto? Summary
    {
        get => GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }

    public TranslationHeatmapMode Mode
    {
        get => GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public string? HoveredDetailText
    {
        get => GetValue(HoveredDetailTextProperty);
        set => SetValue(HoveredDetailTextProperty, value);
    }

    public int LocaleRevision
    {
        get => GetValue(LocaleRevisionProperty);
        set => SetValue(LocaleRevisionProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_attachedTopLevel is not null)
            _attachedTopLevel.ScalingChanged -= OnTopLevelScalingChanged;

        _attachedTopLevel = TopLevel.GetTopLevel(this);
        if (_attachedTopLevel is not null)
            _attachedTopLevel.ScalingChanged += OnTopLevelScalingChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_attachedTopLevel is not null)
        {
            _attachedTopLevel.ScalingChanged -= OnTopLevelScalingChanged;
            _attachedTopLevel = null;
        }
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e)
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
            ? 860
            : availableSize.Width;
        var scale = GetRenderScaling();
        var metrics = ComputeGridMetrics(width, Mode, Summary?.Weeks.Count ?? 53, scale);
        return new Size(width, metrics.TotalHeight);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var width = Bounds.Width;
        if (width <= 0)
            return;

        var summary = Summary;
        var mode = Mode;
        var scale = GetRenderScaling();
        var weekCount = summary?.Weeks.Count ?? 53;
        var metrics = ComputeGridMetrics(width, mode, weekCount, scale);

        // Paint a continuous transparent hit-test surface over the cell grid so gaps never trigger PointerExited.
        context.FillRectangle(
            Brushes.Transparent,
            new Rect(
                metrics.OffsetPx / scale,
                0,
                metrics.GridWidthPx / scale,
                metrics.GridHeightPx / scale));

        var isDark = ActualThemeVariant == ThemeVariant.Dark;
        var l0 = ResolveBrush("PawlyHeatmapL0", isDark ? "#1A1A1A" : "#EFEFEF");
        var l1 = ResolveBrush("PawlyHeatmapL1", isDark ? "#333333" : "#D4D4D4");
        var l2 = ResolveBrush("PawlyHeatmapL2", isDark ? "#666666" : "#A3A3A3");
        var l3 = ResolveBrush("PawlyHeatmapL3", isDark ? "#999999" : "#737373");
        var l4 = ResolveBrush("PawlyHeatmapL4", isDark ? "#CCCCCC" : "#404040");
        var l5 = ResolveBrush("PawlyHeatmapL5", isDark ? "#FAFAFA" : "#171717");
        var levels = new[] { l0, l1, l2, l3, l4, l5 };

        var accentBrush = ResolveBrush("PawlyAccentBrush", isDark ? "#E5E5E5" : "#171717");
        var mutedBrush = ResolveBrush("PawlyTextMuted", isDark ? "#8A8A8A" : "#737373");
        var monoTypeface = ResolveMonoTypeface();

        if (summary is null || summary.Days.Count == 0 || summary.Weeks.Count == 0)
        {
            for (var c = 0; c < metrics.Cols; c++)
            {
                var xPx = metrics.OffsetPx + c * metrics.StepPx;
                for (var r = 0; r < metrics.Rows; r++)
                {
                    var yPx = r * metrics.StepPx;
                    DrawPixelCell(context, xPx, yPx, metrics.CellPx, metrics.BorderPx, scale, l0, null);
                }
            }
            return;
        }

        if (mode == TranslationHeatmapMode.Weekly)
        {
            var skip = Math.Max(0, summary.Weeks.Count - 52);
            for (var c = 0; c < metrics.Cols; c++)
            {
                var xPx = metrics.OffsetPx + c * metrics.StepPx;
                for (var r = 0; r < metrics.Rows; r++)
                {
                    var idx = skip + c * metrics.Rows + r;
                    if (idx >= summary.Weeks.Count)
                        continue;

                    var week = summary.Weeks[idx];
                    var level = Math.Clamp(week.IntensityLevel, 0, 5);
                    var yPx = r * metrics.StepPx;
                    var hover = _hoveredCol == c && _hoveredRow == r ? accentBrush : null;
                    DrawPixelCell(context, xPx, yPx, metrics.CellPx, metrics.BorderPx, scale, levels[level], hover);
                }
            }

            DrawWeeklyMonthLabels(context, summary, skip, metrics, scale, mutedBrush, monoTypeface);
            return;
        }

        var cumulativeMode = mode == TranslationHeatmapMode.Cumulative;
        for (var c = 0; c < metrics.Cols; c++)
        {
            var xPx = metrics.OffsetPx + c * metrics.StepPx;
            for (var r = 0; r < metrics.Rows; r++)
            {
                var idx = c * 7 + r;
                if (idx >= summary.Days.Count)
                    continue;

                var day = summary.Days[idx];
                if (day.IsFuture)
                    continue;

                var rawLevel = cumulativeMode ? day.CumulativeIntensityLevel : day.IntensityLevel;
                var level = Math.Clamp(rawLevel, 0, 5);
                var yPx = r * metrics.StepPx;
                var hover = _hoveredCol == c && _hoveredRow == r ? accentBrush : null;
                DrawPixelCell(context, xPx, yPx, metrics.CellPx, metrics.BorderPx, scale, levels[level], hover);
            }
        }

        DrawDailyMonthLabels(context, summary, metrics, scale, mutedBrush, monoTypeface);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var summary = Summary;
        if (summary is null || summary.Days.Count == 0 || summary.Weeks.Count == 0 || Bounds.Width <= 0)
        {
            ClearHover();
            return;
        }

        var mode = Mode;
        var scale = GetRenderScaling();
        var metrics = ComputeGridMetrics(Bounds.Width, mode, summary.Weeks.Count, scale);
        var pos = e.GetPosition(this);
        var posXPx = pos.X * scale;
        var posYPx = pos.Y * scale;

        if (posXPx < metrics.OffsetPx
            || posXPx >= metrics.OffsetPx + metrics.GridWidthPx
            || posYPx < 0
            || posYPx >= metrics.GridHeightPx)
        {
            ClearHover();
            return;
        }

        var relXPx = posXPx - metrics.OffsetPx;
        var halfGapPx = metrics.GapPx * 0.5;
        var col = Math.Clamp((int)Math.Floor((relXPx + halfGapPx) / metrics.StepPx), 0, metrics.Cols - 1);
        var row = Math.Clamp((int)Math.Floor((posYPx + halfGapPx) / metrics.StepPx), 0, metrics.Rows - 1);

        string? detail = null;
        if (mode == TranslationHeatmapMode.Weekly)
        {
            var skip = Math.Max(0, summary.Weeks.Count - 52);
            var idx = skip + col * metrics.Rows + row;
            if (idx >= summary.Weeks.Count)
            {
                ClearHover();
                return;
            }

            var week = summary.Weeks[idx];
            detail = Loc.F(
                "Loc.Home.Heatmap.HoverWeekFormat",
                week.WeekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                week.WeekEnd.ToString("MM-dd", CultureInfo.InvariantCulture),
                week.WordCount.ToString("N0", CultureInfo.CurrentUICulture),
                week.SegmentCount);
        }
        else
        {
            var idx = col * 7 + row;
            if (idx >= summary.Days.Count || summary.Days[idx].IsFuture)
            {
                ClearHover();
                return;
            }

            var day = summary.Days[idx];
            if (mode == TranslationHeatmapMode.Daily)
            {
                detail = day.WordCount > 0
                    ? Loc.F("Loc.Home.Heatmap.HoverDayFormat",
                        day.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        day.WordCount.ToString("N0", CultureInfo.CurrentUICulture),
                        day.SegmentCount)
                    : Loc.F("Loc.Home.Heatmap.HoverDayZeroFormat",
                        day.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
            else
            {
                detail = Loc.F(
                    "Loc.Home.Heatmap.HoverCumulativeFormat",
                    day.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    day.CumulativeWords.ToString("N0", CultureInfo.CurrentUICulture));
            }
        }

        if (_hoveredCol != col || _hoveredRow != row || !string.Equals(HoveredDetailText, detail, StringComparison.Ordinal))
        {
            _hoveredCol = col;
            _hoveredRow = row;
            HoveredDetailText = detail;
            ToolTip.SetTip(this, detail);
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        ClearHover();
    }

    private void ClearHover()
    {
        if (_hoveredCol is null && _hoveredRow is null && HoveredDetailText is null)
            return;

        _hoveredCol = null;
        _hoveredRow = null;
        HoveredDetailText = null;
        ToolTip.SetTip(this, null);
        InvalidateVisual();
    }

    private static void DrawPixelCell(
        DrawingContext context,
        int xPx,
        int yPx,
        int cellPx,
        int borderPx,
        double scale,
        IBrush fill,
        IBrush? hoverBorderBrush)
    {
        var outer = new Rect(xPx / scale, yPx / scale, cellPx / scale, cellPx / scale);
        if (hoverBorderBrush is not null && cellPx > borderPx * 2)
        {
            context.FillRectangle(hoverBorderBrush, outer);
            var inner = new Rect(
                (xPx + borderPx) / scale,
                (yPx + borderPx) / scale,
                (cellPx - borderPx * 2) / scale,
                (cellPx - borderPx * 2) / scale);
            context.FillRectangle(fill, inner);
        }
        else
        {
            context.FillRectangle(fill, outer);
        }
    }

    private static void DrawDailyMonthLabels(
        DrawingContext context,
        TranslationActivitySummaryDto summary,
        GridMetrics metrics,
        double scale,
        IBrush brush,
        Typeface typeface)
    {
        var labelPoints = new List<(int Col, int Month)>();
        for (var c = 0; c < metrics.Cols; c++)
        {
            var baseIdx = c * 7;
            if (baseIdx >= summary.Days.Count)
                break;

            for (var r = 0; r < 7 && baseIdx + r < summary.Days.Count; r++)
            {
                var d = summary.Days[baseIdx + r];
                if (!d.IsFuture && d.Date.Day == 1)
                {
                    labelPoints.Add((c, d.Date.Month));
                    break;
                }
            }
        }

        if (labelPoints.Count > 0 && labelPoints[0].Col >= 3 && summary.Days.Count > 0 && !summary.Days[0].IsFuture)
        {
            labelPoints.Insert(0, (0, summary.Days[0].Date.Month));
        }

        RenderMonthLabelPoints(context, labelPoints, metrics, scale, brush, typeface);
    }

    private static void DrawWeeklyMonthLabels(
        DrawingContext context,
        TranslationActivitySummaryDto summary,
        int skip,
        GridMetrics metrics,
        double scale,
        IBrush brush,
        Typeface typeface)
    {
        var labelPoints = new List<(int Col, int Month)>();
        int? lastMonth = null;
        for (var c = 0; c < metrics.Cols; c++)
        {
            for (var r = 0; r < metrics.Rows; r++)
            {
                var idx = skip + c * metrics.Rows + r;
                if (idx >= summary.Weeks.Count)
                    break;

                var month = summary.Weeks[idx].WeekEnd.Month;
                if (lastMonth is null || month != lastMonth.Value)
                {
                    labelPoints.Add((c, month));
                    lastMonth = month;
                    break;
                }
            }
        }

        RenderMonthLabelPoints(context, labelPoints, metrics, scale, brush, typeface);
    }

    private static void RenderMonthLabelPoints(
        DrawingContext context,
        List<(int Col, int Month)> labelPoints,
        GridMetrics metrics,
        double scale,
        IBrush brush,
        Typeface typeface)
    {
        var lastLabelRight = double.NegativeInfinity;
        var gridRightDip = (metrics.OffsetPx + metrics.GridWidthPx) / scale;
        var labelTopDip = (metrics.GridHeightPx + (int)Math.Round(7.0 * scale)) / scale;

        foreach (var (col, month) in labelPoints)
        {
            var xDip = (metrics.OffsetPx + col * metrics.StepPx) / scale;
            var labelText = Loc.T($"Loc.Home.Heatmap.Month{month}");
            var formatted = new FormattedText(
                labelText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typeface,
                10.5,
                brush);

            if (xDip < lastLabelRight + 4)
                continue;

            if (xDip + formatted.Width > gridRightDip + 6)
                continue;

            context.DrawText(formatted, new Point(xDip, labelTopDip));
            lastLabelRight = xDip + formatted.Width;
        }
    }

    private double GetRenderScaling()
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        return scale > 0 ? scale : 1.0;
    }

    private IBrush ResolveBrush(string key, string fallbackHex)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out var res) && res is IBrush brush)
            return brush;

        return new SolidColorBrush(Color.Parse(fallbackHex));
    }

    private Typeface ResolveMonoTypeface()
    {
        if (this.TryFindResource("PawlyMonoFontFamily", ActualThemeVariant, out var res) && res is FontFamily family)
            return new Typeface(family);

        return new Typeface("JetBrains Mono, Cascadia Mono, Consolas, monospace");
    }

    private static GridMetrics ComputeGridMetrics(
        double availableWidth,
        TranslationHeatmapMode mode,
        int weekCount,
        double scale)
    {
        var availablePx = Math.Max(100, (int)Math.Floor(availableWidth * scale));
        int cols;
        int rows;
        int gapPx;
        int cellPx;

        if (mode == TranslationHeatmapMode.Weekly)
        {
            cols = 26;
            rows = 2;
            gapPx = Math.Max(3, (int)Math.Round(4.0 * scale));
            var minCellPx = Math.Max(10, (int)Math.Round(10.0 * scale));
            var maxCellPx = Math.Max(minCellPx, (int)Math.Round(24.0 * scale));
            var rawCell = (int)Math.Floor((double)(availablePx - (cols - 1) * gapPx) / cols);
            cellPx = Math.Clamp(rawCell, minCellPx, maxCellPx);
        }
        else
        {
            cols = Math.Max(4, weekCount);
            rows = 7;
            gapPx = availableWidth >= 620
                ? Math.Max(2, (int)Math.Round(3.0 * scale))
                : Math.Max(2, (int)Math.Round(2.0 * scale));
            var minCellPx = Math.Max(6, (int)Math.Round(5.0 * scale));
            var maxCellPx = Math.Max(minCellPx, (int)Math.Round(14.0 * scale));
            var rawCell = (int)Math.Floor((double)(availablePx - (cols - 1) * gapPx) / cols);
            cellPx = Math.Clamp(rawCell, minCellPx, maxCellPx);
        }

        var stepPx = cellPx + gapPx;
        var gridWidthPx = cols * cellPx + (cols - 1) * gapPx;
        var gridHeightPx = rows * cellPx + (rows - 1) * gapPx;
        var offsetPx = Math.Max(0, (int)Math.Floor((availablePx - gridWidthPx) / 2.0));
        var borderPx = Math.Max(1, (int)Math.Round(1.0 * scale));
        var labelAreaHeightPx = (int)Math.Round(23.0 * scale);
        var totalHeight = (gridHeightPx + labelAreaHeightPx) / scale;

        return new GridMetrics(
            cols,
            rows,
            cellPx,
            gapPx,
            stepPx,
            gridWidthPx,
            gridHeightPx,
            offsetPx,
            borderPx,
            totalHeight);
    }

    private readonly record struct GridMetrics(
        int Cols,
        int Rows,
        int CellPx,
        int GapPx,
        int StepPx,
        int GridWidthPx,
        int GridHeightPx,
        int OffsetPx,
        int BorderPx,
        double TotalHeight);
}
