using System.IO;
using System.Windows;
using System.Windows.Controls.Primitives;
using SnapStep.Core;
using SnapStep.Studio;
using Windows.Media.Editing;
using Windows.Storage;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact]
    public void StandardBuildIncludesEveryBackgroundTrack()
    {
        Assert.Equal(MusicSelection.Tracks, MusicSelection.AvailableTracks);
        foreach (var track in MusicSelection.Tracks.Skip(1))
        {
            var name = track + ".m4a";
            var bundled = Path.Combine(AppContext.BaseDirectory, "Assets", "Music", name);
            var local = Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", name);
            Assert.True(File.Exists(bundled), $"Missing bundled background track {track}.");
            Assert.Equal(File.Exists(local) ? local : bundled, new MusicSelection(track, 5).AssetPath);
        }
    }

    [Fact, Trait("Category", "Media")]
    public Task BackgroundMusicStudioCanOpenPauseAndResumeAllBeds() => Sta(async () =>
    {
        foreach (string name in MusicSelection.Tracks.Skip(1))
        {
            var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new System.Windows.Media.MediaPlayer { IsMuted = true };
            source.MediaOpened += (_, _) => opened.TrySetResult(true);
            using var music = new MusicPlayer(() => opened.TrySetResult(false), () => source);
            var choice = new MusicSelection(name, 10);
            music.Play(choice, true);
            Assert.True(await opened.Task.WaitAsync(TimeSpan.FromSeconds(8)), name);
            Assert.True(source.NaturalDuration.TimeSpan.TotalMinutes > 2);
            Assert.Equal(.10, source.Volume, 3);
            music.Play(new("Off", choice.Level, choice.Track), false);
            Assert.Equal(0, source.Volume);
            Assert.NotNull(source.Source);
            music.Pause();
            music.Play(choice with { Level = 7 }, false);
            Assert.Equal(.07, source.Volume, 3);
            music.Play(MusicSelection.Default, false);
            Assert.Null(source.Source);
        }
    });

    [Fact]
    public Task BackgroundMusicDefaultsOnlyForNewGuidesAndRemembersLocalChoice() => Sta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_music_preferences_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var source = Recording.Create([new Observation(1, Gesture.Click, 10, 20, 10, 20, 450, 300, 96)]);
            profile.SaveRecording(source, []);
            var studio = new MainWindow(profile, false);
            studio.SwitchTo(source.Id);
            Assert.False(studio.Music.Selection.Enabled);
            var choices = new RecordingChoices();
            choices.Narration.IsChecked = false;
            studio.PrepareRecordingVoice(choices);
            Assert.Equal(new MusicSelection("Professional Learning", 5), studio.Music.Selection);
            Assert.Equal(MusicSelection.NewGuide.Available, studio.MusicToggle.IsChecked == true);
            Assert.False(studio.Narrate.IsChecked);
            Assert.Equal(.05, studio.Music.Selection.Volume);
            Assert.Equal(studio.Music.Selection, profile.ReadMusic(source.Id));
            studio.Music.Selection = new("Tech Pulse", 7);
            studio.SaveMusicSelection();
            studio.SwitchTo(null);
            Assert.False(studio.Music.Selection.Enabled);
            Assert.False(studio.MusicToggle.IsChecked);
            studio.SwitchTo(source.Id);
            Assert.Equal(new MusicSelection("Tech Pulse", 7), studio.Music.Selection);
            if (studio.Music.Selection.Available)
            {
                Push(studio.MusicToggle);
                Assert.False(studio.Music.Selection.Enabled);
                Assert.False(profile.ReadMusic(source.Id).Enabled);
                studio.SwitchTo(null);
                studio.SwitchTo(source.Id);
                Assert.False(studio.MusicToggle.IsChecked);
                Push(studio.MusicToggle);
            }
            else
            {
                Assert.False(studio.MusicToggle.IsChecked);
                Assert.DoesNotContain("Tech Pulse", studio.TrackPicker.Items.Cast<string>());
            }
            Assert.Equal(new MusicSelection("Tech Pulse", 7), profile.ReadMusic(source.Id));
            Assert.False(studio.Narrate.IsChecked);
            studio.Music.Selection = new("Off", 7);
            studio.SaveMusicSelection();
            Assert.False(profile.ReadMusic(source.Id).Enabled);
            Assert.False(new MusicSelection("../other", 10).Enabled);
            studio.Close();
            return Task.CompletedTask;
        }
        finally { folder.Delete(true); }
    });

    [Fact]
    public Task BackgroundMusicAndVoiceHaveIndependentPressedStatesAndMutedIcons() => Sta(() =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_audio_switches_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var studio = new MainWindow(profile, false);
            studio.SwitchTo(null);
            static void CheckIcon(ToggleButton button, bool on)
            {
                Assert.Equal(on, button.IsChecked);
                var slash = (FrameworkElement)button.Template.FindName("Slash", button);
                var face = (System.Windows.Controls.Border)button.Template.FindName("Face", button);
                Assert.Equal(on ? Visibility.Collapsed : Visibility.Visible, slash.Visibility);
                Assert.Same(button.FindResource(on ? "Tint" : "Field"), face.Background);
                Assert.Same(button.FindResource(on ? "Blue" : "Edge"), face.BorderBrush);
                Assert.Null(button.Template.FindName("Knob", button));
            }
            var root = (FrameworkElement)studio.Content;
            root.Measure(new(990, 640));
            root.Arrange(new Rect(0, 0, 990, 640));
            root.UpdateLayout();
            CheckIcon(studio.Narrate, true);
            CheckIcon(studio.MusicToggle, false);
            bool tracksAvailable = MusicSelection.AvailableTracks.Length > 1;
            Assert.Equal(tracksAvailable, studio.MusicToggle.IsEnabled);
            if (tracksAvailable)
            {
                string expected = studio.Music.Selection.TrackToEnable;
                Push(studio.MusicToggle);
                Assert.Equal(expected, studio.Music.Selection.Track);
            }
            CheckIcon(studio.MusicToggle, tracksAvailable);
            CheckIcon(studio.Narrate, true);
            StudioTheme.Apply(studio, true);
            RenderStudio(studio, "audio-on");
            Push(studio.Narrate);
            CheckIcon(studio.Narrate, false);
            CheckIcon(studio.MusicToggle, tracksAvailable);
            if (tracksAvailable) Push(studio.MusicToggle);
            CheckIcon(studio.MusicToggle, false);
            StudioTheme.Apply(studio, false);
            RenderStudio(studio, "audio-off");
            studio.Close();
            return Task.CompletedTask;
        }
        finally { folder.Delete(true); }
    });

    [Fact, Trait("Category", "Media")]
    public Task BackgroundMusicLoopsAndTrimsEveryTrackToTheGuide() => Sta(async () =>
    {
        var composition = new MediaComposition();
        await VideoExport.AddMusicAsync(composition, MusicSelection.Default, TimeSpan.FromSeconds(5), default);
        Assert.Empty(composition.BackgroundAudioTracks);
        foreach (var name in MusicSelection.Tracks.Skip(1))
        {
            var music = new MusicSelection(name, 9);
            var duration = TimeSpan.FromSeconds(240);
            await VideoExport.AddMusicAsync(composition, music, duration, default);
            Assert.Equal(2, composition.BackgroundAudioTracks.Count);
            var first = composition.BackgroundAudioTracks[0];
            var next = composition.BackgroundAudioTracks[1];
            Assert.Equal(.09, first.Volume, 3);
            Assert.Equal(first.OriginalDuration, next.Delay);
            Assert.Equal(duration.TotalSeconds, (next.Delay + next.TrimmedDuration).TotalSeconds, 3);
            composition.BackgroundAudioTracks.Clear();
        }
    });

    [Fact, Trait("Category", "Media")]
    public Task BackgroundMusicEmbedsOnlyChosenTrackAndEndsWithOneChime() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_music_");
        try
        {
            var sample = Synthetic();
            var pages = new[] { "Start the lesson", "Review the example", "Finish the lesson" }
                .Select((title, i) => sample.Pages[0] with { Title = title, Instruction = title + ".", Seconds = 4,
                    Sounds = i == 2 ? [] : sample.Pages[0].Sounds }).ToArray();
            var book = sample with { Pages = pages, Music = MusicSelection.NewGuide };
            var html = Path.Combine(folder.FullName, "music.html");
            var video = Path.Combine(folder.FullName, "music.mp4");
            await book.SaveAsync(html, ExportKind.Replay, null, new Progress<string>(), default);
            var replay = await File.ReadAllTextAsync(html);
            Assert.Equal(2, replay.Split("data:audio/mp4;base64,").Length);
            Assert.Contains(Convert.ToBase64String(await File.ReadAllBytesAsync(book.Music.AssetPath)), replay);
            Assert.Contains("const bedLevel=0.05;", replay);
            Assert.Contains("Complete.mp3", replay);
            Assert.DoesNotContain(AppContext.BaseDirectory, replay);
            await book.SaveAsync(video, ExportKind.Video, null, new Progress<string>(), default);
            var clip = await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(video));
            Assert.NotEmpty(clip.EmbeddedAudioTracks);
            Assert.InRange(clip.OriginalDuration.TotalSeconds, 13.2, 13.45);
            if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } output)
                foreach (string path in new[] { html, video })
                    File.Copy(path, Path.Combine(output, Path.GetFileName(path)), true);
            var quiet = book with { IncludeSounds = false, Music = MusicSelection.Default };
            await quiet.SaveAsync(html, ExportKind.Replay, null, new Progress<string>(), default);
            var silent = await File.ReadAllTextAsync(html);
            Assert.DoesNotContain("Complete.mp3", silent);
            Assert.DoesNotContain("data:audio/mp4", silent);
        }
        finally { folder.Delete(true); }
    });
}
