using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed class RecordingSourceTests
{
    private static readonly CaptureDisplay Primary = new(1, new(0, 0, 1920, 1080), "Screen 1");
    private static readonly CaptureDisplay Left = new(2, new(-1600, -100, 1600, 900), "Screen 2");

    [Fact]
    public void FinalTypingValueIsEditableAfterAutomaticSaveAndNeverUsedAsALabel()
    {
        var search = new ClickedControl("Search", ClickedRole.Field);
        var recording = Recording.Create([new(1, Gesture.Click, 80, 50, 80, 50, 900, 600, 96),
            new(10, Gesture.TypeText, 80, 50, 80, 50, 900, 600, 96)],
            new Dictionary<int, ClickedControl> { [0] = search, [1] = search });
        var values = new Dictionary<int, string> { [0] = "Ignored", [1] = "  Training example  " };
        var saved = recording.WithFieldValues(values);
        Assert.Null(saved.Timeline.Steps[0].Demo);
        Assert.Equal("Click Search", saved.Timeline.Steps[0].Title);
        Assert.Equal("Type in Search", saved.Timeline.Steps[1].Title);
        Assert.Equal("  Training example  ", saved.Timeline.Steps[1].Demo!.Input);
        Assert.DoesNotContain("Training example", saved.Timeline.Steps[1].Instruction);
        Assert.Equal(recording.Events, saved.Events);
        Assert.Null(recording.WithFieldValues(new Dictionary<int, string> { [1] = "" }).Timeline.Steps[1].Demo);
        Assert.Null(ClickedControlReader.FieldLabel("TextBox"));
        var dir = Directory.CreateTempSubdirectory("SnapStep_typing_");
        try
        {
            using var profile = new LocalProfile(dir.FullName);
            profile.SaveRecording(saved, []);
            var (_, editor, _) = profile.OpenRecording(saved.Id);
            var step = editor.Current.Steps[1];
            Assert.Equal(values[1], step.Demo!.Input);
            editor.EditGuidance(1, step.Id, [new(step.Id, step.Evidence, "title", step.Title)],
                step.Demo with { Input = "Corrected" }, 900, 600);
            Assert.Equal("Corrected", profile.ReadRecording(saved.Id).Timeline.Steps[1].Demo!.Input);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void RegionPreviewMapsNegativeDisplayCoordinatesAndDimsOnlyTheOutside()
    {
        byte[] pixels = Enumerable.Repeat((byte)220, 160 * 90 * 3).ToArray();
        var preview = BitmapSource.Create(160, 90, 96, 96, PixelFormats.Bgr24, null, pixels, 160 * 3);
        var region = new CaptureArea(Left, new(-1200, 100, 800, 400));
        var result = region.Highlight(preview);
        var center = new byte[4];
        var outside = new byte[4];
        result.CopyPixels(new Int32Rect(80, 40, 1, 1), center, 4, 0);
        result.CopyPixels(new Int32Rect(10, 15, 1, 1), outside, 4, 0);
        Assert.Equal(new byte[] { 220, 220, 220, 255 }, center);
        Assert.True(outside[0] < center[0]);
        Assert.Equal(255, outside[3]);
    }

    [Fact, Trait("Category", "MonitorPreview")]
    public void AttachedDisplayThumbnailsAreOpaqueAndContainDesktopContent()
    {
        var displays = CaptureDisplay.Available();
        Assert.NotEmpty(displays);
        foreach (var display in displays)
        {
            var preview = display.Preview();
            Assert.NotNull(preview);
            Assert.Equal(PixelFormats.Bgr24, preview.Format);
            int stride = 3 * preview.PixelWidth;
            var bgr = new byte[stride * preview.PixelHeight];
            preview.CopyPixels(bgr, stride, 0);
            Assert.True(bgr.Max() - bgr.Min() > 10, "The test display needs visible content.");
        }
    }

    [Fact]
    public void PrefersStudioDisplayAndClipsReverseDragInPhysicalCoordinates()
    {
        Assert.Same(Left, CaptureDisplay.Select([Primary, Left], 2));
        Assert.Same(Primary, CaptureDisplay.Select([Primary, Left], 3));
        Assert.Null(CaptureDisplay.Select([], 1));
        var bounds = CaptureArea.Selection(Left.Bounds, new(870.7, 600), new(-50, 46.9));
        Assert.Equal(new Int32Rect(-1600, -54, 871, 554), bounds);
        var region = new CaptureArea(Left, bounds);
        Assert.Equal(new Int32Rect(0, 46, 871, 554), region.Crop);
        Assert.True(region.Contains(new Rect(-1600, -54, 871, 554)));
        Assert.False(region.Contains(new Rect(-1601, -54, 871, 554)));
        Assert.False(region.Contains(Rect.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureArea(Left, new(-1601, 0, 100, 100)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureArea(Left, new(-1500, 0, 10, 30)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CaptureArea(Left, new(-100, 0, 101, 300)));
    }

    [Fact]
    public void RegionRecordingBorderStaysOutsideCropOnNegativeOriginAndFlushEdges()
    {
        var interior = new CaptureArea(Left, new(-1200, 100, 800, 400));
        Assert.Equal(new Int32Rect[]
        {
            new(-1204, 96, 808, 4), new(-1204, 500, 808, 4),
            new(-1204, 100, 4, 400), new(-400, 100, 4, 400)
        }, RegionOutline.BorderBounds(interior));

        var flush = new CaptureArea(Left, new(-1600, -100, 1598, 896));
        Assert.Equal(new Int32Rect[] { new(-1600, 796, 1600, 4), new(-2, -100, 2, 896) },
            RegionOutline.BorderBounds(flush));
        Assert.Empty(RegionOutline.BorderBounds(new CaptureArea(Left, Left.Bounds)));
    }

    [Fact]
    public void RegionJpegContainsOnlyChosenPixelsAndRejectsChangedDimensions()
    {
        var display = new CaptureDisplay(1, new(-96, 12, 96, 80), "Training screen");
        var area = new CaptureArea(display, new(-76, 32, 48, 32));
        var pixels = new byte[96 * 80 * 4];
        for (int y = 0; y < 80; y++)
            for (int x = 0; x < 96; x++)
            {
                int index = 4 * (y * 96 + x);
                pixels[index + (x >= 20 && x < 68 && y >= 20 && y < 52 ? 0 : 2)] = 255;
                pixels[index + 3] = 255;
            }
        var bmp = BitmapSource.Create(96, 80, 96, 96, PixelFormats.Bgra32, null, pixels, 96 * 4);
        Assert.Null(WindowImages.CropJpeg(bmp, new CaptureArea(Primary, Primary.Bounds)));
        var jpeg = WindowImages.CropJpeg(bmp, area);
        Assert.NotNull(jpeg);
        using var stream = new MemoryStream(jpeg);
        var frame = new JpegBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(48, frame.PixelWidth);
        Assert.Equal(32, frame.PixelHeight);
        var bgr = new FormatConvertedBitmap(frame, PixelFormats.Bgr24, null, 0);
        var cropped = new byte[48 * 32 * 3];
        bgr.CopyPixels(cropped, 48 * 3, 0);
        for (int i = 0; i < cropped.Length; i += 3)
        {
            Assert.True(cropped[i] > 245);
            Assert.True(cropped[i + 2] < 10);
        }
    }

    [Fact]
    public void FinalScreenNeedsNewerFrameAndSurvivesLocalEditing()
    {
        var action = new Observation(70, Gesture.Shortcut, 5, 8, 5, 8, 320, 200, 144) { Shortcut = "Esc" };
        Assert.Null(Recording.FinalScreen([], 80));
        Assert.Null(Recording.FinalScreen([action], 70));
        var result = Recording.FinalScreen([action], 120);
        Assert.NotNull(result);
        Assert.Null(Recording.FinalScreen([result], 200));
        Assert.Throws<StudioException>(() => Recording.Create([result]));
        Assert.Throws<StudioException>(() => Recording.Create([result, action]));
        Assert.Throws<StudioException>(() => Recording.Create([action, result, result]));
        var project = Recording.Create([action, result]);
        Assert.True(project.HasResult);
        Assert.Equal("Final screen", project.Timeline.Steps[^1].Title);
        Assert.Null(project.Timeline.Steps[^1].Demo);
        Assert.Throws<StudioException>(() => ActionEdits.Suggest(project.Timeline.Steps[^1], result, "action", "Click"));
        var dir = Directory.CreateTempSubdirectory("SnapStep_result_");
        try
        {
            using var profile = new LocalProfile(dir.FullName);
            Assert.Throws<InvalidDataException>(() => profile.SaveRecording(project, []));
            byte[] image = [0xff, 0xd8, 0xff, 0xd9];
            profile.SaveRecording(project, new() { [1] = image });
            Assert.Equal(project.Id, Assert.Single(profile.Recordings()));
            var item = profile.OpenRecording(project.Id);
            item.Editor.Execute(1, [new("step-2", "evt-0002", "title", "Filter closed")]);
            var restored = profile.OpenRecording(project.Id);
            Assert.Equal("Filter closed", restored.Editor.Current.Steps[1].Title);
            Assert.Equal(image, restored.Images[1]);
            Assert.Equal(Gesture.Result, restored.Recording.Events[^1].Gesture);
        }
        finally { dir.Delete(true); }
    }
}
