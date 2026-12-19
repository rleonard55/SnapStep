using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using SnapStep.Core;

namespace SnapStep.Studio;

internal sealed record AssistantPreferences(string? ModelSlug = null, bool ReviewFirst = false,
    AssistantProvider Provider = AssistantProvider.ChatGpt, string? GeminiModel = null, string? ClaudeModel = null);
internal sealed record EdgeVoiceCatalog(DateTimeOffset FetchedAt, EdgeVoice[] Voices);
internal sealed record PlaybackVolume(int Master = 100, int Effects = 100, bool ActionSounds = true);

// The training project and recordings are independent. Images follow the session's screenshot setting.
public sealed class LocalProfile : IDisposable
{
    private readonly string directory;
    private readonly FileStream lease;

    public LocalProfile(string directory)
    {
        this.directory = directory;
        Directory.CreateDirectory(directory);
        lease = new FileStream(Path.Combine(directory, "profile.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    internal string ProjectsDirectory => Path.Combine(directory, "Projects");
    internal string UpdatesDirectory => Path.Combine(directory, "Updates");
    internal string AssistantWorkspaces => Path.Combine(directory, "AssistantClients");
    internal string NarrationDirectory(Guid? id) => Path.Combine(directory, "Narration", id?.ToString("N") ?? "sample");
    internal EdgeVoice? ReadVoice() => Read<EdgeVoice>("edge-voice", 4096);
    internal void SaveVoice(EdgeVoice voice) => Save("edge-voice", voice);
    internal EdgeVoiceCatalog? ReadVoiceCatalog() => Read<EdgeVoiceCatalog>("edge-voice-catalog", 512 * 1024);
    internal void SaveVoiceCatalog(EdgeVoiceCatalog catalog) => Save("edge-voice-catalog", catalog);
    internal string? ReadTranscript(Guid id) => Read<string>($"transcript-{id:N}");
    internal void SaveTranscript(Guid id, string? text) => Save($"transcript-{id:N}", text ?? "");
    private static string MusicKey(Guid? id) => "music-" + (id?.ToString("N") ?? "sample");
    internal MusicSelection ReadMusic(Guid? id) => Read<MusicSelection>(MusicKey(id), 4096) ?? MusicSelection.Default;
    internal void SaveMusic(Guid? id, MusicSelection selection) => Save(MusicKey(id), selection);
    internal PlaybackVolume ReadPlaybackVolume()
    {
        var volume = Read<PlaybackVolume>("playback-volume", 4096) ?? new PlaybackVolume();
        return volume with { Master = Math.Clamp(volume.Master, 0, 100), Effects = Math.Clamp(volume.Effects, 0, 100) };
    }
    internal void SavePlaybackVolume(PlaybackVolume volume) => Save("playback-volume", volume);
    internal string FolderName => new DirectoryInfo(directory).Name;
    internal bool IsFolder(string path) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), StringComparison.OrdinalIgnoreCase);

    public Registration Account()
    {
        if (Read<Registration>("registration") is { } account) return account;
        var registration = new Registration();
        SaveAccount(registration);
        return registration;
    }

    public void SaveAccount(Registration registration) => Save("registration", registration);

    // Keep preferences independent of the versioned registration and of the open project.
    internal AssistantPreferences LoadAssistantPreferences() =>
        Read<AssistantPreferences>("assistant-preferences", 4096) ?? new();

    internal void SaveAssistantPreferences(AssistantPreferences preferences) =>
        Save("assistant-preferences", preferences);

    internal RecordingPreferences? ReadRecordingPreferences() => Read<RecordingPreferences>("recording-preferences", 4096);
    internal void SaveRecordingPreferences(RecordingPreferences preferences) => Save("recording-preferences", preferences);

    public Timeline OpenTimeline()
    {
        var snapshot = Read<Snapshot>("sample", version: 2) ?? Read<Snapshot>("sample") ?? Snapshot.Sample();
        if (snapshot.Revision < 1 || !snapshot.MatchesTrainingSample() ||
            snapshot.Steps.Any(s => s.Seconds is < 1 or > 120) || snapshot.Steps.All(s => s.Hidden))
            throw new InvalidDataException("Invalid training project.");
        foreach (var step in snapshot.Steps)
        {
            step.Demo?.Validate(804, 510);
            step.Visual?.Validate();
            step.Question?.Validate();
        }
        return new Timeline(snapshot, next =>
        {
            bool layered = next.CustomSteps || next.Steps.Any(s => s.Demo != null || s.Visual != null || s.Question != null) ||
                File.Exists(Path.Combine(directory, "sample.v2.bin"));
            Save("sample", next, layered ? 2 : 1);
        });
    }

    public IEnumerable<Guid> Recordings() => FindRecordings(directory).OrderByDescending(id =>
        Enumerable.Range(1, 3).Max(v => File.GetCreationTimeUtc(Path.Combine(directory, $"tutorial-{id:N}.v{v}.bin"))));

    internal static IEnumerable<Guid> FindRecordings(string directory)
    {
        var known = new HashSet<Guid>();
        foreach (var file in Directory.EnumerateFiles(directory, "tutorial-*.v?.bin"))
        {
            var name = Path.GetFileName(file);
            if (name.Length == 48 && name[43] is '1' or '2' or '3' && Guid.TryParseExact(name.AsSpan(9, 32), "N", out var id)
                && known.Add(id)) yield return id;
        }
    }

    public void SaveRecording(Recording recording, Dictionary<int, byte[]> screenshots)
    {
        recording.Validate(recording.Id);
        ValidateImages(recording, screenshots);
        var key = recording.Id.ToString("N");
        if (File.Exists(Path.Combine(directory, $"tutorial-{key}.v1.bin")) ||
            File.Exists(Path.Combine(directory, $"tutorial-{key}.v2.bin")) ||
            File.Exists(Path.Combine(directory, $"tutorial-{key}.v3.bin")))
            throw new IOException("Recording already exists.");
        if (screenshots.Count > 0) Save("images-" + key, screenshots);
        try { Save("tutorial-" + key, recording, recording.HasResult ? 3 : 2); }
        catch
        {
            if (screenshots.Count > 0) File.Delete(Path.Combine(directory, $"images-{key}.v1.bin"));
            throw;
        }
    }

    public Recording ReadRecording(Guid id)
    {
        var data = Read<Recording>($"tutorial-{id:N}", 8_388_608, 3)
            ?? Read<Recording>($"tutorial-{id:N}", 8_388_608, 2)
            ?? Read<Recording>($"tutorial-{id:N}", 2_097_152) ?? throw new InvalidDataException();
        data.Validate(id);
        foreach (var photo in data.Timeline.Steps.Select(s => s.Design?.Photo).OfType<string>().Distinct())
            _ = TitlePhoto.Read(photo);
        return data;
    }

    public (Recording Recording, Timeline Editor, Dictionary<int, byte[]> Images) OpenRecording(Guid id)
    {
        var recording = ReadRecording(id);
        var frames = Read<Dictionary<int, byte[]>>($"images-{id:N}", 24_000_000) ?? [];
        ValidateImages(recording, frames);
        var editor = new Timeline(recording, updated =>
        {
            var next = recording with { Timeline = updated };
            next.Validate(id);
            Save($"tutorial-{id:N}", next, next.HasResult ? 3 : 2);
        });
        return (recording, editor, frames);
    }

    internal static void ValidateImages(Recording recording, Dictionary<int, byte[]> images)
    {
        if (recording.HasResult && !images.ContainsKey(recording.Events.Length - 1) ||
            recording.Retakes?.Any(pair => pair.Value.Gesture == Gesture.Result && !images.ContainsKey(pair.Key)) == true ||
            images.Any(pair => pair.Key < 0 || pair.Key >= recording.Events.Length && recording.Retakes?.ContainsKey(pair.Key) != true ||
                pair.Value is null or { Length: < 4 or > 750_000 } || pair.Value[0] != 0xff || pair.Value[1] != 0xd8)
            || images.Where(pair => pair.Key < recording.Events.Length).Sum(pair => pair.Value.Length) > 16_000_000
            || images.Where(pair => pair.Key >= recording.Events.Length).Sum(pair => pair.Value.Length) > 16_000_000)
            throw new InvalidDataException("Invalid recording images.");
    }

    private T? Read<T>(string name, int limit = 256 * 1024, int version = 1) where T : class
    {
        string path = Path.Combine(directory, $"{name}.v{version}.bin");
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > limit) throw new InvalidDataException();
        var raw = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<T>(raw, Contract.Json) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    private void Save<T>(string name, T content, int version = 1)
    {
        string path = Path.Combine(directory, $"{name}.v{version}.bin");
        var raw = JsonSerializer.SerializeToUtf8Bytes(content, Contract.Json);
        try
        {
            var encrypted = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
            if (version >= 2 && encrypted.Length > (name == "sample" ? 256 * 1024 : 8_388_608))
                throw new StudioException("size_limit", "The updated slide data exceeds the local project size limit.");
            var temp = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(encrypted);
                    file.Flush(true);
                }
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    public void Dispose() => lease.Dispose();
}
