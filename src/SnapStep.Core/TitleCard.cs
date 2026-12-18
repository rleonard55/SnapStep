namespace SnapStep.Core;

// An opening is an authored step, never an extra mouse event. Its evidence
// anchors it to the guide without copying the underlying image or input.
internal static class TitleCard
{
    internal const string Target = "Title card";
    internal const int DefaultSeconds = 3;
    internal const double AfterSpeech = .45;
    // Seven seconds was the original default. Keep saved files unchanged.
    internal static int MinimumSeconds(int seconds) => seconds == 7 ? DefaultSeconds : seconds;
    internal static double Duration(int seconds, double speech) =>
        Math.Max(MinimumSeconds(seconds), speech + AfterSpeech);
    internal static readonly Observation Frame = new(0, Gesture.Result, 800, 450, 800, 450, 1600, 900, 96);

    internal static Step Create(IEnumerable<Step> steps, string? name = null)
    {
        var visible = steps.Where(s => !s.Hidden && !s.IsTitleCard).ToArray();
        if (visible.Length == 0)
            throw new StudioException("empty_timeline", "Add a visible step before creating a title card.");
        var first = visible[0];
        var actions = visible.Where(s => s.Target != "Result").ToArray();
        bool Has(string title) => actions.Any(s => s.Title == title);
        string title, objective;
        if (Has("Type the expression") && Has("Click Equals"))
        {
            title = Has("Click Plus") ? "Add numbers in Calculator" : "Calculate an expression";
            objective = Has("Click Plus")
                ? "Enter two numbers, use Plus to add them, and check the sum with Equals."
                : "Enter an expression and use Equals to check the result.";
        }
        else
        {
            // Use only displayed action names. Never read field values, paths
            // from the project store, OCR suggestions or hidden steps.
            var labels = actions.Where(s => s.Target is "Click" or "Double-click" &&
                    s.Title.StartsWith(s.Target + " ", StringComparison.Ordinal) && s.Instruction.Contains('“'))
                .Select(s => s.Title[(s.Target.Length + 1)..]).Where(t => t.Length is > 0 and <= 55)
                .Where(t => t is not ("Back" or "Close" or "Cancel" or "Clear" or "OK"))
                .Distinct().ToArray();
            var destination = labels.LastOrDefault();
            title = destination != null ? $"Find and select {destination}" :
                Has("Type in Search") || Has("Type in Windows Search") ? "Search for an item" :
                first.Title.Contains(" · Step ", StringComparison.Ordinal) || first.Target == "Result"
                    ? "Getting started" : first.Title;
            objective = labels.Length switch
            {
                >= 2 => $"Start with “{labels[0]}” and follow the steps to reach “{destination}”.",
                1 => $"Learn where to find “{destination}” and what to expect after selecting it.",
                _ when actions.Any(s => s.Target == "Type text") =>
                    "Follow the example to see where to enter text and how to check the result.",
                _ => "Follow the highlighted actions and compare your result with the final view."
            };
        }
        if (!string.IsNullOrWhiteSpace(name) && name.Length <= 75 &&
            !DateTime.TryParseExact(name, "'Recording 'yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
            title = name.Trim();
        return new($"step-{Guid.NewGuid():N}", first.Evidence, Target, title, objective, DefaultSeconds);
    }
}
