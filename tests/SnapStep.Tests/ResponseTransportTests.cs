using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using SnapStep.Core;

namespace SnapStep.Tests;

public class ResponseTransportTests
{
    private static string Edits() => JsonSerializer.Serialize(new Suggestion("Clarity",
        [new("step-4", "evt-0004", "instruction", "Select Save.")]), Contract.Json);

    private static string Envelope(string status = "completed") => JsonSerializer.Serialize(new
    {
        @object = "response", status, error = (string?)null, incomplete_details = (object?)null,
        output = new[] { new { type = "message", role = "assistant", status,
            content = new[] { new { type = "output_text", text = Edits() } } } }
    });

    private static async Task<Suggestion> Send(string body, string? mime, HttpStatusCode status = HttpStatusCode.OK,
        bool split = false, bool unknownLength = false)
    {
        int calls = 0;
        using var http = new HttpClient(new SimulatedHttp((request, _) =>
        {
            calls++;
            Assert.Equal("text/event-stream", Assert.Single(request.Headers.Accept).MediaType);
            Assert.Equal("application/json", request.Content!.Headers.ContentType!.ToString());
            Assert.True(request.Content.Headers.ContentLength > 0);
            var bytes = Encoding.UTF8.GetBytes(body);
            HttpContent content = split ? new StreamContent(new SmallReads(bytes)) : new ByteArrayContent(bytes);
            if (unknownLength) content.Headers.ContentLength = null;
            if (mime != null) content.Headers.TryAddWithoutValidation("Content-Type", mime);
            return Task.FromResult(new HttpResponseMessage(status) { Content = content });
        }));
        var preview = RequestPreview.Create(Snapshot.Sample(), "step-4", true, "test", "Clean up all of the instructions");
        try { return await new Assistant(http).SendApprovedAsync(preview, 1, Guid.NewGuid().ToString("N"), default); }
        finally { Assert.Equal(1, calls); }
    }

    private sealed class SmallReads(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], ct);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("application/octet-stream")]
    [InlineData("text/plain; charset=utf-8")]
    [InlineData(null)]
    public async Task HeaderDoesNotOverrideValidEventFraming(string? mime)
    {
        var response = "\ufeff \r\n: keepalive\r\n\r\nevent: response.completed\r\ndata: {\"type\":\"response.completed\",\"response\":" +
            Envelope() + "}\r\n\r\n";
        var answer = await Send(response, mime, split: true);
        Assert.Equal("Select Save.", Assert.Single(answer.Edits).Value);
    }

    [Fact]
    public async Task HandlesSseEventNameWithNoRedundantType()
    {
        var result = await Send("event: response.completed\ndata: {\"response\":" + Envelope() + "}\n\n", null);
        Assert.Single(result.Edits);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("text/plain")]
    [InlineData("text/event-stream")]
    [InlineData(null)]
    public async Task CompletedResponseObjectUsesTheSameChecks(string? mime)
    {
        Assert.Single((await Send(Envelope(), mime)).Edits);
        var error = await Assert.ThrowsAsync<StudioException>(() => Send(Envelope().Replace("evt-0004", "evt-0003"), mime));
        Assert.Equal("event_mismatch", error.Code);
    }

    [Fact]
    public async Task ReadsJsonEventSequence()
    {
        var result = await Send("{\"type\":\"response.created\"}\r\n{\"type\":\"response.completed\",\"response\":" +
            Envelope() + "}\n", "application/x-ndjson", split: true);
        Assert.Equal("step-4", Assert.Single(result.Edits).StepId);
    }

    [Fact]
    public async Task MissingHeadersStillEnforceDecodedLimitIncludingPrefix()
    {
        var body = "\ufeff " + Envelope();
        var exact = body + new string(' ', 1_048_576 - Encoding.UTF8.GetByteCount(body));
        Assert.Single((await Send(exact, null, unknownLength: true)).Edits);
        var error = await Assert.ThrowsAsync<StudioException>(() => Send(exact + " ", null, unknownLength: true));
        Assert.Equal("response_limit", error.Code);
    }

    [Fact]
    public async Task MissingContentTypeDoesNotMakeAnUnfinishedStreamReviewable()
    {
        var data = "data: " + JsonSerializer.Serialize(new { type = "response.output_text.done", text = Edits() })
            + "\n\ndata: [DONE]\n\n";
        var error = await Assert.ThrowsAsync<StudioException>(() => Send(data, null, split: true));
        Assert.Equal("stream_cut_short", error.Code);
    }

    [Theory]
    [InlineData("no_terminal", "stream_cut_short")]
    [InlineData("raw", "edit_format")]
    [InlineData("incomplete", "stream_cut_short")]
    [InlineData("empty", "empty_body")]
    [InlineData("html", "web_page")]
    [InlineData("detail", "provider_failed")]
    [InlineData("unknown", "unknown_body")]
    [InlineData("extra", "multiple_results")]
    public async Task InvalidRepliesDoNotLeakTheBody(string kind, string expected)
    {
        string body = kind switch
        {
            "no_terminal" => "{\"type\":\"response.output_text.done\",\"text\":\"DO_NOT_SHOW\"}",
            "raw" => Edits(),
            "incomplete" => Envelope("incomplete"),
            "empty" => "",
            "html" => "<html>DO_NOT_SHOW</html>",
            "detail" => "{\"detail\":\"DO_NOT_SHOW\"}",
            "extra" => Envelope() + "\n" + Envelope(),
            _ => "DO_NOT_SHOW"
        };
        var error = await Assert.ThrowsAsync<StudioException>(() => Send(body, "application/json"));
        Assert.Equal(expected, error.Code);
        Assert.DoesNotContain("DO_NOT_SHOW", error.Message);
    }

    [Theory]
    [InlineData(200, "subscription_sharing_usage_limit_exceeded", "limited")]
    [InlineData(503, "subscription_sharing_usage_unavailable", "plan_unavailable")]
    [InlineData(400, "subscription_sharing_unsupported_capability", "unsupported_request")]
    [InlineData(403, "subscription_sharing_user_not_eligible", "plan_ineligible")]
    public async Task MapsPlanErrorsWithoutEchoingDetails(int status, string code, string expected)
    {
        var data = JsonSerializer.Serialize(new { error = new { code, message = "DO_NOT_SHOW" } });
        var error = await Assert.ThrowsAsync<StudioException>(() => Send(data, "application/json", (HttpStatusCode)status));
        Assert.Equal(expected, error.Code);
        Assert.DoesNotContain("DO_NOT_SHOW", error.Message);
    }
}
