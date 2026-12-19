using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact]
    public void ControlBoundsSurviveProjectRoundTripAndRespectMovedTargets()
    {
        var dir = Directory.CreateTempSubdirectory("SnapStep_bounds_");
        try
        {
            // A secondary monitor with a negative origin and a non-centered click.
            var screen = new Point(-1520, 410);
            var press = new PointerSample(1, 80, 210, 1200, 800, true, false, 144);
            var label = new ClickedControl("Apply", ClickedRole.Button);
            var hit = new ControlHit(label, new Rect(-1550.4, 400, 371.6, 48));
            var control = hit.Local(screen, press);
            var expected = new ControlBounds(49, 200, 373, 48);
            Assert.Equal(expected, control.Bounds);
            Assert.Null(hit.Local(new Point(900, 300), press).Bounds);
            Assert.Null(new ControlHit(label, Rect.Empty).Local(screen, press).Bounds);
            Assert.Null(new ControlHit(label, new Rect(-1600, 200, 1200, 800)).Local(screen, press).Bounds);
            Assert.Equal(new ControlBounds(0, 200, 100, 48),
                new ControlHit(label, new Rect(-1700, 400, 200, 48)).Local(screen, press).Bounds);
            var point = new Observation(1, Gesture.RightClick, 80, 210, 80, 210, 1200, 800, 144);
            Assert.False((point with { ControlBounds = new(0, 0, int.MaxValue, 250) }).Valid);
            Assert.False((point with { ControlBounds = new(91, 200, 10, 48) }).Valid);
            Assert.False((point with { ControlRole = "untrusted role" }).Valid);
            Assert.Null(Recording.Create([point]).Events[0].ControlBounds);
            var rec = Recording.Create([point], new Dictionary<int, ClickedControl> { [0] = control });
            string path = ProjectFile.NewPath(dir.FullName, "Bounds");
            ProjectFile.Create(path, rec, [], MusicSelection.Default, PortableVoice).Dispose();
            using var file = ProjectFile.Open(path);
            var frame = file.Recording.Events[0];
            var step = file.Recording.Timeline.Steps[0];
            var demo = Demonstration.Original(frame);
            Assert.Equal(expected, frame.ControlBounds);
            Assert.Equal("button", frame.ControlRole);
            var page = TutorialExport.Page(step, frame, demo, null, []);
            Assert.True(page.MeasuredControl);
            Assert.Equal(new Rect(49, 200, 373, 48), FocusOutline.Project(new Rect(0, 0, 1200, 800), page.Outline!));
            var moved = TutorialExport.Page(step, frame, demo with { Target = new(560, 260) }, null, []);
            Assert.False(moved.MeasuredControl);
            Assert.Null(moved.ControlRole);
            Assert.Null(FocusOutline.Measured(frame, demo with { Target = new(422, 210) }));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void GlowStaysOnTheImageAndPulsesDuringStillFrames()
    {
        var image = new Rect(10, 30, 900, 560);
        foreach (var point in new[] { image.TopLeft, image.BottomRight, new Point(300, 250) })
        {
            var area = FocusOutline.Area(image, point, null);
            Assert.True(image.Contains(area));
            Assert.True(area.Contains(point));
            Assert.True(area.Width > area.Height);
        }
        var page = new TutorialPage("All", "Click All.", "Click", "", "", 10, [], [])
            { Outline = [.1, .1, .06, .04], Camera = new(0, 0, 1.85) { HoldStart = true, HoldEnd = true, From = new(0, 0, 1.85) } };
        var total = TimeSpan.FromSeconds(10);
        var frames = VideoExport.Frames(page, TimeSpan.Zero, total, total).ToArray();
        Assert.Equal(total.Ticks, frames.Sum(f => f.Duration.Ticks));
        Assert.All(frames, frame => Assert.InRange(frame.Intensity, .30, .80));
        Assert.True(frames.Max(f => f.Intensity) - frames.Min(f => f.Intensity) > .45);
        Assert.Equal(frames[0].Intensity, frames[20].Intensity);
        Assert.Single(VideoExport.Frames(page with { Outline = null, Camera = CameraShot.Wide }, TimeSpan.Zero, total, total));
    }

    [Fact]
    public void NearbyFieldsPanWithoutAFlashOfTheOverview()
    {
        var step = Snapshot.Sample().Steps[0];
        CameraShot At(int x, int y, int width = 1920)
        {
            var frame = new Observation(1, Gesture.Click, x, y, x, y, width, 1200, 96);
            return CameraShot.Plan(step, frame, Demonstration.Original(frame));
        }
        var a = At(190, 132);
        var b = At(580, 250);
        var far = At(1630, 905);
        var enter = a.Between(null, b);
        var pan = b.Between(a, far);
        Assert.InRange(enter.Scale(.625, 4), 1.2, 1.6);
        Assert.Equal(enter.At(4, 4), pan.At(0, 4));
        Assert.True(pan.At(0, 4).X < pan.At(.6, 4).X);
        Assert.True(pan.At(.6, 4).X < pan.At(1.25, 4).X);
        Assert.Equal(a.Zoom, pan.At(.6, 4).Zoom);
        Assert.Equal(1, pan.At(4, 4).Zoom);
        Assert.Equal(1, a.Between(null, At(191, 133, 1440)).Scale(4, 4));
        var page = new TutorialPage("Test", "Click.", "Click", "", "", 4, [], []) { Camera = pan };
        var duration = TimeSpan.FromSeconds(4);
        var frames = VideoExport.Frames(page, TimeSpan.Zero, duration, duration).ToArray();
        Assert.Equal(duration.Ticks, frames.Sum(f => f.Duration.Ticks));
        Assert.True(frames.Take(24).Select(f => f.Pose.X).Distinct().Count() > 16);
        Assert.All(frames.Take(24), f => Assert.Equal(a.Zoom, f.Pose.Zoom));
    }

    [Fact]
    public Task SmallFilterAndNumberStayClearDuringPlayback() => Sta(async () =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_filter_");
        try
        {
            using var profile = new LocalProfile(root.FullName);
            var source = Recording.Create([
                new(1, Gesture.Click, 190, 132, 190, 132, 1920, 1200, 96),
                new(2, Gesture.TypeText, 180, 189, 180, 189, 1920, 1200, 96) { FieldSize = new(272, 36) },
                new(3, Gesture.Click, 580, 250, 580, 250, 1920, 1200, 96),
                new(4, Gesture.Click, 1630, 905, 1630, 905, 1920, 1200, 96)
            ], new Dictionary<int, ClickedControl>
            {
                [0] = new("All", ClickedRole.Button) { Bounds = new(156, 108, 72, 46) }, [1] = new("Filter", ClickedRole.Field),
                [2] = new("Knowledge", ClickedRole.Button), [3] = new("Save", ClickedRole.Button)
            }).WithFieldValues(new Dictionary<int, string> { [1] = "Knowledge" });
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(0, 0, 1920, 1200));
                dc.DrawRectangle(ExportStyle.Ink, null, new Rect(0, 106, 1920, 51));
                dc.DrawRectangle(Brushes.White, new Pen(ExportStyle.Accent, 2), new Rect(44, 171, 272, 36));
                void Label(string text, int x, int y, Brush color) => dc.DrawText(new FormattedText(text,
                    System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 20, color, 1), new Point(x,y));
                Label("All", 180, 118, Brushes.White);
                Label("Favorites", 254, 118, Brushes.White);
                Label("Filter", 55, 175, Brushes.Gray);
                Label("Knowledge", 530, 236, ExportStyle.Accent);
                Label("Save", 1610, 891, ExportStyle.Accent);
            }
            var bmp = new RenderTargetBitmap(1920, 1200, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            var bytes = TutorialExport.Encode(bmp, true);
            profile.SaveRecording(source, new() { [0] = bytes, [1] = bytes, [2] = bytes, [3] = bytes });
            var studio = new MainWindow(profile, false);
            TutorialPage[] pages;
            try
            {
                new System.Windows.Interop.WindowInteropHelper(studio).EnsureHandle();
                studio.SwitchTo(source.Id);
                Push(studio.Narrate);
                studio.PlaybackSounds.IsChecked = false;
                pages = studio.ExportPages();
                var canvas = (FrameworkElement)studio.RecordedStage.Parent;
                Rect Box(FrameworkElement item) => item.TransformToAncestor(canvas).TransformBounds(new Rect(item.RenderSize));
                var editorRing = studio.RecordingOverlay.Children.OfType<Border>().Single(b => b.Child is Border);
                Assert.Equal(Visibility.Visible, editorRing.Visibility);
                Assert.Null(editorRing.Background);
                Assert.Equal(32, editorRing.Width);
                foreach (var index in new[] { 0, 1 })
                {
                    studio.Seek.Value = studio.Seek.Segments[index].End - pages[index].VideoSeconds(0) + 1.6;
                    Push(studio.PlayButton);
                    await Task.Delay(100);
                    var rootView = (FrameworkElement)studio.Content;
                    rootView.Measure(new(1440, 920));
                    rootView.Arrange(new Rect(0, 0, 1440, 920));
                    rootView.UpdateLayout();
                    RenderStudio(studio, index == 0 ? "all" : "filter");
                    var borders = studio.RecordedCanvas.Children.OfType<Border>().ToArray();
                    var card = Box(borders.Single(b => b.MaxWidth == 338));
                    var number = Box(borders.Single(b => b.Width == 26));
                    Assert.True(card.Contains(number));
                    Assert.Equal(26, number.Width, 4);
                    var overlays = studio.RecordingOverlay.Children.OfType<Border>();
                    Assert.Equal(Visibility.Collapsed, overlays.Single(b => b.Child is Border).Visibility);
                    var outline = Assert.Single(studio.RecordingOverlay.Children.OfType<FocusOutline>());
                    Assert.Equal(Visibility.Visible, outline.Visibility);
                    Assert.False(outline.IsHitTestVisible);
                    Assert.InRange(outline.Opacity, .30, .80);
                    Assert.False(Box(outline).IntersectsWith(card));
                    if (index == 0)
                    {
                        Assert.True(outline.Ring);
                        Assert.Equal(40, Box(outline).Width, 5);
                        Assert.Equal(Box(outline).Width, Box(outline).Height, 5);
                        Assert.Equal(190 * 560d / 1200 + 2, Canvas.GetLeft(outline) + outline.Width / 2, 5);
                        Assert.Equal(132 * 560d / 1200, Canvas.GetTop(outline) + outline.Height / 2, 5);
                        Assert.Equal(72 / 1920d, pages[0].Outline![2], 5);
                        Assert.Equal(46 / 1200d, pages[0].Outline![3], 5);
                    }
                    if (index == 1)
                    {
                        Assert.False(outline.Ring);
                        Assert.True(Box(outline).Width > Box(outline).Height);
                        var entry = overlays.Single(b => b.Child is TextBlock);
                        Assert.True(Box(outline).Contains(Box(entry)));
                        Assert.Equal(272 * 560d / 1200, entry.Width, 4);
                        Assert.Equal(36 * 560d / 1200, entry.Height, 4);
                        Assert.False(Box(entry).IntersectsWith(card));
                        Assert.Equal(HorizontalAlignment.Left, ((TextBlock)entry.Child).HorizontalAlignment);
                    }
                    var pose = studio.RecordedStage.RenderTransform.Value;
                    if (SystemParameters.ClientAreaAnimation) Assert.True(pose.M11 > 1);
                    Push(studio.PlayButton);
                    await Task.Delay(90);
                    Assert.Equal(pose, studio.RecordedStage.RenderTransform.Value);
                    Push(studio.PlayButton);
                    Assert.Equal(pose, studio.RecordedStage.RenderTransform.Value);
                    Push(studio.PlayButton);
                }
            }
            finally { studio.Close(); }
            var book = new TutorialExport(1, "Using the filter", "", "", pages) { IncludeSounds = false };
            Assert.Equal(book.CameraAt(0).At(2.505, 2.505), book.CameraAt(1).At(0, 4));
            if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } output)
            {
                await book.SaveAsync(Path.Combine(output, "filter.html"), ExportKind.Replay, null, new Progress<string>(), default);
                var skill = book with { StartingScreen = "Training workspace", Purpose = "Find and save an item using the menu filter.",
                    ExpectedResult = "The selected item is saved." };
                await skill.SaveAsync(SkillExport.Destination(output, SkillExport.SafeTitle(skill)), ExportKind.Skill, null, new Progress<string>(), default);
                await book.SaveAsync(Path.Combine(output, "filter.mp4"), ExportKind.Video, null, new Progress<string>(), default);
            }
        }
        finally { root.Delete(true); }
    });

    [Fact]
    public void CameraFramesOffCenterAnnotationsAndPullsBackBeforeMoving()
    {
        var frame = new Observation(1, Gesture.Click, 1760, 300, 1760, 300, 1920, 1080, 96);
        var demo = Demonstration.Original(frame);
        var step = Snapshot.Sample().Steps[0] with { Visual = Screenshot.Original with
        {
            Marks = [new(1, MarkKind.Outline, new(62, 17), new(98, 48), MarkColor.Blue, ""),
                     new(2, MarkKind.Cover, new(1, 2), new(4, 5), MarkColor.Red, "")]
        }};
        var shot = CameraShot.Plan(step, frame, demo);
        Assert.InRange(shot.Zoom, 1.3, 1.85);
        Assert.Equal(1, shot.Scale(0, 4));
        Assert.Equal(shot.Zoom, shot.Scale(2, 4));
        Assert.Equal(1, shot.Scale(4, 4));
        Assert.Equal(shot.Scale(.25, 4), shot.Scale(3.75, 4), 6);
        var wide = new Rect(0, 0, 1920, 1080);
        foreach (var at in new[] { .1, .3, 1.5, 3.9 })
        {
            var view = shot.At(at, 4).View(wide);
            Assert.Equal(wide.Width / wide.Height, view.Width / view.Height, 6);
            Assert.True(wide.Contains(new Point(view.X + view.Width * .62, view.Y + view.Height * .17)));
            Assert.True(wide.Contains(new Point(view.X + view.Width * .98, view.Y + view.Height * .48)));
        }
        Assert.Equal(CameraShot.Wide, CameraShot.Plan(step, frame, demo with { Action = Gesture.Result }));
        Assert.Equal(CameraShot.Wide, CameraShot.Plan(step, frame, demo with { Action = Gesture.Drag, End = new(1, 1000) }));
        var other = CameraShot.Plan(step with { Visual = null }, frame, demo with { Target = new(90, 900) });
        Assert.True(other.X < shot.X);
        Assert.Equal(wide, other.At(0, 1).View(wide));
        var repeated = shot.Between(shot, shot);
        Assert.Equal(shot.Zoom, repeated.Scale(0, 3));
        Assert.Equal(shot.Zoom, repeated.Scale(3, 3));
        Assert.Equal(1, shot.Between(shot, other).Scale(3, 3));
        Assert.Equal(1, other.Between(shot, null).Scale(0, 3));
    }

    [Fact]
    public void CameraFramesKeepTypingAndAudioOnTheSameClock()
    {
        var page = new TutorialPage("Name", "Enter a label.", "Type", "Test", "", 4, [], [])
            { TypingSize = [.2, .1], Camera = new(.65, .3, 1.65), InputStart = .65 };
        var total = TimeSpan.FromSeconds(7);
        var frames = VideoExport.Frames(page, TimeSpan.FromSeconds(3), total, total).ToArray();
        Assert.Equal(total.Ticks, frames.Sum(x => x.Duration.Ticks));
        Assert.All(frames, f => Assert.True(f.Duration > TimeSpan.Zero));
        Assert.Equal(1, frames[0].Pose.Zoom);
        Assert.Equal(1.65, frames.Max(f => f.Pose.Zoom), 5);
        Assert.Equal(1, frames[^1].Pose.Zoom);
        Assert.Contains(frames, f => f.Text == "Te▏");
        Assert.Equal("Test", frames[^1].Text);
        var result = page with { Camera = CameraShot.Wide, TypingSize = null, Action = "" };
        Assert.Single(VideoExport.Frames(result, TimeSpan.Zero, total, total));
    }

    [Fact]
    public Task FormatsShareTheGuideHierarchyAndPalette() => Sta(async () =>
    {
        var dir = Directory.CreateTempSubdirectory("SnapStep_design_");
        try
        {
            var book = PracticeGuide() with { IncludeSounds = false };
            foreach (var kind in new[] { ExportKind.Word, ExportKind.Pdf, ExportKind.Replay, ExportKind.Article })
            {
                string file = Path.Combine(dir.FullName, kind + TutorialExport.Extension(kind));
                await book.SaveAsync(file, kind, null, new Progress<string>(), default);
                if (kind == ExportKind.Word)
                {
                    using var archive = ZipFile.OpenRead(file);
                    using var stream = archive.GetEntry("word/document.xml")!.Open();
                    var doc = XDocument.Load(stream);
                    var xml = doc.ToString();
                    Assert.Contains(ExportStyle.Blue, xml);
                    Assert.Contains(ExportStyle.Navy, xml);
                    Assert.Contains(ExportStyle.Serif, xml);
                    Assert.Contains(ExportStyle.Mist, xml);
                    Assert.Contains(ExportStyle.Prerequisites, xml);
                    Assert.Contains("✓", xml);
                    Assert.DoesNotContain("> 03 <", xml);
                }
                if (kind is ExportKind.Replay or ExportKind.Article)
                {
                    string html = await File.ReadAllTextAsync(file);
                    Assert.Contains("#" + ExportStyle.Blue, html);
                    Assert.Contains("#" + ExportStyle.Navy, html);
                    Assert.Contains("#" + ExportStyle.Mist, html);
                    Assert.DoesNotContain("{{ExportStyle", html);
                    if (kind == ExportKind.Replay) Assert.Contains("stage.style.transformOrigin", html);
                }
                if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } output)
                    File.Copy(file, Path.Combine(output, "Styled" + Path.GetFileName(file)), true);
            }
            var skill = SkillExport.Render(book);
            Assert.Contains("## " + ExportStyle.Prerequisites, skill);
            Assert.Contains("## " + ExportStyle.Result, skill);
        }
        finally { dir.Delete(true); }
    });
}
