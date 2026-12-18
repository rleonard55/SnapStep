namespace SnapStep.Studio;

// Sample only named tutorial commands while the selected window has focus.
// A recent press is a best-effort hint. It can be consumed by another application.
// Never infer a chord from separate taps, or carry hints across a pause or long gap.
internal sealed class NavigationShortcuts
{
    private static readonly (int Code, string Name)[] Commands =
    [
        (0x09, "Tab"), (0x0D, "Enter"), (0x1B, "Esc"), (0x25, "Left"),
        (0x26, "Up"), (0x27, "Right"), (0x28, "Down")
    ];

    private long? previous;
    private bool held;
    private bool modified;

    internal void Reset()
    {
        previous = null;
        held = modified = false;
    }

    internal string? Sample(long ms, Func<int, short> read)
    {
        short shift = read(0x10), control = read(0x11), alt = read(0x12), leftWin = read(0x5B), rightWin = read(0x5C);
        bool blocked = alt < 0 || leftWin < 0 || rightWin < 0;
        bool modifier = blocked || shift < 0 || control < 0;
        static bool Recent(short state) => (state & 1) != 0;
        bool recentModifier = Recent(shift) || Recent(control) || Recent(alt) || Recent(leftWin) || Recent(rightWin);
        bool acceptTap = previous is { } last && ms - last is >= 0 and <= 80 && !modified && !modifier && !recentModifier;
        string? command = null;
        bool down = false;
        int count = 0;
        foreach (var (code, name) in Commands)
        {
            short state = read(code);
            down |= state < 0;
            if (state >= 0 && (!acceptTap || !Recent(state))) continue;
            count++;
            if (!blocked && control >= 0)
                command = shift >= 0 ? name : name == "Tab" ? "Shift + Tab" : null;
        }
        if (control < 0 && !blocked && shift >= 0 && read(0x53) < 0)
        {
            down = true;
            count++;
            command = "Ctrl + S";
        }

        bool ready = previous.HasValue && !held;
        previous = ms;
        held = down;
        modified = modifier;
        return ready && count == 1 ? command : null;
    }
}
