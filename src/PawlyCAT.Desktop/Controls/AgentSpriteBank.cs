using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace PawlyCAT.Desktop.Controls;

internal sealed record SpriteFrame(Bitmap Bitmap, TimeSpan Delay);

internal sealed record SpriteAnimation(IReadOnlyList<SpriteFrame> Frames);

internal sealed class AgentSpriteSet
{
    public required SpriteAnimation Idle { get; init; }
    public required SpriteAnimation Blinking { get; init; }
    public required SpriteAnimation Happy { get; init; }
    public required SpriteAnimation Thinking { get; init; }
    public required SpriteAnimation Unavailable { get; init; }
}

internal static class AgentSpriteBank
{
    private const int SpriteSize = 48;
    private const string SpriteBaseUri = "avares://PawlyCAT.Desktop/Assets/AgentSprites/";
    private static readonly SKColor AccentLitColor = SKColor.Parse("#73BBFF");
    private static readonly SKColor AccentDimColor = SKColor.Parse("#315477");
    private static readonly SKColor UnavailableMutedColor = SKColor.Parse("#4E5D6E");
    private static readonly ConcurrentDictionary<int, AgentSpriteSet> CacheByScale = new();

    private sealed record SvgPathLayer(
        string Data,
        SKColor Fill,
        string? PathClass,
        string? GroupClass,
        int GroupOffsetX,
        int GroupOffsetY,
        int ScanIndex);

    public static AgentSpriteSet GetForPixelScale(int pixelScale)
    {
        var clamped = Math.Clamp(pixelScale, 1, 8);
        return CacheByScale.GetOrAdd(clamped, BuildSpriteSet);
    }

    private static AgentSpriteSet BuildSpriteSet(int pixelScale) => new()
    {
        Idle = BuildIdle(pixelScale),
        Blinking = BuildBlinking(pixelScale),
        Happy = BuildHappy(pixelScale),
        Thinking = BuildThinking(pixelScale),
        Unavailable = BuildUnavailable(pixelScale)
    };

    private static SpriteAnimation BuildIdle(int pixelScale)
    {
        var layers = ParseSvgLayers("pawlyagent-static.svg");
        var frame = RenderLayersToFrame(layers, pixelScale, TimeSpan.FromMilliseconds(100));
        return new SpriteAnimation([frame]);
    }

    private static SpriteAnimation BuildBlinking(int pixelScale)
    {
        // pawlyagent-blink.svg: @keyframes 46%..48% of 5s => 100ms blink with closed eyes + smile
        var layers = ParseSvgLayers("pawlyagent-blink.svg")
            .Where(l => !HasClass(l.PathClass, "open"))
            .ToList();
        var frame = RenderLayersToFrame(layers, pixelScale, TimeSpan.FromMilliseconds(100));
        return new SpriteAnimation([frame]);
    }

    private static SpriteAnimation BuildHappy(int pixelScale)
    {
        // pawlyagent-hover.svg: greet 420ms steps(1,end) => dy = 0 (76ms), -1 (84ms), -2 (109ms), -1 (67ms), 0 (84ms)
        var layers = ParseSvgLayers("pawlyagent-hover.svg")
            .Where(l => !HasClass(l.PathClass, "open") && !HasClass(l.PathClass, "smile"))
            .ToList();

        (int Dy, int DelayMs)[] keyframes =
        [
            (0, 76),
            (-1, 84),
            (-2, 109),
            (-1, 67),
            (0, 84)
        ];

        var frames = new List<SpriteFrame>(keyframes.Length);
        foreach (var (dy, delayMs) in keyframes)
        {
            frames.Add(RenderLayersToFrame(
                layers,
                pixelScale,
                TimeSpan.FromMilliseconds(delayMs),
                globalOffsetY: dy));
        }

        return new SpriteAnimation(frames);
    }

    private static SpriteAnimation BuildThinking(int pixelScale)
    {
        // pawlyagent-working.svg: signal 900ms steps(1,end) infinite (3 x 300ms)
        // Frame 0: dot1 + chest LED lit; Frame 1: dot2 lit; Frame 2: dot3 lit.
        // Also animates writing-hand & ink dots cleanly across the 3 frames.
        var layers = ParseSvgLayers("pawlyagent-working.svg");
        (int HandDx, int HandDy)[] handOffsets =
        [
            (0, 0),
            (2, 0),
            (3, 1)
        ];

        var frames = new List<SpriteFrame>(3);
        for (var frameIdx = 0; frameIdx < 3; frameIdx++)
        {
            var idx = frameIdx;
            var (handDx, handDy) = handOffsets[idx];
            var frame = RenderLayersToFrame(
                layers,
                pixelScale,
                TimeSpan.FromMilliseconds(300),
                layerTransform: layer =>
                {
                    if (HasClass(layer.PathClass, "ink-one"))
                        return (true, layer.Fill, 0, 0);
                    if (HasClass(layer.PathClass, "ink-two"))
                        return (idx >= 1, layer.Fill, 0, 0);
                    if (HasClass(layer.PathClass, "ink-three"))
                        return (idx >= 2, layer.Fill, 0, 0);

                    if (HasClass(layer.GroupClass, "writing-hand"))
                        return (true, layer.Fill, handDx, handDy);

                    if (layer.ScanIndex >= 0)
                        return (true, layer.ScanIndex == idx ? AccentLitColor : AccentDimColor, 0, 0);

                    if (HasClass(layer.PathClass, "status"))
                        return (true, idx == 0 ? AccentLitColor : AccentDimColor, 0, 0);

                    return (true, layer.Fill, 0, 0);
                });

            frames.Add(frame);
        }

        return new SpriteAnimation(frames);
    }

    private static SpriteAnimation BuildUnavailable(int pixelScale)
    {
        // Same 48x48 robot silhouette with muted/unlit inner ears & closed eyes (#4E5D6E) and dim chest LED (#315477)
        var layers = ParseSvgLayers("pawlyagent-blink.svg")
            .Where(l => !HasClass(l.PathClass, "open") && !HasClass(l.PathClass, "smile"))
            .ToList();

        var frame = RenderLayersToFrame(
            layers,
            pixelScale,
            TimeSpan.FromMilliseconds(100),
            layerTransform: layer =>
            {
                if (HasClass(layer.PathClass, "status"))
                    return (true, AccentDimColor, 0, 0);
                if (layer.Fill == AccentLitColor || HasClass(layer.PathClass, "closed"))
                    return (true, UnavailableMutedColor, 0, 0);
                return (true, layer.Fill, 0, 0);
            });

        return new SpriteAnimation([frame]);
    }

    private static List<SvgPathLayer> ParseSvgLayers(string fileName)
    {
        using var stream = AssetLoader.Open(new Uri($"{SpriteBaseUri}{fileName}"));
        var doc = XDocument.Load(stream);
        var root = doc.Root ?? throw new InvalidOperationException($"Invalid SVG sprite: {fileName}");
        var layers = new List<SvgPathLayer>();
        CollectLayers(root, inheritedFill: null, inheritedGroupClass: null, offsetX: 0, offsetY: 0, layers);
        return layers;
    }

    private static void CollectLayers(
        XElement element,
        string? inheritedFill,
        string? inheritedGroupClass,
        int offsetX,
        int offsetY,
        List<SvgPathLayer> layers)
    {
        var scanCounter = 0;
        foreach (var child in element.Elements())
        {
            var localName = child.Name.LocalName;
            if (string.Equals(localName, "g", StringComparison.OrdinalIgnoreCase))
            {
                var groupFill = child.Attribute("fill")?.Value ?? inheritedFill;
                var cls = child.Attribute("class")?.Value;
                var mergedGroupClass = string.IsNullOrWhiteSpace(cls)
                    ? inheritedGroupClass
                    : string.IsNullOrWhiteSpace(inheritedGroupClass)
                        ? cls
                        : $"{inheritedGroupClass} {cls}";
                var (tx, ty) = ParseTranslate(child.Attribute("transform")?.Value);
                CollectLayers(child, groupFill, mergedGroupClass, offsetX + tx, offsetY + ty, layers);
            }
            else if (string.Equals(localName, "path", StringComparison.OrdinalIgnoreCase))
            {
                var d = child.Attribute("d")?.Value;
                if (string.IsNullOrWhiteSpace(d))
                    continue;

                var fillStr = child.Attribute("fill")?.Value ?? inheritedFill ?? "#000000";
                var fillColor = SKColor.TryParse(fillStr, out var parsed) ? parsed : SKColors.Black;
                var pathClass = child.Attribute("class")?.Value;
                var scanIndex = HasClass(inheritedGroupClass, "scan") ? scanCounter++ : -1;

                layers.Add(new SvgPathLayer(d, fillColor, pathClass, inheritedGroupClass, offsetX, offsetY, scanIndex));
            }
        }
    }

    private static SpriteFrame RenderLayersToFrame(
        IReadOnlyList<SvgPathLayer> layers,
        int pixelScale,
        TimeSpan delay,
        int globalOffsetY = 0,
        Func<SvgPathLayer, (bool Visible, SKColor Fill, int ExtraDx, int ExtraDy)>? layerTransform = null)
    {
        var info = new SKImageInfo(SpriteSize, SpriteSize, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        bitmap.Erase(SKColors.Transparent);

        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint
        {
            IsAntialias = false,
            Style = SKPaintStyle.Fill
        };

        foreach (var layer in layers)
        {
            var visible = true;
            var fill = layer.Fill;
            var extraDx = 0;
            var extraDy = 0;

            if (layerTransform is not null)
                (visible, fill, extraDx, extraDy) = layerTransform(layer);

            if (!visible)
                continue;

            using var path = SKPath.ParseSvgPathData(layer.Data);
            if (path is null)
                continue;

            paint.Color = fill;
            var dx = layer.GroupOffsetX + extraDx;
            var dy = layer.GroupOffsetY + extraDy + globalOffsetY;
            if (dx != 0 || dy != 0)
            {
                canvas.Save();
                canvas.Translate(dx, dy);
                canvas.DrawPath(path, paint);
                canvas.Restore();
            }
            else
            {
                canvas.DrawPath(path, paint);
            }
        }

        return new SpriteFrame(ToIntegerScaledBitmap(bitmap, pixelScale), delay);
    }

    private static bool HasClass(string? classList, string target)
    {
        if (string.IsNullOrWhiteSpace(classList))
            return false;

        foreach (var token in classList.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(token, target, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static (int X, int Y) ParseTranslate(string? transform)
    {
        if (string.IsNullOrWhiteSpace(transform))
            return (0, 0);

        const string prefix = "translate(";
        var start = transform.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return (0, 0);

        var end = transform.IndexOf(')', start + prefix.Length);
        if (end < 0)
            return (0, 0);

        var inner = transform.Substring(start + prefix.Length, end - (start + prefix.Length));
        var parts = inner.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
        var x = parts.Length >= 1 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var px)
            ? (int)Math.Round(px)
            : 0;
        var y = parts.Length >= 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var py)
            ? (int)Math.Round(py)
            : 0;
        return (x, y);
    }

    private static WriteableBitmap ToIntegerScaledBitmap(SKBitmap source, int scale)
    {
        var srcW = source.Width;
        var srcH = source.Height;
        var dstW = srcW * scale;
        var dstH = srcH * scale;
        var wb = new WriteableBitmap(
            new PixelSize(dstW, dstH),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using var locked = wb.Lock();
        var srcBytes = source.Bytes;
        var srcRowBytes = source.RowBytes;
        var dstRowBytes = locked.RowBytes;
        var dstLine = new byte[dstW * 4];

        for (var y = 0; y < srcH; y++)
        {
            var srcRowStart = y * srcRowBytes;
            if (scale == 1)
            {
                Buffer.BlockCopy(srcBytes, srcRowStart, dstLine, 0, srcW * 4);
            }
            else
            {
                for (var x = 0; x < srcW; x++)
                {
                    var s = srcRowStart + x * 4;
                    var b0 = srcBytes[s];
                    var b1 = srcBytes[s + 1];
                    var b2 = srcBytes[s + 2];
                    var b3 = srcBytes[s + 3];
                    var dBase = x * scale * 4;
                    for (var sx = 0; sx < scale; sx++)
                    {
                        var d = dBase + sx * 4;
                        dstLine[d] = b0;
                        dstLine[d + 1] = b1;
                        dstLine[d + 2] = b2;
                        dstLine[d + 3] = b3;
                    }
                }
            }

            var dstYBase = y * scale;
            for (var sy = 0; sy < scale; sy++)
            {
                Marshal.Copy(dstLine, 0, IntPtr.Add(locked.Address, (dstYBase + sy) * dstRowBytes), dstLine.Length);
            }
        }

        return wb;
    }
}
