using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

[Collection("DesktopInput")]
public sealed class WindowCaptureTests(SyntheticDesktop desktop)
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);
    private delegate bool WindowVisitor(nint window, nint data);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, WindowVisitor visit, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int capacity);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out NativeRect bounds);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern nint WindowFromPhysicalPoint(NativePoint point);

    private static List<nint> OutlineWindows()
    {
        var windows = new List<nint>();
        EnumThreadWindows(GetCurrentThreadId(), (handle, _) =>
        {
            var name = new StringBuilder(64);
            GetWindowText(handle, name, name.Capacity);
            if (name.ToString() == "SnapStep region outline") windows.Add(handle);
            return true;
        }, 0);
        return windows;
    }

    [Theory]
    [InlineData(0, false, 1308, 916)]
    [InlineData(-1920, false, -612, 916)]
    [InlineData(0, true, 12, 916)]
    public void BarPlacementKeepsTheCaptionClearAndAvoidsTheSelectedArea(int origin, bool bottomRightRegion,
        int expectedX, int expectedY)
    {
        var work = new Int32Rect(origin, 0, 1900, 1040);
        var lowerRight = new Int32Rect(origin + 1100, 750, 800, 290);
        Assert.Equal(new Int32Rect(expectedX, expectedY, 580, 112),
            RecordingBarPlacement.Choose(work, 580, 112, 12, 56, bottomRightRegion ? lowerRight : work,
                bottomRightRegion ? null : work));
    }

    [Fact, Trait("Category", "Desktop")]
    public Task FloatingBarLeavesTheMaximizedCaptionAreaClickable() => desktop.Run(async (window, target) =>
    {
        var state = window.WindowState;
        var style = window.WindowStyle;
        var resize = window.ResizeMode;
        window.WindowStyle = WindowStyle.SingleBorderWindow;
        window.ResizeMode = ResizeMode.CanResize;
        window.WindowState = WindowState.Maximized;
        try
        {
            await Task.Delay(200);
            var frame = Assert.IsType<Int32Rect>(target.VisibleFrame);
            var close = new NativePoint(frame.X + frame.Width - 25, frame.Y + 18);
            var bar = new RecordingBar(target, new(false, false, false)) { ShowActivated = false };
            bar.PlaceOnTargetDisplay();
            bar.Show();
            try
            {
                await Task.Delay(200);
                Assert.True(GetWindowRect(new System.Windows.Interop.WindowInteropHelper(bar).Handle, out var bounds));
                Assert.True(bounds.Top > frame.Y + frame.Height / 2, $"Expected the bar along the lower edge of {frame}, got {bounds.Left},{bounds.Top}.");
                Assert.Equal(target.Handle, WindowFromPhysicalPoint(close));
            }
            finally { bar.Close(); }
        }
        finally
        {
            window.WindowState = state;
            window.ResizeMode = resize;
            window.WindowStyle = style;
        }
    });

    [Fact, Trait("Category", "Desktop")]
    public Task RegionOutlineUsesPhysicalBoundsAndLetsPointerReachTheSyntheticWindow() => desktop.Run(async (window, target) =>
    {
        Assert.True(target.InFocus, "The synthetic window did not receive focus.");
        var point = window.PointToScreen(new Point(50, 50));
        var display = Assert.Single(CaptureDisplay.Available(), screen =>
            new Rect(screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height).Contains(point));
        var area = new CaptureArea(display, new((int)point.X, (int)point.Y, 96, 80));
        var expected = RegionOutline.BorderBounds(area).ToHashSet();
        var hit = new NativePoint(area.Bounds.X + 5, area.Bounds.Y - 2);
        Assert.Equal(target.Handle, WindowFromPhysicalPoint(hit));

        using (var outline = RegionOutline.TryShow(area))
        {
            Assert.NotNull(outline);
            await Task.Delay(100);
            Assert.True(target.InFocus);
            var handles = OutlineWindows();
            Assert.Equal(4, handles.Count);
            foreach (nint handle in handles)
            {
                Assert.True(IsWindowVisible(handle));
                Assert.True(GetWindowRect(handle, out var box));
                Assert.True(expected.Remove(new(box.Left, box.Top, box.Right - box.Left, box.Bottom - box.Top)));
            }
            Assert.Equal(target.Handle, WindowFromPhysicalPoint(hit));
        }
        Assert.Empty(OutlineWindows());
    });

    // Interactive qualification uses only our own synthetic window and never the desktop.
    [Fact, Trait("Category", "Desktop")]
    public Task RecordingRecoversFromTransientScreenshotStartupFailure() => desktop.Run(async (window, target) =>
    {
        window.Background = Brushes.DodgerBlue;
        window.Content = new System.Windows.Controls.TextBlock { Text = "Screenshot retry test" };
        int attempts = 0;
        var bar = new RecordingBar(target, new(true, false, false), createCapture: source =>
        {
            Assert.Equal(target.Handle, source.Handle);
            if (++attempts == 1) throw new InvalidOperationException("Synthetic graphics startup error.");
            return new WindowImages(source);
        }) { ShowActivated = false, Left = 20 };
        bar.Show();
        try
        {
            for (int i = 0; i < 70 && attempts < 2; i++) await Task.Delay(50);
            Assert.Equal(2, attempts);
            await Task.Delay(300);
            var screen = window.PointToScreen(new Point(70, 55));
            var frame = target.KeyboardPoint(bar.ElapsedMilliseconds, Gesture.TypeText, null, new Rect(screen, new Size(1, 1)));
            Assert.NotNull(frame);
            var pointer = new PointerSample(frame.Milliseconds, frame.X, frame.Y, frame.Width, frame.Height, false, false, frame.Dpi);
            bar.ObservePointer(pointer, screen, target);
            bar.ObservePointer(pointer with { Left = true }, screen, target);
            bar.ObservePointer(pointer, screen, target);
            for (int i = 0; i < 70 && bar.Images.Count == 0; i++) await Task.Delay(50);
            Assert.Contains(0, bar.Images.Keys);
        }
        finally { bar.Close(); }
        var recording = await bar.FinishAsync();
        Assert.Equal(Gesture.Click, recording.Events[0].Gesture);
    });

    [Fact]
    [Trait("Category", "Desktop")]
    public Task CaptureOnlySyntheticWindowAndCheckSavedFrame() => desktop.Run(async (window, target) =>
    {
        window.Background = Brushes.DodgerBlue;
        window.Content = new System.Windows.Controls.TextBlock
        {
            Text = "SnapStep  •  Window test", Foreground = Brushes.White, FontSize = 18, Margin = new(16)
        };
        await Task.Delay(250);
        Assert.True(target.InFocus, "The synthetic window did not receive focus.");
        var dpi = VisualTreeHelper.GetDpi(window);
        int width = (int)Math.Round(window.ActualWidth * dpi.DpiScaleX);
        int height = (int)Math.Round(window.ActualHeight * dpi.DpiScaleY);
        using var capture = new WindowImages(target);
        byte[]? bytes = null;
        for (int i = 0; i < 14 && bytes == null; i++)
        {
            await Task.Delay(100);
            Assert.True(target.InFocus);
            capture.Update();
            bytes = await capture.TakeAsync(width, height);
        }
        Assert.NotNull(bytes);
        Assert.Same(bytes, await capture.TakeAsync(width, height));
        capture.DiscardFrame();
        Assert.Null(await capture.TakeAsync(width, height));
        using var stream = new MemoryStream(bytes);
        var decoder = new JpegBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        Assert.Equal(width, frame.PixelWidth);
        Assert.Equal(height, frame.PixelHeight);
        var rgb = new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0);
        var color = new byte[3];
        rgb.CopyPixels(new Int32Rect(width / 2, height / 2, 1, 1), color, 3, 0);
        Assert.True(color[0] > 215 && color[1] > 90 && color[2] < 90, "Unexpected synthetic image color.");
        var directory = Directory.CreateTempSubdirectory("SnapStep_wgc_");
        try
        {
            using var profile = new LocalProfile(directory.FullName);
            var recording = Recording.Create([new Observation(20, Gesture.Click, 50, 50, 50, 50, width, height, 96)]);
            profile.SaveRecording(recording, new() { [0] = bytes });
            Assert.Equal(bytes, profile.OpenRecording(recording.Id).Images[0]);
        }
        finally { directory.Delete(true); }
    });
}
