using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact]
    public Task AnnotationHistoryRestoresEditsAndPreservesRedoAfterCanceledGesture() => Sta(() =>
    {
        var original = new Annotation(1, MarkKind.Outline, new(8, 30), new(18, 50), MarkColor.Blue, "");
        var surface = new AnnotationSurface(Screenshot.Original with { Marks = [original] });
        surface.SetBackground(SlideImage.Render(Screenshot.Original, 900, 560, null));

        Assert.True(surface.Nudge(Key.Left, large: true));
        var nudged = surface.Active!;
        Assert.Equal(new Pixel(0, 30), nudged.Start);
        Assert.Equal(new Pixel(10, 50), nudged.End);
        Assert.True(surface.Nudge(Key.Left, large: false));
        Assert.Equal(nudged, surface.Active);
        surface.ChangeHistory(false);
        Assert.Equal(original, surface.Active);
        Assert.False(surface.CanUndo);

        surface.Arm(MarkKind.Arrow);
        Assert.True(surface.Begin(new(270, 112)));
        surface.MoveTo(new(540, 224));
        Assert.True(surface.CancelGesture());
        Assert.Equal(original, Assert.Single(surface.Layers));
        Assert.True(surface.CanRedo);
        surface.ChangeHistory(true);
        Assert.Equal(nudged, surface.Active);

        surface.SetStyle(MarkColor.Violet, "D");
        surface.SetStyle(MarkColor.Violet, "Do", captionEdit: true);
        surface.SetStyle(MarkColor.Violet, "Done", captionEdit: true);
        surface.ChangeHistory(false);
        Assert.Equal("D", surface.Active!.Caption);
        surface.ChangeHistory(false);
        Assert.Equal(nudged, surface.Active);
        surface.Remove();
        Assert.False(surface.CanRedo);
        Assert.Empty(surface.Layers);
        surface.ChangeHistory(false);
        Assert.Equal(nudged, surface.Active);
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(404, 668)]
    [InlineData(600, 600)]
    [InlineData(1920, 800)]
    public Task AnnotationLayoutKeepsBadgesRoundAndHandlesAligned(int width, int height) => Sta(() =>
    {
        var number = new Annotation(2, MarkKind.Number, new(50, 22), new(70, 34), MarkColor.Blue, "");
        var label = new Annotation(1, MarkKind.Text, new(12, 22), new(32, 34), MarkColor.Violet, "hello");
        var shot = Screenshot.Original with { Marks = [label, number] };
        var flat = SlideImage.Render(shot, width, height, null);
        var surface = new AnnotationSurface(shot);
        surface.SetBackground(SlideImage.Render(Screenshot.Original, width, height, null));
        surface.Measure(new Size(surface.Width, surface.Height));
        surface.Arrange(new Rect(0, 0, surface.Width, surface.Height));
        var live = new RenderTargetBitmap((int)Math.Ceiling(surface.Width), (int)Math.Ceiling(surface.Height), 96, 96, PixelFormats.Pbgra32);
        live.Render(surface);
        foreach (var image in new BitmapSource[] { flat, live })
        {
            var pixels = new byte[image.PixelWidth * image.PixelHeight * 4];
            image.CopyPixels(pixels, image.PixelWidth * 4, 0);
            Rect bounds = Rect.Empty;
            for (int offset = 0; offset < pixels.Length; offset += 4)
                if (pixels[offset] == 188 && pixels[offset+1] == 94 && pixels[offset+2] == 7)
                    bounds.Union(new Point(offset / 4 % image.PixelWidth, offset / 4 / image.PixelWidth));
            Assert.False(bounds.IsEmpty);
            Assert.InRange(Math.Abs(bounds.Width - bounds.Height), 0, 2);
            Assert.InRange(Math.Abs(bounds.Left + bounds.Width / 2 - image.PixelWidth * .5), 0, 2);
            Assert.InRange(Math.Abs(bounds.Top + bounds.Height / 2 - image.PixelHeight * .22), 0, 2);
            if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } folder)
                File.WriteAllBytes(Path.Combine(folder, $"annotation-{width}-{(image == live ? "live" : "flat")}.png"), TutorialExport.Encode(image));
        }

        var center = new Point(surface.Width / 2, surface.Height * .22);
        Assert.True(surface.Begin(center + new Vector(21, 21)));
        surface.MoveTo(center + new Vector(42, 42));
        surface.Finish(false);
        Assert.Equal(200, surface.Active!.ScalePercent);
        Assert.True(surface.Begin(center));
        surface.MoveTo(new Point(surface.Width * .7, surface.Height * .6));
        surface.Finish(false);
        Assert.Equal(new Pixel(70, 60), surface.Active!.Start);
        Assert.True(surface.Begin(new Point(surface.Width * .12 + 20, surface.Height * .22 + 15)));
        Assert.Equal(1, surface.Selected);
        surface.Finish(true);
        Assert.Equal(Visibility.Visible, surface.DeleteHandle.Visibility);
        return Task.CompletedTask;
    });

    [Fact]
    public Task ScrubberFreezesWidthsAndInvertsTimingCorrectionsWithinEachStep() => Sta(() =>
    {
        var steps = Snapshot.Sample().Steps;
        steps = steps.SetItem(2, steps[2] with { Hidden = true });
        var bar = new StepScrubber();
        bar.Arrange(new Rect(0, 0, 1016, 108));
        bar.SetSteps(steps);
        var edges = bar.Boundaries.ToArray();
        Assert.Equal(6, edges.Length);
        Assert.Equal(3d / 21, edges[1], 9);
        bar.Value = 4;
        foreach (var seconds in new[] { 7d, 12d, 3d })
        {
            double marker = bar.Indicator / bar.Maximum;
            bar.SetSteps(steps, s => s == steps[1] ? seconds : s.Seconds, true);
            Assert.Equal(marker, bar.Indicator / bar.Maximum, 8);
            Assert.Equal(edges, bar.Boundaries.ToArray());
            for (int i = 0; i < bar.Segments.Count; i++)
            {
                var span = bar.Segments[i];
                Assert.Equal(span.Start, bar.TimeAt(8 + 1000 * edges[i]), 8);
                Assert.Equal(span.End, bar.TimeAt(8 + 1000 * edges[i+1]), 8);
            }
            bar.Value += .25;
            Assert.True(bar.Indicator / bar.Maximum > marker);
        }
        for (double t = 0; t <= bar.Maximum; t += .125)
        {
            bar.Value = t;
            Assert.Equal(t, bar.TimeAt(8 + 1000 * bar.Indicator / bar.Maximum), 7);
        }
        bar.SetSteps(steps, s => s.Seconds + 1);
        Assert.NotEqual(edges[1], bar.Boundaries[1]);
        return Task.CompletedTask;
    });

    [Fact]
    public Task FilmstripUsesSavedArtworkAndThePlaybackPlan() => Sta(() =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_filmstrip_");
        try
        {
            using var profile = new LocalProfile(Path.Combine(root.FullName, "profile"));
            var recording = Calculation().WithTitleCard("Add two numbers");
            var original = recording.Timeline.Steps[1];
            var redacted = original with
            {
                Seconds = 8,
                Visual = Screenshot.Original with { Marks = [new(1, MarkKind.Cover, new(30, 30), new(70, 70), MarkColor.Blue, "")] }
            };
            var steps = recording.Timeline.Steps.SetItem(1, redacted).SetItem(2, recording.Timeline.Steps[2] with { Hidden = true });
            recording = recording with { Timeline = recording.Timeline with { Steps = steps } };
            const int w = 640, h = 400, stride = w * 3;
            var pixels = new byte[h * stride];
            for (int i = 2; i < pixels.Length; i += 3) pixels[i] = 240;
            var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, pixels, stride);
            var path = ProjectFile.NewPath(root.FullName, "Filmstrip guide");
            using (ProjectFile.Create(path, recording, new() { [redacted.SourceIndex] = TutorialExport.Encode(source, true) },
                MusicSelection.Default, PortableVoice)) { }

            var studio = new MainWindow(profile, false);
            try
            {
                studio.TryOpenProjectFile(path);
                Push(studio.Narrate);
                Assert.Equal(108, studio.Seek.Height);
                var spans = studio.Seek.Segments;
                Assert.DoesNotContain(spans, span => span.Step.Hidden);
                Assert.Equal(steps.Length - 1, spans.Count);
                double typingDuration = spans[1].End - spans[1].Start;
                Assert.True(typingDuration > 8);
                Assert.Equal(typingDuration / studio.Seek.Maximum, studio.Seek.Boundaries[2] - studio.Seek.Boundaries[1], 9);
                var card = studio.ScrubCardFor(spans[1].Step);
                Assert.Equal("Type text", card.Action);
                var thumbnail = Assert.IsAssignableFrom<BitmapSource>(card.Thumbnail);
                Assert.InRange(thumbnail.PixelWidth, 1, 256);
                var center = new byte[4];
                var corner = new byte[4];
                thumbnail.CopyPixels(new Int32Rect(thumbnail.PixelWidth / 2, thumbnail.PixelHeight / 2, 1, 1), center, 4, 0);
                thumbnail.CopyPixels(new Int32Rect(8, 8, 1, 1), corner, 4, 0);
                Assert.Equal(new byte[] { 57, 41, 25, 255 }, center);
                Assert.InRange(corner[2], 230, 255);
                Assert.NotNull(studio.ScrubCardFor(spans[0].Step).Thumbnail);
                Assert.Null(studio.ScrubCardFor(spans[2].Step).Thumbnail);
                studio.Seek.Value = spans[1].Start;
                StudioTheme.Apply(studio, false);
                RenderStudio(studio, "filmstrip-light");
                StudioTheme.Apply(studio, true);
                RenderStudio(studio, "filmstrip-dark");
                Push(studio.CloseProject);
                Assert.Empty(studio.Seek.Segments);
            }
            finally { studio.Close(); }
            return Task.CompletedTask;
        }
        finally { root.Delete(true); }
    });
}
