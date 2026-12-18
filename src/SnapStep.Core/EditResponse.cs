using System.Text;
using System.Text.Json;

namespace SnapStep.Core;

// A reasoning model may send commentary, deltas and then a complete final message.
// Never concatenate messages from different output items, or apply an unfinished stream.
internal sealed class EditResponse
{
    private readonly Dictionary<int, StringBuilder> fragments = [];
    private readonly HashSet<int> commentary = [];
    private readonly Dictionary<int, string> completed = [];
    private string? final;
    private int count;

    internal static object Format(Step[] steps, bool actions = false, bool screens = false)
    {
        var fields = new List<string> { "instruction", "title", "narration", "seconds", "hidden" };
        if (steps.Any(s => !s.IsTitleCard)) fields.Add("placement");
        fields.AddRange(StepStructure.Fields);
        if (steps.Length > 1) fields.Add("moveTo");
        if (steps.Any(s => s.IsTitleCard)) fields.AddRange(TitleDesign.Fields);
        if (actions && steps.Any(s => !s.IsTitleCard)) fields.AddRange(ActionEdits.Fields);
        if (screens && steps.Any(s => !s.IsTitleCard)) fields.AddRange(ScreenEdits.Fields);
        return new
        {
            type = "json_schema", name = "snapstep_suggestion", strict = true,
            schema = new
            {
                type = "object", additionalProperties = false, required = new[] { "note", "edits" },
                properties = new
                {
                    note = new { type = "string" },
                    edits = new
                    {
                        type = "array", items = new
                        {
                            type = "object", additionalProperties = false,
                            required = new[] { "stepId", "evidence", "field", "value" },
                            properties = new
                            {
                                stepId = new { type = "string", @enum = steps.Select(s => s.Id).ToArray() },
                                evidence = new { type = "string", @enum = steps.Select(s => s.Evidence).Distinct().ToArray() },
                                field = new { type = "string", @enum = fields },
                                value = new { type = "string" }
                            }
                        }
                    }
                }
            }
        };
    }

    private static string? Text(JsonElement o, string key) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v) ? v.GetString() : null;

    private string? Message(JsonElement item, int index)
    {
        if (Text(item, "type") != "message") return null;
        if (Text(item, "phase") == "commentary") { commentary.Add(index); return null; }
        if (Text(item, "status") is "incomplete" or "failed") throw Interrupted();
        if (!item.TryGetProperty("content", out var content)) return null;
        var text = new StringBuilder();
        foreach (var part in content.EnumerateArray())
        {
            if (Text(part, "type") == "refusal") throw Refused();
            if (Text(part, "type") == "output_text") text.Append(Text(part, "text"));
        }
        return text.Length == 0 ? null : text.ToString();
    }

    internal bool Read(JsonElement evt, string? eventName = null)
    {
        if (ResponseTransport.ProviderError(evt) is { } failure) throw failure;
        if (evt.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null ||
            evt.TryGetProperty("detail", out _)) throw Failed();
        var type = Text(evt, "type") ?? eventName;
        if (Text(evt, "object") == "response")
        {
            // A complete, standalone response is distinct from a bare edit object or partial event.
            if (Text(evt, "status") != "completed" || !evt.TryGetProperty("output", out _)) throw Interrupted();
            ReadFinal(evt);
            return true;
        }
        int index = evt.TryGetProperty("output_index", out var number) ? number.GetInt32() : 0;
        switch (type)
        {
            case "response.output_item.added":
                if (Text(evt.GetProperty("item"), "phase") == "commentary") commentary.Add(index);
                break;
            case "response.output_item.done":
                if (Message(evt.GetProperty("item"), index) is { } text) completed[index] = text;
                break;
            case "response.output_text.delta":
                if (commentary.Contains(index)) break;
                var delta = evt.GetProperty("delta").GetString() ?? "";
                if ((count += delta.Length) > 32768 || fragments.Count > 64) throw TooLarge();
                if (!fragments.TryGetValue(index, out var part)) fragments[index] = part = new();
                part.Append(delta);
                break;
            case "response.output_text.done":
                completed[index] = evt.GetProperty("text").GetString() ?? "";
                break;
            case "response.refusal.delta":
            case "response.refusal.done":
                throw Refused();
            case "response.failed":
            case "error":
                throw Failed();
            case "response.incomplete":
                throw new StudioException("model_incomplete", "ChatGPT stopped before completing the edits. Try a smaller selection.");
            case "response.completed":
                if (evt.TryGetProperty("response", out var response)) ReadFinal(response);
                return true;
            case null:
            case "message":
                throw BadFormat();
        }
        return false;
    }

    private void ReadFinal(JsonElement response)
    {
        if (response.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null) throw Failed();
        if (Text(response, "status") is { } status && status != "completed" ||
            response.TryGetProperty("incomplete_details", out var details) && details.ValueKind != JsonValueKind.Null)
            throw Interrupted();
        if (!response.TryGetProperty("output", out var output)) return;
        int i = 0;
        foreach (var item in output.EnumerateArray())
        {
            if (Message(item, i++) is not { } message) continue;
            if (final != null) throw BadFormat();
            final = message;
        }
    }

    internal Suggestion Finish(Step[] selected)
    {
        if (final == null)
        {
            var indexes = completed.Keys.Union(fragments.Keys).Except(commentary).ToArray();
            if (indexes.Length == 0) throw new StudioException("empty_response", "No final text arrived. Try another model.");
            if (indexes.Length != 1) throw BadFormat();
            int index = indexes[0];
            final = completed.TryGetValue(index, out var whole) ? whole : fragments[index].ToString();
        }
        if (final.Length > 32768) throw TooLarge();
        var raw = final.Trim();
        // Tolerate one fenced JSON document. Prose, trailing content and duplicate keys remain invalid.
        if (raw.StartsWith("```json\n", StringComparison.OrdinalIgnoreCase) ||
            raw.StartsWith("```json\r\n", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("```\n", StringComparison.Ordinal))
        {
            if (!raw.EndsWith("```", StringComparison.Ordinal)) throw BadFormat();
            raw = raw[(raw.IndexOf('\n') + 1)..^3].Trim();
        }
        Suggestion result;
        try { result = JsonSerializer.Deserialize<Suggestion>(raw, Contract.Json) ?? throw BadFormat(); }
        catch (JsonException) { throw BadFormat(); }
        if (result.Edits.Length > 24) throw TooLarge();
        foreach (var e in result.Edits)
        {
            if (e is null) throw BadFormat();
            var step = selected.FirstOrDefault(s => s.Id == e.StepId);
            if (step is null || (e.Field == "moveTo" && selected.Length == 1))
                throw new StudioException("step_scope", "An edit targets a step outside the approved selection. Check the selected steps.");
            if (step.Evidence != e.Evidence)
                throw new StudioException("event_mismatch", "The suggested edit references the wrong source event. Request a new suggestion.");
        }
        return result with { Note = Contract.Clean(result.Note, 420, result.Edits.Length > 0) };
    }

    internal static StudioException TooLarge() => new("response_limit", "The response exceeded the edit limit. Try fewer steps.");
    private static StudioException Failed() => new("provider_failed", "ChatGPT reported a failed request. Your draft is unchanged.");
    internal static StudioException Interrupted() => new("stream_cut_short", "The connection ended before ChatGPT finished. Check your connection and try again.");
    private static StudioException Refused() => new("refusal", "ChatGPT declined this request. Try rephrasing the instruction.");
    private static StudioException BadFormat() => new("edit_format", "ChatGPT returned text that could not be validated as edits. Choose another model or rephrase your request.");
}
