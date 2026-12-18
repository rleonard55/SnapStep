using System.IO;
using System.Windows;
using System.Windows.Controls;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    private static Recording Calculation()
    {
        Observation At(int n, Gesture action) => new(n, action, 75, 60, 75, 60, 450, 300, 96);
        return Recording.Create([At(1, Gesture.TypeText), At(2, Gesture.Click), At(3, Gesture.TypeText), At(4, Gesture.Click)],
            new Dictionary<int, ClickedControl>
            {
                [0] = new("expression", ClickedRole.Field), [1] = new("Plus", ClickedRole.Button),
                [2] = new("expression", ClickedRole.Field), [3] = new("Equals", ClickedRole.Button)
            }).WithFieldValues(new Dictionary<int, string> { [0] = "123", [2] = "456" });
    }

    [Fact]
    public Task NarratedOpeningAdvancesLinearlyAndLeavesOnlyAShortBeat() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_title_clock_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var source = Calculation().WithTitleCard("Opening");
            profile.SaveRecording(source, []);
            var requests = new List<TaskCompletionSource<bool>>();
            var studio = new MainWindow(profile, false, new(null, TimeProvider.System), speak: (_, _, _) =>
            {
                var request = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                requests.Add(request);
                return request.Task;
            });
            new System.Windows.Interop.WindowInteropHelper(studio).EnsureHandle();
            studio.SwitchTo(source.Id);
            studio.Speed.SelectedIndex = 5;
            Push(studio.RestartButton);
            var wall = System.Diagnostics.Stopwatch.StartNew();
            while (wall.Elapsed.TotalSeconds < 1.8)
            {
                await Task.Delay(75);
                Assert.InRange(Math.Abs(studio.Seek.Value - wall.Elapsed.TotalSeconds * 2), 0, .35);
                Assert.Equal(0, studio.ActionPosition);
            }
            Assert.Single(requests);
            var position = studio.Seek.Indicator / studio.Seek.Maximum;
            var release = studio.Seek.Value;
            requests[0].SetResult(true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            while (requests.Count == 1) await Task.Delay(10, timeout.Token);
            Assert.InRange(studio.Seek.Segments[0].End - release, .449, .61);
            Assert.True(studio.Seek.Indicator / studio.Seek.Maximum > position);
            Push(studio.PlayButton);
            requests[1].SetResult(true);
            studio.Close();
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task ScrubberKeepsPositionWhenAnEstimateChangesAndSeeksBackToSameTime() => Sta(() =>
    {
        var steps = Snapshot.Sample().Steps;
        var bar = new StepScrubber();
        bar.Arrange(new Rect(0, 0, 1016, 40));
        bar.SetSteps(steps);
        bar.Value = 8;
        double ratio = bar.Indicator / bar.Maximum;
        bar.SetSteps(steps, s => s.Seconds + 2, true);
        Assert.Equal(ratio, bar.Indicator / bar.Maximum, 6);
        foreach (double t in new[] { 0d, 3, 8, 9, 11, bar.Maximum })
        {
            bar.Value = t;
            Assert.Equal(t, bar.TimeAt(8 + 1000 * bar.Indicator / bar.Maximum), 6);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public void OpeningUsesGuideContentAndKeepsTheOriginalEventsAndSteps()
    {
        var source = Calculation();
        var guide = source.WithTitleCard("Recording 2026-12-16 12-30-00");
        guide.Validate(source.Id);
        var cover = guide.Timeline.Steps[0];
        Assert.True(cover.IsTitleCard);
        Assert.Equal(3, cover.Seconds);
        Assert.Equal(3, TitleCard.Duration(7, 0));
        Assert.Equal(3, TitleCard.Duration(3, 1));
        Assert.Equal(5.45, TitleCard.Duration(7, 5));
        Assert.Equal(9, TitleCard.Duration(9, 5));
        Assert.Equal("Add numbers in Calculator", cover.Title);
        Assert.Contains("Plus", cover.Instruction);
        Assert.Contains("Equals", cover.Instruction);
        Assert.Null(cover.Demo);
        Assert.Null(cover.Visual);
        Assert.DoesNotContain("123", SlideNarration.Script(cover));
        Assert.DoesNotContain("456", SlideNarration.Script(cover));
        Assert.Equal(source.Events, guide.Events);
        Assert.Equal(source.Timeline.Steps.ToArray(), guide.Timeline.Steps.Skip(1).ToArray());
        Assert.Equal("Practice addition", source.WithTitleCard("Practice addition").Timeline.Steps[0].Title);
        var timeline = new Timeline(guide, _ => { });
        Assert.Throws<StudioException>(() => timeline.Execute(1, [new(cover.Id, cover.Evidence, "insertStep", "title")]));
        Assert.Throws<StudioException>(() => timeline.EditScreenshot(1, cover.Id, Screenshot.Original));
        Assert.Equal(1, timeline.Current.Revision);
    }

    [Fact]
    public Task TitleCardEditsPersistAndRenderWithoutASecondCallout() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_intro_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var original = Calculation();
            profile.SaveRecording(original, new());
            var studio = new MainWindow(profile, false);
            studio.SwitchTo(original.Id);
            Snapshot Read() => profile.OpenRecording(original.Id).Editor.Current;
            Assert.Equal(4, Read().Steps.Length);
            Assert.Equal(Visibility.Visible, studio.AddTitleCard.Visibility);
            Push(studio.AddTitleCard);
            Assert.Equal(Visibility.Collapsed, studio.AddTitleCard.Visibility);
            var opening = Read().Steps[0];
            Assert.True(opening.IsTitleCard);
            Assert.Equal(Visibility.Collapsed, studio.CueEditor.Visibility);
            Assert.Equal(Visibility.Collapsed, studio.EditImage.Visibility);
            Assert.Empty(studio.RecordingOverlay.Children);
            Assert.IsType<Image>(Assert.Single(studio.RecordedCanvas.Children.Cast<UIElement>()));
            RenderStudio(studio, "opening-card");
            studio.TitleInput.Text = "Practice addition";
            studio.Instruction.Text = "Add two numbers and verify the result.";
            Push(studio.SaveButton);
            var pages = studio.ExportPages();
            Assert.Equal(5, pages.Length);
            var cover = pages[0];
            Assert.True(cover.IsTitleCard);
            Assert.Equal(3, cover.VideoSeconds(0));
            Assert.Equal(6.45, cover.VideoSeconds(6));
            Assert.Equal("Practice addition", cover.Title);
            Assert.Equal("Practice addition. Add two numbers and verify the result.", cover.Script);
            Assert.Empty(cover.Route);
            Assert.Null(cover.Focus);
            Assert.Empty(cover.Direction);
            Assert.Empty(cover.Input);
            Assert.Equal("123", pages[1].Input);
            Assert.Equal(1600, DocumentExport.Decode(cover.Image).PixelWidth);
            Assert.Equal(1280, PlaybackFrame.Render(cover).PixelWidth);
            var replay = Path.Combine(folder.FullName, "test.html");
            var book = new TutorialExport(Read().Revision, cover.Title, "", "", pages);
            await book.SaveAsync(replay, ExportKind.Replay, null, new Progress<string>(), default);
            Assert.Contains(Convert.ToBase64String(cover.Image), await File.ReadAllTextAsync(replay));
            Assert.Contains(cover.Instruction, cover.ImageDescription);
            foreach (var kind in new[] { ExportKind.Article, ExportKind.Word, ExportKind.Pdf })
            {
                var file = Path.Combine(folder.FullName, "opening" + TutorialExport.Extension(kind));
                await book.SaveAsync(file, kind, null, new Progress<string>(), default);
                Assert.True(new FileInfo(file).Length > 1024);
                if (kind == ExportKind.Article)
                {
                    var html = await File.ReadAllTextAsync(file);
                    Assert.Contains(cover.Instruction, html);
                    Assert.Contains(Convert.ToBase64String(cover.Image), html);
                }
                if (kind == ExportKind.Word)
                {
                    using var zip = System.IO.Compression.ZipFile.OpenRead(file);
                    Assert.Equal(cover.Image.Length, zip.GetEntry("word/media/step1.png")!.Length);
                }
            }
            Push(studio.UndoButton);
            Assert.Equal(opening, Read().Steps[0]);
            Push(studio.UndoButton);
            Assert.Equal(original.Timeline.Steps.ToArray(), Read().Steps.ToArray());
            Push(studio.RedoButton);
            Push(studio.RedoButton);
            studio.SwitchTo(original.Id);
            Assert.Equal("Practice addition", studio.TitleInput.Text);
            studio.HideStep.IsChecked = true;
            Push(studio.SaveButton);
            Assert.Equal(4, studio.ExportPages().Length);
            studio.Close();
        }
        finally { folder.Delete(true); }
    });
}
