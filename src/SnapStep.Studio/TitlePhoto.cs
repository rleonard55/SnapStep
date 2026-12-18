using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;

namespace SnapStep.Studio;

internal static class TitlePhoto
{
    // Reopening a guide must not pin a full decoded bitmap per card for its entire undo history.
    private static readonly ConditionalWeakTable<string, WeakReference<BitmapSource>> Cache = new();

    // Re-render the selected image into a bounded, opaque cover. No source path or EXIF is saved.
    internal static string Import(Stream input)
    {
        if (input.Length is < 1 or > 16_777_216) throw Invalid();
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (decoder is not (JpegBitmapDecoder or PngBitmapDecoder) || decoder.Frames.Count != 1) throw Invalid();
        var frame = decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > 32_000_000 || frame.PixelWidth > 12000 || frame.PixelHeight > 12000)
            throw Invalid();
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            var bounds = new Rect(0, 0, 1600, 900);
            dc.DrawRectangle(Brushes.MidnightBlue, null, bounds);
            dc.DrawRectangle(new ImageBrush(frame) { Stretch = Stretch.UniformToFill }, null, bounds);
        }
        var bitmap = new RenderTargetBitmap(1600, 900, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new JpegBitmapEncoder { QualityLevel = 84 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        if (buffer.Length > 1_000_000) throw Invalid();
        return Convert.ToBase64String(buffer.ToArray());
    }

    internal static BitmapSource Read(string data)
    {
        if (Cache.TryGetValue(data, out var weak) && weak.TryGetTarget(out var cached)) return cached;
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(data));
            var jpeg = new JpegBitmapDecoder(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var frame = jpeg.Frames[0];
            if (frame.PixelWidth != 1600 || frame.PixelHeight != 900) throw Invalid();
            var bitmap = new CachedBitmap(frame, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            bitmap.Freeze();
            Cache.AddOrUpdate(data, new(bitmap));
            return bitmap;
        }
        catch (Exception e) when (e is FormatException or NotSupportedException or IOException or ArgumentException)
        { throw Invalid(); }
    }

    internal static StudioException Invalid() => new("invalid_title_image",
        "Choose a valid PNG or JPEG up to 16 MB and 32 megapixels. Try a smaller image if it cannot be saved.");
}
