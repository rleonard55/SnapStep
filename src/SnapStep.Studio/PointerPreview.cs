using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SnapStep.Core;
using Path = System.Windows.Shapes.Path;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private CursorPath? arrival, stroke;
    private Demonstration? displayed;
    private readonly Path pointer = new()
    {
        Data = Geometry.Parse("M1,1 L2,27 9,20 14,31 20,28 15,18 25,17 Z"),
        Fill = ColorBrush("#14243B"), Stroke = Brushes.White, StrokeThickness = 2.1, StrokeLineJoin = PenLineJoin.Round
    };
    private readonly FocusOutline focusOutline = new() { IsHitTestVisible = false };
    private TextBlock? inputDisplay;
    private Border? typingField;
    private Border? actionTag;
    private Border? targetRing;
    private CameraShot shot = CameraShot.Wide;
    private int[] letters = [];
    private (double Scale, double Left, double Top) FrameMap
    {
        get
        {
            if (recording == null) return (1, 0, 0);
            var frame = Frame;
            double size = Math.Min(900d / frame.Width, 560d / frame.Height);
            return (size, (900 - frame.Width * size) / 2, (560 - frame.Height * size) / 2);
        }
    }

    private Point MapToCanvas(Pixel p) => MapToCanvas(p.X, p.Y);
    private Point MapToCanvas(double x, double y)
    {
        var (scale, left, top) = FrameMap;
        return new(left + x * scale, top + y * scale);
    }

    private Rect InteractionArea(Demonstration demo, bool outline = false)
    {
        var p = MapToCanvas(demo.Target);
        var (unit, left, top) = FrameMap;
        var image = new Rect(left, top, Frame.Width * unit, Frame.Height * unit);
        if (outline && FocusOutline.Measured(Frame, demo) is Rect bounds)
            return new Rect(left + bounds.X * unit, top + bounds.Y * unit, bounds.Width * unit, bounds.Height * unit);
        var field = demo.Action == Gesture.TypeText && demo.Input.Length > 0 ? TypingPlayback.Size(Frame) : null;
        if (outline) return FocusOutline.Area(image, p, field);
        return field == null ? new Rect(p.X - 18, p.Y - 18, 36, 36) : TypingPlayback.Field(image, p, field);
    }

    internal static Rect InstructionCard(Rect area, Size size, string preferred)
    {
        double w = size.Width, h = size.Height;
        double x = Math.Clamp(area.X + (area.Width - w) / 2, 6, 894 - w);
        double y = Math.Clamp(area.Y + (area.Height - h) / 2, 6, 554 - h);
        var options = new (string Side, Rect Card)[]
        {
            ("right", new(area.Right + 12, y, w, h)),
            ("left", new(area.Left - 12 - w, y, w, h)),
            ("below", new(x, area.Bottom + 12, w, h)),
            ("above", new(x, area.Top - 12 - h, w, h))
        };
        var canvas = new Rect(6, 6, 888, 548);
        foreach (var option in options.OrderByDescending(o => o.Side == preferred))
            if (canvas.Contains(option.Card)) return option.Card;
        return new Rect(x, area.Y + area.Height / 2 < 280 ? 554 - h : 6, w, h);
    }

    private void DrawOverlay(Demonstration demo)
    {
        ResetCamera();
        CameraShot? Adjacent(Step? step)
        {
            if (step == null || step.IsTitleCard) return null;
            var frame = recording?.At(step);
            return CameraShot.Plan(step, frame ?? Demonstration.SampleFrame(step), step.Demo ?? Demonstration.DefaultFor(step, frame));
        }
        var prior = timeline.Current.Steps.Take(StepIndex).LastOrDefault(s => !s.Hidden);
        var next = timeline.Current.Steps.Skip(StepIndex + 1).FirstOrDefault(s => !s.Hidden);
        shot = CameraShot.Plan(DisplayStep, Frame, demo).Between(Adjacent(prior), Adjacent(next));
        SampleOverlay.Children.Clear();
        RecordingOverlay.Children.Clear();
        typingField = null;
        targetRing = null;
        if (demo.Action == Gesture.Result)
        {
            displayed = null;
            return;
        }
        var layer = Overlay;
        var frame = Frame;
        displayed = demo;
        var start = frame.Approach is { Length: > 0 } points ? points[0] : demo.Target;
        if (prior is { IsTitleCard: false } && (demo.Motion != CursorMotion.Recorded || frame.Approach == null))
        {
            var previous = recording?.At(prior) ?? Demonstration.SampleFrame(prior);
            var finish = (prior.Demo ?? Demonstration.DefaultFor(prior, recording?.At(prior))).Finish;
            start = new((int)(finish.X * (double)frame.Width / previous.Width),
                (int)(finish.Y * (double)frame.Height / previous.Height));
        }
        var via = demo.Motion == CursorMotion.Via;
        arrival = new(start, demo.Target, demo.Motion,
            demo.Motion == CursorMotion.Recorded ? frame.Approach ?? [] : [], demo.HasDestination ? null : demo.Bend);
        stroke = new(demo.Target, demo.End, demo.Motion, frame.Stroke ?? [], demo.HasDestination ? demo.Bend : null);

        void Route(CursorPath path, bool drag)
        {
            var line = new Polyline { Stroke = Palette(drag ? "Purple" : "Blue"), StrokeThickness = drag ? 4 : 2.4,
                StrokeDashArray = drag ? null : new DoubleCollection { 2, 3 }, StrokeLineJoin = PenLineJoin.Round,
                StrokeEndLineCap = PenLineCap.Round, Opacity = .86 };
            foreach (var point in path.GuidePoints) line.Points.Add(MapToCanvas(point.X, point.Y));
            layer.Children.Add(line);
        }
        void Dot(Pixel point, Brush fill)
        {
            var pos = MapToCanvas(point);
            var mark = new Ellipse { Width = 18, Height = 18, Fill = fill, Stroke = Brushes.White, StrokeThickness = 2 };
            Canvas.SetLeft(mark, pos.X - 9);
            Canvas.SetTop(mark, pos.Y - 9);
            layer.Children.Add(mark);
        }
        if (via && !demo.HasDestination || demo.Motion == CursorMotion.Recorded) Route(arrival, false);
        if (demo.HasDestination)
        {
            Route(stroke, demo.Action == Gesture.Drag);
            Dot(demo.End, ColorBrush("#6542A8"));
        }
        if (via) Dot(demo.Bend, Palette("Blue"));
        var hotspot = MapToCanvas(demo.Target);
        targetRing = new Border
        {
            Width = 32, Height = 32, CornerRadius = new(16), BorderThickness = new(1.5),
            BorderBrush = Brushes.White, Effect = (System.Windows.Media.Effects.Effect)FindResource("TargetGlow"),
            Child = new Border { BorderBrush = ColorBrush("#7852CC"), BorderThickness = new(2.5), CornerRadius = new(15) },
            IsHitTestVisible = false
        };
        Canvas.SetLeft(targetRing, hotspot.X - 16);
        Canvas.SetTop(targetRing, hotspot.Y - 16);
        layer.Children.Add(targetRing);
        focusOutline.Ring = demo.Action != Gesture.TypeText || demo.Input.Length == 0;
        var area = focusOutline.Ring ? FocusOutline.Circle(hotspot) : InteractionArea(demo, outline: true);
        focusOutline.RenderTransformOrigin = new(.5, .5);
        focusOutline.InvalidateVisual();
        focusOutline.Width = area.Width;
        focusOutline.Height = area.Height;
        Canvas.SetLeft(focusOutline, area.X);
        Canvas.SetTop(focusOutline, area.Y);
        layer.Children.Add(focusOutline);
        layer.Children.Add(pointer);

        // Render text as a local overlay. It is never injected into another window.
        var badge = new StackPanel { Orientation = Orientation.Horizontal };
        badge.Children.Add(ActionIcon(demo.Action, ActionColor(demo.Action, true), 21));
        var caption = Text(ActionName(demo.Action), 16, true, Brushes.White);
        caption.Margin = new(0, 0, 3, 0);
        badge.Children.Add(caption);
        inputDisplay = null;
        if (demo.Input.Length != 0 || demo.Action == Gesture.TypeText)
        {
            inputDisplay = Text("", 17, true, ColorBrush("#C4E4FF"));
            inputDisplay.MaxWidth = 540;
            inputDisplay.FontFamily = new("Cascadia Mono, Consolas");
            inputDisplay.Margin = new(13, 0, 0, 0);
            if (demo.Action == Gesture.TypeText && demo.Input.Length > 0)
            {
                var box = InteractionArea(demo);
                inputDisplay.Margin = new(0);
                inputDisplay.MaxWidth = double.PositiveInfinity;
                inputDisplay.FontSize = Math.Clamp(box.Height * .57, 1, 20);
                inputDisplay.TextWrapping = TextWrapping.NoWrap;
                inputDisplay.VerticalAlignment = VerticalAlignment.Center;
                inputDisplay.Foreground = Brushes.White;
                double inset = Math.Min(box.Width * .1, inputDisplay.FontSize * .45);
                typingField = new Border
                {
                    Width = box.Width, Height = box.Height, Background = ColorBrush("#102840"),
                    Padding = new(inset, 0, inset, 0), BorderBrush = ColorBrush("#76CBFF"),
                    BorderThickness = new(Math.Min(1.5, box.Height * .06)), ClipToBounds = true,
                    CornerRadius = new(inputDisplay.FontSize / 5), Child = inputDisplay, IsHitTestVisible = false
                };
                Canvas.SetLeft(typingField, box.X);
                Canvas.SetTop(typingField, box.Y);
                layer.Children.Add(typingField);
            }
            else badge.Children.Add(inputDisplay);
        }
        letters = StringInfo.ParseCombiningCharacters(demo.Input);
        var tag = actionTag = new Border
        {
            Background = ColorBrush("#122742"), Padding = new(16, 9, 16, 9), Child = badge, CornerRadius = new(10),
            BorderBrush = ColorBrush("#537498"), BorderThickness = new(1), MaxHeight = 180,
            ToolTip = demo.Input.Length == 0 ? null : demo.Input
        };
        Canvas.SetLeft(tag, 16);
        if (demo.Target.Y > frame.Height * .68 && demo.Target.X < frame.Width * .65) Canvas.SetTop(tag, 14);
        else Canvas.SetBottom(tag, 14);
        layer.Children.Add(tag);
        RenderPosition();
    }

    private void RenderPosition()
    {
        UpdateCamera();
        if (displayed is not { } demo || arrival == null || stroke == null) return;
        int seconds = DisplayStep.Seconds;
        bool animate = previewPosition && SystemParameters.ClientAreaAnimation && demo.Motion != CursorMotion.Instant;
        double t = previewPosition ? fraction : 1;
        double reach = ActionSounds.Reach(seconds) / seconds;
        var (x, y) = animate && t < reach ? arrival.Position(t / reach, demo.Motion != CursorMotion.Recorded) :
            demo.HasDestination ? stroke.Position(animate ? (t - reach) / ActionSounds.StrokeFraction : 1, demo.Motion != CursorMotion.Recorded) :
            (demo.Target.X, demo.Target.Y);
        var pos = MapToCanvas(x, y);
        pointer.Visibility = Visible(typingField == null || !previewPosition);
        Canvas.SetLeft(pointer, pos.X + (previewPosition ? 0 : 8));
        Canvas.SetTop(pointer, pos.Y + (previewPosition ? 0 : 9));
        double phase = (t - reach) * seconds / ActionSounds.RippleSeconds;
        // Fade the cursor after a click so the label stays readable.
        pointer.Opacity = previewPosition && demo.Action is Gesture.Click or Gesture.RightClick or Gesture.DoubleClick
            ? Math.Clamp(((demo.Action == Gesture.DoubleClick ? 2 : 1) - phase) * 2, 0, 1) : 1;
        if (targetRing != null) targetRing.Visibility = Visible(!previewPosition);
        focusOutline.Visibility = Visible(previewPosition);
        bool allowMotion = SystemParameters.ClientAreaAnimation;
        int clicks = demo.Action == Gesture.DoubleClick ? 2 : demo.Action is Gesture.Click or Gesture.RightClick ? 1 : 0;
        double click = previewPosition && allowMotion
            ? FocusOutline.ClickStrength(clicks, ActionPosition - ActionSounds.Reach(seconds)) : 0;
        if (focusOutline.Ring)
        {
            var bounds = FocusOutline.Circle(MapToCanvas(demo.Target), 1 + FocusOutline.ClickScale * click);
            if (focusOutline.Width != bounds.Width)
            {
                focusOutline.Width = bounds.Width;
                focusOutline.Height = bounds.Height;
                Canvas.SetLeft(focusOutline, bounds.X);
                Canvas.SetTop(focusOutline, bounds.Y);
            }
        }
        focusOutline.Opacity = allowMotion
            ? FocusOutline.WithClick(FocusOutline.Intensity(stepPreview?.Elapsed ?? playhead - segment.Start), click) : FocusOutline.Rest;
        if (inputDisplay == null) return;
        if (typingField != null)
        {
            typingField.Visibility = Visible(previewPosition);
            string text = TypingPlayback.At(demo.Input, letters, t * seconds,
                ActionSounds.InputStart(demo, seconds), seconds, !SystemParameters.ClientAreaAnimation)
                .ReplaceLineEndings(" ");
            if (inputDisplay.Text != text)
            {
                inputDisplay.Text = text;
                // Keep the caret visible when a long value is being entered.
                inputDisplay.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                inputDisplay.HorizontalAlignment = TypingPlayback.AlignRight(demo.Input) ||
                    inputDisplay.DesiredSize.Width > typingField.Width - 2 * (typingField.Padding.Left + typingField.BorderThickness.Left) ?
                    HorizontalAlignment.Right : HorizontalAlignment.Left;
            }
            return;
        }
        double from = ActionSounds.InputStart(demo, seconds) / seconds;
        double progress = Math.Clamp((t - from) / Math.Max(.1, (1 - from) * .8), 0, 1);
        int count = (int)(letters.Length * progress);
        inputDisplay.Text = previewPosition && t < from ? "" :
            demo.Input.Length == 0 ? "[example text]" :
            !animate || demo.Action == Gesture.Shortcut || count >= letters.Length ? demo.Input : demo.Input[..letters[count]] + "▏";
    }

    private void ResetCamera()
    {
        RecordedStage.RenderTransform = SampleStage.RenderTransform = Transform.Identity;
        Bubble.RenderTransform = Transform.Identity;
        if (recordingBubble != null) recordingBubble.RenderTransform = Transform.Identity;
        if (actionTag != null) actionTag.RenderTransform = Transform.Identity;
        if (recordingMarker != null) recordingMarker.RenderTransform = Transform.Identity;
        if (targetRing != null) targetRing.RenderTransform = Transform.Identity;
        pointer.RenderTransform = Transform.Identity;
        focusOutline.RenderTransform = Transform.Identity;
    }

    private void UpdateCamera()
    {
        if (!previewPosition || !SystemParameters.ClientAreaAnimation || shot.Zoom <= 1) return;
        var (unit, left, top) = FrameMap;
        var stage = recording == null ? SampleStage : RecordedStage;
        double width = recording == null ? 804 : 900, height = recording == null ? 510 : 560;
        var pose = shot.At(playhead - segment.Start, segment.End - segment.Start);
        double z = pose.Zoom;
        double cx = left + Frame.Width * unit * pose.X, cy = top + Frame.Height * unit * pose.Y;
        var zoom = new ScaleTransform(z, z, cx, cy);
        stage.RenderTransform = zoom;
        pointer.RenderTransform = new ScaleTransform(1 / z, 1 / z);
        if (focusOutline.Ring) focusOutline.RenderTransform = pointer.RenderTransform;
        // Apply the inverse scale to the chrome only. Canvas positions are available
        // even on the first tick, before WPF has arranged the incoming step.
        void Place(Border item, double x, double y)
        {
            var pos = zoom.Transform(new Point(Canvas.GetLeft(item), Canvas.GetTop(item)));
            item.RenderTransform = new MatrixTransform(1 / z, 0, 0, 1 / z, (x - pos.X) / z, (y - pos.Y) / z);
        }
        if (displayed is { } demo)
        {
            if (recording != null && recordingBubble != null && recordingMarker != null)
            {
                var area = zoom.TransformBounds(InteractionArea(demo, outline: true));
                if (focusOutline.Ring) area.Union(FocusOutline.Circle(zoom.Transform(MapToCanvas(demo.Target))));
                var card = InstructionCard(area, recordingBubble.DesiredSize, DisplayStep.Placement);
                Place(recordingBubble, card.X, card.Y);
                Place(recordingMarker, card.X + 8, card.Y + (card.Height - 26) / 2);
            }
        }
        void Pin(Border? item, bool stationary)
        {
            if (item == null) return;
            var pos = VisualTreeHelper.GetOffset(item);
            double Shift(double start, double length, double limit, double center)
            {
                var scaled = (start - center) * z + center;
                var target = stationary ? start : Math.Clamp(scaled + length * (z - 1) / 2, 4, Math.Max(4, limit - length - 4));
                return (target - scaled) / z;
            }
            item.RenderTransform = new MatrixTransform(1 / z, 0, 0, 1 / z,
                Shift(pos.X, item.ActualWidth, width, cx), Shift(pos.Y, item.ActualHeight, height, cy));
        }
        if (recording == null) Pin(Bubble, false);
        Pin(actionTag, true);
    }
}
