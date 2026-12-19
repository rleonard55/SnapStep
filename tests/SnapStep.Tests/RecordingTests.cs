using System.IO;
using System.Text.Json;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed class RecordingTests
{
    [Fact]
    public void NewRecordingDraftsExplainActionsWithoutReadingSampleValues()
    {
        var click = new Observation(25, Gesture.Click, 50, 50, 50, 50, 800, 600, 96);
        var typing = click with { Milliseconds = 100, Gesture = Gesture.TypeText };
        var shortcut = click with { Milliseconds = 200, Gesture = Gesture.Shortcut, Shortcut = "Esc" };
        var unnamed = click with { Milliseconds = 300, Gesture = Gesture.DoubleClick };
        Observation[] actions = [click, typing, shortcut, unnamed];
        var final = Recording.FinalScreen(actions, 450)!;
        const string input = "SAMPLE-742";
        var capture = Recording.Create([.. actions, final], new Dictionary<int, ClickedControl>
        {
            [0] = new("Search", ClickedRole.Button), [1] = new("Search Wikipedia", ClickedRole.Field)
        }).WithFieldValues(new Dictionary<int, string> { [1] = input }).WithTitleCard("Find an article");

        var drafted = capture.WithTrainingNarration().Timeline.Steps;
        var scripts = drafted.Select(SlideNarration.Script).ToArray();
        Assert.StartsWith("Welcome to this walkthrough. Find an article.", scripts[0]);
        Assert.Equal("Select the “Search” button.", scripts[1]);
        Assert.Equal("Type the example shown into the “Search Wikipedia” field.", scripts[2]);
        Assert.Equal("Enter text in the “Search Wikipedia” field.",
            SlideNarration.TrainingDraft(capture.Timeline.Steps[2] with { Demo = null }));
        Assert.Equal("Press Escape.", scripts[3]);
        Assert.Equal("Double-click the highlighted spot.", scripts[4]);
        Assert.Equal("Compare your screen with the result shown here.", scripts[5]);
        Assert.All(scripts, script => Assert.DoesNotContain(input, script));
        Assert.Equal(scripts, capture.WithTrainingNarration().WithTrainingNarration().Timeline.Steps.Select(SlideNarration.Script));
        Assert.Equal(capture.Timeline.Steps.Select(step => step.Instruction), drafted.Select(step => step.Instruction));
        Assert.Equal("Click the “Search” button.", SlideNarration.Script(capture.Timeline.Steps[1]));
        var authored = capture.Timeline.Steps.SetItem(1, capture.Timeline.Steps[1] with { Narration = "Author's script." });
        var withAuthor = capture with { Timeline = capture.Timeline with { Steps = authored } };
        Assert.Equal("Author's script.", withAuthor.WithTrainingNarration().Timeline.Steps[1].Narration);
    }

    [Fact]
    public void ScrollBurstsAreDirectionalEditableAndSeparateAcrossFocusChanges()
    {
        var p = new PointerSample(1, 50, 80, 800, 600, false, false);
        Assert.False(recorder.Scroll(p, Gesture.ScrollDown));
        recorder.Focus(true);
        Assert.Equal(Gesture.ScrollDown, MouseButtonEvents.Wheel(0x400, -120));
        Assert.Equal(Gesture.ScrollUp, MouseButtonEvents.Wheel(0x400, 15));
        Assert.Equal(Gesture.ScrollLeft, MouseButtonEvents.Wheel(0x800, -120));
        Assert.Equal(Gesture.ScrollRight, MouseButtonEvents.Wheel(0x800, 120));
        Assert.Null(MouseButtonEvents.Wheel(0x400, 0));
        Assert.Null(MouseButtonEvents.Wheel(1, -120));
        Assert.False(recorder.Scroll(p with { X = -1 }, Gesture.ScrollDown));
        Assert.False(recorder.Scroll(p with { Left = true }, Gesture.ScrollDown));
        Assert.True(recorder.Scroll(p, Gesture.ScrollDown));
        Assert.False(recorder.Scroll(p with { Milliseconds = 250 }, Gesture.ScrollDown));
        Assert.False(recorder.Scroll(p with { Milliseconds = 500 }, Gesture.ScrollDown));
        Assert.True(recorder.Scroll(p with { Milliseconds = 580 }, Gesture.ScrollUp));
        recorder.Pause();
        recorder.Resume();
        recorder.Focus(true);
        Assert.True(recorder.Scroll(p with { Milliseconds = 620 }, Gesture.ScrollUp));
        Assert.True(recorder.Scroll(p with { Milliseconds = 1150 }, Gesture.ScrollUp));
        Assert.True(recorder.Scroll(p with { Milliseconds = 1190, X = 200 }, Gesture.ScrollUp));
        var recording = Recording.Create(recorder.Events);
        recording.Validate(recording.Id);
        Assert.Equal(5, recording.Events.Length);
        Assert.Equal(7, (int)Gesture.Result);
        var step = recording.Timeline.Steps[0];
        Assert.Equal("Scroll down", step.Title);
        Assert.Equal("Scroll down in the marked area.", SlideNarration.Script(step));
        var frame = recording.At(step);
        var demo = Demonstration.Original(frame);
        Assert.Equal("Scroll down", TutorialExport.Page(step, frame, demo, null, [], false).Action);
        demo.Validate(frame.Width, frame.Height);
    }

    [Fact]
    public void BlankNestedItemsUseTheirNamedButtonOrLink()
    {
        var unnamed = new ClickedControl(null, ClickedRole.Item);
        var parent = new ClickedControl("Self-Service", ClickedRole.Button);
        Assert.Equal(parent, ClickedControlReader.Prefer(unnamed, parent));
        var link = new ClickedControl("Knowledge 5 of 23", ClickedRole.Link);
        var item = new ClickedControl("Knowledge", ClickedRole.Item);
        Assert.Equal(link, ClickedControlReader.Prefer(unnamed, link));
        Assert.Equal(link with { Name = "Knowledge" }, ClickedControlReader.Prefer(link, item));
        Assert.Equal(link, ClickedControlReader.Prefer(link, parent));
        Assert.Equal(unnamed, ClickedControlReader.Prefer(unnamed, new("Search", ClickedRole.Field)));
    }

    [Theory]
    [InlineData("123 +", "Display is 456", "123 + 456")]
    [InlineData("Expression is 123 plus", "456", "123 + 456")]
    [InlineData("6 ×", "7", "6 * 7")]
    [InlineData("1 −", "3", "1 - 3")]
    [InlineData("", "Display is 1.23", "1.23")]
    [InlineData("Expression is ", "Display is 123", "123")]
    [InlineData("Expression", "Display is 123", "123")]
    [InlineData("123 + 456 =", "579", null)]
    [InlineData("Text", "42", null)]
    [InlineData("2 +", "not a number", null)]
    public void NumericDisplayKeepsInputSeparateFromAnswers(string expression, string display, string? expected)
        => Assert.Equal(expected, ArithmeticDisplay.Format(expression, display));

    [Fact]
    public void FirstNumberAndClickedOperatorRemainSeparateFromSecondNumber()
    {
        var changes = new ArithmeticChanges();
        Assert.Null(changes.Observe("", "Display is 0"));
        Assert.Equal("1", changes.Observe("Expression is ", "Display is 1"));
        Assert.Equal("12", changes.Observe("", "12"));
        var first = changes.Observe("", "Display is 123");
        Assert.NotNull(first);
        Assert.Equal("123", first);
        recorder.Focus(true);
        Tick(0, false);
        var entry = new Observation(100, Gesture.TypeText, 70, 80, 70, 80, 800, 600, 96);
        Assert.True(recorder.AddKeyboard(entry));
        Tick(7000, true);
        Tick(7050, false);
        Assert.Null(changes.Observe("Expression is 123 plus", "Display is 123"));
        Assert.Equal("123 + 4", changes.Observe("123 +", "4"));
        var full = changes.Observe("123 +", "456");
        Assert.NotNull(full);
        Assert.Equal("123 + 456", full);
        Assert.True(recorder.AddKeyboard(entry with { Milliseconds = 8700 }));
        Tick(9300, true, y: 220);
        Tick(9350, false, y: 220);
        Assert.Null(changes.Observe("123 + 456 =", "Display is 579"));
        var labels = new Dictionary<int, ClickedControl>
        {
            [0] = new("expression", ClickedRole.Field), [1] = new("Plus", ClickedRole.Button),
            [2] = new("expression", ClickedRole.Field), [3] = new("Equals", ClickedRole.Button)
        };
        var recording = Recording.Create([.. recorder.Events, Recording.FinalScreen(recorder.Events, 9600)!], labels)
            .WithFieldValues(new Dictionary<int, string> { [0] = first, [2] = ArithmeticDisplay.AfterClick(full, labels[1]) });
        recording.Validate(recording.Id);
        Assert.Equal(new[] { "123", "Click Plus", "456", "Click Equals", "Final screen" },
            recording.Timeline.Steps.Select(step => step.Demo?.Input ?? step.Title));
    }

    [Fact]
    public void FullKeyboardExpressionKeepsCorrectionsAndIgnoresPreexistingDisplay()
    {
        var changes = new ArithmeticChanges();
        Assert.Null(changes.Observe("", "42"));
        Assert.Equal("19", changes.Observe("", "19"));
        Assert.Equal("1", changes.Observe("", "1"));
        Assert.Equal("12", changes.Observe("", "12"));
        Assert.Null(changes.Observe("12 +", "12"));
        Assert.Equal("12 + 4", changes.Observe("12 +", "4"));
        Assert.Null(changes.Observe("12 + 4 =", "16"));
        changes.Reset();
        Assert.Null(changes.Observe("", "321"));
        Assert.Equal("12 + 4", ArithmeticDisplay.AfterClick("12 + 4", new("Minus", ClickedRole.Button)));
        Assert.Equal("12 + 4", ArithmeticDisplay.AfterClick("12 + 4", new("Plus", ClickedRole.Field)));
        Assert.Equal("12 + 4", ArithmeticDisplay.AfterClick("12 + 4", null));
        Assert.Equal("-3.5", ArithmeticDisplay.AfterClick("12 * -3.5", new("Multiply", ClickedRole.Button)));
    }

    [Fact]
    public void OnlyNewSimpleEquationsSupplyOperands()
    {
        var changes = new ArithmeticChanges();
        Assert.Null(changes.Observe("Expression is 3 + 5=", "Display is 8"));
        Assert.Null(changes.Completed);
        Assert.Equal("1", changes.Observe("", "Display is 1"));
        Assert.Null(changes.Observe("Expression is 123 + 456=", "Display is 579"));
        Assert.Equal(("123", "+", "456"), changes.Completed);
        Assert.Equal("8", changes.Baseline);
        changes.Observe("Expression is 123 + 456=", "Display is 579");
        Assert.Null(changes.Completed);
        Assert.Equal(("-1.2", "*", "-3"), ArithmeticDisplay.Operands("-1.2 × -3 ="));
        Assert.Null(ArithmeticDisplay.Operands("1 + 2 + 3 ="));
        Assert.Null(ArithmeticDisplay.Operands("1 + 2"));
        Assert.Null(ArithmeticDisplay.Operands("note: 1 + 2 ="));
        Assert.Null(ArithmeticDisplay.Operands(new string('1', 100) + "+2="));
    }

    [Fact]
    public void RecoveryKeepsClickFramesAndFollowingStepsAligned()
    {
        var point = new Observation(310, Gesture.TypeText, 42, 80, 42, 80, 800, 600, 96);
        var plus = point with { Gesture = Gesture.Click, Milliseconds = 120, Y = 300, EndY = 300 };
        var equals = plus with { Milliseconds = 300, Y = 400, EndY = 400 };
        var next = plus with { Milliseconds = 800 };
        var last = Recording.FinalScreen([next], 900)!;
        var labels = new Dictionary<int, ClickedControl>
        {
            [0] = new("Plus", ClickedRole.Button), [1] = new("Equals", ClickedRole.Button),
            [2] = new("Clear", ClickedRole.Button)
        };
        var entries = new Dictionary<int, string>();
        var images = new Dictionary<int, byte[]> { [0] = [1], [1] = [2], [2] = [3], [3] = [4] };
        var complete = new CompletedCalculation(point, "123", "+", "456", "0");
        var events = CompletedCalculation.Reconcile([plus, equals, next, last],
            new Dictionary<int, (int, CompletedCalculation)> { [1] = (0, complete) }, labels, entries, images);
        var session = Recording.Create(events, labels).WithFieldValues(entries);
        session.Validate(session.Id);
        Assert.Equal(new[] { "123", "Click Plus", "456", "Click Equals", "Click Clear", "Final screen" },
            session.Timeline.Steps.Select(s => s.Demo?.Input ?? s.Title));
        Assert.Equal(new byte[] { 1, 1, 2, 2, 3, 4 }, Enumerable.Range(0, 6).Select(i => images[i][0]));
        Assert.Equal(last, events[^1]);
    }

    [Theory]
    [InlineData("Plus", "Equals", "123", "123", 0)] // Reused displayed operand.
    [InlineData("Plus", "Equals", "0", "456", 1)] // Focus boundary.
    [InlineData("Plus", "Clear", "0", "456", 0)]
    [InlineData("Plus", "Six", "0", "456", 0)]
    [InlineData("Six", "Equals", "0", "456", 0)]
    [InlineData("Minus", "Equals", "0", "456", 0)]
    public void RecoveryLeavesUnconfirmedActionsAlone(string first, string last, string baseline, string right, int start)
    {
        var point = new Observation(310, Gesture.TypeText, 42, 80, 42, 80, 800, 600, 96);
        var click = point with { Gesture = Gesture.Click, Milliseconds = 120 };
        var labels = new Dictionary<int, ClickedControl>
        {
            [0] = new(first, ClickedRole.Button), [1] = new(last, ClickedRole.Button)
        };
        var evidence = new CompletedCalculation(point, "123", "+", right, baseline);
        var entries = new Dictionary<int, string>();
        var events = CompletedCalculation.Reconcile([click, click with { Milliseconds = 300 }],
            new Dictionary<int, (int, CompletedCalculation)> { [1] = (start, evidence) }, labels, entries, []);
        Assert.Equal(2, events.Count);
        Assert.Empty(entries);
    }

    [Fact]
    public void MouseEdgesBetweenTwoSamplesProduceOneClick()
    {
        var sample = new PointerSample(1, 45, 50, 800, 600, false, false);
        recorder.Focus(true);
        recorder.Observe(sample, 400);
        recorder.Observe(MouseButtonEvents.Apply(sample with { Milliseconds = 4 }, 1), 400);
        recorder.Observe(MouseButtonEvents.Apply(sample with { Milliseconds = 7 }, 2), 400);
        recorder.Observe(sample with { Milliseconds = 17 }, 400);
        Assert.Equal(Gesture.Click, Assert.Single(recorder.Events).Gesture);
        recorder.Pause();
        recorder.Observe(MouseButtonEvents.Apply(sample, 4), 400);
        recorder.Observe(MouseButtonEvents.Apply(sample, 8), 400);
        Assert.Single(recorder.Events);
    }

    [Fact]
    public async Task NewRecordingStartsWithAllCaptureOptionsAndAllowsIndependentOptOut()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var choices = new RecordingChoices();
                Assert.Equal(new RecordingOptions(true, true, true), choices.Selected);
                choices.TextEntry.IsChecked = false;
                Assert.Equal(new RecordingOptions(true, false, true), choices.Selected);
                choices.TextEntry.IsChecked = true;
                choices.Shortcuts.IsChecked = false;
                Assert.Equal(new RecordingOptions(true, true, false), choices.Selected);
                choices.Screenshots.IsChecked = false;
                choices.Shortcuts.IsChecked = true;
                Assert.Equal(new RecordingOptions(false, true, true), choices.Selected);
                choices.TextEntry.IsChecked = choices.Shortcuts.IsChecked = false;
                Assert.Equal(new RecordingOptions(false, false, false), choices.Selected);
                Assert.Equal(new RecordingOptions(true, true, true), new RecordingChoices().Selected);
                done.SetResult();
            }
            catch (Exception ex) { done.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void RecordingPreferencesSurviveReopeningTheLocalProfile()
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_recording_choices_");
        try
        {
            var saved = new RecordingPreferences(SourceMode.Region, Screenshots: false, Shortcuts: false,
                Narration: false, Microphone: true);
            using (var profile = new LocalProfile(folder.FullName))
            {
                Assert.Null(profile.ReadRecordingPreferences());
                profile.SaveRecordingPreferences(saved);
            }
            using var reopened = new LocalProfile(folder.FullName);
            Assert.Equal(saved, reopened.ReadRecordingPreferences());
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void NamesFromTheClickedControlBecomeEditableInstructions()
    {
        var observations = new[]
        {
            new Observation(10, Gesture.Click, 210, 30, 210, 30, 800, 550, 96),
            new Observation(600, Gesture.DoubleClick, 400, 230, 400, 230, 800, 550, 96),
            new Observation(1000, Gesture.RightClick, 655, 440, 655, 440, 800, 550, 96)
        };
        var labels = new Dictionary<int, ClickedControl>
        {
            [0] = new("New", ClickedRole.Button),
            [1] = new("Training Files", ClickedRole.Item)
        };
        var recording = Recording.Create(observations, labels);
        var steps = recording.Timeline.Steps;
        Assert.Equal("Click New", steps[0].Title);
        Assert.Equal("Click the “New” button.", steps[0].Instruction);
        Assert.Equal("Double-click “Training Files”.", steps[1].Instruction);
        Assert.Equal("Right-click at the marker near the lower right of the window.", steps[2].Instruction);
        Assert.Null(ClickedControl.CleanLabel("Unsafe\u202E label"));
        Assert.Equal(new string('A', 54) + "…", ClickedControl.CleanLabel(new string('A', 75)));
        recording.Validate(recording.Id);
    }
    private readonly PointerRecorder recorder = new();
    private void Tick(long time, bool pressed, int x = 100, int y = 80, bool right = false, int dpi = 96) =>
        recorder.Observe(new(time, x, y, 800, 600, pressed && !right, pressed && right, dpi), 400);

    [Fact]
    public void WaitingPausedAndLostFocusProduceNoEvents()
    {
        Tick(1, false);
        Tick(10, true);
        Tick(20, false);
        recorder.Focus(true);
        Tick(30, true);
        Tick(40, false);
        Tick(50, true);
        recorder.Focus(false);
        recorder.Focus(true);
        Tick(60, false);
        Tick(70, true);
        Tick(80, false);
        Assert.Empty(recorder.Events);
        Assert.Equal(CaptureState.Paused, recorder.State);
        recorder.Resume();
        recorder.Focus(true);
        Tick(90, false);
        Tick(100, true);
        Tick(120, false);
        Assert.Equal(100, Assert.Single(recorder.Events).Milliseconds);
        recorder.Stop();
        recorder.Resume();
        recorder.Focus(true);
        Tick(130, true);
        Tick(140, false);
        Assert.Single(recorder.Events);
        Assert.Equal(CaptureState.Stopped, recorder.State);
    }

    [Fact]
    public void ScreenClickSurvivesStartSearchAndResultActivation()
    {
        recorder.Focus(true);
        Tick(1, false);
        Tick(10, true, 50, 580);
        recorder.FinishAreaClick(new(60, 50, 580, 800, 600, false, false, 144), 400);
        recorder.Pause();
        recorder.Resume();
        recorder.Focus(true);
        Assert.True(recorder.AddKeyboard(new(150, Gesture.TypeText, 160, 100, 160, 100, 800, 600, 96)));
        Tick(310, false);
        Tick(330, true);
        recorder.FinishAreaClick(new(390, 101, 80, 800, 600, false, false), 400);
        recorder.Pause();
        recorder.Resume();
        recorder.Focus(true);
        Tick(500, false);
        var screen = Recording.FinalScreen(recorder.Events, 600);
        Assert.NotNull(screen);
        var labels = new Dictionary<int, ClickedControl>
        {
            [0] = new("Start", ClickedRole.Button),
            [1] = new("Windows Search", ClickedRole.Field),
            [2] = new("Calculator", ClickedRole.Item)
        };
        var project = Recording.Create([.. recorder.Events, screen], labels)
            .WithFieldValues(new Dictionary<int, string> { [1] = "calculator" });
        Assert.Equal(["Click Start", "Type in Windows Search", "Click Calculator", "Final screen"],
            project.Timeline.Steps.Select(s => s.Title).ToArray());
        Assert.Equal("calculator", project.Timeline.Steps[1].Demo!.Input);
        project.Validate(project.Id);
    }

    [Theory]
    [InlineData(120, 110, 80, false, false, 800)]
    [InlineData(120, 100, 80, true, false, 800)]
    [InlineData(120, 100, 80, false, true, 800)]
    [InlineData(120, 100, 80, false, false, 900)]
    [InlineData(120, -1, 80, false, false, 800)]
    [InlineData(901, 100, 80, false, false, 800)]
    public void ScreenTransitionCannotInventAClick(long ms, int x, int y, bool left, bool right, int width)
    {
        recorder.Focus(true);
        Tick(1, false);
        Tick(100, true);
        recorder.FinishAreaClick(new(ms, x, y, width, 600, left, right), 400);
        recorder.Pause();
        Assert.Empty(recorder.Events);
    }

    [Fact]
    public void IneligiblePointOrDpiTransitionDropsTheGesture()
    {
        recorder.Focus(true);
        Tick(1, false);
        Tick(2, true);
        Tick(3, false, x: 800);
        Tick(4, false);
        Tick(5, true);
        Tick(6, false, dpi: 144);
        Tick(7, true);
        recorder.LeaveSurface();
        Tick(8, false);
        Assert.Empty(recorder.Events);
        Assert.Throws<StudioException>(() => Recording.Create(recorder.Events));
    }

    [Theory]
    [InlineData(96)]
    [InlineData(144)]
    public void GestureSequenceKeepsTargetRelativeCoordinates(int dpi)
    {
        recorder.Focus(true);
        Tick(0, false, dpi: dpi);
        Tick(1, true, dpi: dpi);
        Tick(100, false, dpi: dpi);
        Tick(204, true, dpi: dpi);
        Tick(300, false, dpi: dpi);
        Tick(305, true, right: true, dpi: dpi);
        Tick(350, false, dpi: dpi);
        Tick(650, true, dpi: dpi);
        Tick(850, false, x: 390, dpi: dpi);
        Assert.Equal([Gesture.DoubleClick, Gesture.RightClick, Gesture.Drag], recorder.Events.Select(e => e.Gesture).ToArray());
        Assert.Equal(390, recorder.Events[^1].EndX);
        Assert.Equal(dpi, recorder.Events[^1].Dpi);
        Assert.Equal(100, recorder.Events[^1].X);
    }

    [Fact]
    public void SessionIsBoundedAndUnreviewedDataStaysOutOfModelContext()
    {
        recorder.Focus(true);
        Tick(0, false);
        for (int i = 1; i <= 130; i++)
        {
            Tick(i * 1000, true);
            Tick(i * 1000 + 100, false);
        }
        Assert.Equal(PointerRecorder.MaxActions, recorder.Events.Count);
        var recording = Recording.Create(recorder.Events);
        var preview = RequestPreview.Create(recording.Timeline, "step-1", false, "training", "Shorten this step");
        using var doc = JsonDocument.Parse(preview.Content);
        var step = doc.RootElement.GetProperty("steps")[0];
        Assert.False(step.TryGetProperty("x", out _));
        Assert.False(step.TryGetProperty("image", out _));
        Assert.DoesNotContain("milliseconds", preview.Content);
        Assert.Throws<StudioException>(() => RequestPreview.Create(recording.Timeline, "step-1", true, "training", "Edit everything."));
    }

    [Fact]
    public void RecordingIsIndependentAndReorderedStepsKeepEvidence()
    {
        var recording = Recording.Create([
            new(10, Gesture.Click, 25, 30, 25, 30, 800, 600, 96),
            new(1000, Gesture.RightClick, 754, 125, 754, 125, 800, 600, 96)
        ]);
        var directory = Directory.CreateTempSubdirectory("SnapStep_local_");
        try
        {
            using var local = new LocalProfile(directory.FullName);
            local.SaveRecording(recording, []);
            Assert.Equal(recording.Id, Assert.Single(local.Recordings()));
            Assert.Throws<IOException>(() => local.SaveRecording(recording, []));
            var item = local.OpenRecording(recording.Id);
            Assert.Empty(item.Images);
            item.Editor.Execute(1, [new("step-2", "evt-0002", "moveTo", "1")]);
            var reopened = local.OpenRecording(recording.Id);
            Assert.Equal(754, reopened.Recording.At(reopened.Editor.Current.Steps[0]).X);
            Assert.Equal(6, local.OpenTimeline().Current.Steps.Length);
            Assert.Equal(2, reopened.Editor.Current.Steps.Length);
        }
        finally { directory.Delete(true); }
    }
}
