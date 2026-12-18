using System.Text.Json;
using ModelContextProtocol.Protocol;
using SnapStep.Core;

namespace SnapStep.Tests;

public sealed class McpTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock clock = new();
    private readonly Timeline timeline = new();
    private readonly StudioMcp tools;
    public McpTests() => tools = new(timeline, clock);
    private CallToolResult Call(string name, object args, bool allowWrites = true) =>
        tools.Call("snapstep_" + name, JsonSerializer.SerializeToElement(args, Contract.Json), allowWrites);
    private static object Duration(long expectedRevision = 1) => new
        { stepId = "step-4", seconds = 6, expectedRevision, requestId = Guid.NewGuid() };
    private static object Batch() => new
    {
        edits = new[] { new { stepId = "step-4", evidence = "evt-0004", field = "instruction", value = "Choose Save." } },
        expectedRevision = 1, requestId = Guid.NewGuid()
    };

    [Fact]
    public void StructureEditsRequireGrantAndKeepIdsStableAcrossUndo()
    {
        object EditStep(string field, string value, string stepId = "step-4") => new
        {
            edits = new[] { new { stepId, evidence = "evt-0004", field, value } },
            expectedRevision = timeline.Current.Revision, requestId = Guid.NewGuid()
        };
        const string apply = "step_apply_edits";
        var duplicate = EditStep("duplicateStep", "after");
        tools.Authorize(Grant.EditLayout);
        Assert.True(Call(apply, duplicate).IsError);
        tools.Authorize(Grant.EditGuide);
        Assert.True(Call(apply, EditStep("deleteStep", "yes")).IsError);
        Assert.False(Call(apply, duplicate).IsError);
        Assert.False(Call(apply, duplicate).IsError);
        Assert.Equal(7, timeline.Current.Steps.Length);
        string id = timeline.Current.Steps[4].Id;
        Assert.NotEqual("step-4", id);
        Assert.False(Call("step_get", new { stepId = id }).IsError);
        Assert.False(Call(apply, EditStep("instruction", "Save your work.", id)).IsError);
        Assert.False(Call(apply, EditStep("moveTo", "1", id)).IsError);
        Assert.Equal(id, timeline.Current.Steps[0].Id);
        Assert.False(Call(apply, EditStep("deleteStep", "delete", id)).IsError);
        Assert.True(Call("step_get", new { stepId = id }).IsError);
        Assert.False(Call("step_undo", new { expectedRevision = timeline.Current.Revision, requestId = Guid.NewGuid() }).IsError);
        Assert.Equal("Save your work.", timeline.Current.Get(id).Instruction);
        Assert.False(Call(apply, EditStep("insertStep", "before", id)).IsError);
        Assert.True(timeline.Current.Steps[0].Inserted);
    }

    [Fact]
    public void DefaultDenyAndRevocationBlockProjectDataAndRemovePendingEdits()
    {
        Assert.False(Call("system_status", new { }).IsError);
        Assert.True(Call("project_get", new { }).IsError);
        tools.Authorize(Grant.Propose);
        Assert.False(Call("project_get", new { }).IsError);
        Assert.True(Call("step_set_duration", Duration()).IsError);
        Assert.False(Call("ai_propose_edits", Batch()).IsError);
        Assert.Equal(1, timeline.Current.Revision);
        Assert.NotNull(timeline.Pending);
        Assert.True(Call("review_apply", new { }).IsError);
        tools.Revoke();
        Assert.Null(timeline.Pending);
        Assert.True(Call("step_get", new { stepId = "step-4" }).IsError);
        Assert.DoesNotContain("Choose Save.", JsonSerializer.Serialize(tools.Audit));
    }

    [Fact]
    public void GrantExpiresAndMayNotBypassAuthorEdits()
    {
        tools.Authorize(Grant.EditLayout);
        Assert.True(Call("step_set_duration", Duration(), false).IsError);
        Assert.False(Call("ai_propose_edits", Batch()).IsError);
        Assert.True(Call("step_set_duration", Duration()).IsError);
        clock.Now = clock.Now.AddMinutes(30);
        Assert.True(Call("project_get", new { }).IsError);
        Assert.Null(timeline.Pending);
        Assert.Equal(Grant.None, tools.Access);
    }

    [Fact]
    public void DirectEditsAreRevisionCheckedIdempotentAndUndoLimitedToOwnWork()
    {
        tools.Authorize(Grant.EditLayout);
        var edit = Duration();
        Assert.False(Call("step_set_duration", edit).IsError);
        Assert.False(Call("step_set_duration", edit).IsError);
        Assert.Equal(2, timeline.Current.Revision);
        Assert.True(Call("step_set_duration", Duration(1)).IsError);
        Assert.False(Call("step_undo", new { expectedRevision = 2, requestId = Guid.NewGuid() }).IsError);
        Assert.Equal(4, timeline.Current.Get("step-4").Seconds);
        Assert.False(Call("canvas_place", new { stepId = "step-4", placement = "above", expectedRevision = 3, requestId = Guid.NewGuid() }).IsError);
        timeline.Execute(4, [new("step-4", "evt-0004", "seconds", "9")]);
        Assert.True(Call("step_undo", new { expectedRevision = 5, requestId = Guid.NewGuid() }).IsError);
        Assert.Equal(9, timeline.Current.Get("step-4").Seconds);
    }

    [Fact]
    public void InvalidArgumentsAndUnknownOperationsAreRejected()
    {
        tools.Authorize(Grant.EditLayout);
        Assert.True(Call("step_get", new { stepId = "step-4", extra = 3 }).IsError);
        Assert.True(Call("project_get", new { projectId = "other" }).IsError);
        Assert.True(Call("step_get", new { stepId = 1 }).IsError);
        Assert.True(Call("ai_propose_edits", new { edits = new object?[] { null }, expectedRevision = 1, requestId = Guid.NewGuid() }).IsError);
        Assert.True(Call("system_grant", new { }).IsError);
        Assert.True(Call("step_get", new { stepId = "step-0" }).IsError);
        Assert.Equal(1, timeline.Current.Revision);
    }

    [Fact]
    public void InvalidTextSchemaFailsWithoutEchoingInputOrEditing()
    {
        tools.Authorize(Grant.EditLayout);
        const string rejected = "DO-NOT-ECHO";
        var stepId = "step-4";
        var evidence = "evt-0004";
        var field = "title";
        var value = rejected;
        object[] bad =
        [
            new { stepId, field, value }, new { stepId, evidence, field, value, extra = rejected },
            new { stepId, evidence, field, value = 42 }, new { stepId, evidence, field, value = (string?)null },
            new { stepId, evidence, field = rejected, value }, new { stepId = "step-7", evidence, field, value },
            new { stepId, evidence = "evt-0000", field, value }
        ];
        foreach (var invalid in bad)
        {
            var error = Call("ai_propose_edits", new { edits = new[] { invalid }, expectedRevision = 1, requestId = Guid.NewGuid() });
            Assert.True(error.IsError);
            var data = error.StructuredContent!.Value;
            Assert.Equal("invalid_input", data.GetProperty("code").GetString());
            Assert.Contains("edits[0]", data.GetProperty("message").GetString());
            Assert.DoesNotContain(rejected, data.GetRawText());
        }
        var edits = new[] { new { stepId, evidence, field, value } };
        Assert.True(Call("ai_propose_edits", new { edits, expectedRevision = "1", requestId = Guid.NewGuid() }).IsError);
        Assert.True(Call("ai_propose_edits", new { edits, expectedRevision = 0, requestId = Guid.NewGuid() }).IsError);
        Assert.True(Call("ai_propose_edits", new { edits, expectedRevision = 1, requestId = Guid.Empty }).IsError);
        Assert.Null(timeline.Pending);
        Assert.Equal(1, timeline.Current.Revision);
        Assert.DoesNotContain(rejected, JsonSerializer.Serialize(tools.Audit));
    }

    [Theory]
    [InlineData("title", 75)]
    [InlineData("instruction", 320)]
    [InlineData("narration", 600)]
    public void TextLimitsAndChangePlansMatchForAuthorAndClient(string field, int limit)
    {
        tools.Authorize(Grant.EditLayout);
        var author = new Timeline();
        Edit Change(string value) => new("step-4", "evt-0004", field, value);
        CallToolResult Submit(Edit edit) => Call("ai_propose_edits", new
        {
            edits = new[] { edit }, expectedRevision = 1, requestId = Guid.NewGuid()
        });
        foreach (var value in new[] { new string('X', limit + 1), "bad\u202Etext" })
        {
            var error = Assert.Throws<StudioException>(() => author.Execute(1, [Change(value)]));
            var response = Submit(Change(value));
            Assert.True(response.IsError);
            Assert.Equal("invalid_text", error.Code);
            Assert.Equal(error.Code, response.StructuredContent!.Value.GetProperty("code").GetString());
            Assert.Null(timeline.Pending);
            Assert.False(author.CanUndo);
        }
        var valid = Change(new string('A', limit));
        var plan = author.Dispatch(1, StepCommand.Decode([valid]));
        Assert.False(Submit(valid).IsError);
        Assert.Equal(plan.Changes.ToArray(), timeline.Pending!.Changes.ToArray());
        Assert.Equal(1, timeline.Current.Revision);
        timeline.Apply(timeline.Pending.Id);
        Assert.Equal(author.Current.Steps.ToArray(), timeline.Current.Steps.ToArray());
        Assert.True(Call("step_undo", new { expectedRevision = 2, requestId = Guid.NewGuid() }).IsError);
        Assert.Equal(2, timeline.Current.Revision);
    }

    [Fact]
    public void TextPermissionCannotBeUpgradedByChoosingDirectDispatchOrAnotherGuide()
    {
        StepCommand[] commands = [new EditStepText("step-4", "evt-0004", TextPart.Title, "Example")];
        foreach (var access in new[] { Grant.None, Grant.Propose, Grant.EditLayout })
        {
            var denied = Assert.Throws<StudioException>(() => timeline.Dispatch(1, commands,
                client: new(access, Guid.NewGuid(), Propose: false, Selected: timeline)));
            Assert.Equal("access_denied", denied.Code);
        }
        Assert.Throws<StudioException>(() => timeline.Dispatch(1, commands, client: new(Grant.None, Guid.NewGuid(), true, timeline)));
        Assert.Throws<StudioException>(() => timeline.Dispatch(1, commands, client: new(Grant.EditGuide, Guid.NewGuid(), false, new Timeline())));
        Assert.Throws<StudioException>(() => timeline.Execute(1,
            [new("step-4", "evt-0004", "title", "Example")], Origin.Mcp, Guid.NewGuid()));
        Assert.False(timeline.CanUndo);
        var recording = Recording.Create([new(1, Gesture.Click, 10, 10, 10, 10, 800, 600, 96)]);
        var wrongGuide = new StudioMcp(new Timeline(recording.Timeline), clock);
        Assert.Throws<StudioException>(() => wrongGuide.Authorize(Grant.EditLayout));
        Assert.True(wrongGuide.Call("snapstep_project_get", JsonSerializer.SerializeToElement(new { })).IsError);
    }

    [Fact]
    public void DirectRecordingEditsRequireTheCurrentGrantAndMatchingEvidence()
    {
        var events = Enumerable.Range(0, PointerRecorder.MaxActions)
            .Select(i => new Observation(i, Gesture.Click, 10, 10, 10, 10, 480, 360, 96)).ToList();
        events.Add(Recording.FinalScreen(events, 500)!);
        var recording = Recording.Create(events);
        var editor = new Timeline(recording, _ => { });
        tools.SelectProject(editor);
        string GrantAccess(Grant grant)
        {
            tools.Authorize(grant);
            return Call("project_get", new { }).StructuredContent!.Value.GetProperty("projectId").GetString()!;
        }
        var edit = new Edit("step-121", "evt-0121", "instruction", "Check the result.");
        object Direct(string projectId, params Edit[] edits) =>
            new { projectId, edits, expectedRevision = 1, requestId = Guid.NewGuid() };
        string Rejected(object input) => Call("step_apply_edits", input).StructuredContent!.Value.GetProperty("code").GetString()!;
        foreach (var level in new[] { Grant.Propose, Grant.EditLayout })
        {
            var restricted = GrantAccess(level);
            Assert.Equal("access_denied", Rejected(Direct(restricted, edit)));
            Assert.False(Call("ai_propose_edits", Direct(restricted, edit)).IsError);
            Assert.NotNull(editor.Pending);
            tools.Revoke();
            Assert.Null(editor.Pending);
        }
        var previous = GrantAccess(Grant.EditGuide);
        var current = GrantAccess(Grant.EditGuide);
        Assert.NotEqual(previous, current);
        Assert.Equal("access_denied", Rejected(Direct(previous, edit)));
        Assert.Equal("invalid_input", Rejected(Batch()));
        Assert.Equal("evidence_mismatch", Rejected(Direct(current, edit with { Evidence = "evt-0001" })));
        Assert.Equal("invalid_action", Rejected(Direct(current, edit with { Field = "motion", Value = "Straight" })));
        Assert.Equal("invalid_path", Rejected(Direct(current, edit, new Edit("step-1", "evt-0001", "targetPoint", "480,94"))));
        Assert.False(editor.CanUndo);
        Assert.False(Call("step_apply_edits", Direct(current, edit)).IsError);
        Assert.Equal("stale_revision", Rejected(Direct(current, edit)));
        Assert.Equal(edit.Value, editor.Current.Get(edit.StepId).Instruction);
        Assert.False(Call("step_undo", new { projectId = current, expectedRevision = 2, requestId = Guid.NewGuid() }).IsError);
        Assert.Equal(recording.Timeline.Steps, editor.Current.Steps);
        clock.Now = clock.Now.AddMinutes(30);
        Assert.True(Call("project_get", new { }).IsError);
        Assert.Equal("access_denied", Rejected(Direct(current, edit)));
    }

    [Fact]
    public void ApprovalDoesNotOverwriteLocalLayersOrDiscloseTheirValues()
    {
        var step = timeline.Current.Get("step-4");
        var cue = Demonstration.DefaultFor(step, null) with { Input = "Private training example" };
        timeline.EditGuidance(1, step.Id, [new(step.Id, step.Evidence, "title", "Author title")], cue, 804, 510);
        var visual = new Screenshot(ScreenKind.Form, "Local layer", "Name", "Local visual example", "Confirm", []);
        timeline.EditScreenshot(2, step.Id, visual);
        tools.Authorize(Grant.Propose);
        var response = Call("ai_propose_edits", new
        {
            expectedRevision = 3, requestId = Guid.NewGuid(),
            edits = new[] { new Edit(step.Id, step.Evidence, "instruction", "New directions") }
        });
        Assert.False(response.IsError);
        timeline.Apply(timeline.Pending!.Id);
        Assert.Equal(step with { Title = "Author title", Instruction = "New directions", Demo = cue, Visual = visual },
            timeline.Current.Get(step.Id));
        foreach (var read in new[] { Call("step_get", new { stepId = step.Id }), Call("project_get", new { }) })
        {
            var data = read.StructuredContent!.Value.GetRawText();
            Assert.Contains("New directions", data);
            Assert.DoesNotContain(cue.Input, data);
            Assert.DoesNotContain("Local visual example", data);
        }
    }

    [Fact]
    public void ReorderedStepKeepsItsEvidenceAndOtherEditsAcrossAnAtomicProposal()
    {
        timeline.Execute(1, [new("step-4", "evt-0004", "moveTo", "1"), new("step-4", "evt-0004", "narration", "Old")]);
        var prior = timeline.Current;
        tools.Authorize(Grant.Propose);
        var title = new Edit("step-4", "evt-0004", "title", "New title");
        var clear = new Edit("step-4", "evt-0004", "narration", "");
        CallToolResult Request(params Edit[] edits) => Call("ai_propose_edits", new
            { edits, expectedRevision = 2, requestId = Guid.NewGuid() });
        Assert.True(Request(title, clear with { Evidence = "evt-0001" }).IsError);
        Assert.True(Request(title, title).IsError);
        Assert.True(Request(title, title with { Field = "instruction", Value = " " }).IsError);
        Assert.Same(prior, timeline.Current);
        Assert.Null(timeline.Pending);
        Assert.False(Request(title, clear).IsError);
        Assert.Throws<StudioException>(() => timeline.Undo(2));
        timeline.Apply(timeline.Pending!.Id);
        Assert.Equal(prior.Steps[0] with { Title = "New title", Narration = "" }, timeline.Current.Steps[0]);
        timeline.Undo(3);
        Assert.Equal(prior.Steps, timeline.Current.Steps);
    }
}
