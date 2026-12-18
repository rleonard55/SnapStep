using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace SnapStep.Studio;

internal sealed record EdgeVoice(string Id, string Name, string Lang)
{
    public override string ToString() => $"{Name}   ·   {Lang}";
}

internal sealed class EdgeNarrator(string? supportFolder = null) : IDisposable
{
    private readonly string folder = supportFolder ?? Path.Combine(AppContext.BaseDirectory, "EdgeSpeech");
    private CancellationTokenSource? current;
    private MediaPlayer? active;
    private double speechVolume = 1;
    internal double Volume
    {
        get => speechVolume;
        set
        {
            speechVolume = Math.Clamp(value, 0, 1);
            if (active != null) active.Volume = speechVolume;
        }
    }

    internal async Task<EdgeVoice[]> LoadVoicesAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        byte[] payload = await RunAsync(new { operation = "list" }, 256 * 1024, timeout.Token);
        return NormalizeVoices(JsonSerializer.Deserialize<EdgeVoice[]>(payload));
    }

    internal static EdgeVoice[] NormalizeVoices(IEnumerable<EdgeVoice>? voices) => (voices ?? [])
        .Where(v => v != null && v.Id is { Length: > 0 and <= 110 } && v.Id.EndsWith("Neural", StringComparison.Ordinal)
            && v.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && v.Name is { Length: > 0 and <= 200 }
            && v.Lang is { Length: > 0 and <= 40 })
        .DistinctBy(v => v.Id).OrderBy(v => v.Lang).ThenBy(v => v.Name).Take(1500).ToArray();

    internal async Task<byte[]> SynthesizeAsync(EdgeVoice voice, string text, double rate, CancellationToken ct)
    {
        if (text.Length is 0 or > 900) throw new InvalidDataException("Check the length of the narration.");
        using var synthesis = CancellationTokenSource.CreateLinkedTokenSource(ct);
        synthesis.CancelAfter(TimeSpan.FromSeconds(45));
        int ratePercent = (int)Math.Round((Math.Clamp(rate, .5, 2) - 1) * 100);
        var audio = await RunAsync(new { operation = "speak", text, voice = voice.Id, rate = ratePercent },
            3 * 1024 * 1024, synthesis.Token);
        if (audio.Length == 0) throw new IOException("Speech synthesis returned no audio.");
        return audio;
    }

    internal async Task<bool> SpeakAsync(EdgeVoice voice, string text, double rate, double? volume = null,
        NarrationCache? cache = null)
    {
        if (text.Length is 0 or > 900) return false;
        Cancel();
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(115));
        current = request;
        try
        {
            var audio = cache == null ? await SynthesizeAsync(voice, text, rate, request.Token) :
                await cache.GetAsync(voice, text, request.Token);
            request.Token.ThrowIfCancellationRequested();

            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(audio);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            using var source = MediaSource.CreateFromStream(stream, "audio/mpeg");
            using var playback = new MediaPlayer { Volume = volume ?? Volume };
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            playback.MediaEnded += (_, _) => finished.TrySetResult(true);
            playback.MediaFailed += (_, _) => finished.TrySetResult(false);
            request.Token.ThrowIfCancellationRequested();
            active = playback;
            playback.Source = source;
            if (cache != null) playback.PlaybackSession.PlaybackRate = Math.Clamp(rate, .5, 2);
            playback.Play();
            return await finished.Task.WaitAsync(request.Token);
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            return false;
        }
        finally { if (current == request) { current = null; active = null; } }
    }

    private async Task<byte[]> RunAsync<T>(T request, int maxBytes, CancellationToken cancellationToken)
    {
        string python = Path.Combine(folder, "python.exe");
        string script = Path.Combine(folder, "speech.py");
        if (!File.Exists(python) || !File.Exists(script))
            throw new FileNotFoundException("The Edge Speech companion is missing.");
        var settings = new ProcessStartInfo(python) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = folder };
        settings.ArgumentList.Add("-B");
        settings.ArgumentList.Add(script);
        using var process = Process.Start(settings) ?? throw new InvalidOperationException("Could not start Edge Speech.");
        var discardErrors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
        try
        {
            byte[] encoded = JsonSerializer.SerializeToUtf8Bytes(request);
            await process.StandardInput.BaseStream.WriteAsync(encoded, cancellationToken);
            process.StandardInput.Close();
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            Stream response = process.StandardOutput.BaseStream;
            for (int read; (read = await response.ReadAsync(buffer, cancellationToken)) != 0;)
            {
                if (output.Length + read > maxBytes) throw new IOException("Speech response exceeded the size limit.");
                output.Write(buffer, 0, read);
            }
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode != 0) throw new IOException("Microsoft Edge speech is unavailable.");
            return output.ToArray();
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            { /* The companion may have exited concurrently. */ }
            try { await discardErrors.WaitAsync(TimeSpan.FromSeconds(1)); }
            catch (Exception ex) when (Unavailable(ex)) { /* The companion's diagnostic text is never displayed. */ }
        }
    }

    internal static bool Unavailable(Exception ex) => NarrationCache.StorageFailure(ex) || ex is OperationCanceledException
        or TimeoutException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException
        or InvalidOperationException or JsonException or UnauthorizedAccessException or ArgumentException;

    internal void Cancel()
    {
        active = null;
        current?.Cancel();
    }
    public void Dispose() => Cancel();
}
