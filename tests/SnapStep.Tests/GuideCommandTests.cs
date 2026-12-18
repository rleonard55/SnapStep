using System.IO;
using System.IO.Pipelines;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using ModelContextProtocol.Server;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact]
    public Task CanvasAndGuidedShareOneInstructionDraft() => Sta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_inline_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var studio = new MainWindow(profile, false);
            var root = (FrameworkElement)studio.Content;
            T Control<T>(string name) where T : FrameworkElement => (T)studio.FindName(name);
            void Click(string name) => Control<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var recording = Recording.Create([new(1, Gesture.Click, 730, 530, 730, 530, 800, 600, 96)]);
            profile.SaveRecording(recording, []);
            foreach (bool sample in new[] { true, false })
            {
                studio.SwitchTo(sample ? null : recording.Id);
                root.Measure(new(1370, 820));
                root.Arrange(new Rect(0, 0, 1370, 820));
                root.UpdateLayout();
                var input = Control<TextBox>("Instruction");
                var layer = Control<Canvas>(sample ? "SampleTextLayer" : "RecordedTextLayer");
                var bubble = sample ? Control<Border>("Bubble") :
                    Control<Canvas>("RecordedCanvas").Children.OfType<Border>().Single(b => b.MaxWidth == 338);
                var original = input.Text;
                var point = bubble.TranslatePoint(new Point(15, 20), layer);
                Assert.False(studio.EditInstructionAt(new Point(-1, -1)));
                Assert.True(studio.EditInstructionAt(point));
                Assert.True(Control<TabItem>("Guided").IsSelected);
                var box = Assert.IsType<TextBox>(Assert.Single(layer.Children.Cast<UIElement>()));
                Assert.Equal(input.MaxLength, box.MaxLength);
                Assert.Equal(original, box.Text);
                box.Text = "Revised on the canvas.";
                Assert.Equal(box.Text, input.Text);
                input.Text = "Revised in Guided.";
                Assert.Equal(input.Text, box.Text);
                box.Text = "Choose the Knowledge link.";
                Click("SaveButton");
                Assert.Empty(layer.Children.Cast<UIElement>());
                Snapshot Saved() => sample ? profile.OpenTimeline().Current : profile.OpenRecording(recording.Id).Editor.Current;
                var id = sample ? "step-4" : "step-1";
                Assert.Equal("Choose the Knowledge link.", Saved().Get(id).Instruction);
                Assert.Equal(2, Saved().Revision);
                Click("UndoButton");
                Assert.Equal(original, input.Text);
                Assert.Equal(original, Saved().Get(id).Instruction);
            }
            studio.Close();
            return Task.CompletedTask;
        }
        finally { folder.Delete(true); }
    });

    // Exercise the production MCP handlers and WPF dispatcher without attaching
    // to a running editor, its profile, its credentials or a real stdio client.
    [Fact]
    public Task GuidedAndMcpUseTheSameGuideAndUndoHistory() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_commands_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var session = new StudioMcp(null, TimeProvider.System);
            var studio = new MainWindow(profile, false, session);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var requests = new Pipe();
            var replies = new Pipe();
            var server = StudioMcp.ServeAsync(new StreamServerTransport(requests.Reader.AsStream(),
                replies.Writer.AsStream(), "SnapStep"), studio.DispatchMcpAsync, timeout.Token);
            await using var writer = new StreamWriter(requests.Writer.AsStream()) { AutoFlush = true };
            using var reader = new StreamReader(replies.Reader.AsStream());
            int sequence = 0;
            async Task<JsonElement> Request(string method, object parameters)
            {
                int id = ++sequence;
                await writer.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters }));
                while (await reader.ReadLineAsync(timeout.Token) is { } line)
                {
                    var response = JsonSerializer.Deserialize<JsonElement>(line);
                    if (!response.TryGetProperty("id", out var requestId) || requestId.GetInt32() != id) continue;
                    Assert.False(response.TryGetProperty("error", out _));
                    return response.GetProperty("result");
                }
                throw new EndOfStreamException();
            }
            async Task<JsonElement> Call(string name, object arguments, bool error = false)
            {
                var result = await Request("tools/call", new { name = "snapstep_" + name, arguments });
                var isError = result.TryGetProperty("isError", out var flag) && flag.GetBoolean();
                Assert.True(error == isError, isError ? result.GetProperty("structuredContent").GetProperty("code").GetString() : name);
                return result.GetProperty("structuredContent");
            }
            T Control<T>(string name) where T : FrameworkElement => (T)studio.FindName(name);
            void Click(string name)
            {
                var button = Control<Button>(name);
                Assert.True(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Snapshot Saved() => profile.OpenTimeline().Current;
            try
            {
                var hello = await Request("initialize", new { protocolVersion = "2025-11-25",
                    capabilities = new { }, clientInfo = new { name = "synthetic", version = "1" } });
                Assert.Equal("SnapStep", hello.GetProperty("serverInfo").GetProperty("name").GetString());
                await writer.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", method = "notifications/initialized" }));
                var tools = (await Request("tools/list", new { })).GetProperty("tools");
                Assert.Equal(8, tools.GetArrayLength());
                var apply = tools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "snapstep_step_apply_edits");
                var direct = apply.GetProperty("_meta").GetProperty("snapstep/commands")[0];
                Assert.Equal("EditGuide", direct.GetProperty("permission").GetString());
                Assert.False(direct.GetProperty("requiresAuthorReview").GetBoolean());
                var suggest = tools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "snapstep_ai_propose_edits");
                var descriptor = suggest.GetProperty("_meta").GetProperty("snapstep/commands")[0];
                Assert.Equal("step.edit_text", descriptor.GetProperty("id").GetString());
                Assert.True(descriptor.GetProperty("requiresAuthorReview").GetBoolean());
                var schema = suggest.GetProperty("inputSchema").GetProperty("properties").GetProperty("edits").GetProperty("items");
                Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
                var constraints = schema.GetProperty("allOf").EnumerateArray().ToDictionary(
                    c => c.GetProperty("if").GetProperty("properties").GetProperty("field").GetProperty("const").GetString()!,
                    c => c.GetProperty("then").GetProperty("properties").GetProperty("value"));
                Assert.Equal(6, constraints.Count);
                Assert.Equal(320, constraints["instruction"].GetProperty("maxLength").GetInt32());
                Assert.Equal(75, constraints["title"].GetProperty("maxLength").GetInt32());
                Assert.Equal(600, constraints["narration"].GetProperty("maxLength").GetInt32());
                Assert.Equal("delete", constraints["deleteStep"].GetProperty("enum")[0].GetString());
                var structure = apply.GetProperty("_meta").GetProperty("snapstep/commands")[1];
                Assert.Equal("step.structure", structure.GetProperty("id").GetString());
                Assert.Equal(1, structure.GetProperty("maxItems").GetInt32());
                studio.SwitchTo(null);
                Assert.Equal("access_denied", (await Call("project_get", new { }, true)).GetProperty("code").GetString());
                session.Authorize(Grant.Propose);
                var guide = await Call("project_get", new { });
                var step = guide.GetProperty("steps").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "step-4");
                var stepId = step.GetProperty("id").GetString()!;
                var evidence = step.GetProperty("evidence").GetString()!;
                Assert.Equal(new[] { "evidence", "hidden", "id", "instruction", "narration", "placement", "seconds", "target", "title" },
                    step.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
                var malformed = await Call("ai_propose_edits", new
                {
                    expectedRevision = 1, requestId = Guid.NewGuid(),
                    edits = new[] { new { stepId, evidence, field = "title", value = 5 } }
                }, true);
                Assert.Equal("invalid_input", malformed.GetProperty("code").GetString());
                Assert.Contains("edits[0]", malformed.GetProperty("message").GetString());
                var original = Saved().Get(stepId);
                var input = Control<TextBox>("Instruction");
                var field = descriptor.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("field").GetString() == "instruction");
                Assert.Equal(input.MaxLength, field.GetProperty("maxLength").GetInt32());
                Control<TabItem>("Guided").IsSelected = true;
                const string replacement = "Choose Save to finish the training example.";
                input.Text = replacement;
                Click("SaveButton");
                var author = Saved();
                Assert.Equal(2, author.Revision);
                Assert.Equal(original with { Instruction = replacement }, author.Get(stepId));
                Assert.Equal(Origin.Author, author.History[^1].Source);
                Click("UndoButton");
                Assert.Equal(original, Saved().Get(stepId));
                Click("RedoButton");
                Assert.Equal(author.Get(stepId), Saved().Get(stepId));
                Click("UndoButton");
                var current = await Call("step_get", new { stepId });
                var request = new
                {
                    expectedRevision = current.GetProperty("revision").GetInt64(), requestId = Guid.NewGuid(),
                    edits = new[] { new { stepId, evidence, field = "instruction", value = replacement } }
                };
                input.Text = "An unsaved author draft.";
                var busy = await Call("ai_propose_edits", request, true);
                Assert.Equal("editor_busy", busy.GetProperty("code").GetString());
                Assert.Equal("An unsaved author draft.", input.Text);
                input.Text = original.Instruction;
                var response = await Request("tools/call", new { name = "snapstep_ai_propose_edits", arguments = request });
                var receipt = response.GetProperty("structuredContent");
                Assert.Equal("awaiting_author", receipt.GetProperty("state").GetString());
                Assert.Equal(3, receipt.EnumerateObject().Count());
                Assert.Equal("instruction", response.GetProperty("_meta").GetProperty("snapstep/changes")[0].GetProperty("field").GetString());
                Assert.DoesNotContain(replacement, response.GetRawText());
                Assert.Equal(original, Saved().Get(stepId));
                Assert.False(Control<Button>("RedoButton").IsEnabled);
                var tile = Assert.IsType<Border>(Assert.Single(Control<StackPanel>("Differences").Children.Cast<UIElement>()));
                var comparison = Assert.IsType<StackPanel>(tile.Child).Children.OfType<TextBlock>().Select(t => t.Text);
                Assert.Contains(original.Instruction, comparison);
                Assert.Contains(replacement, comparison);
                Click("ApplyButton");
                var applied = Saved();
                Assert.Equal(request.expectedRevision + 1, applied.Revision);
                Assert.Equal(author.Steps.ToArray(), applied.Steps.ToArray());
                Assert.Equal(Origin.Mcp, applied.History[^1].Source);
                Assert.Equal(author.History[^1].Fields, applied.History[^1].Fields);
                Assert.Equal(request.requestId, applied.History[^1].Correlation);
                Assert.False(Control<Button>("RedoButton").IsEnabled);
                Assert.Equal(receipt.GetRawText(), (await Call("ai_propose_edits", request)).GetRawText());
                Assert.Equal(applied.Revision, Saved().Revision);
                Assert.Equal(replacement, (await Call("step_get", new { stepId })).GetProperty("step").GetProperty("instruction").GetString());
                Click("UndoButton");
                Assert.Equal(original, Saved().Get(stepId));
                Click("RedoButton");
                Assert.Equal(author.Get(stepId), Saved().Get(stepId));
                Assert.DoesNotContain(replacement, JsonSerializer.Serialize(session.Audit));
                Control<TabItem>("Guided").IsSelected = true;
                input.Text = "Still editing";
                Click("RevokeButton");
                Assert.Equal(Grant.None, session.Access);
                Assert.Equal("Still editing", input.Text);
                input.Text = replacement;
                session.Authorize(Grant.Propose);
                Click("CloseProject");
                Assert.Equal(Grant.None, session.Access);
                Assert.Equal("access_denied", (await Call("project_get", new { }, true)).GetProperty("code").GetString());

                // Same client, newly opened local recording. No sample grant or request may carry over.
                var recording = Recording.Create(Enumerable.Range(1, 10).Select(i =>
                    new Observation(i, i == 2 ? Gesture.TypeText : Gesture.Click, 110, 90, 110, 90, 1200, 700, 96)).ToArray())
                    .WithFieldValues(new Dictionary<int, string> { [1] = "Private example input" });
                profile.SaveRecording(recording, []);
                studio.SwitchTo(recording.Id);
                Snapshot Local() => profile.OpenRecording(recording.Id).Editor.Current;
                Assert.Equal("access_denied", (await Call("project_get", new { }, true)).GetProperty("code").GetString());
                session.Authorize(Grant.EditGuide);
                var local = await Call("project_get", new { });
                Assert.Equal(10, local.GetProperty("steps").GetArrayLength());
                Assert.DoesNotContain("Private example input", local.GetRawText());
                Assert.DoesNotContain(recording.Id.ToString(), local.GetRawText());
                var projectId = local.GetProperty("projectId").GetString()!;
                var last = (await Call("step_get", new { stepId = "step-10" })).GetProperty("step");
                Assert.Equal("evt-0010", last.GetProperty("evidence").GetString());
                var batch = new
                {
                    projectId, expectedRevision = 1, requestId = Guid.NewGuid(),
                    edits = new[]
                    {
                        new { stepId = "step-1", evidence = "evt-0001", field = "instruction", value = replacement },
                        new { stepId = "step-10", evidence = "evt-0010", field = "targetPoint", value = "1100,620" }
                    }
                };
                Assert.Equal("invalid_input", (await Call("ai_propose_edits", request, true)).GetProperty("code").GetString());
                input.Text = "Keep the local draft";
                Assert.Equal("editor_busy", (await Call("step_apply_edits", batch, true)).GetProperty("code").GetString());
                Assert.Equal("Keep the local draft", input.Text);
                input.Text = recording.Timeline.Get("step-1").Instruction;
                var appliedDirectly = await Call("step_apply_edits", batch);
                Assert.Equal("committed", appliedDirectly.GetProperty("state").GetString());
                Assert.Equal(replacement, input.Text);
                Assert.Equal(appliedDirectly.GetRawText(), (await Call("step_apply_edits", batch)).GetRawText());
                var savedLocal = Local();
                Assert.Equal(2, savedLocal.Revision);
                Assert.Equal(Origin.Mcp, Assert.Single(savedLocal.History).Source);
                Assert.Equal(replacement, savedLocal.Get("step-1").Instruction);
                Assert.Equal(new Pixel(1100, 620), savedLocal.Get("step-10").Demo!.Target);
                Assert.Equal("Private example input", savedLocal.Get("step-2").Demo!.Input);
                Click("UndoButton");
                Assert.Equal(recording.Timeline.Steps.ToArray(), Local().Steps.ToArray());
                Click("RedoButton");
                Assert.Equal(savedLocal.Steps.ToArray(), Local().Steps.ToArray());
                var second = ProjectFolders.Create(folder.FullName, "Synthetic folder copy", recording, []);
                studio.OpenProjectFolder(second);
                Assert.Equal(Grant.None, session.Access);
                session.Authorize(Grant.EditGuide);
                Assert.Equal("access_denied", (await Call("step_apply_edits", batch, true)).GetProperty("code").GetString());
                var folderGuide = await Call("project_get", new { });
                Assert.Equal(1, folderGuide.GetProperty("revision").GetInt64());
                Assert.DoesNotContain("Synthetic folder copy", folderGuide.GetRawText());
                await Call("step_apply_edits", new
                {
                    projectId = folderGuide.GetProperty("projectId").GetString(), expectedRevision = 1,
                    requestId = Guid.NewGuid(),
                    edits = new[] { new { stepId = "step-10", evidence = "evt-0010", field = "title", value = "Folder edit" } }
                });
                Click("CloseProject");
                Assert.Equal(Grant.None, session.Access);
                using var reopened = ProjectFolders.Open(second).Store;
                Assert.Equal("Folder edit", reopened.OpenRecording(recording.Id).Editor.Current.Get("step-10").Title);
                Assert.Equal(savedLocal.Steps.ToArray(), Local().Steps.ToArray());
            }
            finally
            {
                studio.Close();
                await timeout.CancelAsync();
                try { await server.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
            }
        }
        finally { folder.Delete(true); }
    });
}
