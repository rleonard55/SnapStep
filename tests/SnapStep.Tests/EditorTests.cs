using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed class EditorTests
{
    private static Edit Change(string field, string value) => new("step-4", "evt-0004", field, value);

    [Fact]
    public void ProposalIsOneReviewableUndoUnit()
    {
        var editor = new Timeline();
        var original = editor.Current.Steps;
        var plan = editor.Prepare(1, Origin.ChatGPT, [Change("instruction", "Choose Save."),
            Change("narration", "Save the record."), Change("seconds", "7"), Change("placement", "above"),
            Change("moveTo", "2"), Change("title", "Store the record"), Change("hidden", "true")]);
        editor.Stage(plan);
        Assert.Equal(original, editor.Current.Steps);
        Assert.Equal(7, plan.Changes.Length);
        Assert.Throws<StudioException>(() => editor.Apply(Guid.NewGuid()));
        editor.Apply(plan.Id);
        Assert.Equal("step-4", editor.Current.Steps[1].Id);
        Assert.True(editor.Current.Steps[1].Hidden);
        Assert.Equal("Save the record.", editor.Current.Steps[1].Narration);
        Assert.Throws<StudioException>(() => editor.Apply(plan.Id));
        editor.Undo(2);
        Assert.Equal(original, editor.Current.Steps);
        Assert.Equal(3, editor.Current.Revision);
        Assert.False(editor.CanUndo);
    }

    [Theory]
    [InlineData("seconds","0")]
    [InlineData("seconds","121")]
    [InlineData("seconds","1.2")]
    [InlineData("instruction","  ")]
    [InlineData("instruction","\u202e mislead")]
    [InlineData("placement","outside")]
    [InlineData("capture","true")]
    [InlineData("moveTo","7")]
    [InlineData("hidden","maybe")]
    public void InvalidEditsCannotPartiallyCommit(string field, string value)
    {
        var editor = new Timeline();
        var before = editor.Current;
        Assert.Throws<StudioException>(() => editor.Execute(1, [Change("title", "Updated"), Change(field, value)]));
        Assert.Same(before, editor.Current);
    }

    [Fact]
    public void EvidenceStalenessAndEmptyTimelineAreRejected()
    {
        var editor = new Timeline();
        var plan = editor.Prepare(1, Origin.ChatGPT, [Change("seconds", "8")]);
        editor.Execute(1, [Change("title", "Edited")]);
        Assert.Throws<StudioException>(() => editor.Stage(plan));
        Assert.Throws<StudioException>(() => editor.Execute(2, [new("step-4", "evt-0001", "seconds", "9")]));
        Assert.Throws<StudioException>(() => editor.Execute(2, editor.Current.Steps.Select(s =>
            new Edit(s.Id, s.Evidence, "hidden", "true")).ToArray()));
        Assert.Throws<StudioException>(() => editor.Execute(2, [Change("title", "x"), Change("title", "y")]));
        Assert.Equal(2, editor.Current.Revision);
    }

    [Fact]
    public void RevisionJournalIsBoundedAndOmitsText()
    {
        var editor = new Timeline();
        var p = editor.Prepare(1, Origin.ChatGPT, [Change("instruction", "A new instruction.")],
            "A suggestion.", "training-model");
        editor.Stage(p);
        editor.Apply(p.Id);
        var item = Assert.Single(editor.Current.History);
        Assert.Equal(Origin.ChatGPT, item.Source);
        Assert.Equal("training-model", item.Model);
        Assert.Equal("step-4 instruction", item.Fields);
        Assert.DoesNotContain("A new instruction.", JsonSerializer.Serialize(item));
        for (int i = 0; i < 51; i++)
            editor.Execute(editor.Current.Revision, [Change("title", $"Sample {i}")]);
        Assert.Equal(50, editor.Current.History.Length);
        Assert.Equal(53, editor.Current.History[^1].Revision);
    }

    [Fact]
    public void DirectExecutionCannotReplacePendingReview()
    {
        var editor = new Timeline();
        Assert.Throws<StudioException>(() => editor.Execute(1, [Change("seconds", "6")], Origin.ChatGPT));
        var p = editor.Prepare(1, Origin.ChatGPT, [Change("seconds", "5")]);
        editor.Stage(p);
        Assert.Throws<StudioException>(() => editor.Execute(1, [Change("seconds", "6")]));
        editor.Dismiss();
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void FailedSaveDoesNotAdvanceRevisionOrDiscardProposal()
    {
        var editor = new Timeline(persist: _ => throw new IOException());
        var plan = editor.Prepare(1, Origin.ChatGPT, [Change("title", "Save this item")]);
        editor.Stage(plan);
        Assert.Throws<IOException>(() => editor.Apply(plan.Id));
        Assert.Equal(1, editor.Current.Revision);
        Assert.Same(plan, editor.Pending);
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void RedoPreservesHistoryOnFailureAndOnlySuccessfulEditsForkTheHistory()
    {
        bool fail = false;
        var editor = new Timeline(persist: _ => { if (fail) throw new IOException(); });
        editor.Execute(1, [Change("title", "First")]);
        editor.Execute(2, [Change("title", "Second")]);
        fail = true;
        Assert.Throws<IOException>(() => editor.Undo(3));
        Assert.False(editor.CanRedo);
        fail = false;
        editor.Undo(3);
        editor.Undo(4);
        Assert.Throws<StudioException>(() => editor.Redo(4));
        var proposal = editor.Prepare(5, Origin.ChatGPT, [Change("title", "Third")]);
        editor.Stage(proposal);
        Assert.Throws<StudioException>(() => editor.Redo(5));
        Assert.Same(proposal, editor.Pending);
        editor.Dismiss();
        fail = true;
        Assert.Throws<IOException>(() => editor.Redo(5));
        Assert.Throws<IOException>(() => editor.Execute(5, [Change("title", "Replacement")]));
        Assert.Equal(5, editor.Current.Revision);
        Assert.True(editor.CanRedo);
        Assert.False(editor.CanUndo);
        fail = false;
        editor.Redo(5);
        Assert.Equal("First", editor.Current.Get("step-4").Title);
        editor.Redo(6);
        Assert.Equal("Second", editor.Current.Get("step-4").Title);
        Assert.False(editor.CanRedo);
        editor.Undo(7);
        editor.Execute(8, [Change("title", "Replacement")]);
        Assert.False(editor.CanRedo);
        Assert.Throws<StudioException>(() => editor.Redo(9));
        editor.Undo(9);
        Assert.False(new Timeline(editor.Current).CanRedo);
        Assert.DoesNotContain("Replacement", JsonSerializer.Serialize(editor.Current.History));
    }

    [Fact]
    public void ProtectedProfileReopensAndExcludesConcurrentWriters()
    {
        var directory = Directory.CreateTempSubdirectory("SnapStep_test_");
        try
        {
            string host;
            using (var store = new LocalProfile(directory.FullName))
            {
                host = store.Account().Host;
                store.OpenTimeline().Execute(1, [Change("instruction", "Saved training step")]);
                Assert.Throws<IOException>(() => new LocalProfile(directory.FullName));
            }
            using (var reopened = new LocalProfile(directory.FullName))
            {
                Assert.Equal(host, reopened.Account().Host);
                Assert.Equal("Saved training step", reopened.OpenTimeline().Current.Steps[3].Instruction);
                Assert.DoesNotContain("Saved training step", File.ReadAllText(Path.Combine(directory.FullName, "sample.v1.bin")));
            }
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task WpfEditorLayoutAndGuidedSave()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var directory = Directory.CreateTempSubdirectory("SnapStep_ui_");
            try
            {
                using var profile = new LocalProfile(directory.FullName);
                var window = new MainWindow(profile, false);
                var root = (FrameworkElement)window.Content;
                void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                void Layout(int w, int h, string filename)
                {
                    root.Measure(new(w, h));
                    root.Arrange(new Rect(0, 0, w, h));
                    root.UpdateLayout();
                    Assert.True(((Grid)root).ActualWidth > 0);
                    if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is not { } path) return;
                    var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(path, filename + ".png"));
                    encoder.Save(stream);
                }

                Rect Bounds(FrameworkElement control) => new(control.TranslatePoint(new Point(), root), control.RenderSize);
                void CheckPlayerLayout()
                {
                    var scrubber = Bounds(window.Seek);
                    var play = Bounds(window.PlayButton);
                    double center = root.ActualWidth / 2;
                    Assert.InRange(Math.Abs(scrubber.Left + scrubber.Width / 2 - center), 0, 1);
                    Assert.InRange(Math.Abs(play.Left + play.Width / 2 - center), 0, 1);
                    Assert.True(scrubber.Width > root.ActualWidth * .95);
                    Assert.Equal(108, scrubber.Height);
                    Assert.True(scrubber.Bottom <= play.Top);
                    Assert.True(Bounds(window.PlayerStatus).Right <= Bounds(window.PreviousButton).Left);
                    Assert.True(Bounds(window.NextButton).Right < Bounds(window.Narrate).Left);
                    Assert.InRange(Bounds(window.Speed).Left - Bounds(window.NextButton).Right, 6, 16);
                    Assert.True(Bounds(window.Speed).Right < Bounds(window.Narrate).Left);
                    Assert.InRange(Math.Abs(Bounds(window.Speed).Top + Bounds(window.Speed).Height / 2 -
                        (play.Top + play.Height / 2)), 0, 1);
                    Assert.True(Bounds(window.Speed).Right <= root.ActualWidth);
                    Assert.True(Bounds(window.MasterVolume).Left > Bounds(window.MusicToggle).Right);
                    Assert.True(Bounds(window.MasterVolume).Right <= root.ActualWidth);
                    Assert.Null(window.FindName("Preview"));
                    Assert.Contains("Revision 1", window.Revision.ToolTip.ToString());
                }

                Layout(1420, 860, "home");
                Assert.False(window.HasProject);
                Assert.Equal(Visibility.Collapsed, ((Grid)window.FindName("EditorView")).Visibility);
                window.SwitchTo(null);
                Assert.True(window.HasProject);
                Layout(1420, 860, "native-assistant");
                Assert.Equal(StudioTheme.IsDark ? "#FF202226" : "#FFFFFFFF", window.Background.ToString());
                var draft = (TextBox)window.FindName("Prompt");
                draft.Text = "Clean up all of the instructions";
                StudioTheme.Apply(window, false);
                Layout(1420, 860, "studio-light");
                Assert.Equal("#FFFFFFFF", window.Background.ToString());
                StudioTheme.Apply(window, true);
                Layout(1420, 860, "studio-dark");
                CheckPlayerLayout();
                Layout(990, 640, "steps-scroll-gutter");
                var stepsScroll = window.StepScroll;
                var bar = (ScrollBar)stepsScroll.Template.FindName("PART_VerticalScrollBar", stepsScroll);
                Assert.Equal(Visibility.Visible, bar.Visibility);
                var firstStep = (FrameworkElement)window.Navigation.Children[0];
                Assert.True(Bounds(firstStep).Right + 4 <= Bounds(bar).Left);
                stepsScroll.ScrollToBottom();
                root.UpdateLayout();
                Assert.True(stepsScroll.VerticalOffset > 0);
                stepsScroll.ScrollToTop();
                Layout(1420, 860, "studio-dark");
                Assert.Equal("#FF202226", window.Background.ToString());
                Assert.Equal("Clean up all of the instructions", draft.Text);
                Assert.Equal("#FFF3F5F9", ((CheckBox)window.FindName("AllSteps")).Foreground.ToString());
                var picker = (ComboBox)window.FindName("Models");
                window.ConnectionOptions.IsExpanded = true;
                Assert.Equal(Visibility.Collapsed, window.ChatFooter.Visibility);
                ((StackPanel)window.FindName("ConnectedControls")).Visibility = Visibility.Visible;
                ((Button)window.FindName("Connect")).Visibility = Visibility.Collapsed;
                ((TextBlock)window.FindName("OfflineHint")).Visibility = Visibility.Collapsed;
                picker.Visibility = Visibility.Visible;
                picker.ItemsSource = new[] { new ModelChoice("demo", "Training model A"), new ModelChoice("demo-b", "Training model B") };
                picker.SelectedIndex = 0;
                Layout(1420, 860, "picker-dark");
                var selected = (ContentPresenter)picker.Template.FindName("CurrentChoice", picker);
                var textLabel = (TextBlock)VisualTreeHelper.GetChild(selected, 0);
                Assert.Equal("Training model A", textLabel.Text);
                Assert.Equal("#FFF3F5F9", textLabel.Foreground.ToString());
                StudioTheme.Apply(window, false);
                picker.SelectedIndex = 1;
                Layout(1200, 710, "picker-light");
                textLabel = (TextBlock)VisualTreeHelper.GetChild(selected, 0);
                Assert.Equal("Training model B", textLabel.Text);
                Assert.Equal("#FF162035", textLabel.Foreground.ToString());
                picker.ItemsSource = new[] { new ModelChoice("long", "A long Microsoft Edge voice or ChatGPT model name should fit before the arrow") };
                picker.SelectedIndex = 0;
                Layout(990, 640, "compact-toolbar");
                CheckPlayerLayout();
                var revision = (Button)window.FindName("Revision");
                var export = (Button)window.FindName("ExportProject");
                Assert.True(revision.TranslatePoint(new Point(revision.ActualWidth, 0), root).X <=
                    export.TranslatePoint(new Point(), root).X, "History controls must fit beside Export.");
                foreach (var combo in new[] { picker, (ComboBox)window.FindName("Speed") })
                {
                    var caption = (FrameworkElement)combo.Template.FindName("CurrentChoice", combo);
                    var arrow = (FrameworkElement)combo.Template.FindName("PickerChevron", combo);
                    var hitArea = (FrameworkElement)combo.Template.FindName("PickerToggle", combo);
                    Assert.True(hitArea.ActualWidth >= combo.ActualWidth - 1 && hitArea.ActualHeight >= combo.ActualHeight - 1,
                        "The entire dropdown should be clickable.");
                    Assert.True(caption.TranslatePoint(new Point(caption.ActualWidth, 0), combo).X <
                        arrow.TranslatePoint(new Point(), combo).X, "The selected value must stop before the dropdown arrow.");
                }
                var openProject = (Button)window.FindName("OpenProject");
                var guided = (TabItem)window.FindName("Guided");
                Assert.True(openProject.TranslatePoint(new Point(openProject.ActualWidth, 0), root).X <
                    guided.TranslatePoint(new Point(), root).X);
                var voiceToggle = window.Narrate;
                Assert.True(voiceToggle.IsChecked);
                voiceToggle.IsChecked = false;
                Assert.Equal(Visibility.Collapsed, window.VoiceDisclosure.Visibility);
                StudioTheme.Apply(window, true);
                window.ConnectionOptions.IsExpanded = false;
                Assert.Equal(Visibility.Visible, window.ChatFooter.Visibility);
                ((StackPanel)window.FindName("ConnectedControls")).Visibility = Visibility.Collapsed;
                Button Control(string key) => (Button)window.FindName(key);
                var text = (TextBlock)window.FindName("BubbleText");
                guided.IsSelected = true;
                Assert.False(window.NarrationSection.IsExpanded);
                Assert.Equal("Automatic", window.NarrationSource.Text);
                Assert.Equal("#FFF3F5F9", window.NarrationTitle.Foreground.ToString());
                Layout(990, 720, "guided-compact");
                window.PaneScroll.ScrollToEnd();
                Layout(990, 720, "guided-compact");
                var guidedBar = (ScrollBar)window.PaneScroll.Template.FindName("PART_VerticalScrollBar", window.PaneScroll);
                Assert.Equal(Visibility.Visible, guidedBar.Visibility);
                Assert.True(Bounds(window.QuestionButton).Right < Bounds(guidedBar).Left);
                Assert.True(Bounds(window.QuestionButton).Bottom < Bounds(window.SaveButton).Top);
                Assert.Equal(Bounds(window.AskAssistant).Top, Bounds(window.SaveButton).Top);
                window.NarrationSection.IsExpanded = true;
                window.Narration.Text = "Read this custom script.";
                Assert.Equal("Custom", window.NarrationSource.Text);
                Assert.Equal(Visibility.Visible, window.ResetNarration.Visibility);
                Click(window.ResetNarration);
                Assert.Empty(window.Narration.Text);
                Assert.Equal("Automatic", window.NarrationSource.Text);
                Assert.Equal(Visibility.Collapsed, window.ResetNarration.Visibility);
                window.NarrationSection.IsExpanded = false;
                Assert.False(window.PositionAndTiming.IsExpanded);
                Assert.True(window.PickTarget.ActualWidth > 0);
                Assert.Equal(0, window.TargetX.ActualWidth);
                ((TextBox)window.FindName("Instruction")).Text = "Select the blue Save button.";
                Assert.Equal(Visibility.Visible, window.GuidedDraftBar.Visibility);
                var prior = profile.OpenTimeline().Current;
                double seekValue = window.Seek.Value;
                Click(window.PreviewCurrentStep);
                Assert.False(window.Seek.IsEnabled);
                Assert.Equal("Stop preview", System.Windows.Automation.AutomationProperties.GetName(window.PreviewCurrentStep));
                Assert.Equal("Select the blue Save button.", text.Text);
                Assert.Equal(seekValue, window.Seek.Value);
                Layout(990, 720, "preview-this-step");
                Assert.True(Bounds(window.PreviewCurrentStep).Right < Bounds(window.EditImage).Left);
                window.AdvanceStepPreview(120, 1);
                Assert.True(window.Seek.IsEnabled);
                Assert.Equal(seekValue, window.Seek.Value);
                Assert.Equal(prior.Revision, profile.OpenTimeline().Current.Revision);
                Assert.Equal(prior.Get("step-4"), profile.OpenTimeline().Current.Get("step-4"));
                Assert.Equal("Select the blue Save button.", window.Instruction.Text);
                Assert.Equal(Visibility.Visible, window.GuidedDraftBar.Visibility);
                Click(Control("SaveButton"));
                Assert.Equal(Visibility.Collapsed, window.GuidedDraftBar.Visibility);
                Layout(1240, 670, "native-guided");
                Assert.Equal("Select the blue Save button.", text.Text);
                Assert.Equal(text.Text, profile.OpenTimeline().Current.Get("step-4").Instruction);
                window.PaneScroll.ScrollToTop();
                Layout(1430, 912, "guided-simplified");
                var recording = Recording.Create([new Observation(1, Gesture.Click, 100, 100, 100, 100, 450, 300, 144)]);
                profile.SaveRecording(recording, []);
                window.SwitchTo(recording.Id);
                Layout(1420, 860, "recording-map");
                Assert.Equal(Visibility.Visible, ((Grid)window.FindName("RecordedView")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((Viewbox)window.FindName("SampleView")).Visibility);
                Assert.Equal("", draft.Text);
                var callout = ((Canvas)window.FindName("RecordedCanvas")).Children.OfType<Border>()
                    .Single(b => b.Child is TextBlock label && label.Text == recording.Timeline.Get("step-1").Instruction);
                var textLayer = (Canvas)window.FindName("RecordedTextLayer");
                Assert.True(window.EditInstructionAt(callout.TranslatePoint(new Point(16, 16), textLayer)));
                var inline = Assert.IsType<TextBox>(Assert.Single(textLayer.Children.Cast<UIElement>()));
                inline.Text = "Select the first item.";
                Layout(1420, 860, "inline-instruction");
                Assert.Equal(inline.Text, ((TextBox)window.FindName("Instruction")).Text);
                Assert.InRange(Canvas.GetLeft(inline), 0, textLayer.ActualWidth - inline.ActualWidth);
                Assert.InRange(Canvas.GetTop(inline), 0, textLayer.ActualHeight - inline.ActualHeight);
                Click(Control("SaveButton"));
                Assert.Equal("Select the first item.", profile.OpenRecording(recording.Id).Editor.Current.Get("step-1").Instruction);
                Assert.Equal(Visibility.Collapsed, window.PickEnd.Visibility);
                ((ComboBox)window.FindName("ActionKind")).SelectedIndex = (int)Gesture.Drag;
                Assert.Equal(Visibility.Visible, window.PickEnd.Visibility);
                window.PositionAndTiming.IsExpanded = true;
                ((ComboBox)window.FindName("MotionKind")).SelectedIndex = (int)CursorMotion.Via;
                ((TextBox)window.FindName("EndX")).Text = "321";
                ((TextBox)window.FindName("EndY")).Text = "89";
                Click(Control("SaveButton"));
                Layout(1400, 870, "corrected-drag");
                var demo = profile.OpenRecording(recording.Id).Editor.Current.Get("step-1").Demo;
                Assert.Equal(new Pixel(321, 89), demo!.End);
                window.PositionAndTiming.IsExpanded = false;
                var scrub = (Slider)window.FindName("Seek");
                scrub.Value = 2;
                Assert.Contains("00:02", ((TextBlock)window.FindName("TimeLabel")).Text);
                Click(Control("PlayButton"));
                Click(Control("PlayButton"));
                Assert.Equal(2, scrub.Value);
                window.SwitchTo(null);
                Assert.Equal("Select the blue Save button.", text.Text);
                var author = profile.OpenTimeline();
                var screenshot = new Screenshot(ScreenKind.Form, "New configuration item", "Name", "TRAIN-01", "Create",
                    [new(1, MarkKind.Outline, new(63, 70), new(91, 83), MarkColor.Violet, ""),
                     new(2, MarkKind.Arrow, new(45, 74), new(62, 76), MarkColor.Blue, "Submit the form"),
                     new(3, MarkKind.Highlight, new(11, 51), new(31, 62), MarkColor.Gold, "")]);
                author.EditScreenshot(author.Current.Revision, "step-4", screenshot);
                Assert.True(File.Exists(Path.Combine(directory.FullName, "sample.v1.bin")));
                var restored = profile.OpenTimeline();
                var design = restored.Current.Get("step-4").Visual!;
                Assert.Equal(3, design.Marks.Length);
                var bmp = SlideImage.Render(design, 804, 510, null);
                Assert.Equal(1440, bmp.PixelWidth);
                if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } images)
                {
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bmp));
                    using var stream = File.Create(Path.Combine(images, "annotation-preview.png"));
                    png.Save(stream);
                }
                foreach (var tool in Enum.GetValues<MarkKind>())
                {
                    var layer = Screenshot.Original with { Marks = [new(1, tool, new(10, 20), new(55, 66), MarkColor.Red, "Example")] };
                    var result = SlideImage.Render(layer, 804, 510, bmp);
                    if (tool == MarkKind.Cover)
                    {
                        var bytes = new byte[4];
                        result.CopyPixels(new Int32Rect(500, 330, 1, 1), bytes, 4, 0);
                        Assert.Equal(new byte[] { 57, 41, 25, 255 }, bytes);
                    }
                }
                Assert.False(voiceToggle.IsChecked);
                Click(Control("EditImage"));
                Layout(1240, 740, "inline-drawing");
                Assert.Equal(Visibility.Visible, ((Grid)window.FindName("CanvasEditor")).Visibility);
                Assert.False(window.Seek.IsEnabled);
                Assert.Equal(.32, window.PlayerView.Opacity);
                Button[] ImageActions() => ((DockPanel)window.AnnotationInspector.Children.OfType<Border>()
                    .Single(border => border.Name == "ScreenshotActions").Child).Children.OfType<Button>().Reverse().ToArray();
                var imageActions = ImageActions();
                Assert.Equal(new[] { "Close screenshot editor", "Save to step" },
                    imageActions.Select(System.Windows.Automation.AutomationProperties.GetName));
                Assert.Equal(new[] { "Close", "Save" }, imageActions.Select(button =>
                    ((StackPanel)button.Content).Children.OfType<TextBlock>().Single().Text));
                Assert.True(imageActions[0].IsEnabled);
                Assert.False(imageActions[1].IsEnabled);
                var pngAction = Assert.IsType<Button>(((DockPanel)window.AnnotationInspector.Children[0]).Children[0]);
                Assert.Equal("Export flattened PNG…", System.Windows.Automation.AutomationProperties.GetName(pngAction));
                Assert.True(pngAction.IsEnabled);
                Layout(990, 630, "drawing-narrow");
                Assert.Equal(Bounds(imageActions[0]).Top, Bounds(imageActions[1]).Top);
                Assert.True(Bounds(imageActions[1]).Left >= Bounds(window.AnnotationInspector).Left);
                Assert.True(Bounds(window.DrawingToolbar).Width <= Bounds(window.CanvasEditor).Width);
                Assert.True(Bounds(window.ScreenshotControls).Right <= Bounds(window.CanvasEditor).Right);
                Assert.True(Bounds(window.ScreenshotControls).Top >= Bounds(window.CanvasEditor).Bottom);
                Click(imageActions[0]);
                Assert.Equal(Visibility.Collapsed, window.AnnotationInspector.Visibility);
                Assert.True(window.Seek.IsEnabled);
                Assert.Equal(1, window.PlayerView.Opacity);
                Click(Control("EditImage"));
                Layout(1240, 740, "inline-drawing");
                var viewport = Assert.IsType<AnnotationViewport>(window.CanvasEditor.Children[0]);
                var surface = viewport.Surface;
                Assert.Equal(0, window.ScreenshotZoom.SelectedIndex);
                Assert.InRange(viewport.ScrollableWidth, 0, 1);
                Assert.InRange(viewport.ScrollableHeight, 0, 1);
                var annotationHistory = window.ScreenshotControls.Children.OfType<Button>().ToArray();
                Assert.Equal(2, annotationHistory.Length);
                Assert.All(annotationHistory, button => Assert.False(button.IsEnabled));
                var tools = ((StackPanel)window.DrawingToolbar.Child).Children.OfType<Button>().ToArray();
                Assert.Equal(new[] { "Select annotation", "Draw Arrow", "Draw Box", "Draw Text", "Draw Cover", "More annotation tools" },
                    tools.Select(System.Windows.Automation.AutomationProperties.GetName));
                Assert.Equal(new[] { "Highlight", "Number", "Underline" },
                    tools[^1].ContextMenu.Items.OfType<MenuItem>().Select(item => item.Header));
                Assert.False(surface.Begin(new Point(170, 135)));
                Click(tools[4]);
                var coverNotice = window.AnnotationInspector.Children.OfType<TextBlock>().Single(label => label.Text.Contains("flattened PNG"));
                Assert.Equal(Visibility.Visible, coverNotice.Visibility);
                Layout(1240, 740, "annotation-cover");
                Click(tools[2]);
                Assert.Equal(Visibility.Collapsed, coverNotice.Visibility);
                surface.Begin(new Point(170, 135));
                surface.MoveTo(new Point(460, 240));
                Layout(1240, 740, "drawing-live");
                Assert.Equal(Visibility.Collapsed, surface.DeleteHandle.Visibility);
                surface.Finish(false);
                Layout(1240, 740, "drawing-selected");
                Assert.Equal("Discard screenshot changes", System.Windows.Automation.AutomationProperties.GetName(ImageActions()[0]));
                Assert.Equal(Visibility.Visible, surface.DeleteHandle.Visibility);
                Assert.Equal("Delete selected annotation", System.Windows.Automation.AutomationProperties.GetName(surface.DeleteHandle));
                Button SaveImage() => ImageActions().Single(b => b.Name == "SaveScreenshot");
                var originalMark = surface.Active;
                window.ScreenshotZoom.SelectedIndex = 3;
                Layout(1240, 740, "drawing-zoomed");
                Assert.True(viewport.ScrollableWidth > 0);
                Assert.True(viewport.ScrollableHeight > 0);
                Assert.Equal(originalMark, surface.Active);
                Assert.True(surface.DeleteHandle.LayoutTransform.Value.M11 < 1);
                viewport.ScrollToHorizontalOffset(30);
                viewport.ScrollToVerticalOffset(45);
                Layout(1240, 740, "drawing-panned");
                Assert.Equal(30, viewport.HorizontalOffset);
                Assert.Equal(45, viewport.VerticalOffset);
                window.ScreenshotZoom.SelectedIndex = 0;
                Layout(1240, 740, "drawing-selected");
                Assert.InRange(viewport.ScrollableWidth, 0, 1);
                Assert.InRange(viewport.ScrollableHeight, 0, 1);
                Assert.True(annotationHistory[0].IsEnabled);
                Click(annotationHistory[0]);
                Assert.Empty(surface.Layers);
                Assert.False(SaveImage().IsEnabled);
                Assert.True(annotationHistory[1].IsEnabled);
                Click(annotationHistory[1]);
                Assert.Equal(originalMark, surface.Active);
                Click(SaveImage());
                var priorMarks = profile.OpenTimeline().Current.Get("step-4").Visual!.Marks;
                Assert.Single(priorMarks);
                Click(Control("EditImage"));
                Layout(1240, 740, "drawing-reopened");
                var reopenedSurface = Assert.IsType<AnnotationViewport>(window.CanvasEditor.Children[0]).Surface;
                Assert.All(window.ScreenshotControls.Children.OfType<Button>(), button => Assert.False(button.IsEnabled));
                Click(reopenedSurface.DeleteHandle);
                Assert.Equal(Visibility.Collapsed, reopenedSurface.DeleteHandle.Visibility);
                Assert.Empty(reopenedSurface.Layers);
                Click(SaveImage());
                Assert.Empty(profile.OpenTimeline().Current.Get("step-4").Visual!.Marks);
                Click(Control("UndoButton"));
                Assert.Equal(priorMarks.ToArray(), profile.OpenTimeline().Current.Get("step-4").Visual!.Marks.ToArray());
                Click(Control("CloseProject"));
                Assert.False(window.HasProject);
                window.Close();
                done.SetResult();
            }
            catch (Exception ex) { done.TrySetException(ex); }
            finally { directory.Delete(true); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(60));
    }
}
