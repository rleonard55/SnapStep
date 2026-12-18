using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace SnapStep.Studio;

// Local suggestions only. The recognizer gets a small crop, never the whole desktop.
internal static class LocalOcr
{
    internal readonly record struct Word(string Text, Rect Box, int Line);
    internal sealed record Suggestion(string Label, string Title, string Instruction);

    internal static bool NeedsLabel(Step step, Observation frame)
    {
        if (frame.Gesture is not (Gesture.Click or Gesture.DoubleClick or Gesture.RightClick)
            || step.Demo != null && step.Demo.Action != frame.Gesture ||
            step.Visual is { Kind: not ScreenKind.Original } || step.Visual?.Marks.Length > 0) return false;
        string prefix = step.Target + " ";
        return step.Title.StartsWith(prefix, StringComparison.Ordinal) &&
            (step.Title.StartsWith(prefix + "· Step ", StringComparison.Ordinal) &&
             step.Instruction.StartsWith(prefix + "at the marker ", StringComparison.Ordinal) ||
             step.Instruction.StartsWith(prefix + "the highlighted ", StringComparison.Ordinal));
    }

    internal static Suggestion? Suggest(string? label, Observation frame, Step step)
    {
        if (label == null || !NeedsLabel(step, frame)) return null;
        var field = label is "Filter" or "Search";
        if (!field && step.Instruction.Contains("highlighted field", StringComparison.Ordinal)) return null;
        var control = new ClickedControl(label, field ? ClickedRole.Field : ClickedRole.Item);
        var (title, instruction) = control.Guide(frame, step.Target);
        return new(label, title, instruction);
    }

    internal static Int32Rect Crop(BitmapSource image, Observation frame, Pixel point)
    {
        if (!point.Inside(frame.Width, frame.Height)) throw new InvalidDataException("Click is outside the image.");
        int x = (int)((long)point.X * image.PixelWidth / frame.Width);
        int y = (int)((long)point.Y * image.PixelHeight / frame.Height);
        int left = Math.Max(0, x - 170), top = Math.Max(0, y - 40);
        return new(left, top, Math.Min(image.PixelWidth, x + 170) - left, Math.Min(image.PixelHeight, y + 40) - top);
    }

    internal static string? Select(IEnumerable<Word> words, Point point)
    {
        // Split distant buttons on the same OCR line. Rank whole labels, rejecting uncertain rows.
        var phrases = new List<(Rect Box, string Text)>();
        foreach (var line in words.GroupBy(word => word.Line))
        {
            var box = Rect.Empty;
            var text = "";
            foreach (var word in line.OrderBy(w => w.Box.Left))
            {
                if (!box.IsEmpty && word.Box.Left - box.Right > Math.Max(10, box.Height * .85))
                {
                    phrases.Add((box, text));
                    box = Rect.Empty;
                    text = "";
                }
                box.Union(word.Box);
                text = (text + " " + word.Text).Trim();
            }
            if (!box.IsEmpty) phrases.Add((box, text));
        }
        double Distance(Rect box)
        {
            double dx = Math.Max(0, Math.Max(box.Left - point.X, point.X - box.Right));
            double dy = Math.Max(0, Math.Max(box.Top - point.Y, point.Y - box.Bottom));
            return dy > Math.Max(4, box.Height * .55) ? double.PositiveInfinity : dx + dy * 3;
        }
        var nearest = phrases.Select(p => (p.Text, Distance: Distance(p.Box)))
            .Where(p => p.Distance <= 38).OrderBy(p => p.Distance).Take(2).ToArray();
        if (nearest.Length == 0 || nearest.Length == 2 && nearest[1].Distance - nearest[0].Distance < 7) return null;
        string candidate = nearest[0].Text.Trim(' ', '|', '•', '·');
        if (candidate.Length is < 2 or > 55 || !candidate.Any(char.IsLetter) || candidate.Count(char.IsDigit) > 4 ||
            candidate.IndexOfAny(['@', ':', '\\', '/', '=', '<', '>', '*', '•']) >= 0 ||
            !TrainingText.AllowedField(candidate)) return null;
        if (candidate.Equals("Search", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("Search ", StringComparison.OrdinalIgnoreCase)) return "Search";
        if (candidate.Equals("Filter", StringComparison.OrdinalIgnoreCase)) return "Filter";
        return ClickedControl.CleanLabel(candidate);
    }

    internal static string? SelectEntry(IEnumerable<Word> words)
    {
        var candidates = words.Take(2).ToArray();
        if (candidates.Length != 1) return null;
        string text = candidates[0].Text;
        return text.Length is >= 2 and <= 32 && text.All(c => char.IsLetterOrDigit(c) || c == '-') &&
            text.Count(char.IsDigit) <= 4 && TrainingText.AllowedField(text) ? text : null;
    }

    internal static Int32Rect? FieldCrop(BitmapSource image, Observation frame, Pixel size)
    {
        if (size.X is < 24 or > 900 || size.Y is < 12 or > 100) return null;
        double sx = image.PixelWidth / (double)frame.Width, sy = image.PixelHeight / (double)frame.Height;
        int left = (int)Math.Ceiling((frame.X - size.X / 2 + 2) * sx);
        int top = (int)Math.Ceiling((frame.Y - size.Y / 2 + 2) * sy);
        int right = (int)Math.Floor((frame.X + size.X / 2 - 2) * sx);
        int bottom = (int)Math.Floor((frame.Y + size.Y / 2 - 2) * sy);
        if (left < 0 || top < 0 || right > image.PixelWidth || bottom > image.PixelHeight ||
            right - left is < 8 or > 900 || bottom - top is < 6 or > 100) return null;
        return new(left, top, right - left, bottom - top);
    }

    internal static async Task<string?> ReadAsync(BitmapSource image, Observation frame, Pixel point, CancellationToken ct,
        Pixel? fieldSize = null)
    {
        ct.ThrowIfCancellationRequested();
        var engine = OcrEngine.TryCreateFromUserProfileLanguages() ??
            throw new NotSupportedException("No local OCR language available.");
        var region = fieldSize is Pixel size ? FieldCrop(image, frame, size) : Crop(image, frame, point);
        if (region is not { } area) return null;
        var pixels = new CroppedBitmap(image, area);
        var scaled = new TransformedBitmap(pixels, new ScaleTransform(3, 3));
        var converted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
        int stride = converted.PixelWidth * 4;
        byte[] data = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(data, stride, 0);
        using var writer = new DataWriter();
        writer.WriteBytes(data);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(), BitmapPixelFormat.Bgra8,
            converted.PixelWidth, converted.PixelHeight, BitmapAlphaMode.Ignore);
        var result = await engine.RecognizeAsync(bitmap).AsTask(ct);
        ct.ThrowIfCancellationRequested();
        var words = result.Lines.SelectMany((line, index) => line.Words.Select(w =>
        {
            var r = w.BoundingRect;
            return new Word(w.Text, new Rect(r.X / 3, r.Y / 3, r.Width / 3, r.Height / 3), index);
        }));
        if (fieldSize != null) return SelectEntry(words);
        return Select(words, new Point(point.X * (double)image.PixelWidth / frame.Width - area.X,
            point.Y * (double)image.PixelHeight / frame.Height - area.Y));
    }
}

public partial class MainWindow
{
    private CancellationTokenSource? ocrJob;
    private LocalOcr.Suggestion? localSuggestion;

    private readonly Dictionary<int, Pixel> typingCrops = [];
    private string? typingSuggestion;

    private void SetTypingCrops(Recording project, RecordingBar bar)
    {
        if (recording?.Id != project.Id || bar.OcrFields.Count == 0) return;
        for (int i = 0; i < project.Events.Length; i++)
            if (bar.OcrFields.TryGetValue(project.Events[i], out var size)) typingCrops[i] = size;
        UpdateOcr();
    }

    private void ClearOcr()
    {
        ocrJob?.Cancel();
        ocrJob = null;
        localSuggestion = null;
        typingSuggestion = null;
        OcrPanel.Visibility = Visibility.Collapsed;
        UseOcr.Visibility = Visibility.Collapsed;
        OcrResult.Text = "";
    }

    private void OcrChanged(object sender, RoutedEventArgs args)
    {
        if (initialized) UpdateOcr();
    }

    private async void UpdateOcr()
    {
        ClearOcr();
        if (!HasProject || recording == null || mode != Mode.Guided || player.IsEnabled || previewPosition ||
            editingImage || timeline.Pending != null || Dirty ||
            Active.Inserted || !localImages.TryGetValue(Active.SourceIndex, out var bytes)) return;
        Pixel? fieldSize = Frame.Gesture == Gesture.TypeText && Active.Demo == null && Active.Visual == null &&
            typingCrops.TryGetValue(Active.SourceIndex, out var size) ? size : null;
        if (fieldSize == null && !LocalOcr.NeedsLabel(Active, Frame)) return;
        OcrPanel.Visibility = Visibility.Visible;
        if (LocalOcrEnabled.IsChecked != true)
        {
            OcrResult.Text = "Local OCR is off. Enable it in Settings for suggestions.";
            return;
        }
        OcrResult.Text = fieldSize != null ? "Checking the field image on this PC…" : "Reading the area around this click on this PC…";
        var step = Active;
        var frame = Frame;
        var point = CurrentDemo.Target;
        using var job = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        ocrJob = job;
        try
        {
            await Task.Delay(140, job.Token);
            var label = await Task.Run(() => LocalOcr.ReadAsync(Decode(bytes), frame, point, job.Token, fieldSize), job.Token);
            if (job != ocrJob || !HasProject || Active != step || Dirty || player.IsEnabled) return;
            if (fieldSize != null)
            {
                typingSuggestion = label;
                OcrResult.Text = label == null ? "No clear text. Enter the example below." : $"Check local OCR   ·   {label}";
                UseOcr.Visibility = Visible(label != null);
                return;
            }
            localSuggestion = LocalOcr.Suggest(label, frame, step);
            OcrResult.Text = localSuggestion == null ? "No clear label near the click. You can edit the instruction below." :
                $"Suggested target   ·   {localSuggestion.Label}";
            UseOcr.Visibility = Visible(localSuggestion != null);
        }
        catch (Exception ex) when (WindowImages.Unavailable(ex) || ProjectFailure(ex) || ex is COMException or TimeoutException)
        {
            if (ocrJob == job) OcrResult.Text = "Local recognition unavailable. You can still edit this step.";
        }
        finally { if (ocrJob == job) ocrJob = null; }
    }

    private void UseOcrClick(object sender, RoutedEventArgs e)
    {
        if (!HasProject || Dirty || player.IsEnabled) return;
        if (typingSuggestion is { } entry)
        {
            ClearOcr();
            CueInput.Text = entry;
            CueInput.Focus();
            Show("Local OCR suggestion added to your draft. Check the text before saving.");
            return;
        }
        if (localSuggestion is not { } suggested) return;
        ClearOcr();
        TitleInput.Text = suggested.Title;
        Instruction.Text = suggested.Instruction;
        Show("Local OCR suggestion added to your draft. Check the wording before saving.");
    }
}
