using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SnapStep.Studio;

internal static class RecordingBarPlacement
{
    private const uint KeepOrderAndFocus = 0x0004 | 0x0010;
    private const uint KeepSize = 0x0001;

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    internal static void Place(Window bar, WindowTarget target)
    {
        var hwnd = new WindowInteropHelper(bar).Handle;
        var display = target.Area?.Display ?? CaptureDisplay.Preferred(CaptureDisplay.Available(), target.Handle);
        if (display == null)
        {
            var primary = SystemParameters.WorkArea;
            bar.Left = Math.Max(primary.Left, primary.Right - bar.Width - 12);
            bar.Top = Math.Max(primary.Top, primary.Bottom - bar.Height - 12);
            return;
        }
        var work = display.WorkBounds;
        // Place the HWND on the target monitor before measuring its DPI.
        SetWindowPos(hwnd, 0, work.X, work.Y, 0, 0, KeepOrderAndFocus | KeepSize);
        double scale = Math.Max(96, GetDpiForWindow(hwnd)) / 96d;
        var frame = target.VisibleFrame;
        var placement = Choose(work, (int)Math.Ceiling(bar.Width * scale), (int)Math.Ceiling(bar.Height * scale),
            (int)Math.Ceiling(12 * scale), (int)Math.Ceiling(56 * scale), target.Area?.Bounds ?? frame, frame);
        SetWindowPos(hwnd, 0, placement.X, placement.Y, placement.Width, placement.Height, KeepOrderAndFocus);
    }

    internal static Int32Rect Choose(Int32Rect work, int width, int height, int margin, int chromeHeight,
        Int32Rect? captured, Int32Rect? window)
    {
        width = Math.Clamp(width, 1, work.Width);
        height = Math.Clamp(height, 1, work.Height);
        int left = work.X + Math.Min(margin, (work.Width - width) / 2);
        int right = work.X + work.Width - width - (left - work.X);
        int bottom = work.Y + work.Height - height - Math.Min(margin, (work.Height - height) / 2);
        int top = Math.Min(bottom, work.Y + chromeHeight + margin);
        Int32Rect[] options = [new(right, bottom, width, height), new(left, bottom, width, height),
            new(right, top, width, height), new(left, top, width, height)];
        var chrome = window is { } bounds
            ? new Int32Rect(bounds.X, bounds.Y, bounds.Width, Math.Min(bounds.Height, chromeHeight)) : Int32Rect.Empty;
        foreach (var option in options)
            if ((captured is not { } area || !Overlaps(option, area)) && !Overlaps(option, chrome)) return option;
        return options.FirstOrDefault(option => !Overlaps(option, chrome), options[0]);
    }

    private static bool Overlaps(Int32Rect a, Int32Rect b) => !b.IsEmpty &&
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
}
