using System.Windows;
using SnapStep.Core;

namespace SnapStep.Studio;

internal readonly record struct CameraPose(double X, double Y, double Zoom)
{
    internal Rect View(Rect original) => new(
        original.X - X * original.Width * (Zoom - 1), original.Y - Y * original.Height * (Zoom - 1),
        original.Width * Zoom, original.Height * Zoom);
}

// Coordinates are fractions of the original image. Match the real interaction
// points, since the camera anchor can be clamped or shifted by a wide field.
internal readonly record struct CameraShot(double X, double Y, double Zoom)
{
    internal static readonly CameraShot Wide = new(.5, .5, 1);
    internal const double Transition = 1.25, Fraction = .42, Context = .08;
    private Point? Focus { get; init; }
    private Size FrameSize { get; init; }
    public CameraPose? From { get; init; }
    public bool HoldStart { get; init; }
    public bool HoldEnd { get; init; }

    private bool Nearby(CameraShot? other) =>
        Zoom > 1 && other is { Zoom: > 1 } adjacent && FrameSize == adjacent.FrameSize &&
        (Focus is Point a && adjacent.Focus is Point b ? (a - b).Length <= .30 :
            X == adjacent.X && Y == adjacent.Y && Zoom == adjacent.Zoom);

    // The outgoing step holds its framing. The incoming step starts at that exact
    // transform, then eases to its own framing without visiting the overview.
    internal CameraShot Between(CameraShot? previous, CameraShot? next)
    {
        CameraPose? from = previous is { } p && Nearby(p) ? new(p.X, p.Y, p.Zoom) : null;
        return this with { From = from, HoldStart = from == new CameraPose(X, Y, Zoom), HoldEnd = Nearby(next) };
    }

    internal static CameraShot Plan(Step step, Observation frame, Demonstration demo)
    {
        if (step.IsTitleCard || demo.Action == Gesture.Result) return Wide;
        var layout = AnnotationLayout.Fit(frame.Width, frame.Height);
        Point Normal(Pixel point) => new((double)point.X / frame.Width, (double)point.Y / frame.Height);
        var focus = Normal(demo.Target);
        var bounds = new Rect(focus, Normal(demo.Finish));
        if (FocusOutline.Measured(frame, demo) is Rect control)
            bounds.Union(new Rect(control.X / frame.Width, control.Y / frame.Height,
                control.Width / frame.Width, control.Height / frame.Height));
        if (demo.HasDestination && demo.Motion == CursorMotion.Recorded && frame.Stroke is { } stroke)
            foreach (var p in stroke) bounds.Union(Normal(p));
        if (demo.Action == Gesture.TypeText && demo.Input.Length > 0)
        {
            bounds.Union(TypingPlayback.Field(new Rect(0, 0, 1, 1), focus, TypingPlayback.Size(frame)));
        }
        if (step.Visual is { } visual)
        {
            foreach (var mark in visual.Marks)
            {
                if (mark.Kind == MarkKind.Cover) continue; // Privacy masks stay baked into the image.
                var extent = new Rect(layout.Coord(mark.Start), layout.Coord(mark.Start));
                if (mark.Kind == MarkKind.Number) extent.Inflate(AnnotationLayout.Radius(mark), AnnotationLayout.Radius(mark));
                else if (mark.Kind != MarkKind.Text) extent.Union(layout.Coord(mark.End));
                extent.Union(layout.CaptionBounds(mark));
                bounds.Union(new Rect(extent.X / layout.Width, extent.Y / layout.Height,
                    extent.Width / layout.Width, extent.Height / layout.Height));
            }
        }
        bounds.Inflate(.095, .11);
        bounds.Intersect(new Rect(0, 0, 1, 1));
        double maxZoom = Math.Clamp(Math.Max(frame.Width, frame.Height) / 980d, 1.32, 1.85);
        double zoom = Math.Min(maxZoom, 1 / Math.Max(bounds.Width, bounds.Height));
        if (zoom < 1.08) return Wide;
        double Anchor(double start, double end) => Math.Clamp(((start + end) * zoom / 2 - .5) / (zoom - 1), 0, 1);
        return new(Anchor(bounds.Left, bounds.Right), Anchor(bounds.Top, bounds.Bottom), zoom)
            { Focus = focus, FrameSize = new(frame.Width, frame.Height) };
    }

    internal CameraPose At(double elapsed, double duration)
    {
        if (duration <= 0) return new(X, Y, 1);
        double span = Math.Min(Transition, duration * Fraction);
        bool entering = elapsed < span;
        double phase = (entering ? elapsed : duration - elapsed) / span;
        double t = Math.Clamp((phase - Context) / (1 - Context), 0, 1);
        double ease = t * t * (3 - 2 * t);
        if (entering && From is { } p)
            return new(p.X + (X - p.X) * ease, p.Y + (Y - p.Y) * ease, p.Zoom + (Zoom - p.Zoom) * ease);
        return new(X, Y, !entering && HoldEnd ? Zoom : 1 + (Zoom - 1) * ease);
    }

    internal double Scale(double elapsed, double duration) => At(elapsed, duration).Zoom;

}
