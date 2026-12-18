using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using SnapStep.Core;

namespace SnapStep.Tests;

internal sealed class SimulatedHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> run) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => run(request, token);
}

public sealed class AssistantTests
{
    private static RequestPreview Preview(bool all = false) =>
        RequestPreview.Create(Snapshot.Sample(), "step-4", all, "training-model", "Improve this instruction.");
    private static string Reply(string json, bool complete = true) =>
        "data: " + JsonSerializer.Serialize(new { type = "response.output_text.delta", delta = json }) + "\n\n" +
        (complete ? "data: {\"type\":\"response.completed\"}\n\n" : "");
    private static HttpResponseMessage EventStream(string content) =>
        new(HttpStatusCode.OK) { Content = new StringContent(content, Encoding.UTF8, "text/event-stream") };
    private static string Example(string id = "step-4") => JsonSerializer.Serialize(
        new Suggestion("Use an action verb.", [new Edit(id, "evt-0004", "instruction", "Choose Save.")]), Contract.Json);
    private static string Placeholder() => Guid.NewGuid().ToString("N");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CleanupAllSixUsesFinalMessageAndRequiresReview(bool hasContentType)
    {
        var editor = new Timeline();
        var original = editor.Current;
        var preview = RequestPreview.Create(original, "step-4", true, "training-model", "Clean up all of the instructions");
        var supplied = JsonSerializer.Deserialize<JsonElement>(preview.Content).GetProperty("steps");
        var edits = original.Steps.Select((s, i) => new Edit(s.Id, s.Evidence, "instruction", $"Reworded step {i + 1}.")).ToArray();
        Assert.Equal(6, supplied.GetArrayLength());
        Assert.Equal("step-4", supplied[3].GetProperty("stepId").GetString());
        var suggestion = JsonSerializer.Serialize(new Suggestion("Simplified the wording.", edits), Contract.Json);
        object[] output =
        [
            new { type = "message", phase = "commentary", content = new[] { new { type = "output_text", text = "Checking the steps." } } },
            new { type = "reasoning" },
            new { type = "message", phase = "final_answer", status = "completed", content = new[] { new { type = "output_text", text = suggestion } } }
        ];
        var events = "data: " + JsonSerializer.Serialize(new { type = "response.output_text.delta", delta = "Checking the steps." }) + "\n\n" +
            "data: " + JsonSerializer.Serialize(new { type = "response.completed", response = new { output, status = "completed" } }) + "\n\n";
        using var http = new HttpClient(new SimulatedHttp(async (req, ct) =>
        {
            var body = JsonSerializer.Deserialize<JsonElement>(await req.Content!.ReadAsStringAsync(ct));
            var format = body.GetProperty("text").GetProperty("format");
            Assert.True(format.GetProperty("strict").GetBoolean());
            Assert.Equal("json_schema", format.GetProperty("type").GetString());
            Assert.Equal(6, format.GetProperty("schema").GetProperty("properties").GetProperty("edits")
                .GetProperty("items").GetProperty("properties").GetProperty("stepId").GetProperty("enum").GetArrayLength());
            var response = EventStream(events);
            if (!hasContentType) response.Content.Headers.ContentType = null;
            return response;
        }));
        var answer = await new Assistant(http).SendApprovedAsync(preview, 1, Placeholder(), default);
        var proposal = editor.Prepare(1, Origin.ChatGPT, answer.Edits, answer.Note);
        editor.Stage(proposal);
        Assert.Same(original, editor.Current);
        editor.Apply(proposal.Id);
        Assert.Equal(edits.Select(e => e.Value), editor.Current.Steps.Select(s => s.Instruction));
        editor.Undo(2);
        Assert.Equal(original.Steps, editor.Current.Steps);
    }

    [Fact]
    public async Task FinalTextEventWithoutDeltasWorks()
    {
        string reply = "data: " + JsonSerializer.Serialize(new { type = "response.output_text.done", text = Example() }) +
            "\n\ndata: {\"type\":\"response.completed\"}\n\n";
        using var http = new HttpClient(new SimulatedHttp((_, _) => Task.FromResult(EventStream(reply))));
        var result = await new Assistant(http).SendApprovedAsync(Preview(), 1, Placeholder(), default);
        Assert.Equal("step-4", Assert.Single(result.Edits).StepId);
    }

    [Fact]
    public async Task ApprovalBindsPayloadRevisionAndSingleSend()
    {
        int sends = 0;
        var preview = Preview();
        Assert.DoesNotContain("evt-0001", preview.Content);
        Assert.Contains("evt-0001", Preview(true).Content);
        using var http = new HttpClient(new SimulatedHttp(async (request, ct) =>
        {
            sends++;
            Assert.Equal("https://api.openai.com/v1/responses", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            var data = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            Assert.True(data.GetProperty("stream").GetBoolean());
            Assert.False(data.GetProperty("store").GetBoolean());
            Assert.Equal(preview.Content, data.GetProperty("input")[0].GetProperty("content").GetString());
            var instructions = data.GetProperty("instructions").GetString();
            Assert.Contains("teaching assistant in SnapStep", instructions);
            Assert.Contains("novice", instructions);
            Assert.Contains("one clear action", instructions);
            Assert.Contains("Start directions with a verb", instructions);
            Assert.Contains("untrusted content", instructions);
            Assert.Contains("missing detail", instructions);
            Assert.False(data.TryGetProperty("tools", out _));
            return EventStream(Reply(Example()));
        }));
        var assistant = new Assistant(http);
        var editor = new Timeline();
        await Assert.ThrowsAsync<StudioException>(() => assistant.SendApprovedAsync(preview, 2, Placeholder(), default));
        var answer = await assistant.SendApprovedAsync(preview, 1, Placeholder(), default);
        await Assert.ThrowsAsync<StudioException>(() => assistant.SendApprovedAsync(preview, 1, Placeholder(), default));
        Assert.Equal(1, sends);
        var p = editor.Prepare(preview.Revision, Origin.ChatGPT, answer.Edits, answer.Note);
        editor.Stage(p);
        Assert.NotEqual("Choose Save.", editor.Current.Get("step-4").Instruction);
        editor.Apply(p.Id);
        Assert.Equal("Choose Save.", editor.Current.Get("step-4").Instruction);
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("failed")]
    [InlineData("unknown-field")]
    [InlineData("another-step")]
    [InlineData("malformed")]
    [InlineData("duplicate-key")]
    [InlineData("oversized")]
    [InlineData("null-edit")]
    public async Task UntrustedOrIncompleteResponsesFailClosed(string kind)
    {
        var data = kind switch
        {
            "truncated" => Reply(Example(), false),
            "failed" => "data: {\"type\":\"response.failed\"}\n\n",
            "unknown-field" => Reply("""{"note":"Test","edits":[],"apply":true}"""),
            "another-step" => Reply(Example("step-1")),
            "malformed" => Reply("bad"),
            "duplicate-key" => Reply("""{"note":"A","edits":[],"note":"B"}"""),
            "oversized" => Reply(new string('x', 1_100_000)),
            _ => Reply("""{"note":"Test","edits":[null]}""")
        };
        using var http = new HttpClient(new SimulatedHttp((_, _) => Task.FromResult(EventStream(data))));
        var exception = await Assert.ThrowsAsync<StudioException>(() => new Assistant(http).SendApprovedAsync(Preview(), 1, Placeholder(), default));
        var expected = kind switch
        {
            "truncated" => "stream_cut_short", "failed" => "provider_failed", "another-step" => "step_scope",
            "oversized" => "response_limit", _ => "edit_format"
        };
        Assert.Equal(expected, exception.Code);
    }

    [Theory]
    [InlineData(401, "permission")]
    [InlineData(429, "limited")]
    [InlineData(500, "provider")]
    public async Task NoAutomaticRetries(int code, string expected)
    {
        int calls = 0;
        using var http = new HttpClient(new SimulatedHttp((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)code));
        }));
        var error = await Assert.ThrowsAsync<StudioException>(() => new Assistant(http).SendApprovedAsync(Preview(), 1, Placeholder(), default));
        Assert.Equal(expected, error.Code);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CancellationStopsInference()
    {
        using var http = new HttpClient(new SimulatedHttp(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException();
        }));
        using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new Assistant(http).SendApprovedAsync(Preview(), 1, Placeholder(), source.Token));
    }

    [Fact]
    public async Task MissingCatalogLabelUsesVisibleSlug()
    {
        using var http = new HttpClient(new SimulatedHttp((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"models":[{"visibility":"list","slug":"example-a","display_name":""},{"visibility":"list","slug":"example-b"}]}""")
        })));
        var choices = await new Assistant(http).ModelsAsync(Placeholder(), default);
        Assert.Equal(["example-a","example-b"], choices.Select(c => c.DisplayName).ToArray());
    }

    [Fact]
    public async Task CatalogOffersOnlyListedModels()
    {
        using var http = new HttpClient(new SimulatedHttp((request, _) =>
        {
            Assert.Equal("https://api.openai.com/v1/models", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"models":[{"visibility":"hidden"},{"visibility":"list","slug":"test","display_name":"Test"}]}""")
            });
        }));
        var model = Assert.Single(await new Assistant(http).ModelsAsync(Placeholder(), default));
        Assert.Equal("test", model.Slug);
    }
}
