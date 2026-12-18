namespace SnapStep.Core;

internal enum ClickedRole { Button, Item, MenuItem, Tab, CheckBox, Link, List, Field, ColumnHeader, AddressBar }

// Transient during capture. Save the resulting title and instruction through the existing editor model.
internal sealed record ClickedControl(string? Name, ClickedRole Role)
{
    internal ControlBounds? Bounds { get; init; }
    private static readonly string[] Roles = Enum.GetValues<ClickedRole>().Select(r => new ClickedControl(null, r).Kind).ToArray();
    internal static bool KnownRole(string role) => Roles.Contains(role, StringComparer.Ordinal);

    internal static string? CleanLabel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 512) return null;
        string label = string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        try { Contract.Clean(label, 512); }
        catch (StudioException) { return null; }

        const int limit = 55;
        if (label.Length <= limit) return label;
        int end = limit - 1;
        if (char.IsHighSurrogate(label[end - 1])) end--;
        return label[..end].TrimEnd() + "…";
    }

    internal string Kind => Role switch
    {
        ClickedRole.MenuItem => "menu item", ClickedRole.CheckBox => "checkbox", ClickedRole.List => "list",
        ClickedRole.ColumnHeader => "column header", ClickedRole.AddressBar => "address bar",
        _ => Role.ToString().ToLowerInvariant()
    };

    internal (string Title, string Instruction) Guide(Observation observation, string action)
    {
        string target = Role == ClickedRole.AddressBar ? "the address bar" : Name is { } label
            ? Role is ClickedRole.Item or ClickedRole.MenuItem ? $"“{label}”" : $"the “{label}” {Kind}"
            : $"the highlighted {Kind}";
        string title = Name ?? Kind;
        string instruction = observation.Gesture == Gesture.Drag
            ? $"Drag {target} to the end marker."
            : $"{action} {target}.";
        return ($"{action} {title}", instruction);
    }
}
