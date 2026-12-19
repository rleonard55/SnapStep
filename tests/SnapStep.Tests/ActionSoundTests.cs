using System.IO;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact]
    public void DoubleClickPulseUsesTheActionClockWithoutChangingVideoDuration()
    {
        var page = new TutorialPage("Open", "Open the item.", "Double-click", "", "", 4, [], [])
            { Focus = [.5, .5], Outline = [.4, .4, .2, .2], InputStart = .65 };
        var speech = TimeSpan.FromSeconds(2);
        var duration = TimeSpan.FromSeconds(6);
        var frames = VideoExport.Frames(page, speech, duration, duration).ToArray();
        var start = TimeSpan.Zero;
        var peaks = new List<TimeSpan>();
        foreach (var frame in frames)
        {
            Assert.InRange(frame.Click, 0, 1);
            if (start < TimeSpan.FromSeconds(2.65) || start >= TimeSpan.FromSeconds(3.1))
                Assert.Equal(0, frame.Click, 6);
            if (frame.Click > .999) peaks.Add(start);
            start += frame.Duration;
        }
        Assert.Equal(new[] { TimeSpan.FromSeconds(2.65), TimeSpan.FromSeconds(2.86) }, peaks);
        Assert.Equal(duration, start);
        Assert.Equal(0, FocusOutline.ClickStrength(FocusOutline.ClickCount("Scroll down"), 0));
    }

    [Fact]
    public void StandardActionsHalveOnlyTheIdleTail()
    {
        var click = Demonstration.DefaultFor(Snapshot.Sample().Steps[0], null);
        double? Hold(Gesture action, int seconds = 4, string input = "") =>
            ActionSounds.FastHoldAt(click with { Action = action, Input = input }, seconds);
        Assert.Equal(1.01, Hold(Gesture.Click));
        Assert.Equal(1.01, Hold(Gesture.RightClick));
        Assert.Equal(1.37, Hold(Gesture.DoubleClick)!.Value, 6);
        Assert.Equal(2.33, Hold(Gesture.Drag)!.Value, 6);
        Assert.Equal(.65, Hold(Gesture.ScrollDown, 3));
        Assert.Equal(.65, Hold(Gesture.Shortcut, input: "Esc"));
        Assert.Null(Hold(Gesture.Click, input: "Example"));
        Assert.Null(Hold(Gesture.TypeText));
        Assert.Null(Hold(Gesture.Result));
        Assert.Null(Hold(Gesture.Click, 2));
        Assert.Null(Hold(Gesture.Click, 8));
        Assert.Null(ActionSounds.FastHoldAt(null, 4));
        Assert.Equal(2.505, ActionSounds.Duration(click, 4), 6);
        Assert.Equal(1.825, ActionSounds.Duration(click with { Action = Gesture.ScrollUp }, 3), 6);
        Assert.Equal(4, ActionSounds.Duration(click with { Input = "Hello" }, 4));
        Assert.Equal(8, ActionSounds.Duration(click, 8));
        Assert.Equal(1, ActionSounds.Duration(click, 1));
    }

    [Fact, Trait("Category", "Media")]
    public Task StandardClickTimingMatchesStudioReplayAndSilentVideo() => Sta(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("SnapStep_pacing_");
        try
        {
            using var profile = new LocalProfile(folder.FullName);
            var rec = Recording.Create([new Observation(1, Gesture.Click, 70, 85, 70, 85, 450, 300, 96)]);
            profile.SaveRecording(rec, []);
            var studio = new MainWindow(profile, false);
            new System.Windows.Interop.WindowInteropHelper(studio).EnsureHandle();
            studio.SwitchTo(rec.Id);
            Push(studio.Narrate);
            studio.PlaybackSounds.IsChecked = false;
            var page = Assert.Single(studio.ExportPages());
            Assert.Equal(4, page.Seconds);
            Assert.Equal(2.505, page.VideoSeconds(0), 6);
            Assert.Equal(5.2, page.VideoSeconds(5), 6);
            double actionStart = studio.Seek.Maximum - page.VideoSeconds(0);
            var ring = Assert.Single(studio.RecordingOverlay.Children.OfType<FocusOutline>());
            studio.Seek.Value = actionStart + .4;
            var before = ring.Width;
            studio.Seek.Value = actionStart + .65;
            Assert.Equal(before * (System.Windows.SystemParameters.ClientAreaAnimation ? 1.1 : 1),
                ring.Width, 6);
            studio.Seek.Value = actionStart + .96;
            Assert.Equal(before, ring.Width, 6);
            studio.Seek.Value = actionStart;
            Push(studio.PlayButton);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (studio.Seek.Value < studio.Seek.Maximum && clock.Elapsed.TotalSeconds < 5)
            {
                await Task.Delay(25);
                if (studio.Seek.Value < studio.Seek.Maximum)
                    Assert.InRange(Math.Abs(studio.Seek.Value - actionStart - clock.Elapsed.TotalSeconds), 0, .25);
            }
            Assert.Equal(2.505, studio.Seek.Value - actionStart, 6);
            Assert.Equal(studio.Seek.Maximum, studio.Seek.Value);
            Assert.InRange(clock.Elapsed.TotalSeconds, 2.4, 3.5);
            studio.Close();
            var book = Synthetic() with { Pages = [page], IncludeSounds = false, Video = VideoPreset.Options[0] };
            var replay = Path.Combine(folder.FullName, "timing.html");
            var mp4 = Path.Combine(folder.FullName, "timing.mp4");
            await book.SaveAsync(replay, ExportKind.Replay, null, new Progress<string>(), default);
            string html = await File.ReadAllTextAsync(replay);
            Assert.Contains("\"duration\":2.505", html);
            Assert.Contains("\"clickCount\":1", html);
            Assert.Contains("doubleClickGap=0.21", html);
            await book.SaveAsync(mp4, ExportKind.Video, null, new Progress<string>(), default);
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(
                await Windows.Storage.StorageFile.GetFileFromPathAsync(mp4));
            Assert.InRange(clip.OriginalDuration.TotalSeconds, 2.44, 2.58);
            if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } output)
                File.Copy(replay, Path.Combine(output, "timing.html"), true);
        }
        finally { folder.Delete(true); }
    });

    [Fact, Trait("Category", "Media")]
    public Task ActionSoundPlayerDecodesEachAssetAndReplaysIt() => Sta(async () =>
    {
        var demo = Demonstration.DefaultFor(Snapshot.Sample().Steps[0], null);
        var cues = new[] { Gesture.Click, Gesture.DoubleClick, Gesture.ScrollDown, Gesture.Drag, Gesture.TypeText, Gesture.Shortcut }
            .SelectMany(g => ActionSounds.Schedule(demo with { Action = g, Input = ExampleInput(g) }, 3))
            .ToArray();
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var opened = new List<Task>();
        var players = new List<System.Windows.Media.MediaPlayer>();
        using var effects = new EffectPlayer(() => ended.TrySetResult(false), () =>
        {
            var player = new System.Windows.Media.MediaPlayer { IsMuted = true };
            players.Add(player);
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            opened.Add(loaded.Task);
            player.MediaOpened += (_, _) => loaded.TrySetResult();
            player.MediaFailed += (_, e) => loaded.TrySetException(e.ErrorException);
            player.MediaEnded += (_, _) => ended.TrySetResult(true);
            return player;
        });
        effects.Prepare(cues.Append(ActionSounds.Completion));
        Assert.Equal(7, opened.Count);
        await Task.WhenAll(opened).WaitAsync(TimeSpan.FromSeconds(10));
        effects.MasterGain = .4;
        Assert.Equal(cues[0].Volume * .4, players[0].Volume, 6);
        effects.MasterGain = 0;
        Assert.All(players, player => Assert.Equal(0, player.Volume));
        foreach (var cue in cues.Append(cues[0]).Append(ActionSounds.Completion))
        {
            effects.Play(cue, 1);
            Assert.True(await ended.Task.WaitAsync(TimeSpan.FromSeconds(5)), cue.File);
            effects.Stop();
            ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    });

    [Fact]
    public void ActionSoundsFollowEditedGesturesAndTypedExamples()
    {
        var demo = Demonstration.DefaultFor(Snapshot.Sample().Steps[0], null);
        SoundCue Cue(Gesture gesture) => Assert.Single(ActionSounds.Schedule(demo with { Action = gesture }, 4));
        Assert.Equal("MouseClick.mp3", Cue(Gesture.Click).File);
        Assert.Equal(Cue(Gesture.Click), Cue(Gesture.RightClick));
        Assert.Equal(.65, Cue(Gesture.Click).At);
        Assert.Equal("mouse_double_click.wav", Cue(Gesture.DoubleClick).File);
        Assert.Equal("Drag.mp3", Cue(Gesture.Drag).File);
        foreach (var direction in new[] { Gesture.ScrollDown, Gesture.ScrollLeft, Gesture.ScrollRight, Gesture.ScrollUp })
            Assert.Equal("mouse_scroll.wav", Cue(direction).File);
        foreach (var quiet in new[] { Gesture.Result, Gesture.Move, Gesture.Shortcut, Gesture.TypeText })
            Assert.Empty(ActionSounds.Schedule(demo with { Action = quiet }, 4));
        foreach (var input in new[] { "Tab", "Ctrl+S", "Esc" })
        {
            var shortcut = Assert.Single(ActionSounds.Schedule(demo with { Action = Gesture.Shortcut, Input = input }, 4));
            Assert.Equal("keyboard-click.mp3", shortcut.File);
            Assert.Equal(ActionSounds.InputStart(demo, 4), shortcut.At);
        }
        var both = ActionSounds.Schedule(demo with { Action = Gesture.Drag, Input = "ABC" }, 4);
        Assert.Equal(2, both.Length);
        Assert.Equal("short_clean_typing.wav", both[1].File);
        Assert.InRange(both[1].At, .65 + .42 * 4, 4);
        var typing = demo with { Action = Gesture.TypeText, Input = "Hi" };
        var cue = Assert.Single(ActionSounds.Schedule(typing, 2));
        Assert.Equal("short_clean_typing.wav", cue.File);
        Assert.Equal(.6 + 1.4 * .8 / 2, cue.At, 6);
    }

    private static string ExampleInput(Gesture gesture) => gesture switch
    {
        Gesture.Shortcut => "Ctrl+S",
        Gesture.TypeText => "Test",
        _ => ""
    };

    [Fact]
    public void StandardBuildIncludesEveryActionSound()
    {
        var demo = Demonstration.DefaultFor(Snapshot.Sample().Steps[0], null);
        var cues = new[] { Gesture.Click, Gesture.DoubleClick, Gesture.ScrollDown, Gesture.Drag, Gesture.TypeText, Gesture.Shortcut }
            .SelectMany(gesture => ActionSounds.Schedule(demo with { Action = gesture, Input = ExampleInput(gesture) }, 3))
            .Append(ActionSounds.Completion);
        foreach (var cue in cues)
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "Assets", "ActionSounds", Path.ChangeExtension(cue.File, ".wav"));
            Assert.True(File.Exists(bundled), $"Missing built-in action sound {cue.File}.");
            var local = Path.Combine(AppContext.BaseDirectory, "Assets", "Sounds", cue.File);
            Assert.Equal(File.Exists(local) ? local : bundled, cue.AssetPath);
        }
    }

    [Fact]
    public Task MissingOptionalSoundsDoNotPreventReplayExport() => Sta(async () =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_optional_audio_");
        try
        {
            var book = Synthetic();
            var missing = new SoundCue($"missing-{Guid.NewGuid():N}.wav", .35, .5);
            using var effects = new EffectPlayer(() => throw new InvalidOperationException("Missing optional files should be skipped."));
            effects.Prepare([missing]);
            effects.Play(missing, 1);
            book = book with { Pages = [book.Pages[0] with { Sounds = [missing] }], Music = MusicSelection.NewGuide };
            var file = Path.Combine(root.FullName, "optional-audio.html");
            await book.SaveAsync(file, ExportKind.Replay, null, new Progress<string>(), default);
            var replay = await File.ReadAllTextAsync(file);
            Assert.DoesNotContain(missing.File, replay);
            Assert.Contains("\"sounds\":[]", replay);
            Assert.Equal(MusicSelection.NewGuide.Available, replay.Contains("data:audio/mp4;base64,", StringComparison.Ordinal));
        }
        finally { root.Delete(true); }
    });

    [Fact, Trait("Category", "Media")]
    public Task ActionSoundsAreEmbeddedOnceAndRenderWithoutOnlineSpeech() => Sta(async () =>
    {
        var temp = Directory.CreateTempSubdirectory("SnapStep_effects_");
        try
        {
            var book = Synthetic();
            var image = book.Pages[0].Image;
            var step = Snapshot.Sample().Steps[0] with { Seconds = 2 };
            var frame = Demonstration.SampleFrame(step);
            var gestures = new[] { Gesture.Click, Gesture.Shortcut, Gesture.RightClick, Gesture.DoubleClick,
                Gesture.ScrollDown, Gesture.Drag, Gesture.TypeText };
            var pages = gestures.Select(gesture =>
            {
                var demo = Demonstration.Original(frame) with { Action = gesture, End = new(500, 250),
                    Input = ExampleInput(gesture) };
                var instruction = gesture switch
                {
                    Gesture.Click => "Click the button.",
                    Gesture.Shortcut => "Press Ctrl+S.",
                    Gesture.RightClick => "Right-click the button.",
                    Gesture.DoubleClick => "Double-click the button.",
                    Gesture.ScrollDown => "Scroll down.",
                    Gesture.Drag => "Drag the item.",
                    _ => "Type the example."
                };
                // Use the field bounds drawn by the synthetic 804 × 510 form.
                var observed = gesture == Gesture.TypeText ?
                    frame with { Gesture = gesture, X = 402, Y = 289, FieldSize = new(634, 60) } : frame;
                if (gesture == Gesture.TypeText) demo = demo with { Target = new(observed.X, observed.Y) };
                return TutorialExport.Page(step with { Title = instruction, Instruction = instruction }, observed, demo, null, image);
            }).ToArray();
            book = book with { Pages = pages, Video = VideoPreset.Options[0] };
            var replay = Path.Combine(temp.FullName, "effects.html");
            var mp4 = Path.Combine(temp.FullName, "effects.mp4");
            await book.SaveAsync(replay, ExportKind.Replay, null, new Progress<string>(), default);
            string html = await File.ReadAllTextAsync(replay);
            Assert.DoesNotContain(AppContext.BaseDirectory, html);
            var assets = pages.SelectMany(p => p.Sounds).Append(ActionSounds.Completion).DistinctBy(c => c.File).ToArray();
            Assert.Equal(7, assets.Length);
            Assert.Contains("id=\"entry\"", html);
            Assert.Contains("Intl.Segmenter", html);
            Assert.Contains("volume('mute',audio", html);
            Assert.Contains("volume('music',bed", html);
            Assert.DoesNotContain("mouse_click.wav", html);
            Assert.Empty(pages[1].Cue);
            Assert.Equal("keyboard-click.mp3", Assert.Single(pages[1].Sounds).File);
            foreach (var asset in assets)
            {
                var path = asset.AssetPath;
                var mime = path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? "audio/mpeg" : "audio/wav";
                string encoded = Convert.ToBase64String(File.ReadAllBytes(path)).Replace("+", "\\u002B");
                Assert.Equal(2, html.Split($"data:{mime};base64,{encoded}").Length);
            }
            await book.SaveAsync(mp4, ExportKind.Video, null, new Progress<string>(), default);
            var clip = await Windows.Media.Editing.MediaClip.CreateFromFileAsync(
                await Windows.Storage.StorageFile.GetFileFromPathAsync(mp4));
            Assert.NotEmpty(clip.EmbeddedAudioTracks);
            Assert.InRange(clip.OriginalDuration.TotalSeconds, 15.2, 15.5);
            if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } folder)
                foreach (var file in new[] { replay, mp4 })
                    File.Copy(file, Path.Combine(folder, Path.GetFileName(file)), true);
            var quiet = book with { IncludeSounds = false };
            await quiet.SaveAsync(replay, ExportKind.Replay, null, new Progress<string>(), default);
            Assert.DoesNotContain("data:audio/wav", await File.ReadAllTextAsync(replay));
            Assert.DoesNotContain("MouseClick.mp3", await File.ReadAllTextAsync(replay));
            Assert.DoesNotContain("keyboard-click.mp3", await File.ReadAllTextAsync(replay));
            Assert.DoesNotContain("Complete.mp3", await File.ReadAllTextAsync(replay));
        }
        finally { temp.Delete(true); }
    });
}
