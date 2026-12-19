using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapStep.Core;

public sealed class StudioException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed record Step(string Id, string Evidence, string Target, string Title, string Instruction,
    int Seconds, string Narration = "", string Placement = "left", bool Hidden = false)
{
    internal int SourceIndex => int.Parse(Evidence.AsSpan(4), CultureInfo.InvariantCulture) - 1;
    internal bool IsTitleCard => Target == TitleCard.Target;
    internal bool Inserted => Target == "Inserted";
    internal bool Added => Id is { Length: 37 } && Id.StartsWith("step-", StringComparison.Ordinal)
        && Guid.TryParseExact(Id.AsSpan(5), "N", out _);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Demonstration? Demo { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Screenshot? Visual { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TitleDesign? Design { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StepQuestion? Question { get; init; }
}

public sealed record StepQuestion(string Prompt, ImmutableArray<string> Choices, int Correct)
{
    internal const int PromptLimit = 240;
    internal const int ChoiceLimit = 100;
    internal const int MaxChoices = 4;

    internal void Validate()
    {
        Contract.Clean(Prompt, PromptLimit);
        if (Choices.IsDefaultOrEmpty || Choices.Length < 2 || Choices.Length > MaxChoices ||
            Correct < 0 || Correct >= Choices.Length ||
            Choices.Select(choice => Contract.Clean(choice, ChoiceLimit)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Choices.Length)
            throw new StudioException("invalid_question", "Enter two to four different answers and select the correct one.");
    }
}

public sealed record RevisionInfo(long Revision, DateTimeOffset Time, Origin Source, string? Model,
    Guid Correlation, string Fields);

public sealed record Snapshot(long Revision, ImmutableArray<Step> Steps)
{
    // Older readers require one step per event. Keep that invariant for unedited recordings.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CustomSteps { get; init; }
    public ImmutableArray<RevisionInfo> History { get; init; } = [];
    public const string ProjectId = "training-ci";
    public static Snapshot Sample() => new(1, [
        new("step-1", "evt-0001", "Configuration", "Open configuration", "Open Configuration in IT Services.", 3),
        new("step-2", "evt-0002", "Class", "Choose a class", "Select Server from the Class list.", 5),
        new("step-3", "evt-0003", "Name", "Enter a name", "Enter TRAIN-01 in the Name field.", 4),
        new("step-4", "evt-0004", "Save", "Save the record", "Select Save to create TRAIN-01.", 4),
        new("step-5", "evt-0005", "Confirmation", "Verify the item", "Check that the confirmation shows TRAIN-01.", 6),
        new("step-6", "evt-0006", "List", "Finish", "Return to the configuration list.", 3)
    ]);

    public Step Get(string id) => Steps.FirstOrDefault(s => s.Id == id)
        ?? throw new StudioException("unknown_step", "That step is no longer available.");

    internal bool MatchesTrainingSample() => MatchesSource(Sample().Steps) && !Steps.Any(s => s.IsTitleCard);

    internal bool MatchesSource(ImmutableArray<Step> source)
    {
        if (Steps.IsDefaultOrEmpty || Steps.Length > Timeline.MaxSteps ||
            !CustomSteps && Steps.Length != source.Length) return false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in Steps)
        {
            if (step == null || !ids.Add(step.Id)) return false;
            if (step.Design != null && !step.IsTitleCard) return false;
            var original = source.FirstOrDefault(s => s.Evidence == step.Evidence);
            if (original == null) return false;
            if (CustomSteps && step.Added)
            {
                if (!step.Inserted && !step.IsTitleCard && step.Target != original.Target) return false;
            }
            else if (original.Id.Length == 0 || step.Id != original.Id || step.Target != original.Target) return false;
        }
        return true;
    }
}

public sealed record Edit(string StepId, string Evidence, string Field, string Value);
public sealed record Change(string StepId, string Field, string Before, string After);
public enum Origin { Author, LocalExample, ChatGPT, Mcp }
public sealed record Proposal(long BaseRevision, Origin Source, ImmutableArray<Change> Changes,
    ImmutableArray<Step> Result, string Note, Guid Id, string? Model);

public static class Contract
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        NumberHandling = JsonNumberHandling.Strict,
        MaxDepth = 12
    };

    public static string Clean(string value, int max, bool allowEmpty = false)
    {
        if (value is null || value.Length > max || (!allowEmpty && string.IsNullOrWhiteSpace(value))
            || value.Any(c => char.IsControl(c) && c is not ('\n' or '\r'))
            || value.Any(c => c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069'))
            throw new StudioException("invalid_text", $"Check the text. The limit is {max} characters.");
        return value.Trim();
    }
}

// The desktop owns this instance. Both local commands and incoming MCP requests run on its dispatcher.
public sealed class Timeline
{
    internal const int MaxBatch = 24;
    public const int MaxSteps = 250;
    private readonly List<ImmutableArray<Step>> history = [];
    private readonly List<ImmutableArray<Step>> redo = [];
    private readonly List<(long Revision, ImmutableArray<Step> Steps)> versions = [];
    private readonly Action<Snapshot>? persist;
    private readonly int sourceCount;
    private readonly Func<Recording>? liveSource;
    private readonly Recording? initialSource;
    internal Recording? Source => liveSource?.Invoke() ?? initialSource;
    internal IEnumerable<Step> RetainedSteps => Current.Steps.Concat(history.SelectMany(steps => steps))
        .Concat(redo.SelectMany(steps => steps)).Concat(versions.SelectMany(version => version.Steps));
    internal bool IsGuide => Source != null || Current.MatchesTrainingSample();
    internal IEnumerable<long> RestorableRevisions => versions.Select(v => v.Revision).Reverse();
    public Snapshot Current { get; private set; }
    public Proposal? Pending { get; private set; }
    public bool CanUndo => history.Count > 0;
    public bool CanRedo => redo.Count > 0;

    public Timeline(Snapshot? initial = null, Action<Snapshot>? persist = null)
    {
        this.persist = persist;
        Current = initial ?? Snapshot.Sample();
        sourceCount = Current.CustomSteps && Current.MatchesTrainingSample() ? Snapshot.Sample().Steps.Length : Current.Steps.Length;
    }

    // Only the local project loader can bind a recording to its validated editor and save target.
    internal Timeline(Recording recording, Action<Snapshot> persist, Func<Recording>? liveSource = null) : this(recording.Timeline, persist)
    {
        initialSource = recording;
        this.liveSource = liveSource;
        sourceCount = recording.Events.Length;
    }

    public void Check(long revision)
    {
        if (revision != Current.Revision)
            throw new StudioException("stale_revision", "The tutorial changed. Review the current steps and try again.");
    }

    public Proposal Prepare(long revision, Origin origin, IReadOnlyList<Edit> edits, string note = "",
        string? model = null, Guid? correlation = null) =>
        PrepareCore(revision, origin, StepCommand.Decode(edits), note, model, correlation, null);

    // ChatGPT edits always use the authorized request scope and go through proposal review.
    public Proposal PrepareAssistant(RequestPreview request, Suggestion response)
    {
        if (response.Edits.Any(e => !request.Steps.Any(s => s.Id == e.StepId && s.Evidence == e.Evidence)))
            throw new StudioException("step_scope", "An edit targets an unapproved step.");
        return PrepareCore(request.Revision, Origin.ChatGPT, StepCommand.Decode(response.Edits), response.Note,
            request.Model, null, null, request.Frames, request.IncludesScreens);
    }

    internal Proposal Dispatch(long revision, IReadOnlyList<StepCommand> commands,
        CueEdit? cue = null, McpEdit? client = null, Guid? correlation = null)
    {
        client?.Authorize(this, commands, cue);
        bool review = client?.Propose == true;
        Check(revision);
        if (Pending != null)
            throw new StudioException(client == null ? "review_required" : "review_pending", "Review the current suggestion first.");
        cue?.Demo?.Validate(cue.Width, cue.Height);
        var proposal = PrepareCore(revision, client == null ? Origin.Author : Origin.Mcp, commands,
            review ? "The connected MCP client proposed these changes." : "", null,
            client?.Request ?? correlation, cue, frames: client != null ? step => Source?.At(step) : null,
            screens: client != null);
        if (review) Stage(proposal);
        else Commit(proposal);
        return proposal;
    }

    internal Step PreviewGuidance(string id, IReadOnlyList<StepCommand> commands, CueEdit? cue)
    {
        var current = Current;
        try
        {
            return PrepareCore(current.Revision, Origin.Author, commands, "", null, null, cue).Result.Single(step => step.Id == id);
        }
        catch (StudioException ex) when (ex.Code == "no_change")
        {
            return current.Get(id);
        }
    }

    public void EditScreenshot(long revision, string id, Screenshot visual)
    {
        Check(revision);
        if (Pending != null) throw new StudioException("review_required", "Review the current suggestion first.");
        visual.Validate();
        var step = Current.Get(id);
        if (step.IsTitleCard) throw InvalidField();
        var prior = step.Visual ?? Screenshot.Original;
        if (prior with { Marks = visual.Marks } == visual && prior.Marks.SequenceEqual(visual.Marks))
            throw new StudioException("no_change", "This image is already up to date.");
        var result = Current.Steps.Replace(step, step with { Visual = visual });
        Commit(new(revision, Origin.Author, [new(id, "screenshot", "", "")], result, "", Guid.NewGuid(), null));
    }

    internal void EditQuestion(long revision, string id, StepQuestion? question)
    {
        Check(revision);
        if (Pending != null) throw new StudioException("review_required", "Review the current suggestion first.");
        question?.Validate();
        var step = Current.Get(id);
        if (step.Question == question) return;
        var result = Current.Steps.Replace(step, step with { Question = question });
        Commit(new(revision, Origin.Author, [new(id, "question", "", "")], result, "", Guid.NewGuid(), null));
    }

    internal void ReplaceRange(long revision, int first, int count, IReadOnlyList<Step> steps)
    {
        Check(revision);
        if (Pending != null) throw new StudioException("review_required", "Review the current suggestion first.");
        if (first < 0 || count < 1 || first > Current.Steps.Length - count || steps.Count < 1 ||
            Current.Steps.Length - count + steps.Count > MaxSteps || Current.Steps.Skip(first).Take(count).Any(s => s.IsTitleCard))
            throw new StudioException("invalid_range", "Choose a range of captured steps within the project step limit.");
        var result = Current.Steps.RemoveRange(first, count).InsertRange(first, steps);
        SaveRevision(NewRevision(result, Origin.Author, null, Guid.NewGuid(),
            $"Re-recorded steps {first + 1}–{first + count}"));
    }

    public void EditGuidance(long revision, string id, IReadOnlyList<Edit> edits, Demonstration? demo,
        int frameWidth, int frameHeight) =>
        Dispatch(revision, StepCommand.Decode(edits), new(id, demo, frameWidth, frameHeight));

    private Proposal PrepareCore(long revision, Origin origin, IReadOnlyList<StepCommand> edits, string note,
        string? model, Guid? correlation, CueEdit? cue,
        Func<Step, Observation?>? frames = null, bool screens = false)
    {
        Check(revision);
        if (edits is null || edits.Count is < 1 or > MaxBatch)
            throw new StudioException("invalid_batch", $"Submit between 1 and {MaxBatch} changes.");
        var changed = new HashSet<(string, string)>();
        var result = Current.Steps.ToList();
        var diff = ImmutableArray.CreateBuilder<Change>();
        foreach (var e in edits)
        {
            if (e is null || e.Value is null || !changed.Add((e.StepId, e.Field)))
                throw new StudioException("invalid_batch", "A change is missing or targets a field twice.");
            var index = result.FindIndex(s => s.Id == e.StepId);
            if (index < 0 || result[index].Evidence != e.Evidence)
                throw new StudioException("evidence_mismatch", "The change does not match the source event.");
            var step = result[index];
            if (e is DesignEdit design)
            {
                var (updated, change) = design.Plan(step);
                if (updated == step) continue;
                result[index] = updated;
                diff.Add(change);
                continue;
            }
            if (e is StepStructure structure)
            {
                if (edits.Count != 1 || cue != null)
                    throw new StudioException("invalid_batch", "Insert, duplicate or delete one step at a time.");
                if (structure.Value == "title" && Source == null) throw InvalidField();
                diff.Add(structure.Plan(result, index));
                continue;
            }
            if (e is EditStepText text)
            {
                var (updated, change) = text.Plan(step);
                if (change.Before == change.After) continue;
                result[index] = updated;
                diff.Add(change);
                continue;
            }
            var after = Contract.Clean(e.Value, 600, e.Field == "keyboard");
            if (e.Field == "keyboard") after = e.Value; // Preserve intentional spaces.
            if (screens && ScreenEdits.Fields.Contains(e.Field))
            {
                if (step.IsTitleCard) throw InvalidField();
                if (e.Field == "layerOrder" && edits.Any(x => x.StepId == step.Id && x.Field.StartsWith("mark", StringComparison.Ordinal)))
                    throw ScreenEdits.Invalid();
                var (updated, change) = ScreenEdits.Suggest(step, e.Field, after);
                if (change.Before == change.After) continue;
                result[index] = updated;
                diff.Add(change);
                continue;
            }
            if (frames != null && ActionEdits.Fields.Contains(e.Field))
            {
                if (step.IsTitleCard) throw InvalidField();
                var (updated, change) = ActionEdits.Suggest(step, frames(step), e.Field, after);
                if (change.Before == change.After) continue;
                result[index] = updated;
                diff.Add(change);
                continue;
            }
            var before = Value(step, e.Field, index);
            if (after == before) continue;
            if (e.Field == "moveTo")
            {
                var target = Number(after, 1, result.Count) - 1;
                result.RemoveAt(index);
                result.Insert(target, step);
            }
            else
            {
                result[index] = e.Field switch
                {
                    "seconds" => step with { Seconds = Number(after, 1, 120) },
                    "placement" when !step.IsTitleCard && after is "left" or "above" or "below" => step with { Placement = after },
                    "hidden" when after is "true" or "false" => step with { Hidden = after == "true" },
                    _ => throw InvalidField()
                };
            }
            diff.Add(new(step.Id, e.Field, before, after));
        }
        if (frames != null && edits[0] is not StepStructure)
        {
            foreach (var item in result.Where(s => s.Demo != null && s.Demo != Current.Get(s.Id).Demo))
            {
                var frame = frames(item) ?? Demonstration.SampleFrame(item);
                var correction = item.Demo!;
                correction.Validate(frame.Width, frame.Height);
                if (changed.Contains((item.Id, "endPoint")) && !correction.HasDestination ||
                    changed.Contains((item.Id, "viaPoint")) && correction.Motion != CursorMotion.Via)
                    throw ActionEdits.Invalid();
            }
        }
        if (cue is { StepId: var demonstrationStep, Demo: var demo })
        {
            var current = Current.Get(demonstrationStep);
            if (current.IsTitleCard && demo != null) throw InvalidField();
            if (current.Demo != demo)
            {
                int i = result.FindIndex(s => s.Id == demonstrationStep);
                result[i] = result[i] with { Demo = demo };
                diff.Add(new(demonstrationStep, "demonstration", "", ""));
            }
        }
        if (result.All(s => s.Hidden || s.IsTitleCard))
            throw new StudioException("empty_timeline", "Keep at least one visible step besides the title card.");
        if (diff.Count == 0 || result.SequenceEqual(Current.Steps))
            throw new StudioException("no_change", "The tutorial already has these values.");
        return new(revision, origin, diff.ToImmutable(), [.. result], Contract.Clean(note, 420, true),
            correlation ?? Guid.NewGuid(), model is null ? null : Contract.Clean(model, 120));
    }

    public void Stage(Proposal proposal)
    {
        Check(proposal.BaseRevision);
        if (Pending != null)
            throw new StudioException("review_pending", "Apply or dismiss the current suggestion first.");
        Pending = proposal;
    }

    public void Apply(Guid id)
    {
        if (Pending is not { } p || p.Id != id)
            throw new StudioException("missing_proposal", "That suggestion has expired.");
        Check(p.BaseRevision);
        Commit(p);
    }

    public void Dismiss() => Pending = null;

    public void Execute(long revision, IReadOnlyList<Edit> edits, Origin source = Origin.Author, Guid? correlation = null)
    {
        if (source != Origin.Author)
            throw new StudioException("review_required", "Submit external changes through the review or grant path.");
        Dispatch(revision, StepCommand.Decode(edits), correlation: correlation);
    }

    public void Undo(long revision, Origin source = Origin.Author, Guid? correlation = null)
    {
        Check(revision);
        if (Pending != null) throw new StudioException("review_required", "Review the current suggestion first.");
        if (!CanUndo) throw new StudioException("no_undo", "There are no earlier changes in this session.");
        var steps = history[^1];
        var next = NewRevision(steps, source, null, correlation ?? Guid.NewGuid(), $"Undo revision {revision}");
        persist?.Invoke(next);
        RememberVersion();
        redo.Add(Current.Steps);
        history.RemoveAt(history.Count - 1);
        Current = next;
    }

    public void Redo(long revision)
    {
        Check(revision);
        if (Pending != null) throw new StudioException("review_required", "Review the current suggestion first.");
        if (!CanRedo) throw new StudioException("no_redo", "There are no undone changes in this session.");
        var next = NewRevision(redo[^1], Origin.Author, null, Guid.NewGuid(), $"Redo after revision {revision}");
        SaveRevision(next, replay: true);
    }

    private Snapshot NewRevision(ImmutableArray<Step> steps, Origin source, string? model, Guid correlation, string fields)
    {
        long revision = checked(Current.Revision + 1);
        var entry = new RevisionInfo(revision, DateTimeOffset.UtcNow, source, model, correlation, fields);
        return new(revision, steps)
        {
            CustomSteps = steps.Length != sourceCount || steps.Any(s => s.Added),
            History = [.. Current.History.TakeLast(49), entry]
        };
    }

    // Keep replaced content in memory only. The persisted journal deliberately excludes edited values.
    private void RememberVersion()
    {
        if (versions.Count == 50) versions.RemoveAt(0);
        versions.Add((Current.Revision, Current.Steps));
    }

    internal void Restore(long revision, long target)
    {
        Check(revision);
        if (Pending != null) throw new StudioException("review_required", "Review the pending changes first.");
        var steps = versions.Find(v => v.Revision == target).Steps;
        if (steps.IsDefault) throw new StudioException("missing_revision", "That version is no longer available.");
        SaveRevision(NewRevision(steps, Origin.Author, null, Guid.NewGuid(), $"Restore revision {target}"));
    }

    private void Commit(Proposal p)
    {
        // Only known IDs and field names enter the journal. Exclude prompts, notes and changed values.
        string fields = string.Join(", ", p.Changes.Select(c => $"{c.StepId} {c.Field}"));
        SaveRevision(NewRevision(p.Result, p.Source, p.Model, p.Id, fields));
    }

    private void SaveRevision(Snapshot next, bool replay = false)
    {
        persist?.Invoke(next);
        RememberVersion();
        if (history.Count == 50) history.RemoveAt(0);
        history.Add(Current.Steps);
        if (replay) redo.RemoveAt(redo.Count - 1);
        else redo.Clear();
        Current = next;
        Dismiss();
    }

    private static int Number(string value, int min, int max)
    {
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            && n >= min && n <= max && n.ToString(CultureInfo.InvariantCulture) == value) return n;
        throw new StudioException("out_of_range", $"Use a whole number between {min} and {max}.");
    }

    private static StudioException InvalidField() => new("invalid_field", "This field or value cannot be edited.");

    private static string Value(Step step, string field, int index) => field switch
    {
        "seconds" => step.Seconds.ToString(CultureInfo.InvariantCulture),
        "hidden" => step.Hidden ? "true" : "false",
        "placement" => step.Placement,
        "moveTo" => (index + 1).ToString(CultureInfo.InvariantCulture),
        _ => throw InvalidField()
    };
}
