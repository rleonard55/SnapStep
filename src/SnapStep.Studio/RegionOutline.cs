using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace SnapStep.Studio;

internal sealed class RegionOutline : IDisposable
{
    private const int Thickness = 4;
    private const int Popup = unchecked((int)0x80000000);
    private const int Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
    private const uint ShowWithoutActivation = 0x0040 | 0x0010;
    private readonly List<HwndSource> edges = [];

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    internal static RegionOutline? TryShow(CaptureArea area)
    {
        if (!area.IsRegion || !area.Display.Current) return null;
        var outline = new RegionOutline();
        try
        {
            foreach (var box in BorderBounds(area))
            {
                var edge = new HwndSource(new HwndSourceParameters("SnapStep region outline")
                {
                    WindowStyle = Popup,
                    ExtendedWindowStyle = Transparent | ToolWindow | NoActivate,
                    UsesPerPixelOpacity = true,
                    PositionX = box.X,
                    PositionY = box.Y,
                    Width = box.Width,
                    Height = box.Height
                });
                outline.edges.Add(edge);
                edge.RootVisual = new Border
                {
                    Background = Brushes.DeepSkyBlue,
                    BorderBrush = Brushes.Black,
                    BorderThickness = new(Math.Min(box.Width, box.Height) > 2 ? .5 : 0),
                    IsHitTestVisible = false
                };
                // The strip is already outside SnapStep's crop. Also request exclusion
                // from supported capture APIs that may be recording the whole display.
                WindowImages.TryExcludeFromCapture(edge.Handle);
                if (!SetWindowPos(edge.Handle, -1, box.X, box.Y, box.Width, box.Height, ShowWithoutActivation))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            return outline;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            outline.Dispose();
            return null;
        }
    }

    internal static IEnumerable<Int32Rect> BorderBounds(CaptureArea area)
    {
        var bounds = area.Bounds;
        var monitor = area.Display.Bounds;
        int right = bounds.X + bounds.Width, bottom = bounds.Y + bounds.Height;
        // Clip to the selected display. Its physical edge marks any side that
        // has no room for an outside strip.
        int leftEdge = Math.Max(monitor.X, bounds.X - Thickness);
        int topEdge = Math.Max(monitor.Y, bounds.Y - Thickness);
        int rightEdge = Math.Min(monitor.X + monitor.Width, right + Thickness);
        int bottomEdge = Math.Min(monitor.Y + monitor.Height, bottom + Thickness);
        if (topEdge < bounds.Y) yield return new(leftEdge, topEdge, rightEdge - leftEdge, bounds.Y - topEdge);
        if (bottom < bottomEdge) yield return new(leftEdge, bottom, rightEdge - leftEdge, bottomEdge - bottom);
        if (leftEdge < bounds.X) yield return new(leftEdge, bounds.Y, bounds.X - leftEdge, bounds.Height);
        if (right < rightEdge) yield return new(right, bounds.Y, rightEdge - right, bounds.Height);
    }

    public void Dispose()
    {
        foreach (var edge in edges) edge.Dispose();
        edges.Clear();
    }
}
