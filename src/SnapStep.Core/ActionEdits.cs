using System.Globalization;

namespace SnapStep.Core;

// Coordinates and action labels may be shared on a reviewed request. Existing input stays local.
internal static class ActionEdits
{
    internal static readonly string[] Fields = ["action", "motion", "targetPoint", "endPoint", "viaPoint", "keyboard"];
    internal const string Guidance = """
        You may also propose these demonstration fields when explicitly requested. action is Click, RightClick,
        DoubleClick, Drag, Move, TypeText, Shortcut, ScrollUp, ScrollDown, ScrollLeft or ScrollRight.
        motion is Smooth, Recorded, Straight, Via or Instant.
        targetPoint, endPoint and viaPoint are strings "x,y" in frame pixels (origin top left, exclusive width and height).
        Use endPoint with Drag or Move and viaPoint with Via. keyboard is synthetic text (320 characters maximum)
        or a shortcut label (48 maximum). Use an empty string to clear non-shortcut input.
        Existing keyboard input is private. Never guess it. If a new value is
        needed, ask the author for a synthetic example. Do not invent coordinates for an unseen interface.
        A Result slide is a passive screenshot and cannot receive demonstration edits.
        """;

    internal static object Describe(Step step, Observation? source)
    {
        var frame = source ?? Demonstration.SampleFrame(step);
        var cue = step.Demo ?? Demonstration.Original(frame);
        return new
        {
            stepId = step.Id, frame.Width, frame.Height, action = cue.Action.ToString(), motion = cue.Motion.ToString(),
            targetPoint = Format(cue.Target), endPoint = cue.HasDestination ? Format(cue.End) : null,
            viaPoint = cue.Motion == CursorMotion.Via ? Format(cue.Bend) : null
        };
    }

    internal static (Step Step, Change Change) Suggest(Step step, Observation? frame, string field, string value)
    {
        if (frame?.Gesture == Gesture.Result) throw Invalid();
        var original = step.Demo ?? Demonstration.DefaultFor(step, frame);
        var next = field switch
        {
            "action" => original with { Action = Choice<Gesture>(value) },
            "motion" => original with { Motion = Choice<CursorMotion>(value) },
            "targetPoint" => original with { Target = Parse(value) },
            "endPoint" => original with { End = Parse(value) },
            "viaPoint" => original with { Bend = Parse(value) },
            "keyboard" => original with { Input = value },
            _ => throw Invalid()
        };
        string before = field switch
        {
            "action" => original.Action.ToString(), "motion" => original.Motion.ToString(),
            "targetPoint" => Format(original.Target), "endPoint" => Format(original.End),
            "viaPoint" => Format(original.Bend), _ => original.Input
        };
        return (step with { Demo = next }, new(step.Id, field, before, value));
    }

    private static T Choice<T>(string value) where T : struct, Enum =>
        Enum.TryParse<T>(value, out var parsed) && Enum.IsDefined(parsed) && value == parsed.ToString() ? parsed : throw Invalid();
    private static string Format(Pixel p) => FormattableString.Invariant($"{p.X},{p.Y}");
    private static Pixel Parse(string value)
    {
        var parts = value.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int x) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int y)) throw Invalid();
        return new(x, y);
    }

    internal static StudioException Invalid() => new("invalid_action", "Check the action, path and keyboard example. No changes were applied.");
}
