using System.IO;
using System.Net;
using System.Text.Json;
using SnapStep.Core;

namespace SnapStep.Studio;

internal sealed record WalkthroughOptions(string Sample, bool JoinPrevious);
internal enum WalkthroughModes { Both, Guided, Quiz }

internal static class WalkthroughExport
{
    internal static bool Supports(TutorialPage page) => page.Action is "Click" or "Right-click" or "Double-click" or "Type";

    internal static bool HasSample(TutorialPage page) => page.Action == "Type" || Supports(page) && page.Input.Length > 0;

    private static double[]? Target(TutorialPage page) => page.Action == "Type" ? page.WalkthroughField : page.Outline;

    private static bool ValidTarget(double[]? box) => box is { Length: 4 } && box.All(double.IsFinite) &&
        box[0] >= 0 && box[1] >= 0 && box[2] > 0 && box[3] > 0 && box[0] + box[2] <= 1.000001 && box[1] + box[3] <= 1.000001;

    internal static string? Problem(TutorialPage[] pages, WalkthroughOptions[]? options)
    {
        if (options != null && options.Length != pages.Length) return "Review the walkthrough settings again.";
        bool hasAction = false;
        for (int i = 0; i < pages.Length; i++)
        {
            var page = pages[i];
            if (page.IsTitleCard || !page.IsAction) continue;
            string label = $"Slide {i + 1} ({page.Title})";
            if (!Supports(page))
                return $"{label} uses {page.Action}. Hide it or change its action in Guided to export a walkthrough.";
            if (!page.HasWalkthroughImage || page.Image.Length == 0)
                return $"{label} needs a screenshot. Replace its image or re-record it before exporting.";
            if (!ValidTarget(Target(page)) || HasSample(page) && !ValidTarget(page.WalkthroughField))
                return $"{label} needs a target inside its screenshot. Set the target in Guided.";
            var sample = options?[i].Sample ?? page.Input;
            if (HasSample(page))
            {
                try { Contract.Clean(sample, Demonstration.InputLimit); }
                catch (StudioException)
                {
                    return $"{label} needs valid sample text. Use Previous or Next to select it and enter a training value.";
                }
            }
            if (options?[i].JoinPrevious == true && (i == 0 || !Supports(pages[i - 1])))
                return $"{label} needs a previous action to join.";
            hasAction = true;
        }
        return hasAction ? null : "Keep at least one click or typing action visible to export a walkthrough.";
    }

    internal static async Task WriteAsync(TextWriter writer, TutorialExport book, IProgress<string> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Problem(book.Pages, book.Walkthrough) is { } message)
            throw new StudioException("walkthrough_action", message);
        var modes = book.LearnerModes switch
        {
            WalkthroughModes.Both => "both",
            WalkthroughModes.Guided => "guided",
            WalkthroughModes.Quiz => "quiz",
            _ => throw new StudioException("walkthrough_modes", "Choose which modes learners can use.")
        };

        await writer.WriteAsync(Template[0].AsMemory(), ct);
        await writer.WriteAsync(WebUtility.HtmlEncode(book.Title).AsMemory(), ct);
        await writer.WriteAsync(Template[1].AsMemory(), ct);
        await writer.WriteAsync(modes.AsMemory(), ct);
        await writer.WriteLineAsync(Template[2].AsMemory(), ct);
        int number = 0;
        for (int i = 0; i < book.Pages.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var page = book.Pages[i];
            var options = book.Walkthrough?[i];
            var action = page.IsTitleCard ? "" : page.Action;
            var sample = HasSample(page) ? (options?.Sample ?? page.Input).ReplaceLineEndings("\n") : null;
            if (action.Length > 0 && options?.JoinPrevious != true) number++;
            progress.Report($"Preparing slide {i + 1} of {book.Pages.Length}");
            // The default JSON encoder escapes script delimiters from authored text.
            var data = JsonSerializer.Serialize(new
            {
                title = page.Heading,
                instruction = page.IsTitleCard ? page.Instruction : page.Direction,
                action,
                intro = page.IsTitleCard,
                step = action.Length > 0 ? number : 0,
                target = action.Length > 0 ? Target(page) : null,
                sample = action == "Type" ? sample : null,
                afterClick = action != "Type" && sample != null ? new { target = page.WalkthroughField, sample } : null,
                question = page.Question,
                image = page.Image
            });
            if (i > 0) await writer.WriteLineAsync(",".AsMemory(), ct);
            await writer.WriteLineAsync(data.AsMemory(), ct);
        }
        await writer.WriteLineAsync("]".AsMemory(), ct);
        await writer.WriteAsync(Template[3].AsMemory(), ct);
    }

    private static readonly string[] Template = LoadTemplate();

    private static string[] LoadTemplate()
    {
        using var stream = typeof(WalkthroughExport).Assembly.GetManifestResourceStream("SnapStep.Studio.WalkthroughPlayer.html")
            ?? throw new InvalidOperationException("The walkthrough player is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split(["<!-- walkthrough-title -->", "<!-- walkthrough-modes -->",
            "<!-- walkthrough-pages -->"], StringSplitOptions.None);
    }
}
