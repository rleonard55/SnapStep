using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;

namespace SnapStep.Studio;

internal sealed record LegacyRecording(string Name, Recording Recording, Dictionary<int, byte[]> Images, int OmittedImages)
{
    internal static LegacyRecording Read(string manifest)
    {
        if (!Path.IsPathFullyQualified(manifest) || !Path.GetFileName(manifest).Equals("session.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose the session.json file from an older SnapSteps recording.");
        string folder = Path.GetDirectoryName(manifest)!;
        ProjectFolders.CheckLocation(folder);
        using var stream = OpenLocal(manifest, 8 * 1024 * 1024);
        using var document = JsonDocument.Parse(stream, new() { MaxDepth = 32 });
        var root = document.RootElement;
        string session = ReadText(root, "session_id", 100);
        var steps = Field(root, "steps");
        if (session.Length == 0 || steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() == 0)
            throw new InvalidDataException("This file is not a SnapSteps recording with saved steps.");
        var legacy = steps.EnumerateArray().ToArray();
        if (legacy.Any(step => step.ValueKind != JsonValueKind.Object))
            throw new InvalidDataException("The older recording has invalid steps.");
        bool intro = Flag(legacy[0], "is_intro") || ReadText(legacy[0], "action_type", 24) is "intro" or "intro_slide";
        var actions = legacy.Skip(intro && legacy.Length > 1 ? 1 : 0).ToArray();
        if (actions.Length > PointerRecorder.MaxActions)
            throw new StudioException("size_limit", "Import supports up to 120 recorded steps. Split the recording in SnapSteps 1.x first.");

        var images = new Dictionary<int, byte[]>();
        var events = new Observation[actions.Length];
        int bytes = 0, omitted = 0;
        for (int i = 0; i < actions.Length; i++)
        {
            var old = actions[i];
            var screen = Field(old, "screen");
            int width = Dimension(screen, "width", 1440), height = Dimension(screen, "height", 900);
            var reference = Field(old, "screenshot_file");
            if (reference.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(reference.GetString()))
            {
                if (TryImage(folder, session, reference.GetString()!, Field(old, "annotations")) is { } image &&
                    bytes + image.Bytes.Length <= 16_000_000)
                {
                    images[i] = image.Bytes;
                    bytes += image.Bytes.Length;
                    (width, height) = (image.Width, image.Height);
                }
                else omitted++;
            }
            var gesture = Field(old, "gesture");
            var action = Action(old, gesture);
            var coords = Field(old, "coordinates");
            var start = PointAt(action == Gesture.Drag ? Field(gesture, "start") : coords, width, height);
            var end = action == Gesture.Drag ? PointAt(Field(gesture, "end"), width, height, start) : start;
            string? shortcut = action == Gesture.Shortcut ? Shortcut(old) : null;
            events[i] = new(i, shortcut != null && !KnownShortcut(shortcut) ? Gesture.Move : action,
                start.X, start.Y, end.X, end.Y, width, height, 96)
                { Shortcut = shortcut != null && KnownShortcut(shortcut) ? shortcut : null };
            if (action == Gesture.Drag && Field(gesture, "path") is { ValueKind: JsonValueKind.Array } path)
            {
                var trace = new PointerTrace();
                foreach (var sample in path.EnumerateArray().Take(512)) trace.Add(PointAt(sample, width, height), 96);
                events[i] = events[i] with { Stroke = trace.Finish(end) };
            }
        }

        string name = ReadText(root, "title", 75).Trim();
        if (name.Length == 0) name = "Imported SnapSteps recording";
        var recording = Recording.Create(events);
        if (DateTimeOffset.TryParse(ReadText(root, "created_at", 48), CultureInfo.InvariantCulture, DateTimeStyles.None, out var created))
            recording = recording with { Created = created };
        var authored = recording.Timeline.Steps.ToBuilder();
        for (int i = 0; i < authored.Count; i++)
        {
            var old = actions[i];
            var step = authored[i];
            var gesture = Action(old, Field(old, "gesture"));
            string input = gesture == Gesture.Shortcut ? Shortcut(old) ?? "" : ReadText(old, "typed_text", Demonstration.InputLimit);
            if (input.Contains("input suppressed", StringComparison.OrdinalIgnoreCase) || Flag(Field(old, "target"), "is_password")) input = "";
            var timing = Number(Field(old, "duration")) ?? step.Seconds;
            authored[i] = step with
            {
                Title = Or(ReadText(old, "title", 75), step.Title),
                Instruction = Or(ReadText(old, "notes", 320), step.Instruction),
                Narration = ReadText(old, "narration_text", 600).Trim(),
                Seconds = (int)Math.Round(Math.Clamp(timing, 1, 120)),
                Hidden = Flag(old, "hidden"),
                Demo = input.Length > 0 ? Demonstration.Original(events[i]) with { Action = gesture, Input = input } : null
            };
        }
        if (authored.All(step => step.Hidden)) authored[0] = authored[0] with { Hidden = false };
        recording = recording with { Timeline = recording.Timeline with { Steps = authored.ToImmutable() } };
        if (intro && legacy.Length > 1)
        {
            recording = recording.WithTitleCard(Or(ReadText(legacy[0], "title", 75), name));
            var timeline = recording.Timeline;
            var card = timeline.Steps[0];
            recording = recording with { Timeline = timeline with { Steps = timeline.Steps.SetItem(0, card with
            {
                Instruction = Or(ReadText(legacy[0], "subtitle", 320), card.Instruction),
                Narration = ReadText(legacy[0], "narration_text", 600).Trim()
            }) } };
        }
        return new(name, recording, images, omitted);
    }

    private sealed record Frame(byte[] Bytes, int Width, int Height);

    private static Frame? TryImage(string folder, string session, string reference, JsonElement annotations)
    {
        try
        {
            string prefix = $"/api/sessions/{session}/screenshots/";
            string name = reference.StartsWith(prefix, StringComparison.Ordinal) ? reference[prefix.Length..] :
                reference.StartsWith("screenshots/", StringComparison.Ordinal) ? reference[12..] : "";
            if (name.Length is 0 or > 160 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) ||
                Path.GetExtension(name).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg")) return null;
            string screenshots = Path.Combine(folder, "screenshots");
            ProjectFolders.CheckLocation(screenshots);
            using var stream = OpenLocal(Path.Combine(screenshots, name), 32 * 1024 * 1024);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder) || decoder.Frames.Count != 1) return null;
            var source = decoder.Frames[0];
            int width = source.PixelWidth, height = source.PixelHeight;
            if (width is < 1 or > 16384 || height is < 1 or > 16384 || (long)width * height > 40_000_000) return null;
            var masks = Masks(annotations);
            if (masks == null) return null;
            double scale = Math.Min(1, Math.Min(1440d / width, 1000d / height));
            int w = Math.Max(1, (int)Math.Round(width * scale)), h = Math.Max(1, (int)Math.Round(height * scale));
            var image = new DrawingVisual();
            using (var drawing = image.RenderOpen())
            {
                drawing.DrawImage(source, new Rect(0, 0, w, h));
                foreach (var mask in masks)
                {
                    // Round outward so JPEG resampling cannot expose the edge of a covered region.
                    double x = Math.Max(0, Math.Floor(mask.Left * w) - 2), y = Math.Max(0, Math.Floor(mask.Top * h) - 2);
                    double right = Math.Min(w, Math.Ceiling(mask.Right * w) + 2), bottom = Math.Min(h, Math.Ceiling(mask.Bottom * h) + 2);
                    drawing.DrawRectangle(Brushes.Black, null, new Rect(x, y, right - x, bottom - y));
                }
            }
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(image);
            foreach (int quality in new[] { 87, 65, 45 })
            {
                var encoder = new JpegBitmapEncoder { QualityLevel = quality };
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = new MemoryStream();
                encoder.Save(output);
                if (output.Length <= 750_000) return new(output.ToArray(), width, height);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        { /* Keep the edited step without an unreadable screenshot. */ }
        return null;
    }

    private static List<Rect>? Masks(JsonElement annotations)
    {
        var result = new List<Rect>();
        if (annotations.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return result;
        if (annotations.ValueKind != JsonValueKind.Array || annotations.GetArrayLength() > 256) return null;
        foreach (var annotation in annotations.EnumerateArray())
        {
            string kind = ReadText(annotation, "kind", 25);
            if (kind is "spotlight" or "arrow" or "callout") continue;
            var geometry = Field(annotation, "geometry");
            if (kind != "blur" || Number(Field(geometry, "x")) is not double x || Number(Field(geometry, "y")) is not double y ||
                Number(Field(geometry, "width")) is not double w || Number(Field(geometry, "height")) is not double h ||
                x is < 0 or >= 1 || y is < 0 or >= 1 || w is <= 0 or > 1 || h is <= 0 or > 1) return null;
            result.Add(new Rect(x, y, Math.Min(w, 1 - x), Math.Min(h, 1 - y)));
        }
        return result;
    }

    private static FileStream OpenLocal(string path, int limit)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < 1 || info.Length > limit || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The recording contains a missing, linked, or oversized file.");
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static Gesture Action(JsonElement step, JsonElement gesture) => ReadText(step, "action_type", 32) switch
    {
        "click" when ReadText(step, "button", 12) == "right" => Gesture.RightClick,
        "click" => Gesture.Click,
        "right_click" => Gesture.RightClick,
        "double_click" => Gesture.DoubleClick,
        "drag" or "drag_drop" => Gesture.Drag,
        "type" => Gesture.TypeText,
        "shortcut" when Shortcut(step) != null => Gesture.Shortcut,
        "scroll" when Number(Field(gesture, "delta_y")) is > 0 => Gesture.ScrollUp,
        "scroll" when Number(Field(gesture, "delta_y")) is < 0 => Gesture.ScrollDown,
        "scroll" when Number(Field(gesture, "delta_x")) is > 0 => Gesture.ScrollRight,
        "scroll" => Gesture.ScrollLeft,
        _ => Gesture.Move
    };

    private static string? Shortcut(JsonElement step)
    {
        string shortcut = ReadText(step, "shortcut", 48).Trim();
        return shortcut.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant() switch
        {
            "" => null, "ENTER" or "RETURN" => "Enter", "TAB" => "Tab", "SHIFT+TAB" => "Shift + Tab",
            "ESC" or "ESCAPE" => "Esc", "CTRL+S" => "Ctrl + S", "UP" => "Up", "DOWN" => "Down",
            "LEFT" => "Left", "RIGHT" => "Right", _ => shortcut
        };
    }

    private static bool KnownShortcut(string shortcut) => shortcut is "Enter" or "Tab" or "Shift + Tab" or "Esc" or "Ctrl + S" or "Up" or "Down" or "Left" or "Right";
    private static int Dimension(JsonElement item, string key, int fallback) => (int)Math.Clamp(Number(Field(item, key)) ?? fallback, 1, 16384);
    private static Pixel PointAt(JsonElement point, int width, int height, Pixel? fallback = null)
    {
        int Coordinate(string relative, string absolute, int extent, int otherwise) => (int)Math.Round(Math.Clamp(
            Number(Field(point, relative)) is { } ratio ? ratio * extent : Number(Field(point, absolute)) ?? otherwise, 0, extent - 1));
        return new(Coordinate("rel_x", "x", width, fallback?.X ?? width / 2), Coordinate("rel_y", "y", height, fallback?.Y ?? height / 2));
    }

    private static string Or(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    private static bool Flag(JsonElement item, string key) => Field(item, key).ValueKind == JsonValueKind.True;
    private static JsonElement Field(JsonElement item, string key) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) ? value : default;
    private static double? Number(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double n) && double.IsFinite(n) ? n : null;
    private static string ReadText(JsonElement item, string key, int max)
    {
        var value = Field(item, key);
        if (value.ValueKind != JsonValueKind.String) return "";
        var text = new StringBuilder(max);
        foreach (var rune in (value.GetString() ?? "").EnumerateRunes())
        {
            if (Rune.IsControl(rune) && rune.Value is not ('\r' or '\n') ||
                rune.Value is >= 0x202a and <= 0x202e or >= 0x2066 and <= 0x2069) continue;
            if (text.Length + rune.Utf16SequenceLength > max) break;
            text.Append(rune.ToString());
        }
        return text.ToString();
    }
}
