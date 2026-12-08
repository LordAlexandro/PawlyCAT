using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace PawlyCAT.Desktop.Controls;

internal sealed class VectorIconGlyph
{
    public string Key { get; }
    public Geometry StrokeGeometry { get; }
    public Geometry? FillGeometry { get; }
    public double StrokeWidth { get; }

    public VectorIconGlyph(string key, Geometry strokeGeometry, Geometry? fillGeometry = null, double strokeWidth = 1.5)
    {
        Key = key;
        StrokeGeometry = strokeGeometry;
        FillGeometry = fillGeometry;
        StrokeWidth = strokeWidth;
    }
}

internal static class VectorIconBank
{
    private static readonly object SyncLock = new();
    private static readonly Dictionary<Geometry, VectorIconGlyph> GlyphsByGeometry = new(ReferenceEqualityComparer.Instance);

    public static void Register(string key, Geometry strokeGeometry, Geometry? fillGeometry = null, double strokeWidth = 1.5)
    {
        var glyph = new VectorIconGlyph(key, strokeGeometry, fillGeometry, strokeWidth);
        lock (SyncLock)
        {
            GlyphsByGeometry[strokeGeometry] = glyph;
        }
    }

    public static bool TryGetGlyph(Geometry? geometry, out VectorIconGlyph glyph)
    {
        if (geometry is null)
        {
            glyph = null!;
            return false;
        }

        lock (SyncLock)
        {
            return GlyphsByGeometry.TryGetValue(geometry, out glyph!);
        }
    }
}

public sealed class VectorIconPresenter : Control
{
    private const double ViewBoxSize = 24.0;

    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<VectorIconPresenter, Geometry?>(nameof(Data));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<VectorIconPresenter, IBrush?>(nameof(Foreground));

    static VectorIconPresenter()
    {
        AffectsRender<VectorIconPresenter>(DataProperty, ForegroundProperty);
    }

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var data = Data;
        var foreground = Foreground;
        var bounds = Bounds;
        if (data is null || foreground is null || bounds.Width <= 0 || bounds.Height <= 0)
            return;

        if (VectorIconBank.TryGetGlyph(data, out var glyph))
        {
            var targetSize = Math.Min(bounds.Width, bounds.Height);
            var scale = targetSize / ViewBoxSize;
            var offsetX = (bounds.Width - ViewBoxSize * scale) * 0.5;
            var offsetY = (bounds.Height - ViewBoxSize * scale) * 0.5;
            var effectiveStroke = Math.Clamp(1.0 / scale, glyph.StrokeWidth, 1.85);
            var pen = new Pen(foreground, effectiveStroke, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var transform = Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY);

            using (context.PushTransform(transform))
            {
                context.DrawGeometry(null, pen, glyph.StrokeGeometry);
                if (glyph.FillGeometry is not null)
                    context.DrawGeometry(foreground, null, glyph.FillGeometry);
            }

            return;
        }

        // Fallback for non-PawlyCAT geometries (e.g. Semi / Dock built-in glyphs)
        var srcBounds = data.Bounds;
        if (srcBounds.Width <= 0 || srcBounds.Height <= 0)
            return;

        var uniformScale = Math.Min(bounds.Width / srcBounds.Width, bounds.Height / srcBounds.Height);
        var fbOffsetX = (bounds.Width - srcBounds.Width * uniformScale) * 0.5;
        var fbOffsetY = (bounds.Height - srcBounds.Height * uniformScale) * 0.5;
        var fbTransform = Matrix.CreateTranslation(-srcBounds.X, -srcBounds.Y)
            * Matrix.CreateScale(uniformScale, uniformScale)
            * Matrix.CreateTranslation(fbOffsetX, fbOffsetY);

        using (context.PushTransform(fbTransform))
        {
            context.DrawGeometry(foreground, null, data);
        }
    }
}
