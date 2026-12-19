using System.Collections.Immutable;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SnapStep.Core;

namespace SnapStep.Studio;

public sealed class StepScrubber : Slider
{
    internal record Span(int Number, Step Step, double Start, double End);
    internal sealed record Card(string Action, Brush Accent, Drawing? Icon, ImageSource? Thumbnail, Point? Focus);
    internal IReadOnlyList<Span> Segments { get; private set; } = [];
    // Seconds can change as narration completes. Keep the original boundaries
    // (fractions of the track) until a new playback plan is requested.
    internal IReadOnlyList<double> Boundaries { get; private set; } = [];
    private bool dragging;
    private Span? paintedSegment;
    private ImmutableArray<Step> cardSteps;
    private readonly Dictionary<Step, Card> cards = new(ReferenceEqualityComparer.Instance);
    internal Func<Step, Card>? DescribeStep { get; set; }
    internal Action<double, double>? PreviewStep { get; set; }
    internal Action? HidePreview { get; set; }

    internal void ResetCards()
    {
        cards.Clear();
        InvalidateVisual();
    }

    internal Span? SegmentAt(double time) =>
        Segments.FirstOrDefault(span => time < span.End) ?? Segments.LastOrDefault();

    public static readonly DependencyProperty IndicatorProperty = DependencyProperty.Register(
        nameof(Indicator), typeof(double), typeof(StepScrubber), new PropertyMetadata(0d));
    public double Indicator => (double)GetValue(IndicatorProperty);
    private int anchorStep = -1;
    private double anchorTime, anchorPosition;

    // Map in both directions through the same points. The current thumb is an
    // extra point inside its step so a timing correction cannot jump it.
    private double Map(double value, bool toTime)
    {
        if (Segments.Count == 0) return 0;
        int i = 0;
        while (i < Segments.Count - 1 && value >= (toTime ? Boundaries[i + 1] : Segments[i].End)) i++;
        double start = Segments[i].Start, end = Segments[i].End;
        double left = Boundaries[i], right = Boundaries[i + 1];
        if (i == anchorStep)
        {
            if (value < (toTime ? anchorPosition : anchorTime))
                (end, right) = (anchorTime, anchorPosition);
            else
                (start, left) = (anchorTime, anchorPosition);
        }
        return toTime
            ? start + (value - left) / (right - left) * (end - start)
            : left + (value - start) / (end - start) * (right - left);
    }

    internal void SetSteps(ImmutableArray<Step> steps, Func<Step, double>? duration = null, bool preserve = false)
    {
        if (cardSteps != steps)
        {
            cardSteps = steps;
            var visible = new HashSet<Step>(steps.Where(step => !step.Hidden), ReferenceEqualityComparer.Instance);
            foreach (var step in cards.Keys.Where(step => !visible.Contains(step)).ToArray())
                cards.Remove(step);
        }
        var spans = new List<Span>();
        double start = 0;
        for (int i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            if (step.Hidden) continue;
            // A revised forecast applies only to the current and remaining steps.
            double end = preserve && spans.Count < Segments.Count && Segments[spans.Count].End <= Value
                ? Segments[spans.Count].End : start + (duration?.Invoke(step) ?? step.Seconds);
            spans.Add(new(i + 1, step, start, end));
            start = end;
        }
        anchorStep = -1;
        if (!preserve || Boundaries.Count != spans.Count + 1)
            Boundaries = [0d, .. spans.Select(s => s.End / start)];
        else if (Maximum > 0)
        {
            anchorTime = Value;
            anchorPosition = Indicator / Maximum;
            int i = spans.FindIndex(s => s.Start < anchorTime && anchorTime < s.End);
            if (i >= 0 && Boundaries[i] < anchorPosition && anchorPosition < Boundaries[i + 1]) anchorStep = i;
        }
        Segments = spans;
        Maximum = start;
        SetValue(IndicatorProperty, Map(Value, false) * Maximum);
        InvalidateVisual();
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        SetValue(IndicatorProperty, Map(Value, false) * Maximum);
        if (!ReferenceEquals(paintedSegment, SegmentAt(Value))) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (Maximum <= 0 || ActualWidth <= 16 || ActualHeight <= 12) return;
        paintedSegment = SegmentAt(Value);
        var track = ActualWidth - 16;
        Brush Color(string key) => (Brush)FindResource(key);
        var scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var type = new Typeface("Segoe UI Semibold");
        FormattedText Label(string value, Brush ink, double max, double size = 12) => new(
            value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, type, size, ink, scale)
            { MaxTextWidth = max, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        for (int i = 0; i < Segments.Count; i++)
        {
            var segment = Segments[i];
            double x = 8 + Boundaries[i] * track;
            double width = (Boundaries[i + 1] - Boundaries[i]) * track;
            bool active = ReferenceEquals(segment, paintedSegment);
            var area = new Rect(x + Math.Min(1.5, width * .12), 6, width - Math.Min(3, width * .24), ActualHeight - 12);
            dc.DrawRoundedRectangle(Color(active ? "Tint" : "TileFill"), null, area, 6, 6);
            if (active)
                dc.DrawRoundedRectangle(Color("AccentFill"), null, new Rect(area.X, area.Bottom - 3, area.Width, 3), 1.5, 1.5);
            if (area.Width < 24 || area.Height < 18) continue;
            if (area.Width < 58 || area.Height < 68 || DescribeStep == null)
            {
                var number = Label($"{segment.Number:00}", Color("Ink"), area.Width);
                dc.DrawText(number, new(area.X + (area.Width - number.Width) / 2, area.Y + (area.Height - number.Height) / 2));
                continue;
            }
            if (!cards.TryGetValue(segment.Step, out var card))
                cards[segment.Step] = card = DescribeStep(segment.Step);

            var imageArea = new Rect(area.X + 5, area.Y + 5, area.Width - 10, area.Height - 42);
            dc.DrawRoundedRectangle(Color("Canvas"), null, imageArea, 4, 4);
            dc.PushClip(new RectangleGeometry(imageArea, 4, 4));
            if (card.Thumbnail is { Width: > 0, Height: > 0 } image)
                DrawThumbnail(dc, image, imageArea, segment.Step.IsTitleCard, card.Focus);
            else if (area.Width >= 110)
            {
                var missing = Label("No screenshot", Color("Muted"), imageArea.Width - 6, 11);
                dc.DrawText(missing, new(imageArea.X + (imageArea.Width - missing.Width) / 2,
                    imageArea.Y + (imageArea.Height - missing.Height) / 2));
            }
            else DrawIcon(dc, card.Icon, new Rect(imageArea.X + (imageArea.Width - 16) / 2,
                imageArea.Y + (imageArea.Height - 16) / 2, 16, 16));
            dc.Pop();

            double labelX = imageArea.X, labelWidth = imageArea.Width;
            if (card.Icon != null && labelWidth >= 60)
            {
                DrawIcon(dc, card.Icon, new Rect(labelX, imageArea.Bottom + 4, 12, 12));
                labelX += 16;
                labelWidth -= 16;
            }
            dc.DrawText(Label(card.Action, card.Accent, labelWidth, 11), new(labelX, imageArea.Bottom + 3));
            if (!card.Action.Equals(segment.Step.Title, StringComparison.OrdinalIgnoreCase))
                dc.DrawText(Label(segment.Step.Title, Color("Ink"), imageArea.Width), new(imageArea.X, imageArea.Bottom + 17));
        }
    }

    private static void DrawThumbnail(DrawingContext dc, ImageSource image, Rect area, bool titleCard, Point? focus)
    {
        double sx = area.Width / image.Width, sy = area.Height / image.Height;
        double scale = titleCard ? Math.Min(sx, sy) : Math.Max(sx, sy);
        double w = image.Width * scale, h = image.Height * scale;
        double x = area.X + (area.Width - w) / 2, y = area.Y + (area.Height - h) / 2;
        if (focus is Point point)
        {
            x = Math.Clamp(area.X + area.Width / 2 - w * point.X, Math.Min(area.X, area.Right - w), area.X);
            y = Math.Clamp(area.Y + area.Height / 2 - h * point.Y, Math.Min(area.Y, area.Bottom - h), area.Y);
        }
        dc.DrawImage(image, new Rect(x, y, w, h));
    }

    private static void DrawIcon(DrawingContext dc, Drawing? icon, Rect area)
    {
        if (icon == null) return;
        var bounds = icon.Bounds;
        double scale = Math.Min(area.Width / bounds.Width, area.Height / bounds.Height);
        dc.PushTransform(new TranslateTransform(area.X + (area.Width - scale * bounds.Width) / 2,
            area.Y + (area.Height - scale * bounds.Height) / 2));
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
        dc.DrawDrawing(icon);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    internal double TimeAt(double x)
    {
        return Map(Math.Clamp((x - 8) / Math.Max(1, ActualWidth - 16), 0, 1), true);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        dragging = CaptureMouse();
        double x = e.GetPosition(this).X;
        Value = TimeAt(x);
        PreviewStep?.Invoke(x, Value);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        double x = e.GetPosition(this).X;
        double at = TimeAt(x);
        if (dragging) Value = at;
        PreviewStep?.Invoke(x, at);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        if (!dragging) HidePreview?.Invoke();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (dragging) { ReleaseMouseCapture(); e.Handled = true; }
        else base.OnMouseLeftButtonUp(e);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        dragging = false;
        HidePreview?.Invoke();
        base.OnLostMouseCapture(e);
    }
}
