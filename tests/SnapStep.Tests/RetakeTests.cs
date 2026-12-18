using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact]
    public Task RetakeRangeCommitsScreenshotsAndRestoresThemThroughUndoRedoAndReopen() => Sta(() =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_retakes_");
        try
        {
            var source = Calculation().WithTitleCard("Original");
            var originalImage = TutorialExport.Encode(TitleArtwork.Render(source.Timeline.Steps[0]), true);
            var capture = Calculation().WithFieldValues(new Dictionary<int, string> { [0] = "789" });
            var replacementImage = TutorialExport.Encode(TitleArtwork.Render(
                capture.WithTitleCard("Retake").Timeline.Steps[0]), true);
            var path = ProjectFile.NewPath(root.FullName, "Retake transaction");
            string selected;
            using (var file = ProjectFile.Create(path, source, new() { [0] = originalImage }, MusicSelection.NewGuide, PortableVoice))
            {
                var editor = file.Editor;
                var untouched = source.Timeline.Steps[^1];
                Assert.Throws<StudioException>(() => file.ReplaceSteps(0, 1, 2, capture, []));
                Assert.Throws<StudioException>(() => file.ReplaceSteps(1, 0, 1, capture, []));
                Assert.Equal(1, editor.Current.Revision);
                Assert.Null(file.Recording.Retakes);
                selected = file.ReplaceSteps(1, 1, 2, capture, new() { [0] = replacementImage });
                var replacement = editor.Current.Get(selected);
                Assert.Equal("789", replacement.Demo!.Input);
                Assert.Equal(capture.Events[0], editor.Source!.At(replacement));
                Assert.Equal(replacementImage, file.Images[replacement.SourceIndex]);
                Assert.Equal(originalImage, file.Images[0]);
                Assert.Equal(untouched, editor.Current.Steps[^1]);
                Assert.Equal(7, editor.Current.Steps.Length);
                editor.Undo(2);
                Assert.Equal(source.Timeline.Steps.ToArray(), editor.Current.Steps.ToArray());
                Assert.Null(file.Recording.Retakes);
                Assert.Single(file.Images);
                editor.Redo(3);
                Assert.Equal(replacementImage, file.Images[replacement.SourceIndex]);
                editor.Restore(4, 1);
                Assert.Null(file.Recording.Retakes);
                editor.Undo(5);
                Assert.Equal(replacement, editor.Current.Get(selected));
            }
            using var reopened = ProjectFile.Open(path);
            var restored = reopened.Editor.Current.Get(selected);
            Assert.Equal("789", restored.Demo!.Input);
            Assert.Equal(replacementImage, reopened.Images[restored.SourceIndex]);
            Assert.Equal(source.Events.ToArray(), reopened.Recording.Events.ToArray());
        }
        finally { root.Delete(true); }
        return Task.CompletedTask;
    });

    [Fact, Trait("Category", "Desktop")]
    public Task RetakeReviewShowsTheNewFrameAndCanBeDiscardedWithoutChangingTheProject() => Sta(async () =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_review_retake_");
        try
        {
            using var profile = new LocalProfile(root.FullName);
            var source = Calculation();
            var capture = Recording.Create([new Observation(1, Gesture.RightClick, 6, 6, 6, 6, 450, 300, 96)]);
            var path = ProjectFile.NewPath(root.FullName, "Retake review");
            using (ProjectFile.Create(path, source, [], MusicSelection.NewGuide, PortableVoice)) { }
            byte[] originalFile = File.ReadAllBytes(path);
            var frame = TutorialExport.Encode(TitleArtwork.Render(source.WithTitleCard("New frame").Timeline.Steps[0]), true);
            var studio = new MainWindow(profile, false) { ShowInTaskbar = false };
            try
            {
                studio.Show();
                studio.TryOpenProjectFile(path);
                var inspect = studio.Dispatcher.InvokeAsync(() =>
                {
                    var dialog = Assert.Single(studio.OwnedWindows.Cast<Window>(), item => item.Title == "Review replacement");
                    try
                    {
                        static IEnumerable<DependencyObject> Children(DependencyObject parent)
                        {
                            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                            {
                                var child = VisualTreeHelper.GetChild(parent, i);
                                yield return child;
                                foreach (var nested in Children(child)) yield return nested;
                            }
                        }
                        var controls = Children(dialog).ToArray();
                        Assert.NotNull(Assert.Single(controls.OfType<Image>()).Source);
                        Assert.Contains(controls.OfType<TextBlock>(), line => line.Text.Contains("Replace step 1 with 1 captured step"));
                        if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } folder)
                        {
                            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(dialog.ActualWidth),
                                (int)Math.Ceiling(dialog.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                            bitmap.Render(dialog);
                            File.WriteAllBytes(Path.Combine(folder, "review-replacement.png"), TutorialExport.Encode(bitmap));
                        }
                        Push(controls.OfType<Button>().Single(button => Equals(button.Content, "Discard recording")));
                    }
                    finally { if (dialog.IsVisible) dialog.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.False(studio.ReviewRetake(0, [source.Timeline.Steps[0]], capture.Timeline.Steps,
                    new Dictionary<int, byte[]> { [0] = frame }));
                await inspect;
            }
            finally { studio.Close(); }
            Assert.Equal(originalFile, File.ReadAllBytes(path));
        }
        finally { root.Delete(true); }
    });
}
