using System.Globalization;
using System.IO;
using System.Speech.Synthesis;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

public sealed partial class StudioWorkflowTests
{
    [Fact]
    public Task TranscriptIsOptionalBoundedAndSeparateFromGuideEdits() => Sta(async () =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_transcript_");
        try
        {
            var choices = new RecordingChoices();
            Assert.False(choices.Selected.Microphone);
            choices.Microphone.IsChecked = true;
            Assert.True(choices.Selected.Microphone);
            using var notes = new SpokenContext();
            notes.Append("First part.");
            notes.Pause();
            notes.Append("Second part.");
            Assert.Equal("First part. Second part.", notes.Text);
            notes.Append(new string('x', RequestPreview.TranscriptLimit));
            Assert.True(notes.Full);
            await notes.StopAsync();

            var source = Calculation();
            var path = ProjectFile.NewPath(root.FullName, "Practice");
            var copy = ProjectFile.NewPath(root.FullName, "Copy");
            using (var file = ProjectFile.Create(path, source, [], MusicSelection.NewGuide, PortableVoice, transcript: notes.Text))
            {
                Assert.Throws<StudioException>(() => file.SaveTranscript(new string('x', RequestPreview.TranscriptLimit + 1)));
                Assert.Equal(notes.Text, file.Transcript);
            }
            using var profile = new LocalProfile(root.FullName);
            var studio = new MainWindow(profile, false);
            const string updated = "Check both totals.";
            try
            {
                studio.TryOpenProjectFile(path);
                Assert.Equal(Visibility.Visible, studio.TranscriptPanel.Visibility);
                Assert.False(studio.IncludeTranscript.IsChecked);
                studio.IncludeTranscript.IsChecked = true;
                studio.SaveTranscript(updated);
                Assert.False(studio.IncludeTranscript.IsChecked);
                Assert.DoesNotContain(updated, JsonSerializer.Serialize(studio.ExportPages()));
                studio.SaveProjectCopy(copy);
                studio.SaveTranscript("");
                Assert.Equal(Visibility.Collapsed, studio.TranscriptPanel.Visibility);
            }
            finally { studio.Close(); }
            using var original = ProjectFile.Open(path);
            using var duplicate = ProjectFile.Open(copy);
            Assert.Null(original.Transcript);
            Assert.Equal(updated, duplicate.Transcript);
            Assert.Equal(source.Timeline.Revision, duplicate.Editor.Current.Revision);
            string Payload(string? text = null) => RequestPreview.Create(source.Timeline, source.Timeline.Steps[0].Id,
                false, "fixture", "Clarify the goal", true, source, true, text).Content;
            Assert.DoesNotContain("spokenContext", Payload());
            using var json = JsonDocument.Parse(Payload(duplicate.Transcript));
            Assert.Equal(updated, json.RootElement.GetProperty("spokenContext").GetString());
            Assert.DoesNotContain("123", Payload());
            Assert.Throws<StudioException>(() => Payload("invalid\u0001"));
        }
        finally { root.Delete(true); }
    });

    [Fact]
    [Trait("Category", "Desktop")]
    public Task AudioPopupKeepsBothNestedListsOpenAndShowsAllLevels() => Sta(async () =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_popup_window_");
        try
        {
            using var profile = new LocalProfile(root.FullName);
            var voices = new TaskCompletionSource<EdgeVoice[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var studio = new MainWindow(profile, false, new(null, TimeProvider.System),
                synthesize: (_, _, _) => Task.FromResult(new byte[1800]), loadVoices: _ => voices.Task);
            try
            {
                studio.SwitchTo(null);
                studio.ShowActivated = false;
                studio.Show();
                studio.OpenVolume();
                var popup = ((Panel)studio.Narrate.Parent).Children.OfType<Popup>().Single();
                var panel = (Border)popup.Child;
                await Task.Delay(120);
                Assert.True(popup.IsOpen);
                var height = panel.ActualHeight;
                Assert.Equal(100, studio.MasterVolumeSlider.Value);
                Assert.True(studio.MasterVolumeSlider.IsVisible && studio.NarrationVolumeSlider.IsVisible &&
                    studio.MusicVolumeSlider.IsVisible);
                studio.VoicePicker.IsDropDownOpen = true;
                await Task.Delay(100);
                voices.SetResult([PortableVoice, new("en-GB-SoniaNeural", "Microsoft Sonia Online (Natural)", "en-GB")]);
                await Task.Delay(450);
                Assert.True(popup.IsOpen);
                Assert.True(studio.VoicePicker.IsDropDownOpen);
                Assert.Equal(2, studio.VoicePicker.Items.Count);
                studio.VoicePicker.IsDropDownOpen = false;
                studio.OpenVolume();
                await Task.Delay(150);
                Assert.True(popup.IsOpen);
                Assert.True(panel.ActualHeight >= height);
                studio.TrackPicker.IsDropDownOpen = true;
                await Task.Delay(450);
                Assert.True(popup.IsOpen);
                Assert.True(studio.TrackPicker.IsDropDownOpen);
                Assert.Equal(MusicSelection.Tracks.Length, studio.TrackPicker.Items.Count);
                studio.TrackPicker.IsDropDownOpen = false;
            }
            finally { studio.Close(); }
        }
        finally { root.Delete(true); }
    });

    [Fact]
    public Task CachedEdgeVoicesAreAvailableBeforeNetworkRefreshAfterRestart() => Sta(async () =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_voice_catalog_");
        try
        {
            var second = new EdgeVoice("en-GB-SoniaNeural", "Microsoft Sonia Online (Natural)", "en-GB");
            using (var profile = new LocalProfile(root.FullName))
            {
                var first = new MainWindow(profile, false, new(null, TimeProvider.System), loadVoices: _ =>
                    Task.FromResult<EdgeVoice[]>([PortableVoice, second, second]));
                try { Assert.True(await first.RefreshVoiceCatalogAsync()); }
                finally { first.Close(); }
                var catalog = profile.ReadVoiceCatalog()!;
                Assert.Equal(2, catalog.Voices.Length);
                profile.SaveVoiceCatalog(catalog with { FetchedAt = DateTimeOffset.UtcNow.AddDays(-8) });
            }
            using var reopenedProfile = new LocalProfile(root.FullName);
            var response = new TaskCompletionSource<EdgeVoice[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reopened = new MainWindow(reopenedProfile, false, new(null, TimeProvider.System), loadVoices: _ => response.Task);
            try
            {
                reopened.SwitchTo(null);
                reopened.OpenVolume();
                Assert.Equal(2, reopened.VoicePicker.Items.Count);
                Assert.Contains("Ava", reopened.VoicePicker.SelectedItem.ToString());
                var refresh = reopened.RefreshVoiceCatalogAsync();
                await reopened.LoadPopupVoicesAsync();
                Assert.Equal(2, reopened.VoicePicker.Items.Count);
                response.SetException(new IOException("Offline fixture"));
                Assert.True(await refresh);
                Assert.Equal(2, reopened.VoicePicker.Items.Count);
                Assert.Equal(2, reopenedProfile.ReadVoiceCatalog()!.Voices.Length);
            }
            finally { reopened.Close(); }
        }
        finally { root.Delete(true); }
    });

    [Fact]
    public Task AudioPopupChoicesPersistWithoutUnmutingOrSendingScriptsOnHover() => Sta(async () =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_audio_popup_");
        try
        {
            var path = ProjectFile.NewPath(root.FullName, "Popup choices");
            ProjectFile.Create(path, Calculation(), [], MusicSelection.NewGuide, PortableVoice).Dispose();
            using var profile = new LocalProfile(root.FullName);
            var second = new EdgeVoice("en-GB-SoniaNeural", "Microsoft Sonia Online (Natural) - English (United Kingdom)", "en-GB");
            int requests = 0, scripts = 0;
            var loaded = new TaskCompletionSource<EdgeVoice[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var studio = new MainWindow(profile, false, new(null, TimeProvider.System),
                synthesize: (_, _, _) => { scripts++; return Task.FromResult(new byte[1800]); },
                loadVoices: _ => ++requests == 1 ? Task.FromException<EdgeVoice[]>(new IOException()) : loaded.Task);
            var expectedMusic = MusicSelection.NewGuide;
            bool hasTechPulse = MusicSelection.AvailableTracks.Contains("Tech Pulse");
            try
            {
                studio.TryOpenProjectFile(path);
                studio.OpenVolume();
                var popup = ((Panel)studio.Narrate.Parent).Children.OfType<Popup>().Single();
                var panel = (Border)popup.Child;
                Assert.Equal(0, requests);
                Assert.Single(studio.VoicePicker.Items);
                Assert.Equal(MusicSelection.AvailableTracks.Length > 1, studio.TrackPicker.Parent != null);
                await studio.LoadPopupVoicesAsync();
                Assert.Single(studio.VoicePicker.Items);
                Assert.Contains("Ava", studio.VoicePicker.SelectedItem.ToString());
                var pending = studio.LoadPopupVoicesAsync();
                studio.OpenVolume();
                loaded.SetResult([second, PortableVoice]);
                await pending;
                Assert.Equal(expectedMusic.DisplayTrack, studio.TrackPicker.SelectedItem);
                Assert.Equal(MusicSelection.AvailableTracks, studio.TrackPicker.Items.Cast<string>().ToArray());
                if (hasTechPulse)
                {
                    studio.TrackPicker.SelectedItem = "Tech Pulse";
                    studio.MusicVolumeSlider.Value = 13;
                    studio.TrackPicker.SelectedItem = "Off";
                    Assert.False(studio.MusicToggle.IsChecked);
                    Push(studio.MusicToggle);
                    Assert.Equal("Tech Pulse", studio.TrackPicker.SelectedItem);
                    expectedMusic = new("Tech Pulse", 13);
                }
                Assert.Equal(expectedMusic, studio.Music.Selection);
                studio.OpenVolume();
                await studio.LoadPopupVoicesAsync();
                Assert.Equal(2, requests);
                Assert.Equal(0, scripts);
                Assert.Equal(1, studio.VoicePicker.SelectedIndex);
                Push(studio.Narrate);
                studio.VoicePicker.SelectedIndex = 0;
                await studio.AudioPreparation;
                Assert.Equal(second, profile.ReadVoice());
                Assert.False(studio.Narrate.IsChecked);
                Assert.Equal(0, scripts);
                Assert.Equal(expectedMusic, studio.Music.Selection);
                Push(studio.Narrate);
                studio.VoicePicker.SelectedIndex = 1;
                await studio.AudioPreparation;
                Assert.True(scripts > 0);
                studio.VoicePicker.SelectedIndex = 0;
                await studio.AudioPreparation;
                Assert.Equal(second, profile.ReadVoice());
                if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } folder)
                {
                    void RenderPopup(string name)
                    {
                        panel.InvalidateMeasure();
                        panel.Measure(new Size(300, 400));
                        panel.Arrange(new Rect(panel.DesiredSize));
                        panel.UpdateLayout();
                        var image = new RenderTargetBitmap((int)panel.ActualWidth, (int)Math.Ceiling(panel.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                        image.Render(panel);
                        File.WriteAllBytes(Path.Combine(folder, name + ".png"), TutorialExport.Encode(image));
                    }
                    RenderPopup("master-volume");
                }
            }
            finally { studio.Close(); }
            using var reopened = ProjectFile.Open(path);
            Assert.Equal(second, reopened.Voice);
            Assert.Equal(expectedMusic, reopened.Music);
            Assert.NotEmpty(reopened.Audio);
        }
        finally { root.Delete(true); }
    });

    [Fact]
    public Task LevelsAreIndependentAndTypingTracksThePlayhead() => Sta(() =>
    {
        var root = Directory.CreateTempSubdirectory("SnapStep_mix_");
        try
        {
            var path = ProjectFile.NewPath(root.FullName, "Mix");
            var source = Calculation();
            var first = source.Events[0] with { FieldSize = new(145, 30) };
            Assert.False((first with { FieldSize = new(999, 30) }).Valid);
            source = source with { Events = source.Events.SetItem(0, first) };
            ProjectFile.Create(path, source, [], MusicSelection.NewGuide, PortableVoice).Dispose();
            using var profile = new LocalProfile(root.FullName);
            var studio = new MainWindow(profile, false);
            try
            {
                studio.TryOpenProjectFile(path);
                studio.MasterVolume.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
                Assert.Equal(100, studio.NarrationVolumeSlider.Value);
                studio.NarrationVolumeSlider.Value = 62;
                Assert.Equal(.62, studio.Music.Selection.SpeechVolume);
                Assert.Equal(.05, studio.Music.Selection.Volume);
                Assert.Equal(5, studio.MusicVolumeSlider.Value);
                studio.MusicVolumeSlider.Value = 18;
                studio.MasterVolumeSlider.Value = 0;
                Assert.Equal(0, studio.MasterGain);
                Assert.Equal(MusicSelection.NewGuide.Available, studio.MusicToggle.IsChecked == true);
                Assert.True(studio.Narrate.IsChecked);
                Assert.Equal(.62, studio.Music.Selection.SpeechVolume);
                Assert.Equal(.18, studio.Music.Selection.Volume);
                studio.MasterVolumeSlider.Value = 40;
                studio.EffectsVolumeSlider.Value = 35;
                Assert.Equal(.14, studio.EffectsGain, 6);
                Push(studio.PlaybackSounds);
                studio.SaveVolumes();
                Assert.Equal(new PlaybackVolume(40, 35, false), profile.ReadPlaybackVolume());
                Assert.Equal(new PlaybackVolume(40), System.Text.Json.JsonSerializer.Deserialize<PlaybackVolume>("""{"Master":40}"""));
                if (Environment.GetEnvironmentVariable("SNAPSTEP_TEST_VISUALS") is { } folder)
                {
                    var popup = ((Panel)studio.Narrate.Parent).Children.OfType<Popup>().Single();
                    var panel = (Border)popup.Child;
                    panel.Measure(new Size(300, 260));
                    panel.Arrange(new Rect(panel.DesiredSize));
                    panel.UpdateLayout();
                    var image = new RenderTargetBitmap((int)panel.ActualWidth, (int)Math.Ceiling(panel.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                    image.Render(panel);
                    File.WriteAllBytes(Path.Combine(folder, "volume.png"), TutorialExport.Encode(image));
                }
                if (MusicSelection.NewGuide.Available)
                {
                    Push(studio.MusicToggle);
                    Assert.Equal(0, studio.Music.Selection.Volume);
                    Push(studio.MusicToggle);
                }
                Assert.Equal(.18, studio.Music.Selection.Volume);
                Assert.Equal(.62, studio.Music.Selection.SpeechVolume);
                Push(studio.Narrate);
                var typingStep = studio.Seek.Segments[0];
                double actionStart = typingStep.End - typingStep.Step.Seconds;
                studio.Seek.Value = actionStart + .1;
                var field = studio.RecordingOverlay.Children.OfType<Border>().Single(b => b.Child is TextBlock);
                var value = (TextBlock)field.Child;
                Assert.Equal(Visibility.Visible, field.Visibility);
                Assert.Equal("", value.Text);
                studio.Seek.Value = actionStart + 2;
                if (SystemParameters.ClientAreaAnimation) Assert.Equal("1▏", value.Text);
                RenderStudio(studio, "typing-middle");
                studio.Seek.Value = actionStart + 3.9;
                Assert.Equal("123", value.Text);
                Assert.Equal(HorizontalAlignment.Right, value.HorizontalAlignment);
                studio.Seek.Value = actionStart + .2;
                Assert.Equal("", value.Text);
                RenderStudio(studio, "typing-start");
            }
            finally { studio.Close(); }
            var another = new MainWindow(profile, false);
            try
            {
                Assert.Equal(.4, another.MasterGain);
                Assert.Equal(.14, another.EffectsGain, 6);
                Assert.False(another.PlaybackSounds.IsChecked);
            }
            finally { another.Close(); }
            using var reopened = ProjectFile.Open(path);
            Assert.Equal(.62, reopened.Music.SpeechVolume);
            Assert.Equal(.18, reopened.Music.Volume);
            Assert.Equal(first.FieldSize, reopened.Recording.Events[0].FieldSize);
        }
        finally { root.Delete(true); }
        return Task.CompletedTask;
    });

    [Fact]
    public void TypingFramesKeepSpeechLeadAndWholeGraphemes()
    {
        const string text = "a\u0301🙂";
        Assert.Equal("a\u0301▏", TypingPlayback.At(text, StringInfo.ParseCombiningCharacters(text), 2.5, 1, 4));
        var page = new TutorialPage("Example", "Type", "Type", text, "", 4, [], []) { TypingSize = [.4, .1], InputStart = 1 };
        var frames = TypingPlayback.Frames(page, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(page.VideoSeconds(2))).ToArray();
        Assert.Equal(new[] { "", "▏", "a\u0301▏", text }, frames.Select(f => f.Text));
        Assert.Equal(TimeSpan.FromSeconds(3), frames[0].Duration);
        Assert.Equal(6, frames.Sum(f => f.Duration.TotalSeconds), 5);
    }

    [Fact, Trait("Category", "LocalDictation")]
    public Task WindowsDictationRecognizesSyntheticWaveWithoutMicrophone() => Sta(async () =>
    {
        using var wav = new MemoryStream();
        using (var synth = new SpeechSynthesizer())
        {
            synth.SetOutputToWaveStream(wav);
            synth.Speak("Open the calculator. Add two numbers. This is a test.");
            synth.SetOutputToNull();
        }
        wav.Position = 0;
        using var context = new SpokenContext();
        context.Start(wav);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (context.Status == "Mic on") await Task.Delay(40, timeout.Token);
        Assert.False(context.Failed);
        Assert.False(string.IsNullOrWhiteSpace(context.Text));
        await context.StopAsync();
    });
}
