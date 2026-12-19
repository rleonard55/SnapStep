using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;

namespace SnapStep.Studio;

// Only the anchors are percentages. Use a single drawing scale for glyphs,
// strokes, badges and editor handles, regardless of the source orientation.
internal readonly record struct AnnotationLayout(double Width, double Height)
{
    internal static AnnotationLayout Fit(double width, double height)
    {
        double unit = Math.Max(width, height) / 900;
        return new(width / unit, height / unit);
    }

    internal Point Coord(Pixel p) => new(p.X * Width / 100, p.Y * Height / 100);
    internal Pixel Percent(Point p) => new((int)Math.Clamp(Math.Round(100 * p.X / Width), 0, 100),
        (int)Math.Clamp(Math.Round(100 * p.Y / Height), 0, 100));

    internal static double Radius(Annotation mark) => 21 * (mark.ScalePercent ?? 100) / 100d;

    internal Rect CaptionBounds(Annotation mark)
    {
        if (mark.Caption.Length == 0) return Rect.Empty;
        double scale = (mark.ScalePercent ?? 100) / 100d;
        double width = Math.Min(Math.Max(1, Width - 6), Math.Clamp(mark.Caption.Length * 10 + 28, 90, 410) * scale);
        var start = Coord(mark.Start);
        double x = Math.Clamp(start.X + (mark.Kind == MarkKind.Number ? 27 * scale : 0), 3, Math.Max(3, Width - 3 - width));
        double y = Math.Clamp(start.Y - (mark.Kind == MarkKind.Text ? 0 : 48 * scale), 3, Math.Max(3, Height - 3 - 40 * scale));
        return new Rect(x, y, width, 40 * scale);
    }
}

// The same drawing is used for the editor, proposals, playback and flattened PNGs.
internal static class SlideImage
{
    private static SolidColorBrush Ink(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    internal static BitmapSource Render(Screenshot design, int width, int height, ImageSource? original, int pixelLimit = 1440)
    {
        design.Validate();
        double scale = Math.Min((double)pixelLimit / Math.Max(width, height), 2);
        int w = Math.Max(1, (int)(width * scale)), h = Math.Max(1, (int)(height * scale));
        var visual = new DrawingVisual();
        using (var pen = visual.RenderOpen())
        {
            var layout = AnnotationLayout.Fit(w, h);
            double unit = w / layout.Width;
            pen.PushTransform(new ScaleTransform(unit, unit));
            var area = new Rect(0, 0, layout.Width, layout.Height);
            pen.PushClip(new RectangleGeometry(area));
            if (design.Kind == ScreenKind.Original)
            {
                if (original != null) pen.DrawImage(original, area);
                else
                {
                    pen.DrawRectangle(Ink("#EEF3F9"), null, area);
                    var grid = new Pen(Ink("#D4DEEB"), 1);
                    for (int x = 75; x < layout.Width; x += 75) pen.DrawLine(grid, new(x, 0), new(x, layout.Height));
                    for (int y = 75; y < layout.Height; y += 75) pen.DrawLine(grid, new(0, y), new(layout.Width, y));
                    Write(pen, "Pointer map   /   No saved image", 18, 16, 16, Ink("#54647B"), layout.Width - 36);
                }
            }
            else
            {
                // The synthetic form has its own fixed template. Preserve the
                // locations of its fields underneath existing covers and arrows.
                pen.PushTransform(new ScaleTransform(layout.Width / 900, layout.Height / 560));
                DrawTrainingScreen(pen, design);
                pen.Pop();
            }
            foreach (var mark in design.Marks.OrderBy(a => a.Slot)) DrawMark(pen, mark, layout);
            pen.Pop();
            pen.Pop();
        }
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static void Write(DrawingContext dc, string text, double x, double y, double size, Brush ink, double max, int lines = 1)
    {
        var type = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, type, size, ink, 1)
        {
            MaxTextWidth = Math.Max(1, max), MaxLineCount = lines, Trimming = TextTrimming.CharacterEllipsis
        };
        dc.DrawText(label, new(x, y));
    }

    private static void DrawTrainingScreen(DrawingContext dc, Screenshot s)
    {
        var ink = Ink("#12263E");
        var muted = Ink("#536883");
        var line = new Pen(Ink("#CBD7E7"), 1.5);
        dc.DrawRectangle(Ink("#F1F5FA"), null, new(0, 0, 900, 560));
        dc.DrawRectangle(ink, null, new(0, 0, 900, 66));
        Write(dc, "Training workspace", 34, 18, 20, Brushes.White, 530);
        Write(dc, "ILLUSTRATION", 724, 23, 14, Ink("#B6D8FF"), 154);
        dc.DrawRoundedRectangle(Brushes.White, line, new(58, 108, 784, 388), 12, 12);
        Write(dc, s.Title, 96, 143, 29, ink, 699);
        dc.DrawLine(line, new(96, 207), new(804, 207));
        switch (s.Kind)
        {
            case ScreenKind.Confirmation:
                dc.DrawEllipse(Ink("#D9F6E8"), null, new(128, 292), 32, 32);
                dc.DrawGeometry(null, new Pen(Ink("#14724A"), 5), Geometry.Parse("M114 291 L125 302 L143 282"));
                Write(dc, s.Field, 184, 253, 23, ink, 595);
                Write(dc, s.Value, 184, 295, 19, muted, 590, 3);
                break;
            case ScreenKind.List:
                dc.DrawRectangle(Ink("#E5EEF9"), line, new(96, 242, 708, 54));
                Write(dc, s.Field, 118, 255, 18, muted, 656);
                dc.DrawRectangle(Brushes.White, line, new(96, 296, 708, 72));
                Write(dc, s.Value, 118, 315, 20, ink, 656);
                break;
            default:
                Write(dc, s.Field, 98, 243, 19, muted, 680);
                dc.DrawRoundedRectangle(Brushes.White, new Pen(Ink("#3079C6"), 2), new(96, 285, 708, 64), 7, 7);
                Write(dc, s.Value, 114, 302, 21, ink, 666);
                break;
        }
        if (s.Button.Length == 0) return;
        dc.DrawRoundedRectangle(Ink("#065DB1"), null, new(572, 402, 232, 54), 8, 8);
        Write(dc, s.Button, 594, 415, 18, Brushes.White, 190);
    }

    internal static SolidColorBrush MarkInk(MarkColor color) => Ink(color switch { MarkColor.Red => "#C33236", MarkColor.Gold => "#926000",
        MarkColor.Violet => "#733BC1", _ => "#075EBC" });

    internal static void DrawMark(DrawingContext dc, Annotation mark, AnnotationLayout layout)
    {
        var color = MarkInk(mark.Color);
        var pen = new Pen(color, 4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var a = layout.Coord(mark.Start);
        var b = layout.Coord(mark.End);
        double scale = (mark.ScalePercent ?? 100) / 100d;
        var box = new Rect(a, b);
        switch (mark.Kind)
        {
            case MarkKind.Cover:
                dc.DrawRectangle(Ink("#192939"), null, box);
                break;
            case MarkKind.Highlight:
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(65, color.Color.R, color.Color.G, color.Color.B)),
                    new Pen(color, 2), box, 5, 5);
                break;
            case MarkKind.Outline: dc.DrawRoundedRectangle(null, pen, box, 6, 6); break;
            case MarkKind.Underline: dc.DrawLine(pen, new(box.Left, box.Bottom), new(box.Right, box.Bottom)); break;
            case MarkKind.Number:
                double radius = AnnotationLayout.Radius(mark);
                dc.DrawEllipse(color, new Pen(Brushes.White, 3), a, radius, radius);
                Write(dc, mark.Slot.ToString(CultureInfo.InvariantCulture), a.X - 6 * scale, a.Y - 14 * scale, 20 * scale, Brushes.White, 26 * scale);
                break;
            case MarkKind.Arrow:
                var v = a - b;
                v.Normalize();
                var n = new Vector(-v.Y, v.X);
                dc.DrawLine(new Pen(Brushes.White, 8), a, b);
                dc.DrawLine(pen, a, b);
                dc.DrawLine(pen, b, b + v * 22 + n * 11);
                dc.DrawLine(pen, b, b + v * 22 - n * 11);
                break;
        }
        if (string.IsNullOrEmpty(mark.Caption)) return;
        var caption = layout.CaptionBounds(mark);
        dc.DrawRoundedRectangle(color, new Pen(Brushes.White, 1), caption, 6, 6);
        Write(dc, mark.Caption, caption.X + 12 * scale, caption.Y + 7 * scale, 17 * scale, Brushes.White, caption.Width - 22 * scale);
    }
}
