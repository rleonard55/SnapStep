using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapStep.Studio;

internal sealed class AnnotationViewport : ScrollViewer
{
    private const double Gutter = 10;
    private readonly Viewbox image;
    private BitmapSource? bitmap;
    private double? zoom;
    private Point? panStart;
    private Point panOffset;
    internal AnnotationSurface Surface { get; }

    internal AnnotationViewport(AnnotationSurface surface)
    {
        Surface = surface;
        HorizontalScrollBarVisibility = VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Focusable = false;
        image = new Viewbox
        {
            Child = surface,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(Gutter)
        };
        Content = new Grid { Children = { image } };
        SizeChanged += (_, _) => ResizeImage();
    }

    internal void SetBackground(BitmapSource source)
    {
        bitmap = source;
        Surface.SetBackground(source);
        ResizeImage();
    }

    internal void SetZoom(double? scale)
    {
        if (scale == zoom) return;
        double x = ImageCenter(HorizontalOffset, ViewportWidth, image.ActualWidth);
        double y = ImageCenter(VerticalOffset, ViewportHeight, image.ActualHeight);
        zoom = scale;
        ResizeImage();
        UpdateLayout();
        ScrollToHorizontalOffset(scale == null ? 0 : x * image.Width + Gutter - ViewportWidth / 2);
        ScrollToVerticalOffset(scale == null ? 0 : y * image.Height + Gutter - ViewportHeight / 2);
    }

    private static double ImageCenter(double offset, double viewport, double length) => length + 2 * Gutter <= viewport || length == 0
        ? .5 : Math.Clamp((offset + viewport / 2 - Gutter) / length, 0, 1);

    private void ResizeImage()
    {
        if (bitmap == null) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        double width = bitmap.PixelWidth / dpi.DpiScaleX;
        double height = bitmap.PixelHeight / dpi.DpiScaleY;
        double fit = Math.Min(Math.Max(0, ActualWidth - 2 * Gutter) / width, Math.Max(0, ActualHeight - 2 * Gutter) / height);
        double scale = zoom ?? fit;
        image.Width = width * scale;
        image.Height = height * scale;
        Surface.SetViewScale(image.Width / Surface.Width);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ResizeImage();
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (e.ChangedButton != MouseButton.Middle &&
            (e.ChangedButton != MouseButton.Left || !Keyboard.IsKeyDown(Key.Space))) return;
        if (Mouse.Captured != null) return;
        Surface.Focus();
        if (CaptureMouse())
        {
            panStart = e.GetPosition(this);
            panOffset = new(HorizontalOffset, VerticalOffset);
            Cursor = Cursors.SizeAll;
        }
        e.Handled = true;
    }

    internal bool CancelPan()
    {
        if (panStart == null) return false;
        ScrollToHorizontalOffset(panOffset.X);
        ScrollToVerticalOffset(panOffset.Y);
        ReleaseMouseCapture();
        return true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Space && Surface.IsKeyboardFocused) e.Handled = true;
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (panStart is not { } start) return;
        var delta = start - e.GetPosition(this);
        ScrollToHorizontalOffset(panOffset.X + delta.X);
        ScrollToVerticalOffset(panOffset.Y + delta.Y);
        e.Handled = true;
    }

    protected override void OnPreviewMouseUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseUp(e);
        if (panStart == null || e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (panStart == null) return;
        panStart = null;
        ClearValue(CursorProperty);
    }
}
