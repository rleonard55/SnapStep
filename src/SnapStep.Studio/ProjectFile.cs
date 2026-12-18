using System.Collections.Immutable;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;
using SnapStep.Core;

namespace SnapStep.Studio;

// A project contains editable source material. Never zip a directory or extract
// archive-provided paths. The manifest names only event indices and clip hashes.
internal sealed class ProjectFile : IDisposable
{
    internal const string Extension = ".snapstep";
    internal const int AudioLimit = 64 * 1024 * 1024;
    private const int ManifestLimit = 8 * 1024 * 1024;
    private const int FileLimit = 106 * 1024 * 1024;
    private sealed record Manifest(int Version, Recording Recording, MusicSelection Music, EdgeVoice Voice,
        int[] Images, string[] Audio)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Transcript { get; init; }
    }

    internal string FilePath { get; private set; }
    internal Recording Recording { get; private set; }
    internal Timeline Editor { get; }
    internal Dictionary<int, byte[]> Images { get; private set; }
    internal MusicSelection Music { get; private set; }
    internal EdgeVoice Voice { get; private set; }
    internal string? Transcript { get; private set; }
    internal IReadOnlyDictionary<string, byte[]> Audio { get; private set; }
    private FileStream? lease;
    private byte[]? retryDigest;
    private readonly Dictionary<int, byte[]> originalImages;
    private readonly Dictionary<int, (Observation Frame, byte[]? Image)> captureHistory;
    private int nextEvidence;

    private ProjectFile(string path, Recording recording, Dictionary<int, byte[]> images, MusicSelection music,
        EdgeVoice voice, IReadOnlyDictionary<string, byte[]> audio)
    {
        FilePath = path;
        Recording = recording;
        Images = images;
        originalImages = images.Where(pair => pair.Key < recording.Events.Length).ToDictionary();
        captureHistory = recording.Retakes?.ToDictionary(pair => pair.Key,
            pair => (pair.Value, images.GetValueOrDefault(pair.Key))) ?? [];
        nextEvidence = captureHistory.Count == 0 ? recording.Events.Length : captureHistory.Keys.Max() + 1;
        Music = music;
        Voice = voice;
        Audio = audio;
        Editor = new Timeline(recording, SaveTimeline, () => Recording);
    }

    internal static string NewPath(string parent, string name)
    {
        string path = NamedPath(parent, name);
        if (Path.Exists(path)) throw new IOException("That project already exists.");
        return path;
    }

    private static string NamedPath(string parent, string name)
    {
        if (name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) name = name[..^Extension.Length];
        return ProjectFolders.CheckedPath(parent, name) + Extension;
    }

    private static string CheckPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a local .snapstep file.");
        path = Path.GetFullPath(path);
        ProjectFolders.CheckedPath(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
        if (Path.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Linked project files are unsupported.");
        return path;
    }

    private static string ImageName(int index) => FormattableString.Invariant($"images/{index:D4}.jpg");
    private static string AudioName(string key) => $"audio/{key}.mp3";
    private static HashSet<string> Keys(Recording recording, EdgeVoice voice) => recording.Timeline.Steps
        .Where(step => !step.Hidden).Select(step => NarrationCache.Key(voice, SlideNarration.Script(step))).ToHashSet();

    private static void Validate(Recording recording, MusicSelection music, EdgeVoice voice)
    {
        var snapshot = recording.Timeline;
        if (recording.Id == Guid.Empty || snapshot.Revision == long.MaxValue || snapshot.History.IsDefault ||
            snapshot.History.Length > 50 || snapshot.History.Any(h => h == null || !Enum.IsDefined(h.Source) ||
                h.Revision < 1 || h.Revision > snapshot.Revision || h.Model?.Length > 120 || h.Fields.Length > 2048) ||
            !MusicSelection.Tracks.Contains(music.Track) || music.Level is < 1 or > 100 ||
            music.SpeechLevel is < 1 or > 100 ||
            music.ResumeTrack != null && !MusicSelection.Tracks.Contains(music.ResumeTrack) ||
            voice.Id.Length is < 7 or > 106 || !voice.Id.EndsWith("Neural", StringComparison.Ordinal) ||
            !voice.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new InvalidDataException("Invalid project settings.");
        Contract.Clean(voice.Name, 200);
        Contract.Clean(voice.Lang, 40);
        recording.Validate(recording.Id);
        foreach (var step in snapshot.Steps)
        {
            Contract.Clean(step.Title, EditStepText.Describe(TextPart.Title).Limit);
            Contract.Clean(step.Instruction, EditStepText.Describe(TextPart.Instruction).Limit);
            Contract.Clean(step.Narration, EditStepText.Describe(TextPart.Narration).Limit, true);
            if (step.Placement is not ("left" or "above" or "below")) throw new InvalidDataException();
        }
        foreach (var photo in snapshot.Steps.Select(s => s.Design?.Photo).OfType<string>().Distinct())
            _ = TitlePhoto.Read(photo);
    }

    private static void ValidateImages(Recording recording, Dictionary<int, byte[]> images)
    {
        LocalProfile.ValidateImages(recording, images);
        foreach (var bytes in images.Values)
        {
            using var input = new MemoryStream(bytes, false);
            var jpeg = new JpegBitmapDecoder(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (jpeg.Frames.Count != 1 || jpeg.Frames[0].PixelWidth is < 1 or > 1920 ||
                jpeg.Frames[0].PixelHeight is < 1 or > 1080) throw new InvalidDataException("Invalid screenshot.");
            _ = new CachedBitmap(jpeg.Frames[0], BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }
    }

    internal static ProjectFile Open(string path)
    {
        path = CheckPath(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
        try
        {
            if (stream.Length is 0 or > FileLimit) throw new InvalidDataException();
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.Entries.Count > PointerRecorder.MaxActions + 2 + 2 * Timeline.MaxSteps) throw new InvalidDataException();
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in zip.Entries)
                if (!entries.TryAdd(entry.FullName, entry)) throw new InvalidDataException("Duplicate project entry.");

            byte[] Read(string name, int limit)
            {
                if (!entries.Remove(name, out var entry) || entry.Length < 1 || entry.Length > limit)
                    throw new InvalidDataException("Missing or oversized project entry.");
                using var input = entry.Open();
                byte[] bytes = new byte[(int)entry.Length];
                input.ReadExactly(bytes);
                if (input.ReadByte() != -1) throw new InvalidDataException();
                return bytes;
            }

            var manifest = JsonSerializer.Deserialize<Manifest>(Read("project.json", ManifestLimit), Contract.Json)
                ?? throw new InvalidDataException();
            if (manifest.Version != 1 || manifest.Images.Length > PointerRecorder.MaxActions + 1 + Timeline.MaxSteps ||
                manifest.Audio.Length > Timeline.MaxSteps) throw new InvalidDataException("Unsupported project manifest.");
            var recording = manifest.Recording;
            Validate(recording, manifest.Music, manifest.Voice);
            var images = new Dictionary<int, byte[]>();
            int remaining = 16_000_000, retakeRemaining = 16_000_000;
            foreach (int index in manifest.Images)
            {
                ref int budget = ref (index < recording.Events.Length ? ref remaining : ref retakeRemaining);
                byte[] bytes = Read(ImageName(index), Math.Min(budget, 750_000));
                budget -= bytes.Length;
                images.Add(index, bytes);
            }
            ValidateImages(recording, images);
            var audio = new Dictionary<string, byte[]>();
            var keys = Keys(recording, manifest.Voice);
            remaining = AudioLimit;
            foreach (string key in manifest.Audio)
            {
                if (!keys.Remove(key)) throw new InvalidDataException("Unexpected narration.");
                byte[] bytes = Read(AudioName(key), Math.Min(remaining, NarrationCache.Limit));
                remaining -= bytes.Length;
                audio.Add(key, bytes);
            }
            if (entries.Count != 0) throw new InvalidDataException("Unexpected project entry.");
            return new ProjectFile(path, recording, images, manifest.Music, manifest.Voice, audio)
            {
                lease = stream,
                Transcript = manifest.Transcript == null ? null : Contract.Clean(manifest.Transcript, RequestPreview.TranscriptLimit)
            };
        }
        catch (Exception ex)
        {
            stream.Dispose();
            if (ex is ArgumentException or InvalidOperationException or FormatException or OverflowException
                or System.Runtime.InteropServices.COMException)
                throw new InvalidDataException("Invalid project data.", ex);
            throw;
        }
    }

    internal static ProjectFile Create(string path, Recording recording, Dictionary<int, byte[]> images,
        MusicSelection music, EdgeVoice voice, IReadOnlyDictionary<string, byte[]>? audio = null, string? transcript = null)
    {
        path = CheckPath(path);
        if (Path.Exists(path)) throw new IOException("That project already exists.");
        ValidateImages(recording, images);
        var project = new ProjectFile(path, recording, images, music, voice, audio ?? new Dictionary<string, byte[]>());
        project.Transcript = transcript == null ? null : Contract.Clean(transcript, RequestPreview.TranscriptLimit);
        project.Save(recording, music, voice, project.Audio, creating: true);
        return project;
    }

    internal void SaveMusic(MusicSelection selection) => Save(Recording, selection, Voice, Audio);
    internal void SaveTranscript(string? text)
    {
        var previous = Transcript;
        Transcript = text == null ? null : Contract.Clean(text, RequestPreview.TranscriptLimit);
        try { Save(Recording, Music, Voice, Audio); }
        catch { Transcript = previous; throw; }
    }
    internal void SaveVoice(EdgeVoice voice) => Save(Recording, Music, voice, Audio);
    internal void SaveAudio(IReadOnlyDictionary<string, byte[]> clips)
    {
        if (clips.Count != Audio.Count || clips.Keys.Any(k => !Audio.ContainsKey(k)))
            Save(Recording, Music, Voice, clips);
    }

    internal string ReplaceSteps(long revision, int first, int count, Recording capture,
        Dictionary<int, byte[]> screenshots)
    {
        Editor.Check(revision);
        if (capture.Timeline.CustomSteps) throw new InvalidDataException("Expected a new recording for the replacement.");
        capture.Validate(capture.Id);
        ValidateImages(capture, screenshots);
        if (first < 0 || count < 1 || first > Editor.Current.Steps.Length - count)
            throw new StudioException("invalid_range", "Choose the steps to replace.");
        var steps = ReplacementSteps(Editor.Current.Steps.Skip(first).Take(count).ToArray(), capture);
        if (nextEvidence + steps.Length > Recording.EvidenceLimit)
            throw new StudioException("size_limit", "Close and reopen this project before recording more replacements.");
        var retained = Editor.RetainedSteps.Select(step => step.SourceIndex).ToHashSet();
        foreach (var index in captureHistory.Keys.Where(index => !retained.Contains(index)).ToArray()) captureHistory.Remove(index);
        int start = nextEvidence;
        try
        {
            var newSteps = new List<Step>(steps.Length);
            foreach (var step in steps)
            {
                int index = nextEvidence++;
                captureHistory.Add(index, (capture.At(step), screenshots.GetValueOrDefault(step.SourceIndex)));
                newSteps.Add(step with { Id = $"step-{Guid.NewGuid():N}", Evidence = FormattableString.Invariant($"evt-{index + 1:0000}") });
            }
            Editor.ReplaceRange(revision, first, count, newSteps);
            return newSteps[0].Id;
        }
        catch
        {
            while (nextEvidence > start) captureHistory.Remove(--nextEvidence);
            throw;
        }
    }

    internal ImmutableArray<Step> ReplacementSteps(IReadOnlyList<Step> originals, Recording capture)
    {
        bool needsResult = originals.Any(step => Recording.At(step).Gesture == Gesture.Result);
        bool needsActions = originals.Any(step => Recording.At(step).Gesture != Gesture.Result);
        if (needsResult && !capture.HasResult)
            throw new StudioException("missing_result", "Record with Screenshots enabled to replace the final screen.");
        return [.. capture.Timeline.Steps.Where(step => capture.At(step).Gesture == Gesture.Result ? needsResult : needsActions)];
    }

    private void SaveTimeline(Snapshot snapshot)
    {
        var used = snapshot.Steps.Select(step => step.SourceIndex).Where(index => index >= Recording.Events.Length).Distinct();
        var retakes = ImmutableDictionary.CreateBuilder<int, Observation>();
        var images = new Dictionary<int, byte[]>(originalImages);
        foreach (int index in used)
        {
            var (frame, image) = captureHistory[index];
            retakes.Add(index, frame);
            if (image != null) images.Add(index, image);
        }
        var next = Recording with { Timeline = snapshot, Retakes = retakes.Count == 0 ? null : retakes.ToImmutable() };
        LocalProfile.ValidateImages(next, images);
        Save(next, Music, Voice, Audio, projectImages: images);
    }

    internal void Rename(string name)
    {
        string destination = NamedPath(Path.GetDirectoryName(FilePath)!, name);
        if (string.Equals(destination, FilePath, StringComparison.Ordinal)) return;
        var active = EnsureLease();
        CheckCurrentFile(active);
        File.Move(FilePath, destination, overwrite: false);
        FilePath = destination;
    }

    private FileStream EnsureLease()
    {
        if (lease != null) return lease;
        if (retryDigest == null) throw new IOException("Project is closed.");
        // A reader may have blocked publication. Reacquire only the original, unchanged file.
        var reopened = new FileStream(CheckPath(FilePath), FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
        try
        {
            if (reopened.Length > FileLimit || !SHA256.HashData(reopened).SequenceEqual(retryDigest))
                throw new IOException("Project changed outside SnapStep.");
            lease = reopened;
            retryDigest = null;
            return reopened;
        }
        catch
        {
            reopened.Dispose();
            throw;
        }
    }

    private byte[] CheckCurrentFile(FileStream active)
    {
        using var current = new FileStream(CheckPath(FilePath), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        active.Position = 0;
        var digest = SHA256.HashData(active);
        if (current.Length != active.Length || !SHA256.HashData(current).SequenceEqual(digest))
            throw new IOException("Project changed outside SnapStep.");
        return digest;
    }

    private void Save(Recording recording, MusicSelection music, EdgeVoice voice,
        IReadOnlyDictionary<string, byte[]> clips, bool creating = false, Dictionary<int, byte[]>? projectImages = null)
    {
        if (!creating) EnsureLease();
        var images = projectImages ?? Images;
        Validate(recording, music, voice);
        var audio = Keys(recording, voice).Where(clips.ContainsKey).ToDictionary(k => k, k => clips[k]);
        if (audio.Values.Any(c => c.Length is 0 or > NarrationCache.Limit) || audio.Values.Sum(c => c.Length) > AudioLimit)
            throw new InvalidDataException("Project audio exceeds the limit.");
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new Manifest(1, recording, music, voice,
            [.. images.Keys], [.. audio.Keys]) { Transcript = Transcript }, Contract.Json);
        if (json.Length > ManifestLimit) throw new InvalidDataException("Project metadata exceeds the limit.");

        // Hold the staged writer across publication. A sync tool may have
        // renamed the old file while we held it, so check the path first.
        string temp = Path.Combine(Path.GetDirectoryName(FilePath)!, $".snapstep-{Guid.NewGuid():N}.tmp");
        var next = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
        try
        {
            using (var zip = new ZipArchive(next, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Write(string name, byte[] bytes, CompressionLevel level = CompressionLevel.NoCompression)
                {
                    using var output = zip.CreateEntry(name, level).Open();
                    output.Write(bytes);
                }
                Write("project.json", json, CompressionLevel.Fastest);
                foreach (var (index, bytes) in images) Write(ImageName(index), bytes);
                foreach (var (key, bytes) in audio) Write(AudioName(key), bytes);
            }
            next.Flush(true);
            if (lease != null)
            {
                var digest = CheckCurrentFile(lease);
                // Windows requires the old destination to be closed for replacement.
                lease.Dispose();
                lease = null;
                retryDigest = digest;
            }
            File.Move(temp, FilePath, overwrite: !creating);
        }
        catch
        {
            next.Dispose();
            File.Delete(temp);
            throw;
        }
        lease = next;
        retryDigest = null;
        Recording = recording;
        Images = images;
        Music = music;
        Voice = voice;
        Audio = audio;
    }

    public void Dispose()
    {
        lease?.Dispose();
        lease = null;
        retryDigest = null;
    }
}
