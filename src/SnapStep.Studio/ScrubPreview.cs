using System.Windows;
using System.Windows.Media;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private Step? scrubPreviewStep;

    internal void ShowScrubPreview(double x, double at)
    {
        if (!HasProject || !Seek.IsVisible || Seek.Segments.Count == 0) return;
        var span = Seek.SegmentAt(at)!;
        var step = span.Step;
        if (!ReferenceEquals(step, scrubPreviewStep))
        {
            scrubPreviewStep = step;
            ScrubImage.Source = ScrubImageFor(step);
            ScrubEmpty.Visibility = Visible(ScrubImage.Source == null);
        }
        ScrubCaption.Text = $"{span.Number:00} · {ScrubAction(step)} · {step.Title}";
        ScrubPreview.HorizontalOffset = Math.Clamp(x - 116, 0, Math.Max(0, Seek.ActualWidth - 232));
        ScrubPreview.VerticalOffset = -162;
        ScrubPreview.IsOpen = true;
    }

    private Gesture ScrubGesture(Step step) =>
        step.Demo?.Action ?? recording?.At(step).Gesture ?? Demonstration.SampleFrame(step).Gesture;

    private string ScrubAction(Step step) => step.IsTitleCard ? "Title card" : ActionName(ScrubGesture(step));

    internal StepScrubber.Card ScrubCardFor(Step step)
    {
        var gesture = ScrubGesture(step);
        var ink = step.IsTitleCard ? Palette("Purple") : ActionColor(gesture, ((SolidColorBrush)Palette("Surface")).Color.R < 128);
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            if (step.IsTitleCard)
                dc.DrawGeometry(null, new Pen(ink, 1.6), Geometry.Parse("M1 1 H19 V16 H1 Z M5 6 H15 M5 11 H12"));
            else
            {
                var icon = ActionIcons[gesture];
                if (icon.Fill != null) dc.DrawGeometry(ink, null, Geometry.Parse(icon.Fill));
                dc.DrawGeometry(null, new Pen(ink, 2.2) { LineJoin = PenLineJoin.Round }, Geometry.Parse(icon.Outline));
            }
        }
        ImageSource? thumbnail;
        try { thumbnail = ScrubImageFor(step, 256); }
        catch (Exception ex) when (ProjectFailure(ex) || WindowImages.Unavailable(ex)) { thumbnail = null; }
        Point? focus = null;
        if (!step.IsTitleCard && gesture != Gesture.Result)
        {
            var observation = recording?.At(step);
            var frame = observation ?? Demonstration.SampleFrame(step);
            var demo = step.Demo ?? Demonstration.DefaultFor(step, observation);
            focus = new((double)demo.Target.X / frame.Width, (double)demo.Target.Y / frame.Height);
        }
        return new(ScrubAction(step), ink, drawing, thumbnail, focus);
    }

    private ImageSource? ScrubImageFor(Step step, int pixelLimit = 1440)
    {
        if (step.IsTitleCard) return TitleArtwork.Draw(step.Title, step.Instruction, step.Design);
        var art = step.Visual;
        if (art == null || art.Kind == ScreenKind.Original && art.Marks.Length == 0) return Underlay(step, pixelLimit);
        var frame = recording?.At(step);
        return SlideImage.Render(art, frame?.Width ?? 804, frame?.Height ?? 510,
            art.Kind == ScreenKind.Original ? Underlay(step, pixelLimit) : null, pixelLimit);
    }

    private void CloseScrubPreview()
    {
        ScrubPreview.IsOpen = false;
        scrubPreviewStep = null;
        ScrubImage.Source = null;
    }
}
