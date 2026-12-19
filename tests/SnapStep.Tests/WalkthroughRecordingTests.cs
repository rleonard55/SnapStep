using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

[Collection("DesktopInput")]
public sealed class WalkthroughRecordingTests(SyntheticDesktop desktop)
{
    [Fact, Trait("Category", "Desktop")]
    public Task FreshRecordingExportsAnOrderedWalkthrough() => desktop.Run(async (window, target) =>
    {
        const string title = "Create a training label";
        const string sample = "LAB-842";
        var heading = new TextBlock { Text = "Training labels", FontSize = 26, FontWeight = FontWeights.SemiBold };
        var open = new Button { Content = "New label", Height = 34, Width = 105, HorizontalAlignment = HorizontalAlignment.Left };
        var label = new TextBlock { Text = "Training label", Margin = new(0, 10, 0, 3) };
        var entry = new TextBox { Height = 30, FontSize = 16 };
        AutomationProperties.SetName(entry, "Training label");
        var save = new Button { Content = "Save label", Height = 34, Width = 105, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new(0, 8, 0, 0) };
        var result = new TextBlock { FontSize = 16, Foreground = Brushes.DarkGreen, Margin = new(0, 5, 0, 0) };
        var form = new StackPanel { Visibility = Visibility.Collapsed, Children = { label, entry, save } };
        window.Background = Brushes.White;
        window.Content = new StackPanel { Margin = new(18, 10, 18, 10), Children = { heading, open, form, result } };
        open.Click += (_, _) =>
        {
            form.Visibility = Visibility.Visible;
            window.UpdateLayout();
            entry.Focus();
        };
        save.Click += (_, _) => result.Text = $"Saved label {entry.Text}";
        window.UpdateLayout();
        Assert.True(target.InFocus, "The synthetic training form did not receive focus.");

        WindowImages? capture = null;
        var bar = new RecordingBar(target, new(true, true, false), createCapture: source => capture = new WindowImages(source))
            { ShowActivated = false, Left = 20 };
        bar.Show();
        try
        {
            var probe = PointerAt(open).Pointer;
            byte[]? firstFrame = null;
            for (int i = 0; i < 60 && firstFrame == null; i++)
            {
                await Task.Delay(75);
                if (capture != null) firstFrame = await capture.TakeAsync(probe.Width, probe.Height);
            }
            Assert.NotNull(firstFrame);
            Click(open);
            for (int i = 0; i < 80 && !bar.WatchingField; i++) await Task.Delay(50);
            Assert.True(bar.WatchingField && target.InFocus, "The recorder did not attach to the training field.");
            foreach (char character in sample)
            {
                TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, entry, character.ToString()));
                await Task.Delay(75);
            }
            Assert.Equal(sample, entry.Text);
            Click(save);
            Assert.Equal($"Saved label {sample}", result.Text);
            for (int i = 0; i < 60 && bar.Images.Count < 3; i++) await Task.Delay(50);
            await Task.Delay(400);
        }
        finally { bar.Close(); }

        var recording = await bar.FinishAsync();
        recording.Validate(recording.Id);
        Assert.Equal([Gesture.Click, Gesture.TypeText, Gesture.Click, Gesture.Result], recording.Events.Select(item => item.Gesture));
        Assert.Equal(sample, recording.Timeline.Steps[1].Demo?.Input);
        Assert.Equal(Enumerable.Range(0, recording.Events.Length), bar.Images.Keys.Order());

        var folder = Directory.CreateTempSubdirectory("SnapStep_recorded_walkthrough_");
        try
        {
            using var profile = new LocalProfile(Path.Combine(folder.FullName, "profile"));
            var studio = new MainWindow(profile, false);
            var html = Path.Combine(folder.FullName, title + ".html");
            string project;
            try
            {
                var choices = new RecordingChoices(new(Shortcuts: false, Narration: false))
                    { ParentFolder = folder.FullName, ProjectName = title };
                var guide = recording.WithTitleCard(title);
                var resultCheck = new StepQuestion("What confirmed the label was saved?",
                    ["The New label button stayed visible.", $"The screen said Saved label {sample}.",
                        "The training label field was blank."], 1);
                var typingStep = guide.Timeline.Steps[2] with
                {
                    Title = "Enter the training label",
                    Instruction = "Type the sample in the Training label field."
                };
                var finalStep = guide.Timeline.Steps[^1] with { Question = resultCheck };
                var steps = guide.Timeline.Steps.SetItem(2, typingStep).SetItem(guide.Timeline.Steps.Length - 1, finalStep);
                guide = guide with { Timeline = guide.Timeline with { Steps = steps } };
                Assert.Null(studio.SaveAndOpenRecording(choices, guide, new(bar.Images), null));
                project = Assert.Single(Directory.EnumerateFiles(folder.FullName, "*.snapstep"));
                var pages = studio.ExportPages();
                Assert.Equal(["Click", "Type", "Click"], pages.Where(page => page.IsAction).Select(page => page.Action));
                Assert.Equal(resultCheck.Prompt, pages[^1].Question?.Prompt);
                var options = pages.Select((page, index) => new WalkthroughOptions(page.Input, index is 2 or 3)).ToArray();
                var export = new TutorialExport(guide.Timeline.Revision, title, "", "", pages) { Walkthrough = options };
                await export.SaveAsync(html, ExportKind.Walkthrough, null, new Progress<string>(), default);
            }
            finally { studio.Close(); }
            using (var saved = ProjectFile.Open(project))
                Assert.Equal(recording.Id, saved.Recording.Id);
            Assert.Contains(sample, await File.ReadAllTextAsync(html));
            if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } output)
            {
                File.Copy(project, Path.Combine(output, title + ".snapstep"));
                File.Copy(html, Path.Combine(output, title + ".html"));
            }
        }
        finally { folder.Delete(true); }

        (Point Screen, PointerSample Pointer) PointerAt(Button button)
        {
            Assert.True(target.InFocus, "The synthetic training form lost focus.");
            var screen = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
            var point = target.KeyboardPoint(bar.ElapsedMilliseconds, Gesture.TypeText, null, new Rect(screen, new Size(1, 1)));
            Assert.NotNull(point);
            return (screen, new PointerSample(point.Milliseconds, point.X, point.Y, point.Width, point.Height, false, false, point.Dpi));
        }

        void Click(Button button)
        {
            var (screen, pointer) = PointerAt(button);
            bar.ObservePointer(pointer, screen, target);
            bar.ObservePointer(pointer with { Left = true }, screen, target);
            button.Focus();
            bar.ObservePointer(pointer, screen, target);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    });
}
