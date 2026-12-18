using System.Net.ServerSentEvents;
using System.Text.Json;

namespace SnapStep.Core;

// A gateway can preserve a Responses stream but replace its media type. Inspect framing,
// then require completion and the same edit checks for every accepted representation.
internal static class ResponseTransport
{
    private const int ByteLimit = 1_048_576;
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false, MaxDepth = 32 };

    public static async Task<Suggestion> ReadAsync(HttpResponseMessage response, Step[] selected, CancellationToken ct)
    {
        var body = response.Content;
        var media = body.Headers.ContentType?.MediaType?.ToLowerInvariant() switch
        {
            null => "no media type", "text/event-stream" => "event stream", "text/html" => "HTML",
            "application/json" => "JSON", "text/plain" => "plain text", "application/octet-stream" => "binary",
            "application/x-ndjson" => "NDJSON", _ => "other"
        };
        string framing = "empty";
        try
        {
            if (body.Headers.ContentLength > ByteLimit) throw EditResponse.TooLarge();
            await using var source = await body.ReadAsStreamAsync(ct);
            var prefix = new byte[2048];
            int length = 0, first = 0;
            while (length < prefix.Length)
            {
                int n = await source.ReadAsync(prefix.AsMemory(length), ct);
                if (n == 0) break;
                length += n;
                if (prefix[0] == 0xef && length < 3) continue;
                if (first == 0 && prefix.AsSpan(0, length).StartsWith("\uFEFF"u8)) first = 3;
                while (first < length && prefix[first] is 9 or 10 or 13 or 32) first++;
                if (first < length) break;
            }
            ct.ThrowIfCancellationRequested();
            if (first >= length)
                throw new StudioException("empty_body", "The service returned no answer. Check the connection before retrying.");

            await using var stream = new BoundedStream(source, prefix.AsMemory(first, length - first), ByteLimit - length);
            var reader = new EditResponse();
            switch ((char)prefix[first])
            {
                case 'd': case 'e': case 'i': case 'r': case ':':
                    framing = "SSE";
                    await foreach (var item in SseParser.Create(stream).EnumerateAsync(ct))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (string.IsNullOrWhiteSpace(item.Data)) continue;
                        if (item.Data == "[DONE]") break;
                        using var json = JsonDocument.Parse(item.Data, Strict);
                        if (reader.Read(json.RootElement, item.EventType)) return reader.Finish(selected);
                    }
                    throw EditResponse.Interrupted();
                case '{':
                    framing = "JSON";
                    bool done = false;
                    await foreach (var item in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(
                        stream, topLevelValues: true, options: Contract.Json, cancellationToken: ct))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (done) throw new StudioException("multiple_results", "The service returned additional data after completion.");
                        done = reader.Read(item);
                    }
                    ct.ThrowIfCancellationRequested();
                    if (!done) throw EditResponse.Interrupted();
                    return reader.Finish(selected);
                case '<':
                    throw new StudioException("web_page", "A web page replaced the ChatGPT response. Check network or proxy access to api.openai.com.");
                default:
                    throw new StudioException("unknown_body", "The response did not contain ChatGPT events or a JSON result. Check network access.");
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        { throw EditResponse.Interrupted(); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw new StudioException("stream_format", $"Could not validate the response ({media}, {framing}). Your draft is unchanged."); }
        catch (StudioException e) when (e.Code is "web_page" or "unknown_body" or "empty_body" or "stream_cut_short" or "provider_failed")
        { throw new StudioException(e.Code, $"{e.Message} (HTTP {(int)response.StatusCode}, {media}, {framing})"); }
    }

    // Only recognized error codes affect recovery. Never copy remote messages, URLs or raw bodies into the UI.
    public static async Task CheckErrorAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength is 0 or > 16384) return;
        try
        {
            await using var source = await content.ReadAsStreamAsync(ct);
            await using var stream = new BoundedStream(source, default, 16384);
            using var error = await JsonDocument.ParseAsync(stream, Strict, ct);
            if (ProviderError(error.RootElement) is { } failure) throw failure;
        }
        catch (Exception e) when (e is JsonException or IOException or HttpRequestException ||
            e is StudioException { Code: "response_limit" })
        { /* Use the HTTP status when an error body is absent, unreadable or too large. */ }
    }

    public static StudioException? ProviderError(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        if (item.TryGetProperty("response", out var nested) && nested.ValueKind == JsonValueKind.Object)
            item = nested;
        if (item.TryGetProperty("error", out var inner) && inner.ValueKind == JsonValueKind.Object) item = inner;
        if (!item.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String) return null;
        return code.GetString() switch
        {
            "subscription_sharing_usage_limit_exceeded" or "rate_limit_exceeded" or "insufficient_quota" =>
                new("limited", "The usage limit was reached. Choose Manage usage before trying again."),
            "subscription_sharing_user_not_eligible" => new("plan_ineligible", "This account or workspace does not allow ChatGPT plan usage."),
            "subscription_sharing_usage_unavailable" or "subscription_sharing_user_unavailable" =>
                new("plan_unavailable", "ChatGPT could not check plan availability. Keep your session and try later."),
            "subscription_sharing_unsupported_capability" or "unsupported_parameter" =>
                new("unsupported_request", "The selected model or plan does not support this edit format. Choose another model."),
            "subscription_sharing_invalid_user" or "invalid_token" => new("permission", "ChatGPT could not verify your session. Reconnect your account."),
            "model_not_found" => new("model_unavailable", "The selected model is unavailable. Choose another model."),
            _ => null
        };
    }

    // Replay just the inspected prefix and cap decompressed bytes before either parser can buffer an oversized event.
    private sealed class BoundedStream(Stream inner, ReadOnlyMemory<byte> prefix, int remaining) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!prefix.IsEmpty)
            {
                int count = Math.Min(buffer.Length, prefix.Length);
                prefix[..count].CopyTo(buffer);
                prefix = prefix[count..];
                return count;
            }
            int n = await inner.ReadAsync(buffer[..Math.Min(buffer.Length, remaining + 1)], cancellationToken);
            if ((remaining -= n) < 0) throw EditResponse.TooLarge();
            return n;
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
