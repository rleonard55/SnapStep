using System.Globalization;
using System.Windows;
using SnapStep.Core;

namespace SnapStep.Studio;

internal static class TypingPlayback
{
    // Express the field as a fraction of its source image so the same placement survives resizing.
    // Older recordings only have the center point. Keep document-sized providers compact.
    internal static double[] Size(Observation frame) =>
        frame.FieldSize is Pixel size && size.Y <= frame.Height * .3
            ? [(double)size.X / frame.Width, (double)size.Y / frame.Height]
            : [Math.Min(.35, 300d / frame.Width), Math.Min(.07, 36d / frame.Height)];

    internal static Rect Field(Rect image, Point center, double[] size)
    {
        double w = image.Width * size[0], h = image.Height * size[1];
        return new(image.X + Math.Clamp(center.X - image.X - w / 2, 0, image.Width - w),
            image.Y + Math.Clamp(center.Y - image.Y - h / 2, 0, image.Height - h), w, h);
    }

    // Decide once from the complete demonstration so the text never switches sides mid-entry.
    internal static bool AlignRight(string input) => input.Any(char.IsDigit) &&
        input.All(c => char.IsDigit(c) || " .,+-−*/×÷=()%".Contains(c));

    internal static string At(string input, int[] letters, double time, double start, double seconds, bool reduced = false)
    {
        if (time < start) return "";
        var progress = Math.Clamp((time - start) / ((seconds - start) * .8), 0, 1);
        int count = (int)(letters.Length * progress);
        return reduced || count >= letters.Length ? input : input[..letters[count]] + "▏";
    }

    // Video uses a bounded number of stills. Group graphemes when the typing rate exceeds the frame budget.
    internal static IEnumerable<(string Text, TimeSpan Duration)> Frames(TutorialPage page, TimeSpan speech, TimeSpan duration)
    {
        var letters = StringInfo.ParseCombiningCharacters(page.Input);
        if (letters.Length == 0)
        {
            yield return ("", duration);
            yield break;
        }
        int count = Math.Min(letters.Length, Math.Clamp((int)((page.Seconds - page.InputStart) * 9), 1, 24));
        var previous = TimeSpan.Zero;
        string text = "";
        for (int i = 0; i <= count; i++)
        {
            int end = (int)Math.Ceiling(i * (double)letters.Length / count);
            var at = speech + TimeSpan.FromSeconds(page.InputStart + (page.Seconds - page.InputStart) * .8 * end / letters.Length);
            if (at > previous) yield return (text, at - previous);
            previous = at;
            text = end == letters.Length ? page.Input : page.Input[..letters[end]] + "▏";
        }
        yield return (text, duration - previous);
    }
}
