using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace PawlyCAT.Desktop.Services;

internal static class DesktopAccountAvatar
{
    private const int Side = 40;
    private const int RgbByteCount = Side * Side * 3;
    private const int EncodedLength = RgbByteCount / 3 * 4;
    private const int MaximumFileSize = 5 * 1024 * 1024;

    public static Bitmap? Decode(string? encoded)
    {
        if (encoded is not { Length: EncodedLength })
            return null;
        Span<byte> rgb = stackalloc byte[RgbByteCount];
        if (!Convert.TryFromBase64String(encoded, rgb, out var written) || written != rgb.Length)
            return null;

        var bitmap = new WriteableBitmap(new PixelSize(Side, Side), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var frame = bitmap.Lock();
        var row = new byte[Side * 4];
        for (var y = 0; y < Side; y++)
        {
            for (var x = 0; x < Side; x++)
            {
                var source = (y * Side + x) * 3;
                var destination = x * 4;
                row[destination] = rgb[source + 2];
                row[destination + 1] = rgb[source + 1];
                row[destination + 2] = rgb[source];
                row[destination + 3] = 255;
            }
            Marshal.Copy(row, 0, frame.Address + y * frame.RowBytes, row.Length);
        }
        return bitmap;
    }

    public static async Task<string> EncodeAsync(Stream source, CancellationToken cancellationToken)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (bytes.Length + count > MaximumFileSize)
                throw new InvalidDataException("The avatar is larger than 5 MB.");
            bytes.Write(buffer, 0, count);
        }

        bytes.Position = 0;
        using var codec = SKCodec.Create(bytes);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp) ||
            codec.Info.Width <= 0 || codec.Info.Height <= 0 || (long)codec.Info.Width * codec.Info.Height > 24_000_000)
            throw new InvalidDataException("The file is not a supported avatar image.");

        using var original = SKBitmap.Decode(codec) ?? throw new InvalidDataException("The avatar could not be decoded.");
        using var thumb = new SKBitmap(Side, Side);
        using var canvas = new SKCanvas(thumb);
        using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
        var extent = Math.Min(original.Width, original.Height);
        var left = (original.Width - extent) / 2f;
        var top = (original.Height - extent) / 2f;
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(original, new SKRect(left, top, left + extent, top + extent),
            new SKRect(0, 0, Side, Side), paint);
        canvas.Flush();

        var rgb = new byte[RgbByteCount];
        for (var y = 0; y < Side; y++)
        for (var x = 0; x < Side; x++)
        {
            const int last = Side - 1;
            var (sourceX, sourceY) = codec.EncodedOrigin switch
            {
                SKEncodedOrigin.TopRight => (last - x, y),
                SKEncodedOrigin.BottomRight => (last - x, last - y),
                SKEncodedOrigin.BottomLeft => (x, last - y),
                SKEncodedOrigin.LeftTop => (y, x),
                SKEncodedOrigin.RightTop => (y, last - x),
                SKEncodedOrigin.RightBottom => (last - y, last - x),
                SKEncodedOrigin.LeftBottom => (last - y, x),
                _ => (x, y)
            };
            var color = thumb.GetPixel(sourceX, sourceY);
            var offset = (y * Side + x) * 3;
            rgb[offset] = color.Red;
            rgb[offset + 1] = color.Green;
            rgb[offset + 2] = color.Blue;
        }
        return Convert.ToBase64String(rgb);
    }
}
