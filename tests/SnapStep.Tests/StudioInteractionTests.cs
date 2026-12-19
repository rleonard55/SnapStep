using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    private static void Push(ToggleButton toggle)
    {
        Assert.True(toggle.IsEnabled, toggle.Name);
        var peer = new ToggleButtonAutomationPeer(toggle);
        ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)!).Toggle();
    }

    private static void Push(Button button)
    {
        Assert.True(button.IsEnabled, button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void RenderStudio(Window studio, string name)
    {
        if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is not { } folder) return;
        var root = (FrameworkElement)studio.Content;
        root.Measure(new(1440, 920));
        root.Arrange(new Rect(0, 0, 1440, 920));
        root.UpdateLayout();
        var bmp = new RenderTargetBitmap(1440, 920, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        File.WriteAllBytes(Path.Combine(folder, name + ".png"), TutorialExport.Encode(bmp));
    }

    [Fact, Trait("Category", "Desktop")]
    public Task RecordingPickerRestoresChoicesAndFocusesTheSuggestedName() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_recording_picker_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var saved = new RecordingPreferences(SourceMode.Region, Screenshots: false, Shortcuts: false, Narration: false);
            profile.SaveRecordingPreferences(saved);
            var studio = new MainWindow(profile, false) { ShowInTaskbar = false };
            try
            {
                studio.Show();
                var inspection = studio.Dispatcher.InvokeAsync(() =>
                {
                    var dialog = Assert.Single(studio.OwnedWindows.Cast<Window>(), window => window.Title == "New recording");
                    try
                    {
                        var root = Assert.IsType<DockPanel>(dialog.Content);
                        var body = Assert.IsType<DockPanel>(root.Children[^1]);
                        var tabs = Assert.IsType<StackPanel>(body.Children[0]);
                        var buttons = tabs.Children.Cast<Button>().ToArray();
                        Assert.Equal(new[] { "Screen", "Window", "Region", "Clean browser", "Refresh region previews" },
                            buttons.Select(AutomationProperties.GetName));
                        Assert.Equal("Selected", AutomationProperties.GetItemStatus(buttons[2]));
                        Assert.All(buttons.Take(4), button => Assert.IsType<Viewbox>(Assert.IsType<StackPanel>(button.Content).Children[0]));
                        Assert.IsType<Viewbox>(buttons[4].Content);
                        Assert.Equal(buttons[4].ActualHeight, buttons[4].ActualWidth);
                        var name = Assert.IsType<TextBox>(System.Windows.Input.FocusManager.GetFocusedElement(dialog));
                        Assert.Equal("New .snapstep project name", AutomationProperties.GetName(name));
                        Assert.StartsWith("Recording ", name.Text);
                        Assert.Equal(name.Text, name.SelectedText);
                        var side = Assert.Single(root.Children.OfType<Border>());
                        var options = Assert.IsType<StackPanel>(Assert.IsType<ScrollViewer>(side.Child).Content);
                        Assert.Equal(new bool?[] { false, true, false, false, false },
                            options.Children.OfType<CheckBox>().Select(option => option.IsChecked));
                        Push(buttons[0]);
                        Assert.Equal("Selected", AutomationProperties.GetItemStatus(buttons[0]));
                        Assert.Equal("Refresh screen previews", AutomationProperties.GetName(buttons[4]));
                        Push(buttons[4]);
                        Assert.Equal("Selected", AutomationProperties.GetItemStatus(buttons[0]));
                        Push(buttons[3]);
                        Assert.Equal("Selected", AutomationProperties.GetItemStatus(buttons[3]));
                        Assert.Equal(Visibility.Collapsed, buttons[4].Visibility);
                        Assert.Equal(Visibility.Collapsed, body.Children.OfType<UniformGrid>().Single().Visibility);
                        options.Children.OfType<CheckBox>().First().IsChecked = true;
                    }
                    finally { dialog.Close(); }
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Push(studio.HomeRecord);
                await inspection;
                Assert.Equal(saved, profile.ReadRecordingPreferences());
            }
            finally { studio.Close(); }
        }
        finally { folder.Delete(true); }
    });

    [Fact, Trait("Category", "Desktop")]
    public Task RegionPickerStartsWithTheDrawnArea() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_region_picker_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var studio = new MainWindow(profile, false) { ShowInTaskbar = false };
            try
            {
                studio.Show();
                var check = studio.Dispatcher.InvokeAsync(async () =>
                {
                    var dialog = Assert.Single(studio.OwnedWindows.Cast<Window>(), window => window.Title == "New recording");
                    try
                    {
                        var root = (DockPanel)dialog.Content;
                        var start = root.Children.OfType<StackPanel>().SelectMany(row => row.Children.OfType<Button>())
                            .Single(button => Equals(button.Content, "●  Start recording"));
                        Assert.False(start.IsEnabled);
                        var body = (DockPanel)root.Children[^1];
                        var tiles = body.Children.OfType<UniformGrid>().Single();
                        Push((Button)tiles.Children[0]);
                        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        Assert.True(start.IsEnabled);
                        Assert.Contains(body.Children.OfType<DockPanel>().Single().Children.OfType<Button>(),
                            button => Equals(button.Content, "Redraw region"));
                        Push(start);
                    }
                    finally { if (dialog.IsVisible) dialog.Close(); }
                }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                CaptureArea? drawn = null;
                var choices = new RecordingChoices(new(SourceMode.Region)) { ParentFolder = folder.FullName };
                var result = studio.ChooseSource(choices, (_, screen) =>
                    drawn = new CaptureArea(screen, new Int32Rect(screen.Bounds.X + 20, screen.Bounds.Y + 20, 100, 80)));
                await check.Task.Unwrap();
                Assert.NotNull(drawn);
                Assert.Equal(drawn, result?.Area);
                Assert.Equal(SourceMode.Region, choices.Source);
            }
            finally { studio.Close(); }
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task NarrationPrecedesEachActionAndCannotRestartAPausedPlayer() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_speech_clock_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var requests = new List<TaskCompletionSource<bool>>();
            var studio = new MainWindow(profile, false, new(null, TimeProvider.System), speak: (_, _, _) =>
            {
                var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                requests.Add(pending);
                return pending.Task;
            });
            new System.Windows.Interop.WindowInteropHelper(studio).EnsureHandle();
            studio.SwitchTo(null);
            studio.Speed.SelectedIndex = 5;
            Push(studio.RestartButton);
            Assert.Single(requests);
            await Task.Delay(450); // Longer than a normal click at double speed.
            var boundary = studio.Seek.Segments[0].End;
            var originalEdges = studio.Seek.Boundaries.ToArray();
            double loading = studio.Seek.Value;
            Assert.InRange(loading, double.Epsilon, boundary);
            await Task.Delay(150);
            Assert.True(studio.Seek.Value > loading);
            Assert.Equal(0, studio.ActionPosition);
            if (SystemParameters.ClientAreaAnimation)
                Assert.True(studio.SampleStage.RenderTransform.Value.M11 > 1);
            RenderStudio(studio, "speaking");
            requests[0].SetResult(true);
            for (int i = 0; i < 100 && requests.Count == 1; i++) await Task.Delay(75);
            Assert.Equal(2, requests.Count);
            Assert.Equal(originalEdges, studio.Seek.Boundaries.ToArray());
            Assert.InRange(studio.Seek.Indicator / studio.Seek.Maximum, originalEdges[1] - 1e-9, originalEdges[2]);
            boundary = studio.Seek.Segments[0].End;
            Assert.Equal(0, studio.ActionPosition);
            Assert.True(studio.Seek.Value >= boundary);
            var pausedPose = studio.SampleStage.RenderTransform.Value;
            Push(studio.PlayButton);
            Assert.Equal(pausedPose, studio.SampleStage.RenderTransform.Value);
            double paused = studio.Seek.Value;
            requests[1].SetResult(true);
            await Task.Delay(120);
            Assert.Equal(paused, studio.Seek.Value);
            Assert.Equal(pausedPose, studio.SampleStage.RenderTransform.Value);
            Push(studio.PlayButton);
            Assert.Equal(3, requests.Count);
            var narratedPlan = studio.Seek.Segments;
            var beforeMute = ScrubberPosition();
            Push(studio.Narrate);
            Assert.Same(narratedPlan, studio.Seek.Segments);
            Assert.Equal(beforeMute, ScrubberPosition());
            requests[2].SetResult(false);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (studio.ActionPosition == 0) await Task.Delay(50, timeout.Token);
            Assert.True(studio.ActionPosition > 0);
            Assert.Equal(originalEdges, studio.Seek.Boundaries.ToArray());
            Assert.True(studio.Seek.Value > paused);
            var mutedPlan = studio.Seek.Segments;
            var beforeUnmute = ScrubberPosition();
            Push(studio.Narrate);
            Assert.Same(mutedPlan, studio.Seek.Segments);
            Assert.Equal(beforeUnmute, ScrubberPosition());
            Assert.Equal(3, requests.Count);
            while (requests.Count == 3) await Task.Delay(50, timeout.Token);
            Assert.Equal(4, requests.Count);
            double frozen = studio.Seek.Value;
            requests[3].SetResult(false);
            for (int i = 0; i < 30 && studio.Seek.Value == frozen; i++) await Task.Delay(50);
            Assert.True(studio.Seek.Value > frozen);
            Assert.False(studio.Narrate.IsChecked);
            studio.Seek.Value = boundary + .5;
            Assert.Equal(boundary + .5, studio.Seek.Value);
            Assert.InRange(studio.ActionPosition, 0, .500001);
            Push(studio.RestartButton);
            Assert.Equal(0, studio.Seek.Value);
            studio.Close();

            (double Position, double Duration, double Thumb, string Time, double Action) ScrubberPosition() =>
                (studio.Seek.Value, studio.Seek.Maximum, studio.Seek.Indicator, studio.TimeLabel.Text, studio.ActionPosition);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task SingleStepPreviewWaitsForDraftNarrationAndReturnsToTheSameStep() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_step_preview_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var narrated = new List<string>();
            var speech = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var studio = new MainWindow(profile, false, new(null, TimeProvider.System), speak: (_, script, _) =>
            {
                narrated.Add(script);
                return speech.Task;
            });
            Push(studio.Narrate);
            studio.SwitchTo(null);
            studio.Guided.IsSelected = true;
            Push(studio.Narrate);
            double priorSeek = studio.Seek.Value;
            var spans = studio.Seek.Segments;
            const string draft = "Take a moment to read the draft.";
            studio.Narration.Text = draft;
            Push(studio.PreviewCurrentStep);
            Assert.Equal(draft, Assert.Single(narrated));
            studio.AdvanceStepPreview(4, 1);
            Assert.Equal(0, studio.ActionPosition);
            Assert.Equal(priorSeek, studio.Seek.Value);
            speech.SetResult(true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (studio.PlayerStatus.Text == "Narrating…") await Task.Delay(20, timeout.Token);
            studio.AdvanceStepPreview(120, 1);
            Assert.True(studio.Seek.IsEnabled);
            Assert.Same(spans, studio.Seek.Segments);
            Assert.Equal(priorSeek, studio.Seek.Value);
            Assert.Equal(draft, studio.Narration.Text);
            Assert.Single(narrated);
            studio.Narration.Clear();
            studio.Close();
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task NarrationToggleKeepsTheScrubberPositionAndTimingWhilePaused() => Sta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_mute_scrubber_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var studio = new MainWindow(profile, false);
            try
            {
                new System.Windows.Interop.WindowInteropHelper(studio).EnsureHandle();
                studio.SwitchTo(null);
                var spans = studio.Seek.Segments;
                var edges = studio.Seek.Boundaries;
                void VerifyToggle()
                {
                    var before = (studio.Seek.Value, studio.Seek.Maximum, studio.Seek.Indicator, studio.TimeLabel.Text,
                        studio.StepNumber.Text, studio.ActionPosition);
                    Push(studio.Narrate);
                    Assert.Same(spans, studio.Seek.Segments);
                    Assert.Same(edges, studio.Seek.Boundaries);
                    Assert.Equal(before, (studio.Seek.Value, studio.Seek.Maximum, studio.Seek.Indicator, studio.TimeLabel.Text,
                        studio.StepNumber.Text, studio.ActionPosition));
                }
                VerifyToggle();
                Assert.False(studio.Narrate.IsChecked);
                VerifyToggle();
                studio.Seek.Value = spans[1].End - .25;
                Assert.True(studio.ActionPosition > 0);
                VerifyToggle();
                VerifyToggle();
            }
            finally { studio.Close(); }
        }
        finally { folder.Delete(true); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ExportIncludesTypingAndAllowsImmediateConfirmation() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_export_options_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var studio = new MainWindow(profile, false);
            new System.Windows.Interop.WindowInteropHelper(studio).EnsureHandle();
            studio.SwitchTo(null);
            studio.CueInput.Text = "EXAMPLE-720";
            Push(studio.SaveButton);
            // The sample screenshot is drawn from the editor's laid-out form.
            var editor = (FrameworkElement)studio.Content;
            editor.Measure(new Size(1440, 920));
            editor.Arrange(new Rect(0, 0, 1440, 920));
            editor.UpdateLayout();
            var pages = studio.ExportPages();
            Assert.True(pages.Length > 1);
            Assert.Equal("EXAMPLE-720", pages[3].Input);
            Assert.DoesNotContain("EXAMPLE-720", pages[3].Script);
            long revision = profile.OpenTimeline().Current.Revision;
            var dialog = studio.CreateExportDialog(pages, revision);
            static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
            {
                foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
                {
                    yield return child;
                    foreach (var item in Descendants(child)) yield return item;
                }
            }
            var controls = Descendants(dialog).ToArray();
            var options = controls.OfType<CheckBox>().ToArray();
            var sounds = options.Single(c => AutomationProperties.GetName(c) == "Include action sounds");
            var music = controls.OfType<MusicPicker>().Single();
            var track = controls.OfType<ComboBox>().SingleOrDefault(c => AutomationProperties.GetName(c) == "Background music");
            Assert.Equal(MusicSelection.AvailableTracks.Length > 1, track != null);
            if (track == null)
                Assert.Contains(controls.OfType<TextBlock>(), block => block.Text == "No background music tracks are installed.");
            Assert.Equal(studio.Music.Selection, music.Selection);
            Assert.True(sounds.IsChecked);
            var narration = options.Single(c => AutomationProperties.GetName(c).Contains("Edge narration"));
            var approved = options.Single(c => AutomationProperties.GetName(c).StartsWith("I reviewed"));
            var save = controls.OfType<Button>().Single(b => b.Content as string == "Export…");
            var format = controls.OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "Export format");
            var learnerModes = controls.OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "Learner modes");
            var resolution = controls.OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "MP4 resolution");
            var videoOptions = (StackPanel)resolution.Parent;
            Assert.Equal(WalkthroughModes.Both, learnerModes.SelectedValue);
            Assert.Equal(720, ((VideoPreset)resolution.SelectedItem).Height);
            Assert.True(narration.IsChecked);
            Assert.False(approved.IsChecked);
            Assert.False(save.IsEnabled);
            var seek = controls.OfType<Slider>().Single(s => AutomationProperties.GetName(s) == "Preview step position");
            var previews = new HashSet<string>();
            foreach (var kind in Enum.GetValues<ExportKind>())
            {
                format.SelectedIndex = (int)kind;
                if (kind != ExportKind.Skill)
                {
                    var image = controls.OfType<Image>().Single();
                    var frame = Assert.IsAssignableFrom<BitmapSource>(image.Source);
                    if (kind == ExportKind.Pdf) Assert.Equal(1940, frame.PixelHeight);
                    if (kind is ExportKind.Video or ExportKind.Replay)
                    {
                        seek.Value = .55;
                        Assert.NotSame(frame, image.Source);
                    }
                    Assert.True(previews.Add(AutomationProperties.GetName(image)));
                    RenderStudio(dialog, "preview-" + kind);
                }
                Assert.Equal(kind == ExportKind.Video, videoOptions.Visibility == Visibility.Visible);
                Assert.Equal(kind == ExportKind.Walkthrough, ((StackPanel)learnerModes.Parent).Visibility == Visibility.Visible);
                Assert.Equal(kind is ExportKind.Video or ExportKind.Replay, narration.Visibility == Visibility.Visible);
                Assert.Equal(narration.Visibility, sounds.Visibility);
                Assert.Equal(narration.Visibility, music.Visibility);
                Assert.True(approved.IsEnabled);
                Assert.False(approved.IsChecked);
                Assert.False(save.IsEnabled);
                approved.IsChecked = true;
                Assert.True(save.IsEnabled);
                approved.IsChecked = false;
                Assert.False(save.IsEnabled);
                approved.IsChecked = true;
            }
            learnerModes.SelectedValue = WalkthroughModes.Quiz;
            Assert.Equal(WalkthroughModes.Quiz, learnerModes.SelectedValue);
            Assert.Contains(controls.OfType<TextBlock>(), block => block.Text.StartsWith("Learners start in Quiz"));
            Assert.False(approved.IsChecked);
            Assert.False(save.IsEnabled);
            approved.IsChecked = true;
            Assert.True(save.IsEnabled);
            learnerModes.SelectedValue = WalkthroughModes.Guided;
            Assert.Contains(controls.OfType<TextBlock>(), block => block.Text.StartsWith("Learners start in Guided practice"));
            Assert.False(approved.IsChecked);
            var walkthroughSample = controls.OfType<TextBox>().Single(b =>
                AutomationProperties.GetName(b) == "Sample text for this action");
            var join = options.Single(c => AutomationProperties.GetName(c) == "Join the previous walkthrough step");
            var nextSlide = controls.OfType<Button>().Single(b => b.Content as string == "Next");
            var previousSlide = controls.OfType<Button>().Single(b => b.Content as string == "Previous");
            for (int i = 0; i < 3; i++) Push(nextSlide);
            Assert.Equal(Visibility.Visible, walkthroughSample.Visibility);
            Assert.Equal("EXAMPLE-720", walkthroughSample.Text);
            Assert.Equal(Visibility.Visible, join.Visibility);
            join.IsChecked = true;
            Assert.False(approved.IsChecked);
            walkthroughSample.Clear();
            approved.IsChecked = true;
            Assert.False(save.IsEnabled);
            walkthroughSample.Text = "TRAINING-123";
            Assert.False(approved.IsChecked);
            approved.IsChecked = true;
            Assert.True(save.IsEnabled);
            Push(previousSlide);
            Push(nextSlide);
            Assert.Equal("TRAINING-123", walkthroughSample.Text);
            Assert.True(join.IsChecked);
            for (int i = 0; i < 3; i++) Push(previousSlide);
            format.SelectedIndex = (int)ExportKind.Skill;
            var markdown = controls.OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == "Skill file preview");
            Assert.True(markdown.IsReadOnly);
            Assert.Equal(Visibility.Visible, markdown.Visibility);
            Assert.Contains("{{value_4}}", markdown.Text);
            Assert.Contains("inputAfterAction", markdown.Text);
            Assert.DoesNotContain("TRAIN-01", markdown.Text);
            Assert.DoesNotContain("EXAMPLE-720", markdown.Text);
            Assert.Equal(Visibility.Collapsed, controls.OfType<Image>().Single().Visibility);
            RenderStudio(dialog, "skill-options");
            var purpose = controls.OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == "Purpose (optional)");
            purpose.Text = "Practice a sample workflow";
            Assert.Contains(purpose.Text, markdown.Text);
            Assert.False(approved.IsChecked);
            Assert.False(save.IsEnabled);
            format.SelectedIndex = (int)ExportKind.Video;
            Assert.Equal(Visibility.Collapsed, markdown.Visibility);
            approved.IsChecked = true;
            Assert.True(narration.IsChecked);
            if (track != null)
            {
                var availableTrack = MusicSelection.AvailableTracks[1];
                track.SelectedItem = availableTrack;
                Assert.False(approved.IsChecked);
                Assert.False(save.IsEnabled);
                Assert.Equal(availableTrack, music.Selection.Track);
                track.SelectedItem = "Off";
            }
            RenderStudio(dialog, "export-options");
            var estimate = controls.OfType<TextBlock>().Single(t => t.Text.StartsWith("Estimated size"));
            var normal = estimate.Text;
            resolution.SelectedIndex = 2;
            Assert.False(approved.IsChecked);
            Assert.False(save.IsEnabled);
            Assert.NotEqual(normal, estimate.Text);
            var picture = controls.OfType<Image>().Single();
            Assert.Equal(1920, ((BitmapSource)picture.Source).PixelWidth);
            resolution.SelectedIndex = 0;
            Assert.Equal(480, ((BitmapSource)picture.Source).PixelHeight);
            resolution.SelectedItem = VideoPreset.Default;
            Assert.Equal(normal, estimate.Text);
            approved.IsChecked = true;
            narration.IsChecked = false;
            Assert.True(sounds.IsChecked);
            Assert.False(approved.IsChecked);
            approved.IsChecked = true;
            sounds.IsChecked = false;
            Assert.NotEqual(normal, estimate.Text);
            Assert.False(approved.IsChecked);
            Assert.False(save.IsEnabled);
            approved.IsChecked = true;
            Assert.True(save.IsEnabled);
            Push(controls.OfType<Button>().Single(b => b.Content as string == "Next"));
            Assert.True(save.IsEnabled);
            format.SelectedIndex = (int)ExportKind.Replay;
            Assert.False(narration.IsChecked);
            var title = controls.OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == "Title");
            title.Text = "";
            approved.IsChecked = true;
            Assert.False(save.IsEnabled);
            title.Text = "Example";
            Assert.False(approved.IsChecked);
            approved.IsChecked = true;
            Assert.True(save.IsEnabled);
            dialog.Close();
            studio.Close();

            var book = new TutorialExport(revision, "Example", "", "", pages);
            foreach (var kind in new[] { ExportKind.Replay, ExportKind.Article })
            {
                var file = Path.Combine(folder.FullName, kind + ".html");
                await book.SaveAsync(file, kind, null, new Progress<string>(), default);
                Assert.Contains("EXAMPLE-720", await File.ReadAllTextAsync(file));
            }
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public void Mp4EstimateTracksEncoderSettingsAndLongNarration()
    {
        var book = Synthetic();
        var step = book.Pages[0] with { Seconds = 10, Script = "Short script." };
        Assert.Equal(720, book.Video.Height);
        Assert.Equal(1.875, book.Video.EstimateMegabytes([step], false), 3);
        Assert.Equal(2.035, book.Video.EstimateMegabytes([step], true), 3);
        var longer = step with { Script = string.Join(" ", Enumerable.Repeat("example", 50)) };
        Assert.Equal(20.2 * 1.628 / 8, book.Video.EstimateMegabytes([longer], true), 3);
        foreach (var preset in VideoPreset.Options)
        {
            var profile = preset.Profile(true);
            Assert.Equal(preset.Bitrate, profile.Video.Bitrate);
            Assert.Equal(128_000u, profile.Audio.Bitrate);
            Assert.Null(preset.Profile(false).Audio);
        }
    }

    [Fact]
    public Task OnlyAssistantOpensRegistrationAndUnavailableProfileKeepsLocalEditing() => Sta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_startup_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            string path = Path.Combine(folder.FullName, "registration.v1.bin");
            var studio = new MainWindow(profile, false);
            Assert.False(File.Exists(path));
            var recording = Recording.Create([new Observation(1, Gesture.Click, 70, 85, 70, 85, 450, 300, 96)]);
            profile.SaveRecording(recording, []);
            studio.SwitchTo(recording.Id);
            Assert.False(File.Exists(path));
            studio.AssistantTab.IsSelected = true;
            Assert.True(File.Exists(path));
            studio.Close();

            byte[] invalid = [1, 2, 3];
            File.WriteAllBytes(path, invalid);
            var retry = new MainWindow(profile, false);
            retry.SwitchTo(null);
            Assert.False(retry.RequestButtons.IsEnabled);
            Assert.Contains("protected ChatGPT profile", retry.OfflineHint.Text);
            Assert.Equal(invalid, File.ReadAllBytes(path));
            retry.Guided.IsSelected = true;
            Assert.Equal(Visibility.Visible, retry.Properties.Visibility);
            profile.SaveAccount(new Registration());
            retry.AssistantTab.IsSelected = true;
            Assert.True(retry.Connect.IsEnabled);
            Assert.Equal(Visibility.Visible, retry.Connect.Visibility);
            Assert.False(retry.RequestButtons.IsEnabled);
            retry.Close();
            return Task.CompletedTask;
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task SubscriptionProviderAndModelSurviveNewEditorSession() => Sta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_provider_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            profile.SaveAssistantPreferences(new(ModelSlug: "synthetic-openai", Provider: AssistantProvider.Gemini,
                GeminiModel: "Gemini Example", ReviewFirst: true));
            var first = new MainWindow(profile, false);
            first.SwitchTo(null);
            first.AssistantTab.IsSelected = true;
            Assert.Equal((int)AssistantProvider.Gemini, first.Providers.SelectedIndex);
            Assert.False(first.ExternalModel.IsEditable);
            Assert.Equal("Gemini Example", first.ExternalModel.SelectedValue);
            Assert.Contains(first.ExternalModel.Items.Cast<ModelChoice>(), model => model.Slug == "Gemini 4 Hydrogen");
            Assert.Equal(Visibility.Collapsed, first.ChatGptControls.Visibility);
            Assert.Equal(Visibility.Collapsed, first.RequestActions.Visibility);
            Assert.Equal(Visibility.Visible, first.ExternalRequestActions.Visibility);
            Assert.False(first.ConnectionOptions.IsExpanded);
            Assert.False(File.Exists(Path.Combine(folder.FullName, "registration.v1.bin")));

            first.ExternalModel.SelectedValue = "Gemini 4 Hydrogen";
            Assert.Equal("Gemini 4 Hydrogen", profile.LoadAssistantPreferences().GeminiModel);
            first.Providers.SelectedIndex = (int)AssistantProvider.Claude;
            Assert.Equal("", first.ExternalModel.SelectedValue);
            Assert.Contains(first.ExternalModel.Items.Cast<ModelChoice>(), model => model.Slug == "sonnet");
            first.ExternalModel.SelectedValue = "sonnet";
            first.Providers.SelectedIndex = (int)AssistantProvider.Gemini;
            Assert.Equal("Gemini 4 Hydrogen", first.ExternalModel.SelectedValue);
            first.Providers.SelectedIndex = (int)AssistantProvider.Claude;
            first.Close();

            var saved = profile.LoadAssistantPreferences();
            Assert.Equal("synthetic-openai", saved.ModelSlug);
            Assert.True(saved.ReviewFirst);
            var reopened = new MainWindow(profile, false);
            reopened.SwitchTo(null);
            reopened.AssistantTab.IsSelected = true;
            Assert.Equal((int)AssistantProvider.Claude, reopened.Providers.SelectedIndex);
            Assert.Equal("sonnet", reopened.ExternalModel.SelectedValue);
            reopened.Prompt.Text = "Draft instructions for the official client.";
            Assert.True(reopened.CopyMessage.IsEnabled);
            Assert.Equal("Paste into Claude Code", reopened.ExternalDelivery.Text);
            StudioTheme.Apply(reopened, true);
            RenderStudio(reopened, "assistant-claude-dark");
            reopened.ExternalModel.SelectedValue = "";
            Assert.Null(profile.LoadAssistantPreferences().ClaudeModel);
            reopened.Providers.SelectedIndex = (int)AssistantProvider.ChatGpt;
            Assert.Equal(Visibility.Visible, reopened.ChatGptControls.Visibility);
            Assert.Equal(Visibility.Visible, reopened.RequestActions.Visibility);
            reopened.Close();
            return Task.CompletedTask;
        }
        finally { folder.Delete(true); }
    });

    [Theory]
    [InlineData((int)AssistantProvider.Gemini, "Gemini Example", "agy", ".agents/mcp_config.json")]
    [InlineData((int)AssistantProvider.Claude, "sonnet", "claude", "mcp.json")]
    public void SubscriptionClientUsesAWorkspaceWithOnlyTheScopedServer(int providerIndex, string model,
        string command, string configName)
    {
        var provider = (AssistantProvider)providerIndex;
        var folder = Directory.CreateTempSubdirectory("SnapStep_client_");
        try
        {
            var root = Path.Combine(folder.FullName, "Owner's workspace");
            var executable = Path.Combine(folder.FullName, "Installed app", "SnapStep.exe");
            string launch = AssistantClients.PrepareLaunch(provider, model, root, executable);
            Assert.Contains("Owner''s workspace", launch);
            Assert.Contains($"try {{ {command} ", launch);
            Assert.Contains($"--model '{model}'", launch);
            var config = Path.Combine(root, provider.ToString(), configName);
            using var json = JsonDocument.Parse(File.ReadAllText(config));
            JsonElement server = Assert.Single(json.RootElement.GetProperty("mcpServers").EnumerateObject()).Value;
            Assert.Equal(executable, server.GetProperty("command").GetString());
            Assert.Equal("--mcp", Assert.Single(server.GetProperty("args").EnumerateArray()).GetString());
            Assert.DoesNotContain("--model", AssistantClients.PrepareLaunch(provider, "", root, executable));
            Assert.Throws<ArgumentException>(() => AssistantClients.PrepareLaunch(provider, "--help", root, executable));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public Task SignedInAssistantRestoresModelAndSendsOnlyWhenPressed() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_preferences_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            profile.SaveAccount(new Registration
            {
                ClientId = "synthetic", NoticeSeen = true,
                Session = new Credentials
                {
                    Access = Guid.NewGuid().ToString("N"), Refresh = Guid.NewGuid().ToString("N"),
                    Scope = "resource.invoke chatgpt.tokens.use.direct", Expires = DateTimeOffset.UtcNow.AddHours(1)
                }
            });
            int catalogs = 0, previews = 0;
            bool offerSecond = true;
            var status = HttpStatusCode.OK;
            var sent = new List<string>();
            async Task<HttpResponseMessage> Respond(HttpRequestMessage request, CancellationToken ct)
            {
                await Task.Yield();
                if (request.Method == HttpMethod.Get)
                {
                    catalogs++;
                    string[] choices = offerSecond ? ["first", "second"] : ["first"];
                    var models = choices.Select(slug => new { slug, visibility = "list", display_name = $"Model {slug}" });
                    return new(status) { Content = new StringContent(JsonSerializer.Serialize(new { models })) };
                }
                var body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
                sent.Add(body.GetProperty("model").GetString()!);
                var delta = JsonSerializer.Serialize(new Suggestion("Sample only.",
                    [new("step-4", "evt-0004", "instruction", "Choose Save.")]), Contract.Json);
                string result = "data: " + JsonSerializer.Serialize(new { type = "response.output_text.delta", delta }) +
                    "\n\ndata: {\"type\":\"response.completed\"}\n\n";
                return new(HttpStatusCode.OK) { Content = new StringContent(result, Encoding.UTF8, "text/event-stream") };
            }
            async Task WaitFor(Func<bool> ready)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (!ready()) await Task.Delay(10, timeout.Token);
            }
            MainWindow Open()
            {
                var window = new MainWindow(profile, false, new StudioMcp(null, TimeProvider.System),
                    new SimulatedHttp(Respond), _ => { previews++; return false; });
                window.SwitchTo(null);
                window.AssistantTab.IsSelected = true;
                Assert.Equal(Visibility.Collapsed, window.Connect.Visibility);
                return window;
            }
            var first = Open();
            await WaitFor(() => first.Send.IsEnabled);
            Assert.Equal("Send request", first.Send.Content);
            first.Models.SelectedIndex = 1;
            Assert.Equal("second", profile.LoadAssistantPreferences().ModelSlug);
            first.Close();

            var next = Open();
            await WaitFor(() => next.Send.IsEnabled);
            Assert.Equal(1, next.Models.SelectedIndex);
            Assert.Equal(2, catalogs);
            Assert.Empty(sent);
            next.Prompt.Text = "Rewrite this instruction.";
            RenderStudio(next, "signed-in");
            Push(next.Send);
            await WaitFor(() => next.ReviewPanel.Visibility == Visibility.Visible);
            Assert.Equal("second", Assert.Single(sent));
            Assert.Equal(0, previews);
            Assert.Single(next.ChatMessages.Children);
            Assert.Empty(next.Prompt.Text);
            Assert.Equal(Visibility.Collapsed, next.ChatFooter.Visibility);
            Assert.Equal(Visibility.Collapsed, next.ChatWaiting.Visibility);
            Assert.Equal(1, profile.OpenTimeline().Current.Revision);
            StudioTheme.Apply(next, true);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            RenderStudio(next, "assistant-proposal-dark");
            Push(next.ApplyButton);
            Assert.Equal("Choose Save.", profile.OpenTimeline().Current.Get("step-4").Instruction);
            Assert.Equal(2, next.ChatMessages.Children.Count);
            Assert.Equal(Visibility.Visible, next.ChatFooter.Visibility);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            RenderStudio(next, "assistant-reply-dark");
            next.ReviewFirst.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("Review request", next.Send.Content);
            Assert.Equal(0, previews);
            next.Prompt.Text = "Rewrite again.";
            Push(next.Send);
            Assert.Equal(1, previews);
            Assert.Single(sent);
            Assert.Equal(2, next.ChatMessages.Children.Count);
            Assert.Equal("Rewrite again.", next.Prompt.Text);
            next.SwitchTo(null);
            Assert.Empty(next.ChatMessages.Children);
            next.Close();

            status = HttpStatusCode.ServiceUnavailable;
            var retry = Open();
            await WaitFor(() => retry.RetryModels.Visibility == Visibility.Visible);
            Assert.False(retry.Send.IsEnabled);
            Assert.Equal("Retry loading models", retry.RetryModels.Content);
            status = HttpStatusCode.OK;
            offerSecond = false;
            Push(retry.RetryModels);
            await WaitFor(() => retry.Send.IsEnabled);
            Assert.Equal("Review request", retry.Send.Content);
            Assert.Equal(0, retry.Models.SelectedIndex);
            Assert.Contains("unavailable", retry.ModelStatus.Text);
            Assert.Equal("second", profile.LoadAssistantPreferences().ModelSlug);
            retry.SendDirect.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("Send request", retry.Send.Content);
            Assert.False(profile.LoadAssistantPreferences().ReviewFirst);
            Assert.Single(sent);
            retry.Close();
        }
        finally { folder.Delete(true); }
    });

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task TemporaryRefreshFailuresKeepTheSessionForRetry(HttpStatusCode status)
    {
        using var client = new HttpClient(new SimulatedHttp((_, _) => Task.FromResult(new HttpResponseMessage(status))));
        var session = new Registration
        {
            ClientId = "synthetic",
            Session = new Credentials { Access = Guid.NewGuid().ToString("N"), Refresh = Guid.NewGuid().ToString("N"),
                Scope = "resource.invoke chatgpt.tokens.use.direct", Expires = DateTimeOffset.UtcNow.AddMinutes(-5) }
        };
        var account = new ChatGptAccount(client, session, _ => Assert.Fail("Should not replace a valid registration."));
        var error = await Assert.ThrowsAsync<StudioException>(() => account.AccessAsync(default));
        Assert.Equal("temporarily_unavailable", error.Code);
        Assert.True(account.Connected);
    }

    private static MenuItem StepOption(Button button, string label) =>
        button.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label));

    private static void ChooseStepOption(Button button, string label)
    {
        var item = StepOption(button, label);
        Assert.True(item.IsEnabled, label);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    [Fact]
    public Task StepMenusEditRecordedGuideWithoutMutatingCapture() => Sta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_rows_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var events = new[] { Gesture.Click, Gesture.ScrollDown, Gesture.ScrollUp, Gesture.RightClick, Gesture.Shortcut,
                Gesture.TypeText, Gesture.Drag, Gesture.DoubleClick, Gesture.Move, Gesture.ScrollLeft, Gesture.ScrollRight }
                .Select((action, i) => new Observation(i, action, 100, 100, 100, 100, 450, 300, 96)
                    { Shortcut = action == Gesture.Shortcut ? "Esc" : null }).ToList();
            events.Add(Recording.FinalScreen(events, 500)!);
            var source = Recording.Create(events);
            var image = TutorialExport.Encode(SlideImage.Render(Screenshot.Original, 450, 300, null), true);
            profile.SaveRecording(source, new() { [0] = image, [events.Count - 1] = image });
            var studio = new MainWindow(profile, false);
            studio.SwitchTo(source.Id);
            Snapshot Read() => profile.OpenRecording(source.Id).Editor.Current;
            Button[] Rows() => studio.Navigation.Children.OfType<Grid>().Select(card => (Button)card.Children[0]).ToArray();
            Button Row(int i) => Rows()[i];
            Assert.Equal(events.Count, Rows().Length);
            var actions = (Button)((Grid)Row(0).Parent).Children[1];
            Assert.True(actions.Focusable);
            Assert.Equal(0, actions.Opacity);
            Assert.Equal("More actions for step 1", AutomationProperties.GetName(actions));
            Push(actions);
            Assert.True(Row(0).ContextMenu.IsOpen);
            Assert.Same(actions, Row(0).ContextMenu.PlacementTarget);
            Row(0).ContextMenu.IsOpen = false;
            Assert.False(studio.StepDetailsPanel.IsExpanded);
            Assert.Contains("evt-0001", studio.StepDetails.Text);
            Assert.Contains("450 × 300", studio.StepDetails.Text);
            Assert.Equal(events.Count - 1, studio.Navigation.Children.OfType<Button>().Count());
            Assert.Contains("Left-click", AutomationProperties.GetName(Row(0)));
            Assert.Contains("Right-click", AutomationProperties.GetName(Row(3)));
            var colors = new HashSet<string>();
            foreach (Button row in Rows())
            {
                var line = (DockPanel)((StackPanel)((Grid)row.Content).Children[1]).Children[1];
                Assert.IsType<Viewbox>(line.Children[0]);
                colors.Add(((TextBlock)line.Children[1]).Foreground.ToString());
            }
            if (!SystemParameters.HighContrast) Assert.Equal(events.Count, colors.Count);
            RenderStudio(studio, "step-actions");
            ChooseStepOption(Row(0), "Duplicate step");
            var copy = Read().Steps[1];
            Assert.True(copy.Added);
            Assert.Equal(source.Timeline.Steps[0] with { Id = copy.Id }, copy);
            studio.Instruction.Text = "Edit the copy.";
            ChooseStepOption(Row(1), "Delete step");
            Assert.Equal(events.Count + 1, Read().Steps.Length);
            Push(studio.SaveButton);
            Assert.Equal("Edit the copy.", Read().Get(copy.Id).Instruction);
            Assert.Equal(source.Timeline.Steps[0].Instruction, Read().Steps[0].Instruction);
            ChooseStepOption(Row(1), "Move up");
            Assert.Equal(copy.Id, Read().Steps[0].Id);
            ChooseStepOption(Row(0), "Move down");
            Assert.Equal(copy.Id, Read().Steps[1].Id);
            ChooseStepOption(Row(1), "Delete step");
            Assert.DoesNotContain(Read().Steps, i => i.Id == copy.Id);
            Assert.False(Read().CustomSteps);
            Push(studio.UndoButton);
            Assert.Equal(copy.Id, Read().Steps[1].Id);
            Push(studio.RedoButton);
            Assert.Equal(events.Count, Read().Steps.Length);
            Push(Row(events.Count - 1));
            ChooseStepOption(Row(events.Count - 1), "Insert after");
            var added = Read().Steps[^1];
            Assert.True(added.Inserted);
            Assert.Equal(events.Count - 1, added.SourceIndex);
            Assert.Equal(Gesture.Click, source.At(added).Gesture);
            Assert.Empty(studio.ExportPages()[^1].Input);
            Assert.Empty(studio.ExportPages()[^2].Route);
            ChooseStepOption(Row(0), "Insert before");
            Assert.True(Read().Steps[0].Inserted);
            Assert.Equal("evt-0001", Read().Steps[0].Evidence);
            Assert.Equal(events.Count + 2, Read().Steps.Length);
            studio.Close();
            var reopened = profile.OpenRecording(source.Id);
            Assert.Equal(2, reopened.Images.Count);
            Assert.Equal(events.Count + 2, reopened.Editor.Current.Steps.Length);
            Assert.Equal(added.Id, reopened.Editor.Current.Steps[^1].Id);
            Assert.Equal(3, MainWindow.DropIndex(0, 4));
            Assert.Equal(1, MainWindow.DropIndex(3, 1));
            Assert.Equal(2, MainWindow.DropIndex(2, 3));
            return Task.CompletedTask;
        }
        finally { folder.Delete(true); }
    });

    [Fact, Trait("Category", "Desktop")]
    public Task StepCardRevealsActionsAndKeepsItsContextMenuReadable() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_step_menu_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var studio = new MainWindow(profile, false) { ShowActivated = false };
            studio.SwitchTo(null);
            studio.Show();
            var card = studio.Navigation.Children.OfType<Grid>().First();
            var row = Assert.IsType<Button>(card.Children[0]);
            var actions = Assert.IsType<Button>(card.Children[1]);
            var menu = row.ContextMenu;
            try
            {
                // The test host has no App.xaml. Exercise the Fluent popup used by Studio.
                menu.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.Dark.xaml")
                });
                studio.UpdateLayout();
                Assert.True(actions.ActualHeight > 0);
                var center = actions.TranslatePoint(new Point(0, actions.ActualHeight / 2), row);
                Assert.InRange(Math.Abs(center.Y - row.ActualHeight / 2), 0, 1);
                menu.PlacementTarget = row;
                menu.IsOpen = true;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.True(menu.IsOpen);
                Assert.Same(row, menu.PlacementTarget);
                Assert.Equal(1, actions.Opacity);
                if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } images)
                {
                    // Let the Fluent slide animation finish before capturing the popup.
                    await Task.Delay(300);
                    var bitmap = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth * 2),
                        (int)Math.Ceiling(menu.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
                    bitmap.Render(menu);
                    File.WriteAllBytes(Path.Combine(images, "step-context-menu.png"), TutorialExport.Encode(bitmap));
                }
                var commands = menu.Items.OfType<MenuItem>().ToArray();
                Assert.Equal(6, commands.Length);
                Assert.All(commands, command => Assert.Equal(studio.FontFamily.Source, command.FontFamily.Source));
            }
            finally { menu.IsOpen = false; studio.Close(); }
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task CardActionsTargetTheirOwnStepAndGapWithUndo() => Sta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_cards_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var source = Recording.Create([new Observation(1, Gesture.Click, 70, 85, 70, 85, 450, 300, 96),
                new Observation(2, Gesture.RightClick, 20, 50, 20, 50, 450, 300, 96),
                new Observation(3, Gesture.ScrollDown, 50, 80, 50, 80, 450, 300, 96)]);
            profile.SaveRecording(source, new());
            var studio = new MainWindow(profile, false);
            studio.SwitchTo(source.Id);
            Snapshot Read() => profile.OpenRecording(source.Id).Editor.Current;
            Grid Card(int i) => studio.Navigation.Children.OfType<Grid>().ElementAt(i);
            Button Row(int i) => (Button)Card(i).Children[0];
            Button Gap(int i) => studio.Navigation.Children.OfType<Button>().ElementAt(i);
            var originals = Read().Steps;
            var select = Row(1);
            Assert.Equal(2, ((Grid)select.Content).Children.Count);
            Assert.Equal(2, Card(1).Children.OfType<Button>().Count());
            Assert.Equal(0d, Gap(1).Opacity);
            Assert.Equal("Insert step between 2 and 3", Gap(1).ToolTip);
            ChooseStepOption(Row(1), "Duplicate step");
            var copy = Read().Steps[2];
            Assert.Equal(originals[1] with { Id = copy.Id }, copy);
            Assert.True(copy.Added);
            ChooseStepOption(Row(0), "Delete step");
            Assert.Equal(originals[1], Read().Steps[0]);
            Assert.Equal(copy.Id, Read().Steps[1].Id);
            Push(studio.UndoButton);
            Push(studio.UndoButton);
            Assert.Equal(originals.ToArray(), Read().Steps.ToArray());
            Push(Gap(1));
            var inserted = Read().Steps[2];
            Assert.True(inserted.Inserted);
            Assert.Equal(originals[1].SourceIndex, inserted.SourceIndex);
            Assert.Equal(originals[2].Id, Read().Steps[3].Id);
            studio.TitleInput.Text = "Do not discard";
            ChooseStepOption(Row(0), "Delete step");
            Assert.Equal(4, Read().Steps.Length);
            Assert.Equal("Do not discard", studio.TitleInput.Text);
            Push(studio.SaveButton);
            ChooseStepOption(Row(0), "Delete step");
            ChooseStepOption(Row(0), "Delete step");
            ChooseStepOption(Row(1), "Delete step");
            Assert.Equal(inserted.Id, Assert.Single(Read().Steps).Id);
            Assert.False(StepOption(Row(0), "Delete step").IsEnabled);
            Assert.Empty(studio.Navigation.Children.OfType<Button>());
            studio.Close();
            return Task.CompletedTask;
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public void PlaybackPlacementProtectsFocusAndFitsEvenLongDirections()
    {
        foreach (var x in new[] { 0, 20, 960, 1900, 1919 })
        foreach (var y in new[] { 0, 20, 540, 1060, 1079 })
        foreach (var side in new[] { "left", "below", "above" })
        foreach (var size in new[] { new Size(240, 70), new Size(872, 456) })
        {
            var box = PlaybackFrame.Place(new Point(x, y), size, side);
            Assert.True(new Rect(0, 0, 1920, 1080).Contains(box));
            Assert.False(Rect.Inflate(box, 40, 40).Contains(new Point(x, y)));
        }
        // The final route sample is rounded, so a click can end a fraction of a pixel from its focus.
        var above = PlaybackFrame.Place(new Point(1480, 827), new Size(365, 80), "above", new Point(1479.99, 826.99));
        Assert.True(above.Bottom <= 767);
        var page = Synthetic().Pages[0];
        var result = page with { Route = [], Focus = null, Instruction = Recording.ResultInstruction };
        Assert.Empty(result.Direction);
        Assert.Equal("Verify the total.", (result with { Instruction = "Verify the total." }).Direction);
        Assert.Empty((page with { Instruction = "Press Enter.", Input = "Enter", Action = "Shortcut" }).Cue);
        var frame = PlaybackFrame.Render(page with { Instruction = new string('W', 320), Input = new string('W', 320) });
        Assert.Equal(1280, frame.PixelWidth);
        Assert.Equal(720, frame.PixelHeight);
    }

    [Fact]
    public void StepStructureValidatesBoundariesAndLineage()
    {
        var recorded = Recording.Create([new(1, Gesture.Click, 4, 4, 4, 4, 450, 300, 96)]);
        var timeline = new Timeline(recorded.Timeline);
        var only = recorded.Timeline.Steps[0];
        Edit Command(string field, string value) => new(only.Id, only.Evidence, field, value);
        foreach (var edit in new[] { Command("deleteStep", "delete"), Command("insertStep", "other"),
            Command("duplicateStep", "before"), Command("deleteStep", ""), Command("moveTo", "2") })
            Assert.Throws<StudioException>(() => timeline.Execute(1, [edit]));
        Assert.Throws<StudioException>(() => timeline.Execute(1, [Command("insertStep", "before"), Command("title", "New")]));
        Assert.Equal(1, timeline.Current.Revision);
        timeline.Execute(1, [Command("duplicateStep", "after")]);
        var snapshot = timeline.Current;
        Assert.True(snapshot.MatchesSource(recorded.Timeline.Steps));
        var copy = snapshot.Steps[^1];
        foreach (var invalid in new[] { only, copy with { Evidence = "evt-0002" }, copy with { Target = "Forged" },
            copy with { Id = "step-2" } })
            Assert.False((snapshot with { Steps = [only, invalid] }).MatchesSource(recorded.Timeline.Steps));
        var full = new Timeline(snapshot with { Steps = [only, .. Enumerable.Range(1, Timeline.MaxSteps - 1)
            .Select(_ => copy with { Id = $"step-{Guid.NewGuid():N}" })] });
        Assert.Equal("step_limit", Assert.Throws<StudioException>(() =>
            full.Execute(snapshot.Revision, [Command("insertStep", "after")])).Code);
    }
}
