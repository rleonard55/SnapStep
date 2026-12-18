using System.IO;
using System.Security.Cryptography;
using System.Text;
using SnapStep.Core;

namespace SnapStep.Studio;

// One cache per open guide. Cache the normal-speed MP3 so all playback speeds and
// both narrated export formats can use exactly the same recording.
internal sealed class NarrationCache(string directory, Func<EdgeVoice, string, CancellationToken, Task<byte[]>> synthesize,
    IReadOnlyDictionary<string, byte[]>? embedded = null)
{
    internal const int Limit = 3 * 1024 * 1024;
    private readonly SemaphoreSlim gate = new(1, 1);

    internal static string Key(EdgeVoice voice, string script) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"mp3-v1\0{voice.Id}\0{script}")));

    private string FileFor(EdgeVoice voice, string script) => Path.Combine(directory, Key(voice, script) + ".bin");

    // The bundled Edge companion emits constant-rate 48 kbit/s MP3. Index the
    // protected files once, then refine the estimates as clips are read or saved.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> durations = new();
    private bool indexed;
    internal static double ClipSeconds(int bytes) => bytes / 6000d;

    internal double Estimate(EdgeVoice voice, string script)
    {
        if (embedded?.TryGetValue(Key(voice, script), out var clip) == true) return ClipSeconds(clip.Length);
        if (!indexed)
        {
            indexed = true;
            try
            {
                if (Directory.Exists(directory))
                    foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.bin"))
                        if (file.Length is > 256 and <= Limit + 4096)
                            durations.TryAdd(file.FullName, ClipSeconds((int)file.Length));
            }
            catch (Exception ex) when (StorageFailure(ex)) { /* Fall back to script length. */ }
        }
        return durations.TryGetValue(FileFor(voice, script), out var seconds) ? seconds :
            Math.Max(.6, script.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length * .4);
    }

    internal static bool StorageFailure(Exception ex) => ex is IOException or CryptographicException
        or UnauthorizedAccessException or InvalidDataException;

    private static byte[]? Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length is <= 0 or > Limit + 4096) return null;
            var audio = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy(path), DataProtectionScope.CurrentUser);
            return audio.Length is > 0 and <= Limit ? audio : null;
        }
        catch (CryptographicException) { return null; } // Damaged clips can be regenerated.
    }

    private static byte[] Entropy(string path) => Convert.FromHexString(Path.GetFileNameWithoutExtension(path));

    // Only include audio matching the saved visible scripts. Copying a project must
    // never start a synthesis request or include unrelated files from the profile.
    internal Dictionary<string, byte[]> Available(EdgeVoice voice, Snapshot snapshot)
    {
        var result = new Dictionary<string, byte[]>();
        long total = 0;
        foreach (var script in snapshot.Steps.Where(s => !s.Hidden).Select(SlideNarration.Script).Distinct())
        {
            var key = Key(voice, script);
            var clip = embedded?.GetValueOrDefault(key) ?? Read(FileFor(voice, script));
            if (clip == null) continue;
            if ((total += clip.Length) > ProjectFile.AudioLimit) throw new InvalidDataException("Narration exceeds the project limit.");
            result.Add(key, clip);
        }
        return result;
    }

    internal async Task<byte[]> GetAsync(EdgeVoice voice, string script, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (embedded?.TryGetValue(Key(voice, script), out var packaged) == true) return packaged;
        var path = FileFor(voice, script);
        byte[] Track(byte[] clip)
        {
            durations[path] = ClipSeconds(clip.Length);
            return clip;
        }
        if (await Task.Run(() => Read(path), ct) is { } hit) return Track(hit);
        // Playback can read a ready clip immediately, even during background preparation.
        // On a miss, serialize companion processes and recheck after the previous writer.
        await gate.WaitAsync(ct);
        try
        {
            if (await Task.Run(() => Read(path), ct) is { } ready) return Track(ready);
            ct.ThrowIfCancellationRequested();
            var audio = await synthesize(voice, script, ct);
            if (audio.Length is 0 or > Limit) throw new InvalidDataException("Invalid narration audio size.");
            await Task.Run(() =>
            {
                var bytes = ProtectedData.Protect(audio, Entropy(path), DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(directory);
                string temp = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
                try
                {
                    File.WriteAllBytes(temp, bytes);
                    ct.ThrowIfCancellationRequested();
                    File.Move(temp, path, true);
                }
                finally { File.Delete(temp); }
            }, ct);
            return Track(audio);
        }
        finally { gate.Release(); }
    }

    internal async Task PruneAsync(EdgeVoice voice, IEnumerable<string> scripts, CancellationToken ct)
    {
        var keep = scripts.Select(s => FileFor(voice, s)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        await gate.WaitAsync(ct);
        try
        {
            await Task.Run(() =>
            {
                if (!Directory.Exists(directory)) return;
                foreach (var path in Directory.EnumerateFiles(directory, "*.bin"))
                {
                    ct.ThrowIfCancellationRequested();
                    var key = Path.GetFileNameWithoutExtension(path);
                    if (key.Length == 64 && key.All(Uri.IsHexDigit) && !keep.Contains(path)) File.Delete(path);
                }
            }, ct);
        }
        finally { gate.Release(); }
    }
}
