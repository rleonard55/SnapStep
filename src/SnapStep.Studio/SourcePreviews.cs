using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SnapStep.Studio;

internal static class SourcePreviews
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Box { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Thumbnail
    {
        public uint Flags;
        public Box Destination, Source;
        public byte Opacity;
        public int Visible, ClientOnly;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out NativeSize size);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(nint thumbnail, ref Thumbnail properties);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(nint thumbnail);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    // Let DWM paint the visible tiles directly. No unselected window pixels enter a recording.
    internal static void Attach(Window dialog, Border host, WindowTarget source)
    {
        nint thumbnail = 0;
        NativeSize size = default;
        void Position()
        {
            if (thumbnail == 0 || size.Width <= 0 || size.Height <= 0 || !host.IsVisible) return;
            var dpi = VisualTreeHelper.GetDpi(host);
            var offset = host.TranslatePoint(new Point(), dialog);
            double scale = Math.Min(host.ActualWidth * dpi.DpiScaleX / size.Width, host.ActualHeight * dpi.DpiScaleY / size.Height);
            int width = (int)(size.Width * scale), height = (int)(size.Height * scale);
            int left = (int)((offset.X + host.ActualWidth / 2) * dpi.DpiScaleX - width / 2.0);
            int top = (int)((offset.Y + host.ActualHeight / 2) * dpi.DpiScaleY - height / 2.0);
            var info = new Thumbnail
            {
                Flags = 1 | 8, Visible = source.Alive && width > 0 && height > 0 ? 1 : 0,
                Destination = new Box { Left = left, Top = top, Right = left + width, Bottom = top + height }
            };
            if (DwmUpdateThumbnailProperties(thumbnail, ref info) == 0 && info.Visible != 0) host.Child = null;
        }
        void Layout(object? sender, EventArgs args) => Position();
        host.Loaded += (_, _) =>
        {
            if (source.Alive && DwmRegisterThumbnail(new WindowInteropHelper(dialog).Handle, source.Handle, out thumbnail) == 0 &&
                DwmQueryThumbnailSourceSize(thumbnail, out size) == 0)
            {
                Position();
                host.LayoutUpdated += Layout;
            }
        };
        host.Unloaded += (_, _) =>
        {
            host.LayoutUpdated -= Layout;
            if (thumbnail != 0) DwmUnregisterThumbnail(thumbnail);
            thumbnail = 0;
        };
    }

    internal static CaptureArea? DrawRegion(Window owner, CaptureDisplay display)
    {
        if (!display.Current) return null;
        var canvas = new Canvas { Background = new SolidColorBrush(Color.FromArgb(70, 0, 10, 27)), Cursor = Cursors.Cross };
        var overlay = new Window
        {
            Owner = owner, Title = "Select a region", WindowStyle = WindowStyle.None, AllowsTransparency = true,
            ResizeMode = ResizeMode.NoResize, Topmost = true, ShowInTaskbar = false,
            Background = Brushes.Transparent, Content = canvas, WindowStartupLocation = WindowStartupLocation.Manual
        };
        var box = new Rectangle { Stroke = Brushes.DeepSkyBlue, StrokeThickness = 3, Fill = new SolidColorBrush(Color.FromArgb(35, 80, 190, 250)) };
        var hint = new TextBlock { Text = "Drag to select a region    ·    Esc to cancel", Background = Brushes.Black,
            Foreground = Brushes.White, FontSize = 16, Padding = new(14, 9, 14, 9) };
        Canvas.SetLeft(hint, 18);
        Canvas.SetTop(hint, 18);
        canvas.Children.Add(box);
        canvas.Children.Add(hint);
        var b = display.Bounds;
        void FitScreen(object? sender, EventArgs e)
        {
            if (!SetWindowPos(new WindowInteropHelper(overlay).Handle, -1, b.X, b.Y, b.Width, b.Height, 0x0040))
                overlay.Dispatcher.InvokeAsync(overlay.Close);
        }
        overlay.SourceInitialized += FitScreen;
        overlay.Loaded += (sender, e) => FitScreen(sender, e);
        Point? anchor = null;
        CaptureArea? selected = null;
        overlay.KeyDown += (_, e) => { if (e.Key == Key.Escape) overlay.Close(); };
        canvas.MouseRightButtonDown += (_, _) => overlay.Close();
        canvas.MouseLeftButtonDown += (_, e) =>
        {
            if (canvas.CaptureMouse()) anchor = e.GetPosition(canvas);
        };
        canvas.LostMouseCapture += (_, _) => anchor = null;
        Int32Rect Measure(Point from, Point to)
        {
            var start = canvas.PointToScreen(from);
            var end = canvas.PointToScreen(to);
            return CaptureArea.Selection(b, new(start.X - b.X, start.Y - b.Y), new(end.X - b.X, end.Y - b.Y));
        }
        canvas.MouseMove += (_, e) =>
        {
            if (anchor is not { } from) return;
            var to = e.GetPosition(canvas);
            var rect = Measure(from, to);
            Canvas.SetLeft(box, Math.Min(from.X, to.X));
            Canvas.SetTop(box, Math.Min(from.Y, to.Y));
            box.Width = Math.Abs(from.X - to.X);
            box.Height = Math.Abs(from.Y - to.Y);
            hint.Text = $"{rect.Width} × {rect.Height} px    ·    Esc to cancel";
        };
        canvas.MouseLeftButtonUp += (_, e) =>
        {
            if (anchor is not { } from) return;
            var rect = Measure(from, e.GetPosition(canvas));
            anchor = null;
            canvas.ReleaseMouseCapture();
            if (rect.Width < 16 || rect.Height < 16 || rect == display.Bounds)
            {
                hint.Text = "Choose a smaller area, at least 16 × 16 pixels. Esc cancels.";
                return;
            }
            if (display.Current) selected = new CaptureArea(display, rect);
            overlay.Close();
        };
        overlay.ShowDialog();
        return selected;
    }
}
