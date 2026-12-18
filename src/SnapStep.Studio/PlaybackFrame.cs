using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapStep.Studio;

internal static class PlaybackFrame
{
    // Keep the image, target and card in the same layout coordinates and scale them together.
    private const int Width = 1920, Height = 1080;
    private const double Margin = 24, Gap = 84;

    internal static Rect Place(Point? focus, Size card, string side, Point? destination = null, Rect? outline = null)
    {
        double w = card.Width, h = card.Height;
        if (focus is not Point p)
            return new((Width - w) / 2, Height - Margin - h, w, h);

        double x = Math.Clamp(p.X - w / 2, Margin, Width - Margin - w);
        double y = Math.Clamp(p.Y - h / 2, Margin, Height - Margin - h);
        var available = new Rect(Margin, Margin, Width - 2 * Margin, Height - 2 * Margin);
        // A long card at the center needs a smaller gutter to fit wholly on one side.
        double gap = Math.Min(Gap, Math.Max(available.Width / 2 - w, available.Height / 2 - h));
        var area = outline ?? new Rect(p, p);
        double clearance = outline == null ? gap : 24;
        var positions = new (string Side, Rect Box)[]
        {
            ("left", new(area.Left - clearance - w, y, w, h)),
            ("right", new(area.Right + clearance, y, w, h)),
            ("below", new(x, area.Bottom + clearance, w, h)),
            ("above", new(x, area.Top - clearance - h, w, h))
        };
        if (outline != null && !positions.Any(item => available.Contains(item.Box)))
            return Place(p, card, side, destination);
        return positions.Where(item => available.Contains(item.Box))
            .OrderBy(item => destination is Point end && (p - end).Length > 1 && Rect.Inflate(item.Box, Gap, Gap).Contains(end))
            .ThenByDescending(item => item.Side == side).First().Box;
    }

    internal static BitmapSource Render(TutorialPage page, VideoPreset? preset = null, string? typed = null,
        CameraPose? pose = null, BitmapSource? source = null, double intensity = FocusOutline.Rest,
        double? replayTime = null, double click = 0)
    {
        preset ??= VideoPreset.Default;
        var image = source ?? DocumentExport.Decode(page.Image);
        double scale = Math.Min((double)Width / image.PixelWidth, (double)Height / image.PixelHeight);
        double w = scale * image.PixelWidth, h = scale * image.PixelHeight;
        var original = new Rect((Width - w) / 2, (Height - h) / 2, w, h);
        var box = pose?.View(original) ?? original;
        w = box.Width;
        h = box.Height;
        Point? Position(double[]? xy) => xy == null ? null : new Point(box.X + xy[0] * w, box.Y + xy[1] * h);
        var end = Position(page.Route.LastOrDefault());
        var focus = Position(page.Focus) ?? end;
        Rect? outline = page.Outline is { } area ? FocusOutline.Project(box, area) :
            focus is Point target ? FocusOutline.Area(box, target, page.TypingSize) : null;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform((double)preset.Width / Width, (double)preset.Height / Height));
            dc.DrawRectangle(ExportStyle.Ink, null, new Rect(0, 0, Width, Height));
            dc.DrawImage(image, box);
            if (focus is Point field && page.TypingSize is { } size)
            {
                var rect = TypingPlayback.Field(box, field, size);
                double font = Math.Clamp(rect.Height * .57, 1, 42);
                double inset = Math.Min(rect.Width * .1, font * .45);
                dc.PushClip(new RectangleGeometry(rect));
                dc.DrawRoundedRectangle(Brushes.White, new Pen(ExportStyle.Accent, Math.Min(6, font * .23)),
                    rect, font / 5, font / 5);
                var value = new FormattedText((typed ?? page.Input).ReplaceLineEndings(" "), CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, new Typeface("Consolas"), font, ExportStyle.Ink, 1);
                var right = rect.Right - inset - value.WidthIncludingTrailingWhitespace;
                dc.DrawText(value, new Point(TypingPlayback.AlignRight(page.Input) ? right : Math.Min(rect.Left + inset, right),
                    rect.Y + (rect.Height - value.Height) / 2));
                dc.Pop();
                page = page with { Input = "", Placement = field.Y < Height / 2 ? "below" : "above" };
                end = null;
            }
            else if (focus is Point point)
            {
                if (end is Point destination && (point - destination).Length > 55)
                {
                    dc.DrawLine(new Pen(Brushes.White, 7), point, destination);
                    dc.DrawLine(new Pen(ExportStyle.Accent, 4), point, destination);
                    dc.DrawEllipse(ExportStyle.Accent, new Pen(Brushes.White, 3), destination, 10, 10);
                }
            }
            if (outline is Rect bounds)
            {
                bool ring = page.TypingSize == null && focus.HasValue;
                var glow = ring ? FocusOutline.Circle(focus!.Value, 2 * (1 + FocusOutline.ClickScale * click)) : bounds;
                outline = ring ? Rect.Union(bounds, FocusOutline.Circle(focus!.Value, 2)) : bounds;
                dc.PushOpacity(FocusOutline.WithClick(intensity, click));
                FocusOutline.Draw(dc, glow, 2, ring);
                dc.Pop();
            }
            if (replayTime is double time && page.TypingSize == null && page.Route.Length > 0)
            {
                double t = page.Action == "Drag" && time >= page.InputStart ? 1 : Math.Clamp(time / page.Seconds, 0, 1);
                double index = t * (page.Route.Length - 1);
                var left = Position(page.Route[(int)Math.Floor(index)])!.Value;
                var right = Position(page.Route[(int)Math.Ceiling(index)])!.Value;
                var cursor = left + (right - left) * (index - Math.Floor(index));
                if (page.Action is not ("Click" or "Right-click" or "Double-click") ||
                    time < page.InputStart + ActionSounds.RippleSeconds * (page.Action == "Double-click" ? 2 : 1))
                {
                    dc.PushTransform(new TranslateTransform(cursor.X, cursor.Y));
                    dc.DrawGeometry(ExportStyle.Ink, new Pen(Brushes.White, 3), Geometry.Parse("M1 1 L2 36 L12 28 L19 43 L27 39 L20 24 L32 23 Z"));
                    dc.Pop();
                }
            }
            if (page.Direction.Length > 0 || page.Cue.Length > 0)
                DrawCard(dc, page, focus, end, outline);
            dc.Pop();
        }
        var output = new RenderTargetBitmap(preset.Width, preset.Height, 96, 96, PixelFormats.Pbgra32);
        output.Render(visual);
        output.Freeze();
        return output;
    }

    private static void DrawCard(DrawingContext dc, TutorialPage page, Point? focus, Point? destination, Rect? outline)
    {
        var face = new Typeface(ExportStyle.Strong);
        double size = 34, max = 592;
        FormattedText Text(string value, Brush brush) => new(value, CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, face, size, brush, 1) { MaxTextWidth = max };
        FormattedText instruction, cue;
        double height;
        do
        {
            instruction = Text(page.Direction.ReplaceLineEndings(" "), ExportStyle.Ink);
            cue = Text(page.Cue.ReplaceLineEndings(" "), ExportStyle.Accent);
            height = instruction.Height + (page.Cue.Length > 0 ? 9 + cue.Height : 0) + 36;
            // Keep enough room for an entire card on either side of a centered target.
            if (height <= 456) break;
            max = 820;
            size -= 2;
            if (size < 14) throw new System.IO.InvalidDataException("Shorten the directions or typing example for video.");
        } while (true);

        double width = Math.Ceiling(Math.Max(instruction.Width, cue.Width)) + 52;
        var card = Place(focus, new Size(width, height), page.Placement, destination, outline);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)), null,
            new Rect(card.X, card.Y + 5, width, height), 12, 12);
        dc.DrawRoundedRectangle(ExportStyle.Background, new Pen(ExportStyle.Divider, 2), card, 12, 12);
        dc.PushClip(new RectangleGeometry(card, 12, 12));
        dc.DrawRectangle(ExportStyle.Accent, null, new Rect(card.X, card.Y, 8, height));
        dc.Pop();
        dc.DrawText(instruction, new Point(card.X + 26, card.Y + 18));
        if (page.Cue.Length > 0)
            dc.DrawText(cue, new Point(card.X + 26, card.Y + 27 + instruction.Height));
    }
}
