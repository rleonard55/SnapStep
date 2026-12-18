using System.IO;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

namespace SnapStep.Studio;

internal sealed record VideoPreset(int Width, int Height, uint Bitrate)
{
    internal const uint AudioBitrate = 128_000;
    internal const int FramesPerSecond = 24;
    internal static readonly VideoPreset Default = new(1280, 720, 1_500_000);
    internal static readonly VideoPreset[] Options = [new(854, 480, 800_000), Default, new(1920, 1080, 2_500_000)];

    public override string ToString() => $"{Height}p   ·   {Width} × {Height}";

    internal double EstimateMegabytes(TutorialPage[] pages, bool narrated, bool sounds = false, bool music = false)
    {
        // Approximate speech at 150 words/minute without sending text to the voice service.
        double seconds = 0;
        foreach (var page in pages)
        {
            double speech = narrated ? page.Script.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length * .4 : 0;
            var duration = page.VideoSeconds(speech);
            if (sounds && page.Sounds.Length > 0)
                duration = Math.Max(duration, speech + page.Sounds[^1].At + .5);
            seconds += duration;
        }
        if (sounds) seconds += 1.306; // Hold the last frame until Complete.mp3 ends.
        bool hasAudio = narrated || sounds || music;
        return seconds * (Bitrate + (hasAudio ? AudioBitrate : 0)) / 8_000_000;
    }

    internal MediaEncodingProfile Profile(bool narrated)
    {
        var profile = MediaEncodingProfile.CreateMp4(Height == 1080 ? VideoEncodingQuality.HD1080p : VideoEncodingQuality.HD720p);
        profile.Video.Width = (uint)Width;
        profile.Video.Height = (uint)Height;
        profile.Video.Bitrate = Bitrate;
        profile.Video.FrameRate.Numerator = FramesPerSecond;
        profile.Video.FrameRate.Denominator = 1;
        if (narrated) profile.Audio.Bitrate = AudioBitrate;
        else profile.Audio = null;
        return profile;
    }
}

internal static class VideoExport
{
    internal readonly record struct ImageFrame(string Text, CameraPose Pose, double Intensity, TimeSpan Duration,
        double Click, double? DragTime);

    // Camera motion uses 24 fps. Between moves, sample the slow glow every third
    // frame and reuse identical images across cycles, including during narration.
    internal static IEnumerable<ImageFrame> Frames(
        TutorialPage page, TimeSpan speech, TimeSpan duration, TimeSpan motionDuration)
    {
        IEnumerable<(string Text, TimeSpan Duration)> typing = page.TypingSize == null ? [(page.Cue, duration)] :
            TypingPlayback.Frames(page, speech, duration);
        var keys = new SortedSet<TimeSpan> { TimeSpan.Zero, duration };
        var text = new Dictionary<TimeSpan, string>();
        var start = TimeSpan.Zero;
        foreach (var frame in typing)
        {
            if (start < duration) { text[start] = frame.Text; keys.Add(start); }
            start += frame.Duration;
        }
        double moving = 0;
        if (page.Camera.Zoom > 1)
        {
            double span = Math.Min(CameraShot.Transition, CameraShot.Fraction * motionDuration.TotalSeconds);
            int frames = (int)Math.Ceiling(span * 24);
            moving = frames / 24d;
            for (int i = 0; i <= frames; i++)
            {
                var time = TimeSpan.FromTicks((long)Math.Round(i * TimeSpan.TicksPerSecond / 24d));
                if (!page.Camera.HoldStart) keys.Add(time);
                if (!page.Camera.HoldEnd) keys.Add(motionDuration - time);
            }
        }
        if (page.Outline != null)
        {
            double first = page.Camera.HoldStart ? 0 : moving;
            double last = motionDuration.TotalSeconds - (page.Camera.HoldEnd ? 0 : moving);
            for (int i = 1; i / 8d < last - 1d / 24; i++)
                if (i / 8d > first + 1d / 24) keys.Add(TimeSpan.FromSeconds(i / 8d));
        }
        int clicks = page.Focus != null && page.Outline != null ? FocusOutline.ClickCount(page.Action) : 0;
        var firstClick = speech + TimeSpan.FromSeconds(page.InputStart);
        bool drag = page.Action == "Drag" && page.Route.Length > 1 && page.InputStart > 0;
        if (drag)
        {
            int samples = Math.Clamp((int)Math.Ceiling(24 * page.InputStart), 2, 144);
            for (int i = 0; i <= samples; i++)
            {
                var time = speech + TimeSpan.FromSeconds(i * page.InputStart / samples);
                if (time < duration) keys.Add(time);
            }
        }
        for (int i = 0; i < clicks; i++)
        {
            var startClick = firstClick + TimeSpan.FromSeconds(i * FocusOutline.DoubleClickGap);
            for (int j = 0; j / 24d < FocusOutline.ClickDuration; j++)
            {
                var time = startClick + TimeSpan.FromSeconds(j / 24d);
                if (time < duration) keys.Add(time);
            }
            var endClick = startClick + TimeSpan.FromSeconds(FocusOutline.ClickDuration);
            if (endClick < duration) keys.Add(endClick);
        }
        string current = "";
        var previous = TimeSpan.Zero;
        foreach (var next in keys.Skip(1))
        {
            if (text.TryGetValue(previous, out var value)) current = value;
            var pose = page.Camera.At(previous.TotalSeconds, motionDuration.TotalSeconds);
            double pulse = FocusOutline.Intensity(previous.TotalSeconds % FocusOutline.Period);
            double click = FocusOutline.ClickStrength(clicks, (previous - firstClick).TotalSeconds);
            double? dragTime = drag ? Math.Clamp((previous - speech).TotalSeconds, 0, page.InputStart) : null;
            yield return new(current, pose, pulse, next - previous, click, dragTime);
            previous = next;
        }
    }

    private static TimeSpan FrameTime(int frame) => TimeSpan.FromTicks(
        (long)Math.Round((double)frame * TimeSpan.TicksPerSecond / VideoPreset.FramesPerSecond));

    private static int FrameAtOrAfter(TimeSpan time) =>
        (int)Math.Ceiling((time.Ticks - .5) * VideoPreset.FramesPerSecond / TimeSpan.TicksPerSecond);

    // Windows accepts a duration for each image clip. Quantize the clip boundaries
    // before composing them, so two visual events in the same frame share one image.
    private static IEnumerable<ImageFrame> EncoderFrames(TutorialPage page, TimeSpan speech,
        TimeSpan duration, TimeSpan motionDuration, int first, int end)
    {
        ImageFrame? current = null;
        var planned = TimeSpan.Zero;
        int start = first;
        foreach (var image in Frames(page, speech, duration, motionDuration))
        {
            int boundary = first + FrameAtOrAfter(planned);
            planned += image.Duration;
            if (boundary >= end) break;
            if (current is { } prior && boundary > start)
                yield return prior with { Duration = FrameTime(boundary) - FrameTime(start) };
            current = image;
            start = boundary;
        }
        if (current is { } last)
            yield return last with { Duration = FrameTime(end) - FrameTime(start) };
    }

    internal static async Task AddMusicAsync(MediaComposition composition, MusicSelection music,
        TimeSpan duration, CancellationToken ct)
    {
        if (!music.Available) return;
        var source = await StorageFile.GetFileFromPathAsync(music.AssetPath);
        for (var at = TimeSpan.Zero; at < duration;)
        {
            ct.ThrowIfCancellationRequested();
            var bed = await BackgroundAudioTrack.CreateFromFileAsync(source);
            if (bed.OriginalDuration <= TimeSpan.Zero) throw new InvalidDataException("Empty background track.");
            bed.Delay = at;
            bed.Volume = music.Volume;
            if (bed.OriginalDuration > duration - at)
                bed.TrimTimeFromEnd = bed.OriginalDuration - (duration - at);
            composition.BackgroundAudioTracks.Add(bed);
            at += bed.OriginalDuration;
        }
    }

    internal static async Task RenderAsync(string destination, TutorialExport book,
        Func<string, CancellationToken, Task<byte[]>>? speak, IProgress<string> progress, CancellationToken ct)
    {
        var composition = new MediaComposition();
        var work = Directory.CreateTempSubdirectory("SnapStep_render_");
        try
        {
            int firstFrame = 0;
            for (int i = 0; i < book.Pages.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var page = book.Pages[i] with { Camera = book.CameraAt(i) };
                var offset = FrameTime(firstFrame);
                progress.Report($"Preparing video step {i + 1} of {book.Pages.Length}");
                var actionStart = TimeSpan.Zero;
                if (speak != null)
                {
                    byte[] audio = await speak(page.Script, ct);
                    string sound = Path.Combine(work.FullName, $"{i}.mp3");
                    await File.WriteAllBytesAsync(sound, audio, ct);
                    var track = await BackgroundAudioTrack.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(sound));
                    track.Delay = offset;
                    track.Volume = book.Music.SpeechVolume;
                    actionStart = track.OriginalDuration;
                    composition.BackgroundAudioTracks.Add(track);
                }
                var duration = TimeSpan.FromSeconds(page.VideoSeconds(actionStart.TotalSeconds));
                if (book.IncludeSounds)
                {
                    foreach (var cue in page.Sounds.Where(cue => cue.Available))
                    {
                        ct.ThrowIfCancellationRequested();
                        var track = await BackgroundAudioTrack.CreateFromFileAsync(
                            await StorageFile.GetFileFromPathAsync(cue.AssetPath));
                        var at = actionStart + TimeSpan.FromSeconds(cue.At);
                        track.Delay = offset + at;
                        track.Volume = cue.Volume;
                        composition.BackgroundAudioTracks.Add(track);
                        if (at + track.OriginalDuration > duration) duration = at + track.OriginalDuration;
                    }
                }
                var motionDuration = duration;
                if (i == book.Pages.Length - 1)
                {
                    await AddMusicAsync(composition, book.Music, offset + duration, ct);
                    if (book.IncludeSounds && ActionSounds.Completion.Available)
                    {
                        var cue = ActionSounds.Completion;
                        var finish = await BackgroundAudioTrack.CreateFromFileAsync(
                            await StorageFile.GetFileFromPathAsync(cue.AssetPath));
                        finish.Delay = offset + duration;
                        finish.Volume = cue.Volume;
                        composition.BackgroundAudioTracks.Add(finish);
                        duration += finish.OriginalDuration;
                    }
                }
                int endFrame = firstFrame + FrameAtOrAfter(duration);
                var source = DocumentExport.Decode(page.Image);
                var images = new Dictionary<(string, CameraPose, double, double, double?), string>();
                foreach (var frame in EncoderFrames(page, actionStart, duration, motionDuration, firstFrame, endFrame))
                {
                    ct.ThrowIfCancellationRequested();
                    var key = (frame.Text, frame.Pose, frame.Intensity, frame.Click, frame.DragTime);
                    if (!images.TryGetValue(key, out var image))
                    {
                        image = Path.Combine(work.FullName, $"{i}-{images.Count}.jpg");
                        var bitmap = PlaybackFrame.Render(page, book.Video, frame.Text, frame.Pose, source, frame.Intensity,
                            replayTime: frame.DragTime, click: frame.Click);
                        await File.WriteAllBytesAsync(image, TutorialExport.Encode(bitmap, true), ct);
                        images.Add(key, image);
                    }
                    composition.Clips.Add(await MediaClip.CreateFromImageFileAsync(await StorageFile.GetFileFromPathAsync(image), frame.Duration));
                }
                firstFrame = endFrame;
            }
            var output = await StorageFile.GetFileFromPathAsync(destination);
            var profile = book.Video.Profile(composition.BackgroundAudioTracks.Count != 0);
            var update = new Progress<double>(p => progress.Report($"Encoding MP4   {p:0}%"));
            var error = await composition.RenderToFileAsync(output, MediaTrimmingPreference.Precise, profile).AsTask(ct, update);
            if (error != TranscodeFailureReason.None) throw new IOException("Windows video encoding failed.");
        }
        finally
        {
            composition.Clips.Clear();
            composition.BackgroundAudioTracks.Clear();
            work.Delete(true);
        }
    }
}
