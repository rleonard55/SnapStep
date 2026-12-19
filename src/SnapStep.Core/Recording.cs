using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace SnapStep.Core;

public enum CaptureState { Waiting, Recording, Paused, Stopped }
// Persisted numerically. New values follow Result so old recordings keep their meaning.
public enum Gesture { Click, RightClick, DoubleClick, Drag, TypeText, Shortcut, Move, Result, ScrollUp, ScrollDown, ScrollLeft, ScrollRight }

public static class ScrollGesture
{
    public static string? Label(this Gesture action) => action switch
    {
        Gesture.ScrollUp => "Scroll up", Gesture.ScrollDown => "Scroll down",
        Gesture.ScrollLeft => "Scroll left", Gesture.ScrollRight => "Scroll right", _ => null
    };
}

public readonly record struct PointerSample(long Milliseconds, int X, int Y, int Width, int Height,
    bool Left, bool Right, int Dpi = 96)
{
    public bool Eligible => X >= 0 && Y >= 0 && Width > X && Height > Y && Width <= 16384 && Height <= 16384 &&
        Dpi is >= 48 and <= 960 && Milliseconds >= 0;
}

public readonly record struct ControlBounds(int X, int Y, int Width, int Height)
{
    internal bool Fits(Observation frame) =>
        frame.Gesture is Gesture.Click or Gesture.RightClick or Gesture.DoubleClick or Gesture.Drag &&
        X >= 0 && Y >= 0 && Width > 0 && Height > 0 && Width <= frame.Width - X && Height <= frame.Height - Y &&
        X <= frame.X && frame.X - X < Width && Y <= frame.Y && frame.Y - Y < Height;
}

public sealed record Observation(long Milliseconds, Gesture Gesture, int X, int Y, int EndX, int EndY,
    int Width, int Height, int Dpi)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<Pixel>? Approach { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<Pixel>? Stroke { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Shortcut { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Pixel? FieldSize { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ControlBounds? ControlBounds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ControlRole { get; init; }

    private bool ValidTrace(ImmutableArray<Pixel>? trace) => trace is null ||
        trace.Value.Length <= PointerTrace.Limit && trace.Value.All(p => p.Inside(Width, Height));

    public bool Valid => ValidTrace(Approach) && ValidTrace(Stroke) &&
        (ControlBounds == null || ControlBounds.Value.Fits(this)) &&
        (ControlRole == null || ClickedControl.KnownRole(ControlRole)) &&
        (FieldSize is not Pixel size || Gesture == Gesture.TypeText &&
            size.X > 0 && size.X <= Width && size.Y > 0 && size.Y <= Height) &&
        (Gesture == Gesture.Shortcut ? Shortcut is "Enter" or "Tab" or "Shift + Tab" or "Esc" or "Ctrl + S" or "Up" or "Down" or "Left" or "Right" : Shortcut == null) && Enum.IsDefined(Gesture) && new PointerSample(Milliseconds, X, Y, Width, Height, false, false, Dpi).Eligible &&
        EndX >= 0 && EndX < Width && EndY >= 0 && EndY < Height;
}

// The platform adapter supplies only points inside the foreground target. A lost identity, pause,
// or pointer crossing an ineligible surface breaks the current gesture and requires a release.
public sealed class PointerRecorder
{
    public const int MaxActions = 120;
    public const int MaxMinutes = 30;
    private PointerSample? down;
    private readonly PointerTrace trace = new();
    private ImmutableArray<Pixel> approach = [];
    private (int Width, int Height, int Dpi) frame;
    private bool armed;
    private int firstInSegment;
    private long lastWheel;
    private readonly List<Observation> events = [];
    public IReadOnlyList<Observation> Events => events;
    public CaptureState State { get; private set; } = CaptureState.Waiting;
    public int Epoch { get; private set; }
    public bool InGesture => down != null;
    internal bool LastWasRightClick => events.Count > firstInSegment && events[^1].Gesture == Gesture.RightClick;

    public void Focus(bool eligible)
    {
        if (State == CaptureState.Waiting && eligible) State = CaptureState.Recording;
        else if (State == CaptureState.Recording && !eligible) Pause();
    }

    public void LeaveSurface() { down = null; armed = false; trace.Clear(); approach = []; }

    public bool AddKeyboard(Observation action)
    {
        if (State != CaptureState.Recording || events.Count >= MaxActions || InGesture ||
            action.Gesture is not (Gesture.TypeText or Gesture.Shortcut) || !action.Valid) return false;
        events.Add(action);
        trace.Clear();
        return true;
    }

    internal bool Scroll(PointerSample point, Gesture direction)
    {
        if (State != CaptureState.Recording || events.Count >= MaxActions || InGesture ||
            !point.Eligible || point.Left || point.Right || direction.Label() == null) return false;
        var last = events.LastOrDefault();
        bool burst = events.Count > firstInSegment && last?.Gesture == direction &&
            point.Milliseconds - lastWheel is >= 0 and <= 450 && point.Width == last.Width &&
            point.Height == last.Height && point.Dpi == last.Dpi &&
            Math.Abs(point.X - last.X) <= 32 && Math.Abs(point.Y - last.Y) <= 32;
        lastWheel = point.Milliseconds;
        if (burst) return false;
        var travel = trace.Finish(new(point.X, point.Y));
        events.Add(new(point.Milliseconds, direction, point.X, point.Y, point.X, point.Y,
            point.Width, point.Height, point.Dpi) { Approach = travel.IsEmpty ? null : travel });
        return true;
    }

    public void Pause()
    {
        if (State == CaptureState.Stopped) return;
        LeaveSurface();
        firstInSegment = events.Count;
        State = CaptureState.Paused;
        Epoch++;
    }

    public void Resume()
    {
        if (State == CaptureState.Paused && events.Count < MaxActions) State = CaptureState.Waiting;
    }

    public void Stop()
    {
        Pause();
        State = CaptureState.Stopped;
    }

    // A shell action can replace the foreground window before the next mouse-up sample.
    // Only finish a stationary press on the same selected screen or region. Never infer a release.
    internal void FinishAreaClick(PointerSample release, int doubleClickMs)
    {
        if (down is not { } press || !release.Eligible || release.Left || release.Right ||
            release.Milliseconds - press.Milliseconds is < 0 or > 750 ||
            release.Width != press.Width || release.Height != press.Height) return;
        int tolerance = Math.Max(4, press.Dpi / 20);
        if (Math.Abs(release.X - press.X) > tolerance || Math.Abs(release.Y - press.Y) > tolerance) return;
        Observe(release with { Dpi = press.Dpi }, doubleClickMs);
    }

    public void Observe(PointerSample point, int doubleClickMs)
    {
        if (State != CaptureState.Recording || !point.Eligible || events.Count >= MaxActions ||
            point.Left && point.Right) { LeaveSurface(); return; }
        var size = (point.Width, point.Height, point.Dpi);
        if (size != frame)
        {
            LeaveSurface();
            frame = size;
        }
        var pixel = new Pixel(point.X, point.Y);
        if (point.Left || point.Right)
        {
            if (armed)
            {
                approach = trace.Finish(pixel);
                down = point;
                armed = false;
            }
            if (down != null) trace.Add(pixel, point.Dpi);
            return;
        }
        armed = true;
        if (down is not { } start) { trace.Add(pixel, point.Dpi); return; }
        var stroke = trace.Finish(pixel);
        trace.Add(pixel, point.Dpi);
        down = null;
        if (start.Width != point.Width || start.Height != point.Height || start.Dpi != point.Dpi ||
            point.Milliseconds < start.Milliseconds) return;
        int tolerance = Math.Max(4, point.Dpi / 20);
        bool moved = Math.Abs(start.X - point.X) > tolerance || Math.Abs(start.Y - point.Y) > tolerance;
        var gesture = moved ? Gesture.Drag : start.Right ? Gesture.RightClick : Gesture.Click;
        if (gesture == Gesture.Click && events.Count > firstInSegment && events[^1] is { Gesture: Gesture.Click } last &&
            start.Milliseconds - last.Milliseconds >= 0 && start.Milliseconds - last.Milliseconds <= doubleClickMs &&
            last.Dpi == start.Dpi && last.Width == start.Width && last.Height == start.Height && Math.Abs(last.X - start.X) <= tolerance &&
            Math.Abs(last.Y - start.Y) <= tolerance)
        {
            events[^1] = last with { Gesture = Gesture.DoubleClick };
            return;
        }
        events.Add(new(start.Milliseconds, gesture, start.X, start.Y, point.X, point.Y, point.Width, point.Height, point.Dpi)
        {
            Approach = approach.IsEmpty ? null : approach,
            Stroke = moved && !stroke.IsEmpty ? stroke : null
        });
    }
}

public sealed record Recording(Guid Id, DateTimeOffset Created, Snapshot Timeline, ImmutableArray<Observation> Events)
{
    internal const int EvidenceLimit = 9999;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<int, Observation>? Retakes { get; init; }
    internal const string ResultInstruction = "Review the final screen.";
    internal bool HasResult => !Events.IsDefaultOrEmpty && Events[^1].Gesture == Gesture.Result;

    internal static Observation? FinalScreen(IReadOnlyList<Observation> events, long capturedAt)
    {
        if (events.Count == 0 || events.Count > PointerRecorder.MaxActions) return null;
        var last = events[^1];
        if (last.Gesture == Gesture.Result || capturedAt <= last.Milliseconds) return null;
        int x = last.Width / 2, y = last.Height / 2;
        return new(capturedAt, Gesture.Result, x, y, x, y, last.Width, last.Height, last.Dpi);
    }

    private static bool ValidEvents(IReadOnlyList<Observation> events)
    {
        if (events.Count is < 1 or > PointerRecorder.MaxActions + 1 || events.Any(e => e == null || !e.Valid)) return false;
        if (events[^1].Gesture != Gesture.Result)
            return events.Count <= PointerRecorder.MaxActions && events.All(e => e.Gesture != Gesture.Result);
        var actions = events.Take(events.Count - 1).ToArray();
        return actions.All(e => e.Gesture != Gesture.Result) && events[^1] == FinalScreen(actions, events[^1].Milliseconds);
    }

    public static Recording Create(IReadOnlyList<Observation> events) => Create(events, null);

    internal static Recording Create(IReadOnlyList<Observation> events, IReadOnlyDictionary<int, ClickedControl>? targets)
    {
        if (!ValidEvents(events))
            throw new StudioException("no_actions", "No complete in-window actions were recorded.");
        var steps = events.Select((e, i) =>
        {
            if (e.Gesture == Gesture.Result)
                return new Step($"step-{i + 1}", $"evt-{i + 1:0000}", "Result", "Final screen", ResultInstruction, 3);
            if (e.Gesture.Label() is { } scroll)
                return new Step($"step-{i + 1}", $"evt-{i + 1:0000}", scroll, scroll, $"{scroll} in the marked area.", 3);
            var action = ActionTarget(e.Gesture);
            var control = targets?.GetValueOrDefault(i);
            if (control is { Role: ClickedRole.Field, Name: "expression" } && e.Gesture == Gesture.TypeText)
                return new Step($"step-{i + 1}", $"evt-{i + 1:0000}", action, "Type the expression",
                    "Type the expression shown.", 4);
            if (control is { Role: ClickedRole.Field, Name: { } label } && e.Gesture == Gesture.TypeText)
                return new Step($"step-{i + 1}", $"evt-{i + 1:0000}", action, $"Type in {label}",
                    $"Enter the example text in the “{label}” field.", 4);
            if (control != null && e.Gesture is Gesture.Click or Gesture.RightClick or Gesture.DoubleClick or Gesture.Drag)
            {
                var (title, directions) = control.Guide(e, action);
                return new Step($"step-{i + 1}", $"evt-{i + 1:0000}", action, title, directions, 4);
            }
            var instruction = e.Gesture switch
            {
                Gesture.Drag => "Drag from the numbered point to the end marker.",
                Gesture.TypeText => "Enter the example text in the highlighted field.",
                Gesture.Shortcut => $"Press {e.Shortcut}.",
                Gesture.Move => "Move to the marked position.",
                _ => $"{action} at the marker {Location(e)}."
            };
            string stepTitle = e.Gesture == Gesture.Shortcut ? $"Press {e.Shortcut}" : $"{action} · Step {i + 1}";
            return new Step($"step-{i + 1}", $"evt-{i + 1:0000}", action, stepTitle, instruction, 4);
        });
        // Attach geometry after keyboard reconciliation and field reordering, using the
        // same final indices as the instruction labels and images.
        var observations = events.Select((e, i) =>
        {
            if (targets?.GetValueOrDefault(i) is not { } hit) return e;
            return e with { ControlRole = hit.Kind, ControlBounds = hit.Bounds is { } b && b.Fits(e) ? b : null };
        });
        return new(Guid.NewGuid(), DateTimeOffset.Now, new(1, [.. steps]), [.. observations]);
    }

    private static string ActionTarget(Gesture gesture) => gesture.Label() ?? gesture switch
    {
        Gesture.Result => "Result", Gesture.DoubleClick => "Double-click", Gesture.RightClick => "Right-click",
        Gesture.Drag => "Drag", Gesture.Move => "Move", Gesture.TypeText => "Type text",
        Gesture.Shortcut => "Shortcut", _ => "Click"
    };

    // Store only the final supported value on the editable typing step, never on the observation.
    internal Recording WithFieldValues(IReadOnlyDictionary<int, string> values)
    {
        if (values.Count == 0) return this;
        var steps = Timeline.Steps.ToBuilder();
        foreach (var (index, value) in values)
        {
            if (index < 0 || index >= Events.Length || Events[index].Gesture != Gesture.TypeText ||
                string.IsNullOrEmpty(value)) continue;
            var step = steps[index];
            if (step.Evidence != $"evt-{index + 1:0000}") throw new InvalidDataException("Mismatched typing step.");
            var demo = Demonstration.Original(Events[index]) with { Input = value };
            demo.Validate(Events[index].Width, Events[index].Height);
            steps[index] = step with { Demo = demo };
        }
        return this with { Timeline = Timeline with { Steps = steps.ToImmutable() } };
    }

    private static string Location(Observation e)
    {
        int column = e.X * 3 / e.Width;
        int row = e.Y * 3 / e.Height;
        if (row == 1 && column == 1) return "in the center of the window";
        if (row == 1) return column == 0 ? "on the left side of the window" : "on the right side of the window";
        if (column == 1) return row == 0 ? "near the top of the window" : "near the bottom of the window";
        return $"near the {(row == 0 ? "upper" : "lower")} {(column == 0 ? "left" : "right")} of the window";
    }

    internal Recording WithTitleCard(string projectName)
    {
        var opening = TitleCard.Create(Timeline.Steps, projectName);
        return this with { Timeline = Timeline with { Steps = Timeline.Steps.Insert(0, opening), CustomSteps = true } };
    }

    internal Recording WithTrainingNarration() => this with
    {
        Timeline = Timeline with
        {
            Steps = [.. Timeline.Steps.Select(step => string.IsNullOrWhiteSpace(step.Narration)
                ? step with { Narration = SlideNarration.TrainingDraft(step) }
                : step)]
        }
    };

    public Observation At(Step step)
    {
        if (step.IsTitleCard) return TitleCard.Frame;
        var index = step.SourceIndex;
        var frame = index < Events.Length ? Events[index] : Retakes![index];
        return step.Inserted ? Demonstration.NewClick(frame.Width, frame.Height, frame.Dpi) : frame;
    }

    public void Validate(Guid id)
    {
        if (id != Id || Events.IsDefault || !ValidEvents(Events) || Timeline.Revision < 1)
            throw new InvalidDataException("Invalid local recording.");
        var sources = Create(Events).Timeline.Steps;
        if (Retakes != null)
        {
            if (Retakes.Count is 0 or > SnapStep.Core.Timeline.MaxSteps || !Timeline.CustomSteps ||
                Retakes.Any(pair => pair.Key < Events.Length || pair.Key >= EvidenceLimit || pair.Value == null || !pair.Value.Valid))
                throw new InvalidDataException("Invalid replacement capture.");
            sources = sources.AddRange(Retakes.Select(pair => new Step("", FormattableString.Invariant($"evt-{pair.Key + 1:0000}"),
                ActionTarget(pair.Value.Gesture), "", "", 4)));
        }
        if (!Timeline.MatchesSource(sources) || Timeline.Steps.Any(s => s.Seconds is < 1 or > 120) ||
            Timeline.Steps.All(s => s.Hidden || s.IsTitleCard))
            throw new InvalidDataException("Invalid local recording.");
        foreach (var step in Timeline.Steps)
        {
            if (step.IsTitleCard && step.Visual != null)
                throw new InvalidDataException("A title card cannot contain a source image.");
            step.Design?.Validate();
            step.Question?.Validate();
            var frame = At(step);
            if (frame.Gesture == Gesture.Result && step.Demo != null)
                throw new InvalidDataException("A final screen cannot contain a demonstration.");
            step.Demo?.Validate(frame.Width, frame.Height);
            step.Visual?.Validate();
        }
    }
}
