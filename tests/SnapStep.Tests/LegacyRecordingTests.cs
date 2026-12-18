using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact]
    public Task OlderSnapStepsRecordingImportsWithoutOpeningExternalPathsOrKeepingRedactedPixels() => Sta(() =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_v1_import_");
        try
        {
            string screenshots = root.CreateSubdirectory("screenshots").FullName;
            string image = Path.Combine(screenshots, "step_0001.png");
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen()) drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, 120, 100));
            var bitmap = new RenderTargetBitmap(120, 100, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output = File.Create(image)) encoder.Save(output);
            byte[] original = File.ReadAllBytes(image);
            string manifest = Path.Combine(root.FullName, "session.json");
            File.WriteAllText(manifest, """
                {"session_id":"session_test", "title":"Old guide", "steps":[
                  {"action_type":"intro","is_intro":true,"title":"Start here","subtitle":"Follow the example."},
                  {"action_type":"type","title":"Enter an example","notes":"Type the training value.","narration_text":"Type the example.",
                   "typed_text":"TRAIN-01","coordinates":{"rel_x":0.65,"rel_y":0.5},
                   "screenshot_file":"/api/sessions/session_test/screenshots/step_0001.png",
                   "annotations":[{"kind":"blur","geometry":{"x":0.2,"y":0.2,"width":0.4,"height":0.4}}]},
                  {"action_type":"shortcut","shortcut":"Ctrl+Shift+S","notes":"Save a copy.","screenshot_file":"screenshots/../step_0001.png"},
                  {"action_type":"type","typed_text":"[password field – input suppressed]"}
                ]}
                """);
            var imported = LegacyRecording.Read(manifest);
            Assert.Equal("Old guide", imported.Name);
            Assert.Equal(1, imported.OmittedImages);
            Assert.Equal(original, File.ReadAllBytes(image));
            var steps = imported.Recording.Timeline.Steps;
            Assert.True(steps[0].IsTitleCard);
            Assert.Equal("Follow the example.", steps[0].Instruction);
            Assert.Equal("Type the training value.", steps[1].Instruction);
            Assert.Equal("Type the example.", steps[1].Narration);
            Assert.Equal("TRAIN-01", steps[1].Demo?.Input);
            Assert.Equal(new Pixel(78, 50), steps[1].Demo!.Target);
            Assert.Equal(Gesture.Shortcut, steps[2].Demo?.Action);
            Assert.Equal("Ctrl+Shift+S", steps[2].Demo?.Input);
            Assert.Null(steps[3].Demo);

            byte[] converted = Assert.Single(imported.Images).Value;
            using var stream = new MemoryStream(converted);
            var snapshot = new FormatConvertedBitmap(new JpegBitmapDecoder(stream, BitmapCreateOptions.None,
                BitmapCacheOption.OnLoad).Frames[0], PixelFormats.Gray8, null, 0);
            var pixel = new byte[1];
            snapshot.CopyPixels(new Int32Rect(44, 42, 1, 1), pixel, 1, 0);
            Assert.InRange(pixel[0], 0, 8);
            snapshot.CopyPixels(new Int32Rect(97, 80, 1, 1), pixel, 1, 0);
            Assert.InRange(pixel[0], 245, 255);

            string portable = ProjectFile.NewPath(root.FullName, "Old guide imported");
            using (ProjectFile.Create(portable, imported.Recording, imported.Images, MusicSelection.Default, PortableVoice)) { }
            using var reopened = ProjectFile.Open(portable);
            Assert.Equal("TRAIN-01", reopened.Editor.Current.Steps[1].Demo?.Input);
            Assert.Equal(converted, reopened.Images[0]);
        }
        finally { root.Delete(true); }
        return Task.CompletedTask;
    });
}
