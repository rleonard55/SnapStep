namespace SnapStep.Core;

public static class SlideNarration
{
    // Resolve on demand so an edit, reorder or undo never leaves a stale generated script.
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
}
