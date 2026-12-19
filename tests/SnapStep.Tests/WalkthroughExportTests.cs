using System.IO;
using System.Text.Json;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact]
    public Task WalkthroughExportsOnlyReviewedActionsInTheirGroupedOrder() => Sta(async () =>
    {
        var book = WalkthroughGuide();
        var folder = Directory.CreateTempSubdirectory("SnapStep_walkthrough_");
        try
        {
            var file = Path.Combine(folder.FullName, "Walkthrough.html");
            await book.SaveAsync(file, ExportKind.Walkthrough, (_, _) => throw new InvalidOperationException(),
                new Progress<string>(), default);
            var html = await File.ReadAllTextAsync(file);
            Assert.Contains("default-src 'none'", html);
            Assert.Contains("data-learner-modes=\"both\"", html);
            Assert.DoesNotContain("Raw recording value", html);
            Assert.DoesNotContain("Private narration script", html);
            Assert.DoesNotContain("<script>unexpected()", html);
            const string marker = "<script id=\"pages\" type=\"application/json\">";
            int start = html.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
            using var json = JsonDocument.Parse(html[start..html.IndexOf("</script>", start, StringComparison.Ordinal)]);
            var slides = json.RootElement.EnumerateArray().ToArray();
            Assert.Equal(new[] { "", "Click", "Type", "Click", "Right-click", "Double-click", "" },
                slides.Select(slide => slide.GetProperty("action").GetString()));
            Assert.Equal(new[] { 0, 1, 1, 1, 2, 3, 0 }, slides.Select(slide => slide.GetProperty("step").GetInt32()));
            Assert.Equal(book.Pages[1].Outline, slides[1].GetProperty("target").Deserialize<double[]>());
            Assert.Equal(book.Pages[2].WalkthroughField, slides[2].GetProperty("target").Deserialize<double[]>());
            Assert.Equal("  DEMO-<123>\nÄ  ", slides[2].GetProperty("sample").GetString());
            Assert.Equal(book.Pages[2].Instruction, slides[2].GetProperty("instruction").GetString());
            Assert.Equal(book.Pages[2].Image, slides[2].GetProperty("image").GetBytesFromBase64());
            Assert.Null(slides[1].GetProperty("sample").GetString());
            var afterClick = slides[5].GetProperty("afterClick");
            Assert.Equal("LABEL-521", afterClick.GetProperty("sample").GetString());
            Assert.Equal(book.Pages[5].WalkthroughField, afterClick.GetProperty("target").Deserialize<double[]>());
            var question = slides[5].GetProperty("question").Deserialize<StepQuestion>();
            Assert.Equal(book.Pages[5].Question!.Prompt, question!.Prompt);
            Assert.Equal(book.Pages[5].Question!.Correct, question.Correct);
            Assert.Equal(book.Pages[5].Question!.Choices.ToArray(), question.Choices.ToArray());
            if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } output)
                File.Copy(file, Path.Combine(output, "Walkthrough.html"), true);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                book.SaveAsync(file, ExportKind.Walkthrough, null, new Progress<string>(), new CancellationToken(true)));
            var unsupported = book with { Pages = [.. book.Pages, book.Pages[1] with { Action = "Drag" }], Walkthrough = null };
            var error = await Assert.ThrowsAsync<StudioException>(() =>
                unsupported.SaveAsync(file, ExportKind.Walkthrough, null, new Progress<string>(), default));
            Assert.Contains("uses Drag", error.Message);
            Assert.Equal(html, await File.ReadAllTextAsync(file));
            Assert.Single(Directory.EnumerateFiles(folder.FullName));
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task WalkthroughExportsOnlyTheSelectedLearnerMode() => Sta(async () =>
    {
        var book = WalkthroughGuide();
        var folder = Directory.CreateTempSubdirectory("SnapStep_walkthrough_modes_");
        try
        {
            var path = Path.Combine(folder.FullName, "Walkthrough.html");
            foreach (var (mode, value) in new[] { (WalkthroughModes.Guided, "guided"), (WalkthroughModes.Quiz, "quiz") })
            {
                var configured = book with { LearnerModes = mode };
                await configured.SaveAsync(path, ExportKind.Walkthrough, null, new Progress<string>(), default);
                var html = await File.ReadAllTextAsync(path);
                Assert.Contains($"data-learner-modes=\"{value}\"", html);
                Assert.DoesNotContain("<!-- walkthrough-modes -->", html);
            }
            var before = await File.ReadAllTextAsync(path);
            var invalid = book with { LearnerModes = (WalkthroughModes)(-1) };
            var error = await Assert.ThrowsAsync<StudioException>(() =>
                invalid.SaveAsync(path, ExportKind.Walkthrough, null, new Progress<string>(), default));
            Assert.Equal("walkthrough_modes", error.Code);
            Assert.Equal(before, await File.ReadAllTextAsync(path));
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task WalkthroughRejectsInvalidTargetsImagesSamplesAndGrouping() => Sta(() =>
    {
        var book = WalkthroughGuide();
        var click = book.Pages[1];
        var type = book.Pages[2];
        Assert.Null(WalkthroughExport.Problem([click, type], null));
        Assert.Contains("needs a target", WalkthroughExport.Problem([click with { Outline = [.95, .95, .2, .2] }], null));
        Assert.Contains("needs a screenshot", WalkthroughExport.Problem([click with { HasWalkthroughImage = false }], null));
        Assert.Contains("needs valid sample text", WalkthroughExport.Problem([type with { Input = "  " }], null));
        Assert.Contains("needs valid sample text", WalkthroughExport.Problem([type], [new("sample\0", false)]));
        Assert.Contains("needs a previous action", WalkthroughExport.Problem([book.Pages[0], click],
            [new("", false), new("", true)]));
        Assert.Contains("Keep at least one", WalkthroughExport.Problem([book.Pages[^1]], null));
        return Task.CompletedTask;
    });

    private static TutorialExport WalkthroughGuide()
    {
        var source = PracticeGuide();
        var step = Snapshot.Sample().Steps[0] with { Title = "Open the form", Instruction = "Click New." };
        var frame = new Observation(0, Gesture.Click, 216, 70, 216, 70, 804, 510, 96) { ControlBounds = new(200, 55, 80, 32) };
        var click = TutorialExport.Page(step, frame, Demonstration.Original(frame), null, source.Pages[0].Image);
        var field = new Observation(1, Gesture.TypeText, 430, 235, 430, 235, 804, 510, 96) { FieldSize = new(240, 38) };
        var type = TutorialExport.Page(step with { Title = "Enter the sample", Instruction = "Enter text. </script><script>unexpected()" },
            field, Demonstration.Original(field) with { Input = "Raw recording value" }, null, source.Pages[0].Image);
        return source with
        {
            Pages =
            [
                click with { Title = "Create a label", Action = "", IsTitleCard = true },
                click with { Script = "Private narration script" },
                type,
                click with { Title = "Save the label", Instruction = "Click Save.", Outline = [.7, .73, .16, .08] },
                click with { Title = "Open the menu", Instruction = "Right-click New.", Action = "Right-click" },
                TutorialExport.Page(step with { Title = "Open the label", Instruction = "Double-click the label." },
                    frame, Demonstration.Original(frame) with { Action = Gesture.DoubleClick, Input = "LABEL-521" },
                    null, source.Pages[0].Image) with
                {
                    Question = new("Which screen opened?", ["The label details", "The label list"], 0)
                },
                source.Pages[^1]
            ],
            Walkthrough = [new("", false), new("", false), new("  DEMO-<123>\r\nÄ  ", true), new("", true),
                new("", false), new("LABEL-521", false), new("", false)]
        };
    }
}
