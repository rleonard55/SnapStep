using System.Collections.Immutable;

namespace SnapStep.Core;

public readonly record struct Pixel(int X, int Y)
{
    public bool Inside(int width, int height) => X >= 0 && X < width && Y >= 0 && Y < height;
    public double Distance(Pixel other) => double.Hypot((double)X - other.X, (double)Y - other.Y);
}

public enum CursorMotion { Smooth, Recorded, Straight, Via, Instant }

// Coordinates are local to the original frame. Only the author can override a demonstration.
// Text is deliberately absent from the immutable observation, AI request and revision summary.
public sealed record Demonstration(Gesture Action, Pixel Target, Pixel End, CursorMotion Motion, Pixel Bend, string Input)
{
    public const int InputLimit = 320;
    public static Demonstration Original(Observation source) => new(source.Gesture, new(source.X, source.Y),
        new(source.EndX, source.EndY), CursorMotion.Smooth,
        new(source.Width / 2, source.Height / 2), source.Shortcut ?? "");

    public bool HasDestination => Action is Gesture.Drag or Gesture.Move;
    public Pixel Finish => HasDestination ? End : Target;

    public void Validate(int width, int height)
    {
        if (!Enum.IsDefined(Action) || Action == Gesture.Result || !Enum.IsDefined(Motion) || !Target.Inside(width, height) ||
            !End.Inside(width, height) || !Bend.Inside(width, height))
            throw new StudioException("invalid_path", $"Keep points inside the frame. X runs from 0 to {width - 1} and Y from 0 to {height - 1}.");
        if (Input is null || Input.Length > (Action == Gesture.Shortcut ? 48 : InputLimit) ||
            Action == Gesture.Shortcut && string.IsNullOrWhiteSpace(Input))
            throw new StudioException("invalid_cue", "Enter a shortcut or shorten the example text.");
        // Check using the normal text rules but preserve intentional leading and trailing spaces.
        Contract.Clean(Input, InputLimit, true);
    }

    public static Demonstration DefaultFor(Step step, Observation? source)
    {
        if (source != null) return Original(source);
        var result = Original(SampleFrame(step));
        return result.Action == Gesture.TypeText ? result with { Input = "TRAIN-01" } : result;
    }

    internal static Observation NewClick(int width, int height, int dpi) =>
        new(0, Gesture.Click, width / 2, height / 2, width / 2, height / 2, width, height, dpi);

    public static Observation SampleFrame(Step step)
    {
        if (step.Inserted) return NewClick(804, 510, 96);
        var (x, y) = step.Evidence switch
        {
            "evt-0001" => (317, 62), "evt-0002" => (726, 236), "evt-0003" => (381, 236),
            "evt-0005" => (303, 161), _ => (744, 434)
        };
        return new(0, step.Evidence == "evt-0003" ? Gesture.TypeText : Gesture.Click, x, y, x, y, 804, 510, 96);
    }
}

// Retain a bounded trace for a gesture, dropping tiny jitters and nearly collinear points.
internal sealed class PointerTrace
{
    internal const int Limit = 32;
    private readonly List<Pixel> points = [];
    public void Clear() => points.Clear();

    public void Add(Pixel point, int dpi)
    {
        if (points.Count != 0 && points[^1].Distance(point) < Math.Max(3, dpi / 20)) return;
        if (points.Count >= Limit * 2)
            for (int i = points.Count - 2; i > 0; i -= 2) points.RemoveAt(i);
        points.Add(point);
    }

    public ImmutableArray<Pixel> Finish(Pixel last)
    {
        if (points.Count == 0) return [];
        if (points[^1] != last) points.Add(last);
        while (points.Count > 2)
        {
            int remove = 1;
            double smallest = double.MaxValue;
            for (int i = 1; i + 1 < points.Count; i++)
            {
                var a = points[i - 1];
                var b = points[i];
                var c = points[i + 1];
                double detour = a.Distance(b) + b.Distance(c) - a.Distance(c);
                if (detour < smallest) (remove, smallest) = (i, detour);
            }
            if (points.Count <= Limit && smallest > 1.4) break;
            points.RemoveAt(remove);
        }
        ImmutableArray<Pixel> result = points.Count > 1 ? [.. points] : [];
        Clear();
        return result;
    }
}

public sealed class CursorPath
{
    private readonly double[] distances;
    public ImmutableArray<Pixel> Points { get; }
    internal IReadOnlyList<(double X, double Y)> GuidePoints { get; }

    public CursorPath(Pixel first, Pixel last, CursorMotion motion, ImmutableArray<Pixel> trace, Pixel? via = null)
    {
        List<Pixel> points = [first];
        if (motion == CursorMotion.Via && via is { } bend) points.Add(bend);
        else if (motion is CursorMotion.Recorded or CursorMotion.Smooth && !trace.IsDefaultOrEmpty)
        {
            for (int i = 1; i < trace.Length - 1; i++)
                if (trace[i] != points[^1]) points.Add(trace[i]);
        }
        points.Add(last);
        Points = [.. points];
        GuidePoints = motion == CursorMotion.Smooth && points.Count > 2
            ? RoundCorners(points) : points.Select(p => ((double)p.X, (double)p.Y)).ToArray();
        distances = new double[GuidePoints.Count];
        for (int i = 1; i < GuidePoints.Count; i++)
            distances[i] = distances[i - 1] + double.Hypot(
                GuidePoints[i].X - GuidePoints[i - 1].X, GuidePoints[i].Y - GuidePoints[i - 1].Y);
    }

    private static List<(double X, double Y)> RoundCorners(List<Pixel> points)
    {
        var rounded = new List<(double X, double Y)> { (points[0].X, points[0].Y) };
        static (double X, double Y) Lerp((double X, double Y) a, (double X, double Y) b, double t) =>
            (a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        for (int i = 1; i < points.Count - 1; i++)
        {
            var (previous, corner, next) = (points[i - 1], points[i], points[i + 1]);
            double incoming = previous.Distance(corner), outgoing = corner.Distance(next);
            // Cut a small corner within the original path's local triangle.
            // Endpoints, long straight runs, and the direction of a turn stay intact.
            double trim = Math.Min(24, .25 * Math.Min(incoming, outgoing));
            if (trim < .25)
            {
                rounded.Add((corner.X, corner.Y));
                continue;
            }
            var entry = Lerp((corner.X, corner.Y), (previous.X, previous.Y), trim / incoming);
            var exit = Lerp((corner.X, corner.Y), (next.X, next.Y), trim / outgoing);
            for (int sample = 0; sample <= 8; sample++)
            {
                double t = sample / 8d;
                var turn = ((double)corner.X, (double)corner.Y);
                rounded.Add(Lerp(Lerp(entry, turn, t), Lerp(turn, exit, t), t));
            }
        }
        rounded.Add((points[^1].X, points[^1].Y));
        return rounded;
    }

    public (double X, double Y) Position(double progress, bool ease = true)
    {
        double t = Math.Clamp(progress, 0, 1);
        if (ease) t = t * t * (3 - 2 * t);
        double length = t * distances[^1];
        for (int i = 1; i < GuidePoints.Count; i++)
        {
            if (distances[i] < length || distances[i] <= distances[i - 1]) continue;
            double s = (length - distances[i - 1]) / (distances[i] - distances[i - 1]);
            return (GuidePoints[i - 1].X + (GuidePoints[i].X - GuidePoints[i - 1].X) * s,
                GuidePoints[i - 1].Y + (GuidePoints[i].Y - GuidePoints[i - 1].Y) * s);
        }
        return (Points[^1].X, Points[^1].Y);
    }
}

public static class Playback
{
    public static (Step Step, double Fraction) Locate(ImmutableArray<Step> steps, double seconds)
    {
        double remaining = Math.Max(0, seconds);
        Step? last = null;
        foreach (var step in steps)
        {
            if (step.Hidden) continue;
            if (remaining < step.Seconds) return (step, remaining / step.Seconds);
            remaining -= step.Seconds;
            last = step;
        }
        return (last ?? throw new StudioException("empty_timeline", "Keep one step visible."), 1);
    }
}
