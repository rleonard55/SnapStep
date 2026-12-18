using System.Collections.Immutable;
using System.Globalization;

namespace SnapStep.Core;

public enum ScreenKind { Original, Form, List, Confirmation }
public enum MarkKind { Arrow, Highlight, Outline, Number, Text, Cover, Underline }
public enum MarkColor { Blue, Violet, Red, Gold }

public sealed record Annotation(int Slot, MarkKind Kind, Pixel Start, Pixel End, MarkColor Color, string Caption)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? ScalePercent { get; init; }
    public string Describe() => $"{Kind}  ·  {Start.X}%,{Start.Y}% → {End.X}%,{End.Y}%  ·  {Color}  {Caption}".TrimEnd();
    internal void Validate()
    {
        if (ScalePercent is < 50 or > 250 || Slot is < 1 or > Screenshot.MaxMarks || !Enum.IsDefined(Kind) || !Enum.IsDefined(Color) ||
            !Start.Inside(101, 101) || !End.Inside(101, 101) || Start == End ||
            Kind is MarkKind.Highlight or MarkKind.Outline or MarkKind.Cover &&
                (Start.X == End.X || Start.Y == End.Y))
            throw ScreenEdits.Invalid();
        Contract.Clean(Caption, 96, Kind != MarkKind.Text);
    }
}

// An authoring layer over immutable evidence. Points are percentages of the image, never desktop coordinates.
public sealed record Screenshot(ScreenKind Kind, string Title, string Field, string Value, string Button,
    ImmutableArray<Annotation> Marks)
{
    public const int MaxMarks = 8;
    public static Screenshot Original => new(ScreenKind.Original, "", "", "", "", []);
    public void Validate()
    {
        if (!Enum.IsDefined(Kind) || Marks.IsDefault || Marks.Length > MaxMarks ||
            Marks.Any(m => m == null) || Marks.Select(m => m.Slot).Distinct().Count() != Marks.Length)
            throw ScreenEdits.Invalid();
        Contract.Clean(Title, 72, Kind == ScreenKind.Original);
        Contract.Clean(Field, 48, true);
        Contract.Clean(Value, 96, true);
        Contract.Clean(Button, 32, true);
        foreach (var item in Marks) item.Validate();
    }

    public string Description => Kind == ScreenKind.Original ? "Original" : $"{Kind} · {Title} · {Field} · {Value} · {Button}";
}

internal static class ScreenEdits
{
    internal static readonly string[] Fields = ["screen", .. Enumerable.Range(1, Screenshot.MaxMarks).Select(i => $"mark{i}"), "layerOrder"];
    internal const string Guidance = """
        For explicit screenshot edits, generate a labeled synthetic training screen with field 'screen', value
        'Form|Title|Label|Example|Button', 'List|Title|Column|Row|Button' or 'Confirmation|Title|Message|Detail|Button'.
        Use 'Original' to restore the original background. Preserve the original unless asked to replace it.
        For annotations use mark1 through mark8. Value 'Arrow|10,20|42,55|Blue|caption' uses two points
        as integer percentages (0 to 100) from the image top left. Kinds are Arrow, Highlight, Outline,
        Number, Text, Cover, Underline. Colors are Blue, Violet, Red, Gold. Use an empty last part for no caption.
        Use @keep as the caption to retain local text. Append |150 to Text or Number to set size (50..250 percent).
        For layerOrder supply all occupied slots in back-to-front order, e.g. 2,1,3. Do not combine with mark edits.
        Use 'remove' to delete one mark. Choose unused slots when adding. Never claim to see an image or
        to erase original pixels. Use supplied positions or synthetic layout. Ask for missing target locations.
        """;

    internal static object Describe(Step step)
    {
        var shot = step.Visual ?? Screenshot.Original;
        return new { stepId = step.Id, background = shot.Kind.ToString(),
            marks = shot.Marks.Select(a => new { a.Slot, kind = a.Kind.ToString(), a.Start, a.End, color = a.Color.ToString(), a.ScalePercent }) };
    }

    internal static (Step Step, Change Change) Suggest(Step step, string field, string value)
    {
        var shot = step.Visual ?? Screenshot.Original;
        string before, after;
        var pieces = value.Split('|');
        if (field == "screen")
        {
            before = shot.Description;
            if (value == "Original") shot = Screenshot.Original with { Marks = shot.Marks };
            else if (pieces.Length == 5 && Choice<ScreenKind>(pieces[0]) is { } type && type != ScreenKind.Original)
                shot = new(type, pieces[1], pieces[2], pieces[3], pieces[4], shot.Marks);
            else throw Invalid();
            after = shot.Description;
        }
        else if (field == "layerOrder")
        {
            var slots = shot.Marks.OrderBy(m => m.Slot).ToArray();
            var order = value.Split(',', StringSplitOptions.TrimEntries);
            var keys = slots.Select(m => m.Slot.ToString(CultureInfo.InvariantCulture)).ToArray();
            if (!keys.SequenceEqual(order.Order(StringComparer.Ordinal))) throw Invalid();
            before = string.Join(",", keys);
            after = string.Join(",", order);
            shot = shot with { Marks = [.. order.Select((key, i) =>
                slots[Array.IndexOf(keys, key)] with { Slot = slots[i].Slot })] };
        }
        else
        {
            int slot = Array.IndexOf(Fields, field);
            if (slot < 1) throw Invalid();
            var prior = shot.Marks.SingleOrDefault(a => a.Slot == slot);
            static string DescribeMark(Annotation mark) => mark.Describe() +
                (mark.ScalePercent is { } scale ? $" · {scale}%" : "");
            before = prior == null ? "" : DescribeMark(prior);
            var marks = shot.Marks.Where(m => m.Slot != slot).ToList();
            after = "";
            if (value != "remove")
            {
                if (pieces.Length is not (5 or 6)) throw Invalid();
                var kind = Choice<MarkKind>(pieces[0]);
                int? scale = prior?.Kind == kind ? prior.ScalePercent : null;
                if (pieces.Length == 6)
                {
                    if (kind is not (MarkKind.Number or MarkKind.Text) ||
                        !int.TryParse(pieces[5], NumberStyles.None, CultureInfo.InvariantCulture, out int size)) throw Invalid();
                    scale = size;
                }
                var next = new Annotation(slot, kind, Point(pieces[1]), Point(pieces[2]),
                    Choice<MarkColor>(pieces[3]), pieces[4] == "@keep" ? prior?.Caption ?? throw Invalid() : pieces[4])
                    { ScalePercent = scale };
                marks.Add(next);
                after = DescribeMark(next);
            }
            shot = shot with { Marks = [.. marks.OrderBy(m => m.Slot)] };
        }
        shot.Validate();
        return (step with { Visual = shot }, new(step.Id, field, before, after));
    }

    internal static StudioException Invalid() => new("invalid_screenshot", "Check screen labels and annotation points. Draw inside the image and add a caption for text.");
    private static T Choice<T>(string value) where T : struct, Enum =>
        Enum.TryParse<T>(value, out var parsed) && Enum.IsDefined(parsed) && parsed.ToString() == value ? parsed : throw Invalid();
    private static Pixel Point(string text)
    {
        var xy = text.Split(',', StringSplitOptions.TrimEntries);
        if (xy.Length == 2 && int.TryParse(xy[0], NumberStyles.None, CultureInfo.InvariantCulture, out int x) &&
            int.TryParse(xy[1], NumberStyles.None, CultureInfo.InvariantCulture, out int y)) return new(x, y);
        throw Invalid();
    }
}
