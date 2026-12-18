using System.IO;
using System.Text.Json;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed class SlideTests
{
    private static Edit Field(string name, string value) => new("step-4", "evt-0004", name, value);
    private static readonly Observation TextEvent = new(170, Gesture.TypeText, 120, 50, 120, 50, 900, 600, 96);
    private static readonly Screenshot Picture = new(ScreenKind.Form, "Training screen", "Asset", "Sample 23", "Save",
        [new(1, MarkKind.Arrow, new(36, 32), new(63, 57), MarkColor.Blue, "Choose this")]);

    [Fact]
    public void SimplifiedMotionRetainsEndpointsAndBreaksOnPause()
    {
        var recorder = new PointerRecorder();
        recorder.Focus(true);
        for (int i = 0; i < 300; i++)
            recorder.Observe(new(i * 16, i * 2, i % 23 * 7, 900, 600, i >= 120, false), 500);
        recorder.Observe(new(5100, 620, 44, 900, 600, false, false), 500);
        var drag = Assert.Single(recorder.Events);
        Assert.Equal(Gesture.Drag, drag.Gesture);
        Assert.InRange(drag.Approach!.Value.Length, 2, 32);
        Assert.InRange(drag.Stroke!.Value.Length, 2, 32);
        Assert.Equal(new Pixel(620, 44), drag.Stroke.Value[^1]);
        recorder.Pause();
        Assert.False(recorder.AddKeyboard(TextEvent));
        recorder.Resume();
        recorder.Focus(true);
        Assert.False(recorder.AddKeyboard(TextEvent with { Gesture = Gesture.Shortcut, Shortcut = "arbitrary input" }));
        Assert.True(recorder.AddKeyboard(TextEvent with { Milliseconds = 5500, Gesture = Gesture.Shortcut, Shortcut = "Tab" }));
        recorder.Stop();
        Assert.False(recorder.AddKeyboard(TextEvent));
    }

    [Fact]
    public void PathsAndSeekAreBoundedIncludingHiddenSteps()
    {
        var path = new CursorPath(new(0, 0), new(100, 100), CursorMotion.Via, [], new(0, 100));
        Assert.Equal((0d, 0d), path.Position(-1));
        Assert.Equal((0d, 100d), path.Position(.5));
        Assert.Equal((100d, 100d), path.Position(2));
        var steps = Snapshot.Sample().Steps;
        steps = steps.SetItem(1, steps[1] with { Hidden = true });
        Assert.Equal("step-3", Playback.Locate(steps, 3).Step.Id);
        Assert.Equal(.5, Playback.Locate(steps, 5).Fraction);
        Assert.Equal(("step-6", 1d), (Playback.Locate(steps, 1000).Step.Id, Playback.Locate(steps, 1000).Fraction));
    }

    [Fact]
    public void SmoothDragRoundsTheTurnAndPreservesItsPickupAndDrop()
    {
        Pixel start = new(0, 0), turn = new(0, 100), drop = new(100, 100);
        var path = new CursorPath(start, drop, CursorMotion.Smooth, [start, turn, drop]);
        Assert.Equal((0d, 0d), path.Position(0));
        Assert.Equal((100d, 100d), path.Position(1));
        var midpoint = path.Position(.5);
        Assert.InRange(midpoint.X, 1, 12);
        Assert.InRange(midpoint.Y, 88, 99);
        Assert.All(path.GuidePoints, p =>
        {
            Assert.InRange(p.X, 0, 100);
            Assert.InRange(p.Y, 0, 100);
        });
        var recorded = new CursorPath(start, drop, CursorMotion.Recorded, [start, turn, drop]);
        Assert.Equal((0d, 100d), recorded.Position(.5, ease: false));

        var page = new TutorialPage("Move", "Drag it.", "Drag", "", "", 4, [[0, 0], [.9, .9]], [])
            { InputStart = 2.33 };
        var duration = TimeSpan.FromSeconds(5);
        var frames = VideoExport.Frames(page, TimeSpan.FromSeconds(1), duration, duration).ToArray();
        Assert.Equal(duration.Ticks, frames.Sum(f => f.Duration.Ticks));
        Assert.Equal(0, frames[0].DragTime);
        Assert.Equal(2.33, frames[^1].DragTime);
        Assert.True(frames.Select(f => f.DragTime).Distinct().Count() > 40);
    }

    [Fact]
    public void KeyboardCorrectionAndImageSurviveRestartWithoutChangingEvidence()
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_annotation_");
        var rec = Recording.Create([TextEvent]);
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            profile.SaveRecording(rec, []);
            var tl = profile.OpenRecording(rec.Id).Editor;
            var demo = Demonstration.Original(TextEvent) with { Input = " Example 88 ", Target = new(166, 72) };
            tl.EditGuidance(1, "step-1", [new("step-1", "evt-0001", "instruction", "Enter the training code.")], demo, 900, 600);
            tl.EditScreenshot(2, "step-1", Picture);
            var opened = profile.OpenRecording(rec.Id);
            var step = opened.Editor.Current.Steps[0];
            Assert.Equal(demo, step.Demo);
            Assert.Equal("Choose this", step.Visual!.Marks[0].Caption);
            Assert.Equal(120, opened.Recording.At(step).X);
            Assert.DoesNotContain("Example 88", JsonSerializer.Serialize(tl.Current.History));
            Assert.DoesNotContain("Choose this", JsonSerializer.Serialize(tl.Current.History));
            var request = RequestPreview.Create(opened.Editor.Current, "step-1", false, "test", "Move it", true, rec, true);
            Assert.DoesNotContain("Example 88", request.Content);
            Assert.DoesNotContain("Choose this", request.Content);
            Assert.DoesNotContain("Sample 23", request.Content);
            Assert.Contains("166,72", request.Content);
            tl.Undo(3);
            Assert.Null(tl.Current.Steps[0].Visual);
            tl.Undo(4);
            Assert.Null(tl.Current.Steps[0].Demo);
            Assert.Null(profile.OpenRecording(rec.Id).Editor.Current.Steps[0].Demo);
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("Password")]
    [InlineData("API key")]
    [InlineData("")]
    [InlineData("sign-in code")]
    [InlineData("New credential")]
    public void UnsafeFieldMetadataPreventsValueReading(string name) => Assert.False(TrainingText.AllowedField(name));

    [Fact]
    public void AssistantCanResizeReorderAndClearWithoutSharingLocalValues()
    {
        var t = new Timeline();
        t.EditScreenshot(1, "step-4", Screenshot.Original with { Marks = [
            new(1, MarkKind.Text, new(5,5), new(15,15), MarkColor.Blue, "Local caption"),
            new(3, MarkKind.Outline, new(10,10), new(30,30), MarkColor.Violet, "")] });
        RequestPreview Preview() => RequestPreview.Create(t.Current, "step-4", false, "test", "Edit", true, includeScreens: true);
        var first = Preview();
        Assert.DoesNotContain("Local caption", first.Content);
        t.Stage(t.PrepareAssistant(first, new("Resize", [
            Field("keyboard", "Private example"), Field("mark1", "Text|10,15|30,35|Red|@keep|150")])));
        t.Apply(t.Pending!.Id);
        var second = Preview();
        Assert.DoesNotContain("Private example", second.Content);
        Assert.Throws<StudioException>(() => t.PrepareAssistant(second, new("Invalid", [Field("layerOrder", "1,1")])));
        Assert.Throws<StudioException>(() => t.PrepareAssistant(second, new("Invalid", [
            Field("mark1", "remove"), Field("layerOrder", "3,1")])));
        t.Stage(t.PrepareAssistant(second, new("Reorder", [Field("layerOrder", "3,1"), Field("keyboard", "")])));
        t.Apply(t.Pending!.Id);
        var step = t.Current.Get("step-4");
        Assert.Empty(step.Demo!.Input);
        var moved = step.Visual!.Marks.Single(m => m.Slot == 3);
        Assert.Equal("Local caption", moved.Caption);
        Assert.Equal(150, moved.ScalePercent);
        t.Undo(t.Current.Revision);
        Assert.Equal("Private example", t.Current.Get("step-4").Demo!.Input);
        Assert.Equal(MarkKind.Text, t.Current.Get("step-4").Visual!.Marks[0].Kind);
    }

    [Fact]
    public void AssistantCanProposeAWholeSlideAsOneUndoableChange()
    {
        var t = new Timeline();
        var request = RequestPreview.Create(t.Current, "step-4", false, "test", "Make a form", true, includeScreens: true);
        var edit = new Suggestion("Show the path.", [
            Field("motion", "Via"), Field("viaPoint", "340,266"), Field("targetPoint", "166,72"),
            Field("action", "TypeText"), Field("keyboard", "TRAIN-A"),
            Field("screen", "Form|Training screen|Asset|Example 9|Save"),
            Field("mark1", "Arrow|10,20|40,70|Blue|Enter here"), Field("instruction", "Enter the code.")
        ]);
        t.Stage(t.PrepareAssistant(request, edit));
        Assert.Null(t.Current.Get("step-4").Demo);
        Assert.Null(t.Current.Get("step-4").Visual);
        t.Apply(t.Pending!.Id);
        var step = t.Current.Get("step-4");
        Assert.Equal("TRAIN-A", step.Demo!.Input);
        Assert.Equal(new Pixel(340, 266), step.Demo.Bend);
        Assert.Equal(MarkKind.Arrow, step.Visual!.Marks.Single().Kind);
        Assert.Equal("Enter the code.", SlideNarration.Script(step));
        Assert.Equal("My script", SlideNarration.Script(step with { Narration = "My script" }));
        Assert.DoesNotContain("TRAIN-A", SlideNarration.Script(step));
        Assert.Throws<StudioException>(() => t.PrepareAssistant(request, edit));
        t.Undo(2);
        Assert.Null(t.Current.Get("step-4").Demo);
        Assert.Null(t.Current.Get("step-4").Visual);
    }

    [Theory]
    [InlineData("targetPoint", "900,400", true, false)]
    [InlineData("targetPoint", "120,40", false, true)]
    [InlineData("mark1", "Arrow|0,0|40,30|Blue|Example", true, false)]
    [InlineData("mark1", "Arrow|0,0|101,40|Blue|Example", true, true)]
    [InlineData("motion", "Run", true, true)]
    [InlineData("screen", "External|url", true, true)]
    [InlineData("endPoint", "10,20", true, true)]
    public void InvalidOrUnapprovedActionsCannotMutateTimeline(string field, string value, bool actions, bool screens)
    {
        var t = new Timeline();
        var preview = RequestPreview.Create(t.Current, "step-4", false, "test", "Change", actions, includeScreens: screens);
        Assert.Throws<StudioException>(() => t.PrepareAssistant(preview, new("Change", [Field("seconds", "8"), Field(field, value)])));
        Assert.Equal(1, t.Current.Revision);
        Assert.Null(t.Pending);
    }

    [Fact]
    public void McpCanStageButCannotExtractKeyboardOrImageText()
    {
        var timeline = new Timeline();
        var server = new StudioMcp(timeline, TimeProvider.System);
        server.Authorize(Grant.Propose);
        var response = server.Call("snapstep_ai_propose_edits", JsonSerializer.SerializeToElement(new
        {
            requestId = Guid.NewGuid(), expectedRevision = 1,
            edits = new[] { Field("keyboard", "TRAIN-A"), Field("screen", "Form|Demo|Value|Sample 23|OK") }
        }, Contract.Json), true);
        Assert.False(response.IsError);
        Assert.Equal(1, timeline.Current.Revision);
        timeline.Apply(timeline.Pending!.Id);
        var json = server.Call("snapstep_project_get", JsonSerializer.SerializeToElement(new { }), true).StructuredContent!.Value;
        Assert.DoesNotContain("TRAIN-A", json.GetRawText());
        Assert.DoesNotContain("Sample 23", json.GetRawText());
        Assert.DoesNotContain("TRAIN-A", JsonSerializer.Serialize(server.Audit));
    }
}
