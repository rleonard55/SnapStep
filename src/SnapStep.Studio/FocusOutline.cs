using System.Windows;
using System.Windows.Media;
using SnapStep.Core;

namespace SnapStep.Studio;

// Playback decoration only. The editor keeps its precise, draggable target.
internal sealed class FocusOutline : FrameworkElement
{
    internal bool Ring { get; set; }
    internal const double Radius = 20;
    internal static Rect Circle(Point center, double unit = 1) =>
        new(center.X - Radius * unit, center.Y - Radius * unit, 2 * Radius * unit, 2 * Radius * unit);

    internal const double Period = 2.5;
    internal const double Rest = .55, Amplitude = .24;
    internal static double Intensity(double seconds) =>
        Rest + Amplitude * Math.Sin(2 * Math.PI * seconds / Period);

    internal const double ClickDuration = .24, DoubleClickGap = .21, ClickScale = .10, ClickOpacity = .45;

    internal static int ClickCount(string action) => action switch
    {
        "Click" or "Right-click" => 1,
        "Double-click" => 2,
        _ => 0
    };

    internal static double ClickStrength(int clicks, double elapsed)
    {
        if (clicks == 0 || elapsed < 0) return 0;
        if (clicks == 2 && elapsed >= DoubleClickGap) elapsed -= DoubleClickGap;
        return Math.Max(0, 1 - elapsed / ClickDuration);
    }

    internal static double WithClick(double intensity, double strength) =>
        intensity + (1 - intensity) * ClickOpacity * strength;

    internal static Rect? Measured(Observation frame, Demonstration demo)
    {
        if (frame.ControlBounds is not { } b || demo.Action is not
            (Gesture.Click or Gesture.DoubleClick or Gesture.RightClick or Gesture.Drag)) return null;
        var box = new Rect(b.X, b.Y, b.Width, b.Height);
        return demo.Target.X >= box.Left && demo.Target.X < box.Right &&
            demo.Target.Y >= box.Top && demo.Target.Y < box.Bottom ? box : null;
    }

    internal static Rect Project(Rect image, double[] outline) =>
        new(image.X + outline[0] * image.Width, image.Y + outline[1] * image.Height,
            image.Width * outline[2], image.Height * outline[3]);

    // Older clicks have only a point. For typing, outline the field with a small gutter.
    internal static Rect Area(Rect image, Point target, double[]? field)
    {
        var unit = Math.Min(image.Width / 900, image.Height / 560);
        if (field != null)
            return Rect.Inflate(TypingPlayback.Field(image, target, field), 3 * unit, 3 * unit);
        double w = 56 * unit, h = 26 * unit;
        return new Rect(image.X + Math.Clamp(target.X - image.X - w / 2, 0, image.Width - w),
            image.Y + Math.Clamp(target.Y - image.Y - h / 2, 0, image.Height - h), w, h);
    }

    internal static void Draw(DrawingContext dc, Rect area, double unit, bool ring = false)
    {
        double radius = ring ? area.Width / 2 : Math.Min(6 * unit, area.Height / 4);
        // Build the halo outside the stroke. No fill or blur crosses the target text.
        for (int i = 1; i <= 8; i++)
        {
            double spread = i * unit;
            dc.PushOpacity(.16 * (9 - i) / 8);
            dc.DrawRoundedRectangle(null, new Pen(ExportStyle.Highlight, 1.6 * unit),
                Rect.Inflate(area, spread, spread), radius + spread, radius + spread);
            dc.Pop();
        }
        dc.DrawRoundedRectangle(null, new Pen(Brushes.White, 3.6 * unit), area, radius, radius);
        dc.DrawRoundedRectangle(null, new Pen(ExportStyle.Accent, 2 * unit), area, radius, radius);
    }

    protected override void OnRender(DrawingContext dc) => Draw(dc, new Rect(RenderSize), 1, Ring);
}
