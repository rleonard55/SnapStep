using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using System.Xml.Linq;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact]
    public void ProjectFolderKeepsImagesEditsAndLeaseSeparate()
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_folder_");
        try
        {
            var recording = Recording.Create([new Observation(1, Gesture.Click, 70, 85, 70, 85, 450, 300, 96)]);
            var folder = ProjectFolders.Create(root.FullName, "Test project", recording, new() { [0] = [255, 216, 0, 0] });
            Assert.Throws<IOException>(() => ProjectFolders.Create(root.FullName, "Test project", recording, []));
            Assert.Throws<InvalidDataException>(() => ProjectFolders.Open(root.FullName));
            Assert.False(File.Exists(Path.Combine(root.FullName, "profile.lock")));
            var (store, id) = ProjectFolders.Open(folder);
            using (store)
            {
                Assert.Throws<IOException>(() => ProjectFolders.Open(folder));
                var (_, timeline, images) = store.OpenRecording(id);
                Assert.Single(images);
                timeline.Execute(1, [new("step-1", "evt-0001", "title", "Changed")]);
            }
            using var reopened = ProjectFolders.Open(folder).Store;
            Assert.Equal("Changed", reopened.OpenRecording(id).Editor.Current.Steps[0].Title);
            Assert.False(File.Exists(Path.Combine(folder, "registration.v1.bin")));
            Assert.DoesNotContain("Changed", File.ReadAllText(Directory.GetFiles(folder, "tutorial-*").Single()));
            foreach (string invalid in new[] { "..", "CON.txt", "test.", "a/b", "a:b", " " })
                Assert.Throws<InvalidDataException>(() => ProjectFolders.NewPath(root.FullName, invalid));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void HistoryRestoresAsUndoableEditAndRejectsStaleOrPendingChanges()
    {
        var timeline = new Timeline();
        var original = timeline.Current;
        timeline.Execute(1, [new("step-1", "evt-0001", "title", "Corrected")]);
        timeline.Execute(2, [new("step-1", "evt-0001", "seconds", "14")]);
        var latest = timeline.Current;
        Assert.Throws<StudioException>(() => timeline.Restore(1, 2));
        Assert.Throws<StudioException>(() => timeline.Restore(3, 9));
        timeline.Stage(timeline.Prepare(3, Origin.ChatGPT, [new("step-1", "evt-0001", "seconds", "8")]));
        Assert.Throws<StudioException>(() => timeline.Restore(3, 1));
        timeline.Dismiss();
        timeline.Restore(3, 1);
        Assert.Equal(original.Steps, timeline.Current.Steps);
        Assert.Equal(4, timeline.Current.Revision);
        timeline.Undo(4);
        Assert.Equal(latest.Steps, timeline.Current.Steps);
        Assert.Empty(new Timeline(timeline.Current).RestorableRevisions);
        var failed = new Timeline(persist: s => { if (s.Revision == 3) throw new IOException(); });
        failed.Execute(1, [new("step-1", "evt-0001", "seconds", "9")]);
        Assert.Throws<IOException>(() => failed.Restore(2, 1));
        Assert.Equal(2, failed.Current.Revision);
    }

    [Fact]
    public void NoMcpGrantWithoutAnOpenProject()
    {
        var mcp = new StudioMcp(null, TimeProvider.System);
        Assert.Throws<StudioException>(() => mcp.Authorize(Grant.Propose));
        mcp.SelectProject(new Timeline());
        mcp.Authorize(Grant.Propose);
        mcp.SelectProject(null);
        Assert.Equal(Grant.None, mcp.Access);
        Assert.Throws<StudioException>(() => mcp.Authorize(Grant.EditLayout));
    }

    [Fact]
    public void PointerDragUsesFrameScaleAndBounds()
    {
        var frame = new Observation(1, Gesture.Click, 100, 100, 100, 100, 450, 300, 144);
        Assert.Equal(new Pixel(104, 90), MainWindow.ShiftPoint(new(100, 100), new Vector(8, -20), 2, frame));
        Assert.Equal(new Pixel(449, 0), MainWindow.ShiftPoint(new(10, 15), new Vector(500, -60), .5, frame));
    }

    private sealed class KeypadSessionFactAttribute : FactAttribute
    {
        public KeypadSessionFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SNAPSTEP_TEST_CALCULATOR")))
                Skip = "Requires a dedicated Calculator handle and interactive test input.";
        }
    }

    [KeypadSessionFact, Trait("Category", "Keypad")]
    public Task RecordSyntheticKeypadSession() => Sta(async () =>
    {
        Assert.True(nint.TryParse(Environment.GetEnvironmentVariable("SNAPSTEP_TEST_CALCULATOR"), out var handle));
        var target = WindowTarget.Available().Single(w => w.Handle == handle && w.Title == "Calculator");
        // Do not warm up UI Automation before the recorder starts.
        var bar = new RecordingBar(target, new(true, true, true));
        bar.Show();
        try
        {
            for (int i = 0; i < 3600 && bar.IsVisible && bar.Events.Count(e => e.Gesture == Gesture.Click) < 2; i++)
                await Task.Delay(100);
            await Task.Delay(700);
        }
        finally { bar.Close(); }
        var session = await bar.FinishAsync();
        session.Validate(session.Id);
        Assert.Equal(new[] { "123", "Click Plus", "456", "Click Equals", "Final screen" },
            session.Timeline.Steps.Select(s => s.Demo?.Input ?? s.Title));
        Assert.Equal(5, bar.Images.Count);
    }, timeoutSeconds: 420);

    private static async Task Sta(Func<Task> check, int timeoutSeconds = 75)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.InvokeAsync(async () =>
            {
                try { await check(); done.TrySetResult(); }
                catch (Exception ex) { done.TrySetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(timeoutSeconds));
    }

    [Fact]
    public Task SurfaceDrawMoveResizeReorderAndCancel() => Sta(() =>
    {
        var surface = new AnnotationSurface(Screenshot.Original);
        surface.Arm(MarkKind.Outline);
        Assert.True(surface.Begin(new(90, 56)));
        surface.MoveTo(new(360, 224));
        Assert.Equal(new Pixel(40, 40), surface.Active!.End);
        surface.Finish(false);
        surface.Begin(new(360, 224));
        surface.MoveTo(new(540, 280));
        surface.Finish(false);
        Assert.Equal(new Pixel(60, 50), surface.Active!.End);
        surface.Begin(new(200, 120));
        surface.MoveTo(new(290, 176));
        surface.Finish(false);
        Assert.Equal(new Pixel(20, 20), surface.Active!.Start);
        surface.Begin(new(200, 150));
        surface.MoveTo(new(700, 200));
        surface.Finish(true);
        Assert.Equal(new Pixel(20, 20), surface.Active!.Start);
        surface.Arm(MarkKind.Arrow);
        surface.Begin(new(720, 112));
        surface.MoveTo(new(720, 336));
        surface.Finish(false);
        surface.Reorder(-1);
        Assert.Equal(MarkKind.Arrow, surface.Layers.First().Kind);
        surface.Remove();
        Assert.Single(surface.Layers);
        var scrubber = new StepScrubber();
        var steps = Snapshot.Sample().Steps;
        scrubber.SetSteps(steps.SetItem(1, steps[1] with { Hidden = true }));
        Assert.Equal(5, scrubber.Segments.Count);
        Assert.Equal(new StepScrubber.Span(3, steps[2], 3, 7), scrubber.Segments[1]);
        Assert.Equal(20, scrubber.Segments[^1].End);
        return Task.CompletedTask;
    });

    private static TutorialExport Synthetic()
    {
        var sample = Snapshot.Sample();
        var steps = sample.Steps;
        var art = new Screenshot(ScreenKind.Form, "Sample", "Label", "Synthetic", "Save", []);
        var image = TutorialExport.Encode(SlideImage.Render(art, 804, 510, null));
        var first = steps[0] with { Title = "Test <button>", Instruction = "Check </script> & continue", Narration = "Script only." };
        var page = TutorialExport.Page(first, Demonstration.SampleFrame(first), Demonstration.DefaultFor(first, null) with { Input = "Omitted" }, null, image, false);
        Assert.Throws<InvalidDataException>(() => TutorialExport.Page(first with { Hidden = true }, Demonstration.SampleFrame(first),
            Demonstration.DefaultFor(first, null), null, image, true));
        return new(1, "Try the editor", "Learn the basics", "Training data", [page with { Seconds = 1 }, page with { Title = "Second step", Seconds = 1 }]);
    }

    [Fact]
    public Task DocumentsUseReviewedContentOnly() => Sta(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("SnapStep_exports_");
        try
        {
            var book = Synthetic();
            foreach (var kind in new[] { ExportKind.Article, ExportKind.Replay, ExportKind.Word, ExportKind.Pdf })
            {
                var path = Path.Combine(dir.FullName, kind + TutorialExport.Extension(kind));
                await book.SaveAsync(path, kind, null, new Progress<string>(), default);
                var output = File.ReadAllText(path);
                Assert.DoesNotContain("Omitted", output);
                Assert.DoesNotContain("Script only.", output);
                if (kind == ExportKind.Article)
                {
                    Assert.Contains("&lt;/script&gt;", output);
                    Assert.DoesNotContain("<script", output);
                    Assert.Equal(2, output.Split("<li>").Length - 1);
                }
                if (kind == ExportKind.Replay)
                {
                    Assert.Single(output.Split("</script>").Skip(1));
                    Assert.DoesNotContain("https:", output);
                    Assert.Contains("data:image/png", output);
                    Assert.DoesNotContain(book.Purpose, output);
                    Assert.DoesNotContain(book.Requirements, output);
                    Assert.DoesNotContain("<h1>", output);
                    Assert.Contains("requestFullscreen", output);
                }
                if (kind == ExportKind.Word)
                {
                    using var archive = ZipFile.OpenRead(path);
                    Assert.Equal(2, archive.Entries.Count(e => e.Name.EndsWith(".png")));
                    foreach (var entry in archive.Entries.Where(e => !e.Name.EndsWith(".png")))
                    {
                        using var stream = entry.Open();
                        Assert.NotNull(XDocument.Load(stream).Root);
                    }
                }
                if (kind == ExportKind.Pdf) Assert.StartsWith("%PDF-1.4", output);
                if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } folder)
                    File.Copy(path, Path.Combine(folder, Path.GetFileName(path)), true);
                var before = File.ReadAllBytes(path);
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => book.SaveAsync(path, kind, null,
                    new Progress<string>(), new CancellationToken(true)));
                Assert.Equal(before.Length, new FileInfo(path).Length);
                Assert.True(File.ReadAllBytes(path).SequenceEqual(before));
            }
        }
        finally { dir.Delete(true); }
    });

    [Fact, Trait("Category", "OnlineNarration")]
    public Task OnlineNarratedVideoAndReplay() => Sta(async () =>
    {
        var companion = Environment.GetEnvironmentVariable("SNAPSTEP_TEST_ONLINE_VOICES");
        if (string.IsNullOrWhiteSpace(companion)) return;
        using var narrator = new EdgeNarrator(companion);
        var voice = new EdgeVoice("en-US-AvaNeural", "Ava", "en-US");
        byte[] sample = await narrator.SynthesizeAsync(voice, "Select the sample button to save your changes.", 1, default);
        var book = Synthetic();
        var dir = Directory.CreateTempSubdirectory("SnapStep_narrated_");
        try
        {
            foreach (var kind in new[] { ExportKind.Video, ExportKind.Replay })
            {
                var file = Path.Combine(dir.FullName, "narrated" + TutorialExport.Extension(kind));
                await book.SaveAsync(file, kind, (_, _) => Task.FromResult(sample), new Progress<string>(), default);
                if (kind == ExportKind.Video)
                {
                    var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(file));
                    Assert.True(clip.OriginalDuration.TotalSeconds > 3);
                    Assert.NotEmpty(clip.EmbeddedAudioTracks);
                }
                else Assert.Contains(Convert.ToBase64String(sample), File.ReadAllText(file));
                if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } folder)
                    File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), true);
            }
        }
        finally { dir.Delete(true); }
    });

    [Theory, Trait("Category", "Media")]
    [InlineData(854, 480)]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    public Task WindowsEncoderProducesPlayableVideo(int width, int height) => Sta(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("SnapStep_video_");
        try
        {
            var book = Synthetic();
            var form = new Screenshot(ScreenKind.Form, "New training record", "Reference", "TRN-042", "Save", []);
            var image = TutorialExport.Encode(SlideImage.Render(form, 1440, 810, null));
            var step = Snapshot.Sample().Steps[0] with { Title = "Check the reference", Instruction = "Check the reference number.", Placement = "below", Seconds = 1 };
            var frame = new Observation(0, Gesture.Click, 390, 455, 390, 455, 1440, 810, 96);
            var check = TutorialExport.Page(step, frame, Demonstration.Original(frame), null, image, false);
            var save = TutorialExport.Page(step with { Title = "Save the record", Instruction = "Select Save to finish.", Placement = "above" },
                frame, Demonstration.Original(frame) with { Target = new(1110, 620) }, check.Route[^1], image, false);
            book = book with { Pages = [check, save], Video = VideoPreset.Options.Single(p => p.Height == height) };
            var file = Path.Combine(dir.FullName, "sample.mp4");
            await book.SaveAsync(file, ExportKind.Video, null, new Progress<string>(), default);
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(file));
            // Two one-second slides. A locally supplied completion chime extends the final image.
            if (ActionSounds.Completion.Available) Assert.InRange(clip.OriginalDuration.TotalSeconds, 3.2, 3.5);
            else Assert.InRange(clip.OriginalDuration.TotalSeconds, 1.95, 2.05);
            var video = clip.GetVideoEncodingProperties();
            Assert.Equal((uint)width, video.Width);
            Assert.Equal((uint)height, video.Height);
            Assert.Equal(24d, (double)video.FrameRate.Numerator / video.FrameRate.Denominator, 1);
            if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } folder)
            {
                File.Copy(file, Path.Combine(folder, height == 720 ? "sample.mp4" : $"sample-{height}p.mp4"), true);
                if (height != 720) return;
                File.WriteAllBytes(Path.Combine(folder, "video-preview.png"), TutorialExport.Encode(PlaybackFrame.Render(save)));
                var preview = book with { Pages = [check with { Seconds = 3 }, save with { Seconds = 3 }] };
                await preview.SaveAsync(Path.Combine(folder, "presentation.html"), ExportKind.Replay, null, new Progress<string>(), default);
            }
        }
        finally { dir.Delete(true); }
    });
}
