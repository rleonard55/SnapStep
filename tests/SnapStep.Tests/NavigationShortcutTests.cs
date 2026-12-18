using SnapStep.Studio;
using SnapStep.Core;

namespace SnapStep.Tests;

public sealed class NavigationShortcutTests
{
    private readonly NavigationShortcuts sampler = new();
    private long ms;
    private string? Read(params (int Key, short State)[] active) =>
        sampler.Sample(ms += 16, key => active.FirstOrDefault(item => item.Key == key).State);

    [Fact]
    public void DropsStaleHeldAndAmbiguousTaps()
    {
        Assert.Null(Read((9, 1)));
        Assert.Equal("Tab", Read((9, 1)));
        Assert.Equal("Esc", Read((27, 1)));
        Assert.Null(Read((9, 1), (13, 1)));
        ms += 200;
        Assert.Null(Read((13, 1)));
        Assert.Equal("Enter", Read((13, short.MinValue)));
        Assert.Null(Read((13, short.MinValue)));
        Assert.Null(Read((13, 1)));
        sampler.Reset();
        Assert.Null(Read((9, short.MinValue)));
        Assert.Null(Read((9, short.MinValue)));
        Assert.Null(Read());
        Assert.Equal("Tab", Read((9, short.MinValue)));
    }

    [Fact]
    public void RecognizesSimultaneousChordsOnlyAndRejectsOtherModifiers()
    {
        Assert.Null(Read());
        Assert.Equal("Shift + Tab", Read((16, -1), (9, -1)));
        Assert.Null(Read());
        Assert.Equal("Ctrl + S", Read((17, -1), (83, -1)));
        Assert.Null(Read());
        Assert.Null(Read((17, 1), (9, 1)));
        Assert.Null(Read((18, -1), (9, -1)));
        Assert.Null(Read());
        Assert.Null(Read((91, -1), (13, -1)));
        Assert.Null(Read());
        Assert.Null(Read((17, -1), (27, -1)));
    }

    [Fact]
    public void ContextMenuEscapeDoesNotCarryAcrossCommandsOrPause()
    {
        var recorder = new PointerRecorder();
        recorder.Focus(true);
        var pointer = new PointerSample(1, 40, 60, 800, 600, false, false);
        void ContextClick(long start)
        {
            recorder.Observe(pointer with { Milliseconds = start }, 500);
            recorder.Observe(pointer with { Milliseconds = start + 10, Right = true }, 500);
            recorder.Observe(pointer with { Milliseconds = start + 20 }, 500);
            Assert.True(recorder.LastWasRightClick);
        }
        Assert.False(recorder.LastWasRightClick);
        ContextClick(10);
        Assert.True(recorder.AddKeyboard(new(50, Gesture.Shortcut, 40, 60, 40, 60, 800, 600, 96)
            { Shortcut = "Esc" }));
        Assert.False(recorder.LastWasRightClick);
        ContextClick(75);
        recorder.Pause();
        recorder.Resume();
        Assert.False(recorder.LastWasRightClick);
    }

    [Fact]
    public void ShortcutTitleShowsTheCapturedCommand()
    {
        var snapshot = Recording.Create([new Observation(100, Gesture.Shortcut, 10, 10, 10, 10, 900, 600, 96)
            { Shortcut = "Esc" }]);
        Assert.Equal("Press Esc", snapshot.Timeline.Steps[0].Title);
        Assert.Equal("Press Esc.", snapshot.Timeline.Steps[0].Instruction);
    }

    [Fact]
    public void FieldGuidanceUsesFixedLabelsOnly()
    {
        Assert.Null(ClickedControlReader.FieldLabel(null));
        Assert.Null(ClickedControlReader.FieldLabel("private-filter-value"));
        Assert.Null(ClickedControlReader.FieldLabel("password"));
        Assert.Equal("Filter", ClickedControlReader.FieldLabel("filter"));
        Assert.Equal("Search", ClickedControlReader.FieldLabel("searchInput"));
        var label = new ClickedControl("Filter", ClickedRole.Field);
        var recording = Recording.Create([new(12, Gesture.Click, 80, 50, 80, 50, 900, 600, 96),
            new(110, Gesture.TypeText, 80, 50, 80, 50, 900, 600, 96)],
            new Dictionary<int, ClickedControl> { [0] = label, [1] = label });
        recording.Validate(recording.Id);
        Assert.Equal("Click the “Filter” field.", recording.Timeline.Steps[0].Instruction);
        Assert.Equal("Type in Filter", recording.Timeline.Steps[1].Title);
        Assert.Equal("Enter the example text in the “Filter” field.", recording.Timeline.Steps[1].Instruction);
        Assert.Equal("Training app", new WindowTarget(1, 2, 3, "Training app").ToString());
    }
}
