using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapStep.Studio;

internal sealed record CaptureDisplay(nint Handle, Int32Rect Bounds, string Name)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Int32Rect Pixels => new(Left, Top, Right - Left, Bottom - Top);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }
    private delegate bool MonitorCallback(nint monitor, nint dc, nint rect, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public ushort Planes, BitsPerPixel;
        public uint Compression, ImageSize;
        public int XResolution, YResolution;
        public uint Colors, Important;
    }

    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapHeader header,
        uint usage, out nint pixels, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint bitmap);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(nint dc, int mode);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(nint dst, int x, int y, int w, int h,
        nint src, int sx, int sy, int sw, int sh, uint operation);

    private static Int32Rect? Read(nint handle)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(handle, ref info) ? info.Monitor.Pixels : null;
    }
    internal bool Current => Read(Handle) == Bounds;
    internal Int32Rect WorkBounds
    {
        get
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            return GetMonitorInfo(Handle, ref info) ? info.Work.Pixels : Bounds;
        }
    }

    internal static List<CaptureDisplay> Available()
    {
        var displays = new List<CaptureDisplay>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            if (Read(handle) is { Width: > 0, Height: > 0 } bounds)
                displays.Add(new(handle, bounds, $"Screen {displays.Count + 1}"));
            return true;
        }, 0);
        return displays;
    }

    internal static CaptureDisplay? Preferred(IReadOnlyList<CaptureDisplay> displays, nint owner) =>
        Select(displays, MonitorFromWindow(owner, 2));

    internal static CaptureDisplay? Select(IReadOnlyList<CaptureDisplay> displays, nint nearest) =>
        displays.FirstOrDefault(d => d.Handle == nearest) ?? displays.FirstOrDefault();

    // Build an in-memory thumbnail only when the user opens Screen or Region.
    internal BitmapSource? Preview(CaptureArea? selection = null)
    {
        if (!Current) return null;
        var b = Bounds;
        var scale = Math.Min(440d / b.Width, 246d / b.Height);
        int width = Math.Max(1, (int)(b.Width * scale)), height = Math.Max(1, (int)(b.Height * scale));
        var dc = GetDC(0);
        if (dc == 0) return null;
        nint buffer = 0, bitmap = 0, previous = 0;
        try
        {
            buffer = CreateCompatibleDC(dc);
            // The fourth byte of a desktop bitmap is unused. WPF can interpret it as zero alpha.
            // Capture top-down BGR and copy the pixels before releasing the native buffer.
            var header = new BitmapHeader { Size = Marshal.SizeOf<BitmapHeader>(), Width = width, Height = -height,
                Planes = 1, BitsPerPixel = 24 };
            bitmap = CreateDIBSection(dc, ref header, 0, out var pixels, 0, 0);
            if (buffer == 0 || bitmap == 0 || pixels == 0) return null;
            previous = SelectObject(buffer, bitmap);
            SetStretchBltMode(buffer, 4);
            if (previous == 0 || !StretchBlt(buffer, 0, 0, width, height, dc, b.X, b.Y, b.Width, b.Height, 0x00CC0020) || !GdiFlush())
                return null;
            int stride = (width * 3 + 3) & ~3;
            var preview = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, stride * height, stride);
            preview.Freeze();
            return selection?.Display == this ? selection.Highlight(preview) : preview;
        }
        finally
        {
            if (previous != 0) SelectObject(buffer, previous);
            if (bitmap != 0) DeleteObject(bitmap);
            if (buffer != 0) DeleteDC(buffer);
            ReleaseDC(0, dc);
        }
    }
}

internal sealed record CaptureArea
{
    internal CaptureDisplay Display { get; }
    internal Int32Rect Bounds { get; }
    internal bool IsRegion => Bounds != Display.Bounds;
    internal string Name => IsRegion ? $"Region on {Display.Name} · {Bounds.Width} × {Bounds.Height}" : Display.Name;
    internal Int32Rect Crop => new(Bounds.X - Display.Bounds.X, Bounds.Y - Display.Bounds.Y, Bounds.Width, Bounds.Height);

    internal CaptureArea(CaptureDisplay display, Int32Rect bounds)
    {
        Display = display;
        Bounds = bounds;
        var full = display.Bounds;
        if (bounds.Width < 16 || bounds.Height < 16 || bounds.X < full.X || bounds.Y < full.Y ||
            (long)bounds.X + bounds.Width > (long)full.X + full.Width ||
            (long)bounds.Y + bounds.Height > (long)full.Y + full.Height)
            throw new ArgumentOutOfRangeException(nameof(bounds));
    }

    internal BitmapSource Highlight(BitmapSource preview)
    {
        int w = preview.PixelWidth, h = preview.PixelHeight;
        var local = Crop;
        double sx = (double)w / Display.Bounds.Width, sy = (double)h / Display.Bounds.Height;
        var region = new Rect(local.X * sx, local.Y * sy, local.Width * sx, local.Height * sy);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var full = new Rect(0, 0, w, h);
            dc.DrawImage(preview, full);
            var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), new RectangleGeometry(region));
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(148, 6, 16, 34)), null, outside);
            dc.DrawRectangle(null, new Pen(Brushes.White, 5), region);
            dc.DrawRectangle(null, new Pen(Brushes.DodgerBlue, 3), region);
        }
        var result = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }

    internal bool Contains(Rect rect) => !rect.IsEmpty && rect.Width > 0 && rect.Height > 0 &&
        rect.Left >= Bounds.X && rect.Top >= Bounds.Y && rect.Right <= Bounds.X + Bounds.Width &&
        rect.Bottom <= Bounds.Y + Bounds.Height;

    internal static Int32Rect Selection(Int32Rect monitor, Point start, Point finish)
    {
        int left = Math.Clamp((int)Math.Floor(Math.Min(start.X, finish.X)), 0, monitor.Width);
        int top = Math.Clamp((int)Math.Floor(Math.Min(start.Y, finish.Y)), 0, monitor.Height);
        int right = Math.Clamp((int)Math.Ceiling(Math.Max(start.X, finish.X)), 0, monitor.Width);
        int bottom = Math.Clamp((int)Math.Ceiling(Math.Max(start.Y, finish.Y)), 0, monitor.Height);
        return new(monitor.X + left, monitor.Y + top, right - left, bottom - top);
    }
}
