using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;

namespace SnapStep.Studio;

// Vector artwork keeps draft previews sharp and renders the same cover for every export.
internal static class TitleArtwork
{
    private static readonly Rect Bounds = new(0, 0, TitleCard.Frame.Width, TitleCard.Frame.Height);
    private static Color ColorOf(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    private static Brush Ink(string hex) => new SolidColorBrush(ColorOf(hex));

    private static void DrawScreens(DrawingContext dc, Brush aqua, bool screens)
    {
        var thin = new Pen(Ink("#4068C4F8"), 2);
        Point center = new(1290, 460);
        foreach (int radius in new[] { 264, 344, 424 })
            dc.DrawEllipse(null, thin, center, radius, radius);
        dc.DrawEllipse(aqua, null, new(1290, 116), 9, 9);
        dc.DrawEllipse(Ink("#86A4FF"), null, new(1084, 736), 12, 12);

        if (!screens) return;
        // Three offset screens and a click at the end of a curved path.
        dc.PushTransform(new RotateTransform(-9, center.X, center.Y));
        for (int i = 2; i >= 0; i--)
        {
            var box = new Rect(1098 + i * 36, 339 - i * 36, 356, 248);
            dc.DrawRoundedRectangle(Ink(i switch { 0 => "#ECF6FF", 1 => "#77AAFC", _ => "#486BE2" }),
                new Pen(Ink("#A7D9FF"), 2), box, 30, 30);
        }
        foreach (int x in new[] { 1138, 1163, 1188 })
            dc.DrawEllipse(Ink("#8EACD4"), null, new(x, 375), 7, 7);
        dc.DrawRoundedRectangle(Ink("#264AAB"), null, new(1131, 417, 184, 19), 9, 9);
        dc.DrawRoundedRectangle(Ink("#AEC9E8"), null, new(1131, 452, 247, 12), 6, 6);
        dc.DrawRoundedRectangle(Ink("#0D887F"), null, new(1131, 498, 174, 52), 14, 14);
        dc.DrawGeometry(null, new Pen(Brushes.White, 6), Geometry.Parse("M 1199,524 L 1212,537 1235,511"));
        dc.Pop();
        dc.DrawGeometry(null, new Pen(aqua, 4) { DashStyle = new DashStyle([2, 3], 0) },
            Geometry.Parse("M 1610,715 C 1450,817 1293,754 1270,565"));
        dc.DrawGeometry(Ink("#11275C"), new Pen(Brushes.White, 9) { LineJoin = PenLineJoin.Round },
            Geometry.Parse("M 1252,516 L 1278,675 1318,631 1362,688 1396,662 1350,605 1402,586 Z"));
    }

    private static void DrawCustom(DrawingContext dc, TitleDesign style)
    {
        dc.PushTransform(new MatrixTransform(5.6, 0, 0, 5.6, 960, 170));
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, 100, 100)));
        foreach (var (kind, hex, v) in style.Shapes())
        {
            var fill = Ink(hex);
            switch (kind)
            {
                case "circle": dc.DrawEllipse(fill, null, new(v[0], v[1]), v[2], v[2]); break;
                case "rect": dc.DrawRoundedRectangle(fill, null, new(v[0], v[1], v[2], v[3]), 2, 2); break;
                case "line": dc.DrawLine(new Pen(fill, 1.6), new(v[0], v[1]), new(v[2], v[3])); break;
                case "poly":
                    var polygon = new StreamGeometry();
                    using (var g = polygon.Open())
                    {
                        g.BeginFigure(new(v[0], v[1]), true, true);
                        for (int i = 2; i < v.Length; i += 2) g.LineTo(new(v[i], v[i + 1]), true, false);
                    }
                    dc.DrawGeometry(fill, null, polygon);
                    break;
            }
        }
        dc.Pop();
        dc.Pop();
    }

    internal static DrawingImage Draw(string title, string objective, TitleDesign? design = null)
    {
        var art = new DrawingGroup();
        using (var dc = art.Open())
        {
            dc.PushClip(new RectangleGeometry(Bounds));
            var style = design ?? TitleDesign.Default;
            style.Validate();
            var original = style.Background == "Default";
            var stops = original || style.Photo != null ? new[] { "#" + ExportStyle.Navy, "#" + ExportStyle.Blue } : style.Background.Split('|');
            var start = ColorOf(stops[0]);
            var end = ColorOf(stops[^1]);
            dc.DrawRectangle(new LinearGradientBrush(start, end, 14), null, Bounds);
            if (style.Photo != null)
                dc.DrawImage(TitlePhoto.Read(style.Photo), Bounds);
            else if (original)
                dc.DrawEllipse(new RadialGradientBrush(ColorOf("#AE246AF2"), ColorOf("#00246AF2")), null, new(1330, 430), 680, 680);
            // Only darken the text side of photos and mixed-lightness gradients.
            static bool Light(Color c) => c.R * .299 + c.G * .587 + c.B * .114 > 140;
            bool light = Light(start) && Light(end);
            if (style.Photo != null || Light(start) != Light(end))
                dc.DrawRectangle(new LinearGradientBrush(new GradientStopCollection
                {
                    new(ColorOf("#EA091225"), 0), new(ColorOf("#B5091225"), .52), new(Colors.Transparent, .85)
                }, 0), null, Bounds);
            var aqua = original ? ExportStyle.Highlight : Ink(light ? "#123D52" : "#70F3DC");
            if (style.Artwork is "Screens" or "Rings") DrawScreens(dc, aqua, style.Artwork == "Screens");
            else if (style.Artwork != "None") DrawCustom(dc, style);

            FormattedText Fit(string content, double size, double width, double height, Brush brush, string family)
            {
                var text = new FormattedText(content.ReplaceLineEndings(" "), CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, new Typeface(family), size, brush, 1) { MaxTextWidth = width };
                while (text.Height > height && size > 14) text.SetFontSize(size -= 2);
                return text;
            }
            var heading = Fit(title, 94, 795, 310, light ? Ink("#0D1C36") : Brushes.White, original ? ExportStyle.Serif : "Segoe UI Bold");
            var summary = Fit(objective, 43, 765, 288, Ink(light ? "#152947" : "#DBE9FF"), "Segoe UI");
            double y = (Bounds.Height - heading.Height - summary.Height - 130) / 2;
            if (style.Badge.Length > 0)
            {
                dc.DrawRoundedRectangle(aqua, null, new(105, y + 14, 49, 6), 3, 3);
                dc.DrawText(Fit(style.Badge, 26, 700, 45, aqua, "Segoe UI Semibold"), new(174, y));
            }
            else y -= 32;
            dc.DrawText(heading, new(100, y + 64));
            dc.DrawText(summary, new(105, y + 107 + heading.Height));
            dc.Pop();
        }
        var image = new DrawingImage(art);
        image.Freeze();
        return image;
    }

    internal static BitmapSource Render(Step step)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawImage(Draw(step.Title, step.Instruction, step.Design), Bounds);
        var output = new RenderTargetBitmap((int)Bounds.Width, (int)Bounds.Height, 96, 96, PixelFormats.Pbgra32);
        output.Render(visual);
        output.Freeze();
        return output;
    }
}
