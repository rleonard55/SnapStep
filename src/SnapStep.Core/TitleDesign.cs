using System.Globalization;
using System.Text.Json.Serialization;

namespace SnapStep.Core;

// The design is independent of the source event. Never expose a local photo to either assistant.
public sealed record TitleDesign(string Background = "Default", string Artwork = "Screens", string Badge = "WALKTHROUGH")
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Photo { get; init; }

    internal static readonly TitleDesign Default = new();
    internal static readonly string[] Fields = ["titleBackground", "titleArtwork", "titleBadge"];
    internal const string Guidance = """
        For a Title card, edit title, instruction (learning objective), narration, seconds, hidden and these design fields.
        titleBackground is Default, a solid #RRGGBB, or a two-color gradient #RRGGBB|#RRGGBB.
        Changing the background replaces any imported image. Keep the background unless asked to change it.
        titleBadge is a short label above the title (up to 32 characters, empty to hide).
        titleArtwork is Screens (original illustration), Rings, None (plain background), or a custom vector image.
        For an image request, design a relevant original illustration on the right using titleArtwork. Use
        Draw|shape|shape... with 1-16 layered shapes, 600 characters total. Each shape is a space-separated
        kind, #RRGGBB and integers from 0 to 100 in a square from top left to bottom right. Use
        circle color cx cy radius, rect color x y width height, line color x1 y1 x2 y2 or poly color x1 y1 x2 y2 x3 y3 ...
        Example: Draw|circle #245889 50 50 48|rect #FFFFFF 22 23 56 54|poly #076878 40 36 64 50 40 64
        No code, paths, links, image data, screenshot edits, pointer or keyboard actions on title cards.
        """;

    internal static object Describe(Step step)
    {
        var style = step.Design ?? Default;
        return new { titleBackground = style.Background, titleArtwork = style.Artwork, titleBadge = style.Badge };
    }

    internal static bool IsColor(string value) =>
        value.Length == 7 && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit);

    internal void Validate()
    {
        if (Background == null || Artwork == null || Badge == null || Badge.Contains('\n') || Badge.Contains('\r'))
            throw Invalid();
        if (Background == "Photo")
        {
            if (Photo is not { Length: > 0 and <= 1_400_000 }) throw Invalid();
        }
        else if (Photo != null || Background != "Default" &&
            (Background.Split('|') is not { Length: 1 or 2 } colors || !colors.All(IsColor))) throw Invalid();
        Contract.Clean(Badge, 32, true);
        if (Artwork is not ("Screens" or "None" or "Rings")) _ = Shapes();
    }

    // Only numeric primitives reach WPF. No model-provided markup or drawing code is executed.
    internal List<(string Kind, string Color, int[] Values)> Shapes()
    {
        var parts = Contract.Clean(Artwork, 600).Split('|');
        if (parts.Length is < 2 or > 17 || parts[0] != "Draw") throw Invalid();
        var shapes = new List<(string, string, int[])>();
        foreach (var part in parts.Skip(1))
        {
            var tokens = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 5 || !IsColor(tokens[1])) throw Invalid();
            int[] v = tokens.Skip(2).Select(s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture,
                out var n) && n is >= 0 and <= 100 ? n : throw Invalid()).ToArray();
            bool valid = tokens[0] switch
            {
                "circle" => v.Length == 3 && v[2] > 0,
                "rect" => v.Length == 4 && v[2] > 0 && v[3] > 0,
                "line" => v.Length == 4 && (v[0] != v[2] || v[1] != v[3]),
                "poly" => v.Length >= 6 && v.Length % 2 == 0,
                _ => false
            };
            if (!valid) throw Invalid();
            shapes.Add((tokens[0], tokens[1], v));
        }
        return shapes;
    }

    internal static StudioException Invalid() => new("invalid_title_design",
        "Check the title card background and artwork. Use a hex color, two colors separated by |, or Default.");
}

internal sealed record DesignEdit(string StepId, string Evidence, string Key, string Value)
    : StepCommand(StepId, Evidence, Value)
{
    internal override string Field => Key;
    internal const string Id = "step.edit_title_design";
    internal string? ImportedPhoto { get; init; }

    internal (Step, Change) Plan(Step step)
    {
        if (!step.IsTitleCard) throw new StudioException("invalid_field", "Choose a title card for design edits.");
        var current = step.Design ?? TitleDesign.Default;
        string value = Contract.Clean(Value, 600, Key == "titleBadge");
        (TitleDesign next, string before) = Key switch
        {
            "titleBackground" when value != "Photo" || ImportedPhoto != null =>
                (current with { Background = value, Photo = ImportedPhoto }, current.Background),
            "titleArtwork" => (current with { Artwork = value }, current.Artwork),
            "titleBadge" => (current with { Badge = value }, current.Badge),
            _ => throw TitleDesign.Invalid()
        };
        next.Validate();
        return (step with { Design = next == TitleDesign.Default ? null : next },
            new(step.Id, Field, before, ImportedPhoto == null ? value : "New background image"));
    }
}
