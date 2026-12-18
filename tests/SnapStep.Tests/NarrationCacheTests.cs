using System.IO;
using System.Text;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact, Trait("Category", "Media")]
    public Task CachedMp3PlaysAtDifferentSpeedsAndExportsWithNoCompanion() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_cached_media_");
        try
        {
            // Silent MPEG-1 Layer III frames, 128 kbps mono at 44.1 kHz, no padding.
            var audio = new byte[417 * 80];
            for (int i = 0; i < audio.Length; i += 417)
                new byte[] { 0xff, 0xfb, 0x90, 0xc0 }.CopyTo(audio, i);
            var book = Synthetic();
            var voice = new EdgeVoice("test", "Test", "en");
            var script = book.Pages[0].Script;
            var cache = new NarrationCache(folder.FullName, (_, _, _) => Task.FromResult(audio));
            await cache.GetAsync(voice, script, default);
            var offline = new NarrationCache(folder.FullName, (_, _, _) => throw new IOException("Offline"));
            using var player = new EdgeNarrator(folder.FullName);
            foreach (double speed in new[] { 1.0, 2.0 })
                Assert.True(await player.SpeakAsync(voice, script, speed, volume: 0, cache: offline));
            var path = Path.Combine(folder.FullName, "cached.mp4");
            await book.SaveAsync(path, ExportKind.Video, (text, ct) => offline.GetAsync(voice, text, ct),
                new Progress<string>(), default);
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(
                await Windows.Storage.StorageFile.GetFileFromPathAsync(path));
            Assert.True(clip.OriginalDuration.TotalSeconds > 3);
            Assert.NotEmpty(clip.EmbeddedAudioTracks);
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task SavePreparesVisibleScriptsAndReusesOnlyMatchingAudio() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_clips_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var source = Recording.Create([
                new Observation(1, Gesture.Click, 10, 20, 10, 20, 450, 300, 96),
                new Observation(2, Gesture.RightClick, 20, 30, 20, 30, 450, 300, 96)
            ]).WithTitleCard("Practice");
            profile.SaveRecording(source, []);
            var requests = new List<string>();
            Task<byte[]> Generate(EdgeVoice voice, string script, CancellationToken ct)
            {
                requests.Add(script);
                return Task.FromResult(Encoding.UTF8.GetBytes(script));
            }
            var studio = new MainWindow(profile, false, new(null, TimeProvider.System), synthesize: Generate);
            studio.SwitchTo(source.Id);
            Assert.Empty(requests);
            var choices = new RecordingChoices();
            Assert.True(choices.Narration.IsChecked);
            studio.PrepareRecordingVoice(choices);
            await studio.AudioPreparation;
            Assert.Equal(source.Timeline.Steps.Select(SlideNarration.Script).Distinct(), requests);
            var dir = profile.NarrationDirectory(source.Id);
            Assert.Equal(3, Directory.GetFiles(dir, "*.bin").Length);
            requests.Clear();
            studio.Narration.Text = "Read the revised introduction.";
            Push(studio.SaveButton);
            await studio.AudioPreparation;
            Assert.Equal("Read the revised introduction.", Assert.Single(requests));
            Assert.Equal(3, Directory.GetFiles(dir, "*.bin").Length);
            Assert.All(Directory.GetFiles(dir), file =>
                Assert.DoesNotContain("revised introduction", Encoding.UTF8.GetString(File.ReadAllBytes(file))));
            requests.Clear();
            studio.Seconds.Text = "9";
            Push(studio.SaveButton);
            await studio.AudioPreparation;
            Assert.Equal(9, profile.OpenRecording(source.Id).Editor.Current.Steps[0].Seconds);
            Assert.Empty(requests);
            studio.HideStep.IsChecked = true;
            Push(studio.SaveButton);
            await studio.AudioPreparation;
            Assert.Equal(2, Directory.GetFiles(dir, "*.bin").Length);
            Assert.Empty(requests);
            choices.Narration.IsChecked = false;
            studio.PrepareRecordingVoice(choices);
            Assert.False(studio.Narrate.IsChecked);
            studio.HideStep.IsChecked = false;
            Push(studio.SaveButton);
            await studio.AudioPreparation;
            Assert.Empty(requests);
            studio.Close();
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task PreparedClipSurvivesReopenAndFeedsReplayWithoutAnotherRequest() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_reuse_");
        try
        {
            var book = Synthetic();
            var script = book.Pages[0].Script;
            var voice = new EdgeVoice("synthetic", "Test", "en");
            int calls = 0;
            var cache = new NarrationCache(folder.FullName, async (_, _, ct) =>
            {
                calls++;
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                return [1, 2, 3, 4];
            });
            await Task.WhenAll(cache.GetAsync(voice, script, default), cache.GetAsync(voice, script, default));
            Assert.Equal(1, calls);
            var reopened = new NarrationCache(folder.FullName, (_, _, _) => throw new IOException("Offline"));
            var path = Path.Combine(folder.FullName, "replay.html");
            await book.SaveAsync(path, ExportKind.Replay, (text, token) => reopened.GetAsync(voice, text, token),
                new Progress<string>(), default);
            Assert.Contains("AQIDBA==", File.ReadAllText(path));
            File.WriteAllBytes(Assert.Single(Directory.GetFiles(folder.FullName, "*.bin")), [0, 1, 2]);
            await cache.GetAsync(voice, script, default);
            Assert.Equal(2, calls);
            var other = voice with { Id = "different" };
            await cache.GetAsync(other, script, default);
            Assert.Equal(3, calls);
            await cache.PruneAsync(other, [script], default);
            await Assert.ThrowsAsync<IOException>(() => reopened.GetAsync(voice, script, default));
            Assert.Single(Directory.GetFiles(folder.FullName, "*.bin"));
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task VoiceOffCancelsGenerationAndFailureNeverRollsBackSavedEdits() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_voice_cancel_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var studio = new MainWindow(profile, false, new(null, TimeProvider.System), synthesize: async (_, _, token) =>
            {
                if (!started.TrySetResult()) throw new IOException("Offline");
                await Task.Delay(Timeout.Infinite, token);
                return [1];
            });
            studio.SwitchTo(null);
            studio.Narration.Text = "First edit.";
            Push(studio.SaveButton);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Push(studio.Narrate);
            await studio.AudioPreparation.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(Directory.Exists(profile.NarrationDirectory(null)));
            Push(studio.Narrate);
            studio.Narration.Text = "Second edit.";
            Push(studio.SaveButton);
            await studio.AudioPreparation;
            Assert.Equal("Second edit.", profile.OpenTimeline().Current.Get("step-4").Narration);
            Assert.Contains("Retry", studio.VoiceDisclosure.Text);
            studio.Close();
        }
        finally { folder.Delete(true); }
    });
}
