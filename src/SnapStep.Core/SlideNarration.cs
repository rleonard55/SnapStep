namespace SnapStep.Core;

public static class SlideNarration
{
    // Legacy guides and steps without a narration draft still resolve from their directions.
    public static string Script(Step step)
    {
        if (!string.IsNullOrWhiteSpace(step.Narration)) return step.Narration.Trim();
        string instruction = step.Instruction.Trim();
        if (step.IsTitleCard)
        {
            string title = step.Title.Trim();
            return title + (title.EndsWith('.') || title.EndsWith('!') || title.EndsWith('?') ? " " : ". ") + instruction;
        }
        bool generic = instruction is "Click the numbered target." or "Right-click the numbered target."
            or "Double-click the numbered target." or "Drag from the numbered point to the end marker."
            or "Move to the marked position." or "Enter the example text in the highlighted field.";
        string text = !generic ? instruction : step.Demo?.Action switch
        {
            Gesture action when action.Label() is { } scroll => $"{scroll} in the marked area.",
            Gesture.Shortcut => "Press the shortcut shown on screen.",
            Gesture.TypeText => "Enter the example text in the highlighted field.",
            Gesture.Drag => "Drag from the numbered point to the end marker.",
            Gesture.Move => "Move the pointer to the marked position.",
            Gesture.DoubleClick => "Double-click the numbered target.",
            Gesture.RightClick => "Right-click the numbered target.",
            Gesture.Click => "Click the numbered target.",
            _ => instruction
        };
        if (generic && step.Visual is { Kind: not ScreenKind.Original } scene && !string.IsNullOrWhiteSpace(scene.Title))
            text = $"On the {scene.Title.Trim()} screen, " + char.ToLowerInvariant(text[0]) + text[1..];
        if (step.Demo is { Input.Length: > 0, Action: not (Gesture.TypeText or Gesture.Shortcut) })
            text += " Then enter the text shown on screen.";
        return text;
    }

    internal static string TrainingDraft(Step step)
    {
        var instruction = step.Instruction.Trim();
        var script = Script(step);
        if (step.IsTitleCard) return "Welcome to this walkthrough. " + script;

        const string typing = "Enter the example text in ";
        return step.Target switch
        {
            "Result" when instruction == Recording.ResultInstruction => "Compare your screen with the result shown here.",
            "Type text" when instruction.StartsWith(typing, StringComparison.Ordinal) =>
                (string.IsNullOrEmpty(step.Demo?.Input) ? "Enter text in " : "Type the example shown into ") + instruction[typing.Length..],
            "Type text" when instruction == "Type the expression shown." && string.IsNullOrEmpty(step.Demo?.Input) =>
                "Enter an expression in the calculator.",
            "Shortcut" => instruction switch
            {
                "Press Ctrl + S." => "Press Control plus S.",
                "Press Shift + Tab." => "Hold Shift and press Tab.",
                "Press Esc." => "Press Escape.",
                "Press Up." => "Press the Up Arrow key.",
                "Press Down." => "Press the Down Arrow key.",
                "Press Left." => "Press the Left Arrow key.",
                "Press Right." => "Press the Right Arrow key.",
                _ => script
            },
            "Drag" when instruction == "Drag from the numbered point to the end marker." =>
                "Press and hold at the highlighted point, then drag to the end marker.",
            "Move" when instruction == "Move to the marked position." => "Move the pointer to the highlighted spot.",
            "Click" or "Right-click" or "Double-click" when
                instruction.StartsWith(step.Target + " at the marker ", StringComparison.Ordinal) =>
                $"{step.Target} the highlighted spot.",
            "Click" when script.StartsWith("Click ", StringComparison.Ordinal) => "Select " + script[6..],
            _ => script
        };
    }
}
