using System.Collections.Immutable;

namespace SnapStep.Core;

// Edit remains the existing wire contract. Decode it at the boundary so that a
// mixed batch (including legacy layout, action and image edits) stays atomic.
internal abstract record StepCommand(string StepId, string Evidence, string Value)
{
    internal abstract string Field { get; }

    internal sealed record Property(string StepId, string Evidence, string Key, string Value)
        : StepCommand(StepId, Evidence, Value)
    {
        internal override string Field => Key;
    }

    internal static StepCommand[] Decode(IReadOnlyList<Edit> edits)
    {
        if (edits is null || edits.Count is < 1 or > Timeline.MaxBatch)
            throw new StudioException("invalid_batch", $"Submit between 1 and {Timeline.MaxBatch} changes.");
        return edits.Select<Edit, StepCommand>(edit =>
        {
            if (edit is null) throw new StudioException("invalid_batch", "An edit is missing.");
            if (TitleDesign.Fields.Contains(edit.Field))
                return new DesignEdit(edit.StepId, edit.Evidence, edit.Field, edit.Value);
            if (StepStructure.Fields.Contains(edit.Field))
                return new StepStructure(edit.StepId, edit.Evidence, edit.Field, edit.Value);
            var text = EditStepText.Fields.FirstOrDefault(f => f.Key == edit.Field);
            return text == null
                ? new Property(edit.StepId, edit.Evidence, edit.Field, edit.Value)
                : new EditStepText(edit.StepId, edit.Evidence, text.Part, edit.Value);
        }).ToArray();
    }
}

internal sealed record StepStructure(string StepId, string Evidence, string Operation, string Value)
    : StepCommand(StepId, Evidence, Value)
{
    internal override string Field => Operation;
    internal const string Id = "step.structure";
    internal static readonly ImmutableArray<(string Field, string[] Values)> Options =
    [
        ("insertStep", ["before", "after", "title"]),
        ("duplicateStep", ["after"]),
        ("deleteStep", ["delete"])
    ];
    internal static IEnumerable<string> Fields => Options.Select(o => o.Field);
    internal const string Guidance = "For structural edits submit only one edit. Use insertStep with before or after (or title on the first step of a recording without an opening), " +
        "duplicateStep with after, or deleteStep with delete. Reference the selected step and its evidence. " +
        "Insert reuses its image with a new editable click. Delete removes the guide step only.";

    internal Change Plan(List<Step> steps, int index)
    {
        var source = steps[index];
        if (!Options.Any(option => option.Field == Operation && option.Values.Contains(Value)))
            throw new StudioException("invalid_field", "Choose before, after or title for insertion, after for duplicate, or delete for removal.");
        if (Operation == "deleteStep")
        {
            steps.RemoveAt(index);
            return new(source.Id, Field, source.Title, "Remove from guide");
        }
        bool duplicate = Operation == "duplicateStep";
        if (steps.Count >= Timeline.MaxSteps)
            throw new StudioException("step_limit", $"A guide supports up to {Timeline.MaxSteps} steps.");
        if (Value == "title")
        {
            if (index != 0 || steps.Any(s => s.IsTitleCard))
                throw new StudioException("invalid_field", "Add a title card only at the start of a recording without one.");
            var opening = TitleCard.Create(steps);
            steps.Insert(0, opening);
            return new(source.Id, Field, source.Title, "Add opening title card");
        }
        string id = $"step-{Guid.NewGuid():N}";
        // Preserve the image and its covers. A new instruction never inherits typed input.
        var image = source.IsTitleCard && !duplicate
            ? steps.Skip(index + 1).FirstOrDefault(s => !s.IsTitleCard && !s.Hidden) ?? steps.First(s => !s.IsTitleCard && !s.Hidden)
            : source;
        var added = duplicate ? source with { Id = id } :
            new Step(id, image.Evidence, "Inserted", "New step", "Click the marked point.", 4) { Visual = image.Visual };
        steps.Insert(Value == "after" ? index + 1 : index, added);
        return new(source.Id, Field, source.Title, $"{added.Title} ({Value} this step)");
    }
}

internal enum TextPart { Title, Instruction, Narration }

internal sealed record TextDefinition(TextPart Part, string Key, int Limit, bool AllowEmpty,
    Func<Step, string> Read, Func<Step, string, Step> Write);

internal sealed record EditStepText(string StepId, string Evidence, TextPart Part, string Value)
    : StepCommand(StepId, Evidence, Value)
{
    internal const string Id = "step.edit_text";
    internal static readonly ImmutableArray<TextDefinition> Fields =
    [
        new(TextPart.Title, "title", 75, false, s => s.Title, (s, value) => s with { Title = value }),
        new(TextPart.Instruction, "instruction", 320, false, s => s.Instruction, (s, value) => s with { Instruction = value }),
        new(TextPart.Narration, "narration", 600, true, s => s.Narration, (s, value) => s with { Narration = value })
    ];

    internal static TextDefinition Describe(TextPart part) => Fields.FirstOrDefault(f => f.Part == part)
        ?? throw new StudioException("invalid_field", "Choose a title, instruction or narration.");
    internal override string Field => Describe(Part).Key;

    internal (Step Step, Change Change) Plan(Step step)
    {
        var field = Describe(Part);
        var value = Contract.Clean(Value, field.Limit, field.AllowEmpty);
        return (field.Write(step, value), new(step.Id, field.Key, field.Read(step), value));
    }
}

// Session authority is supplied by the attended host, never by tool arguments.
internal sealed record McpEdit(Grant Access, Guid Request, bool Propose, Timeline Selected)
{
    internal void Authorize(Timeline guide, IReadOnlyList<StepCommand> commands, CueEdit? cue)
    {
        bool granted = Access is Grant.Propose or Grant.EditLayout or Grant.EditGuide;
        bool layout = Access == Grant.EditLayout && commands.Count == 1 &&
            commands[0] is StepCommand.Property { Field: "seconds" or "placement" };
        if (!granted || Request == Guid.Empty || cue != null || !guide.IsGuide || !ReferenceEquals(Selected, guide)
            || !Propose && !layout && Access != Grant.EditGuide)
            throw new StudioException("access_denied", "The desktop session does not authorize this action.");
    }
}

internal sealed record CueEdit(string StepId, Demonstration? Demo, int Width, int Height);
