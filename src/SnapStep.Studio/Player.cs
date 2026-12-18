using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private readonly Stopwatch clock = new();
    private readonly DispatcherTimer player = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(25) };
    private static readonly double[] Rates = [0.5, 0.75, 1, 1.25, 1.5, 2];
    private bool writingSeek, positioning, previewPosition;
    private double playhead;
    private readonly Dictionary<string, double> voiceLengths = [];
    private StepScrubber.Span segment = null!;
    internal double ActionPosition { get; private set; }
    private double fraction;
    private bool speaking;
    private EffectPlayer? effects;
    private MusicPlayer? musicPlayer;
    private MusicSelection savedMusic = MusicSelection.Default;
    private SoundCue[] cues = [];

    private void LoadMusic(Guid? id)
    {
        musicPlayer?.Dispose();
        try { savedMusic = projectFile?.Music ?? profile.ReadMusic(id); }
        catch (Exception ex) when (ProjectFailure(ex))
        {
            savedMusic = MusicSelection.Default;
            Show("Could not read this guide’s music setting. Choose a track in Settings.", true);
        }
        Music.Selection = savedMusic;
    }

    private void PlayMusic(bool restart)
    {
        musicPlayer ??= new MusicPlayer(() =>
        {
            if (!closed) Show("The background track could not play. Check the app’s Assets folder.", true);
        });
        musicPlayer.Play(Music.Selection, restart, MasterGain);
    }

    internal void SaveMusicSelection()
    {
        if (!HasProject || closed || Music.Selection == savedMusic) return;
        try
        {
            if (projectFile != null) projectFile.SaveMusic(Music.Selection);
            else profile.SaveMusic(recording?.Id, Music.Selection);
            savedMusic = Music.Selection;
        }
        catch (Exception ex) when (ProjectFailure(ex))
        { Show("Music changed for this session. Could not remember it on this device.", true); }
    }

    private void MusicToggled(object sender, RoutedEventArgs e)
    {
        if (MusicToggle.IsChecked == Music.Selection.Enabled) return;
        Music.SetEnabled(MusicToggle.IsChecked == true);
        SaveMusicSelection();
    }

    private void PlaybackSoundsClick(object sender, RoutedEventArgs e)
    {
        if (PlaybackSounds.IsChecked != true) effects?.Stop();
        else if (player.IsEnabled) PrepareEffects();
    }

    private void PrepareEffects()
    {
        cues = displayed == null || PlaybackSounds.IsChecked != true ? [] : ActionSounds.Schedule(displayed, Active.Seconds);
        if (PlaybackSounds.IsChecked != true) return;
        effects ??= new EffectPlayer(() =>
        {
            if (!closed) Show("An action sound could not play. Check the app’s Assets folder.", true);
        });
        effects.MasterGain = MasterGain;
        effects.Prepare(cues);
        effects.Prepare([ActionSounds.Completion]);
    }

    private void ConfigurePlayer()
    {
        Seek.PreviewStep = ShowScrubPreview;
        Seek.HidePreview = CloseScrubPreview;
        Seek.DescribeStep = ScrubCardFor;
        ConfigureVolume();
        Music.Changed += () =>
        {
            var choice = Music.Selection;
            ApplyPlaybackLevels();
            SyncVolumeSliders(choice);
            MusicToggle.IsChecked = choice.Enabled;
            if (TrackPicker.SelectedItem as string != choice.Track) TrackPicker.SelectedItem = choice.Track;
            MusicToggle.ToolTip = choice.Enabled && !choice.Available
                ? $"{choice.Track} is missing. Add the optional audio file to play it."
                : choice.Enabled
                ? $"Turn off music · {choice.Track} at {choice.Level}%"
                : $"Turn on music · {choice.TrackToEnable} at {choice.Level}%";
            if (player.IsEnabled) PlayMusic(false);
        };
        Speed.ItemsSource = Rates.Select(r => $"{r:0.##}×").ToArray();
        Speed.SelectedIndex = 2;
        player.Tick += (_, _) =>
        {
            if (!clock.IsRunning) return;
            var elapsed = clock.Elapsed.TotalSeconds;
            clock.Restart();
            var rate = Rates[Math.Max(0, Speed.SelectedIndex)];
            double next = playhead + elapsed * rate;
            if (speaking)
            {
                // Never skip a spoken instruction, even during a slow cache miss.
                double lead = next - segment.Start - ActionPosition;
                // Keep room for the demonstration inside its fixed step width,
                // even when an uncached voice needs longer than expected.
                if (lead >= voiceLengths[Active.Id])
                    Retime(lead + 1);
                playhead = next;
                UpdateCamera();
                UpdatePosition();
                return;
            }
            // End the segment at the shortened hold, without accelerating the clock.
            next = Math.Min(next, segment.End);
            if (PlaybackSounds.IsChecked == true)
                foreach (var cue in cues)
                {
                    double at = segment.Start + voiceLengths[Active.Id] + cue.At;
                    if (playhead < at && next >= at) effects?.Play(cue, rate);
                }
            Locate(next);
            // Only a running clock can finish a guide. Seek and step navigation never ring.
            if (playhead >= Seek.Maximum && PlaybackSounds.IsChecked == true)
                effects?.Play(ActionSounds.Completion, 1);
        };
        // Scrubbing pauses the clock so a timer tick cannot fight the thumb.
        Seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => StopPlayback(keepFrame: true)));
        ConfigureCueEditor();
    }

    private double Forecast(Step step) =>
        voiceEnabled ? audioCache!.Estimate(preferredVoice, SlideNarration.Script(step)) : 0;

    private double Duration(Step step)
    {
        var speech = voiceLengths[step.Id];
        if (step.IsTitleCard) return TitleCard.Duration(step.Seconds, speech);
        var demo = step.Demo ?? Demonstration.DefaultFor(step, recording?.At(step));
        return speech + ActionSounds.Duration(demo, step.Seconds);
    }

    private void Schedule(bool preserve)
    {
        writingSeek = true;
        try { Seek.SetSteps(timeline.Current.Steps, Duration, preserve); }
        finally { writingSeek = false; }
        segment = Seek.Segments.FirstOrDefault(s => s.Number >= StepIndex + 1) ?? Seek.Segments[^1];
    }

    private void Retime(double speech)
    {
        voiceLengths[Active.Id] = Math.Max(0, speech);
        Schedule(true);
    }

    private void SyncPlayer()
    {
        if (positioning) return;
        voiceLengths.Clear();
        foreach (var step in timeline.Current.Steps.Where(s => !s.Hidden)) voiceLengths[step.Id] = Forecast(step);
        Schedule(false);
        previewPosition = false;
        ActionPosition = fraction = 0;
        playhead = segment.Number < StepIndex + 1 ? Seek.Maximum : segment.Start;
        UpdateTransport();
    }

    private void VoiceTimingChanged()
    {
        if (!HasProject) return;
        if (!player.IsEnabled && !previewPosition) { SyncPlayer(); return; }
        foreach (var step in timeline.Current.Steps.Skip(StepIndex).Where(s => !s.Hidden))
            voiceLengths[step.Id] = Forecast(step);
        double spent = playhead - segment.Start - ActionPosition;
        Retime(spent + voiceLengths[Active.Id]);
        UpdateTransport();
    }

    private void SpeechFinished()
    {
        Retime(playhead - segment.Start - ActionPosition);
        UpdateTransport();
    }

    private void UpdatePosition()
    {
        static string Stamp(double t) => $"{(int)t / 60:00}:{(int)t % 60:00}";
        writingSeek = true;
        double position = playhead;
        Seek.Value = position;
        writingSeek = false;
        TimeLabel.Text = $"{Stamp(position)} / {Stamp(Seek.Maximum)}";
    }

    private void UpdateTransport()
    {
        UpdatePosition();
        PlayerStatus.Text = speaking ? "Narrating…" : Active.Hidden ? "Hidden in preview" : "";
        AutomationProperties.SetItemStatus(Seek, Active.Hidden ? PlayerStatus.Text :
            $"Step {timeline.Current.Steps.Take(StepIndex + 1).Count(s => !s.Hidden)} of {timeline.Current.Steps.Count(s => !s.Hidden)} · {ScrubAction(Active)} · {Active.Title}");
        PreviousButton.IsEnabled = timeline.Current.Steps.Take(StepIndex).Any(s => !s.Hidden);
        NextButton.IsEnabled = timeline.Current.Steps.Skip(StepIndex + 1).Any(s => !s.Hidden);
    }

    private void Locate(double at)
    {
        if (!initialized || !HasProject) return;
        playhead = Math.Clamp(at, 0, Seek.Maximum);
        segment = Seek.Segments.FirstOrDefault(s => playhead < s.End) ?? Seek.Segments[^1];
        var step = timeline.Current.Steps[segment.Number - 1];
        bool changed = selected != step.Id;
        ActionPosition = Math.Max(0, playhead - segment.Start - voiceLengths[step.Id]);
        fraction = playhead >= segment.End ? 1 : Math.Min(1, ActionPosition / step.Seconds);
        previewPosition = true;
        if (changed)
        {
            selected = step.Id;
            positioning = true;
            try { Refresh(); }
            finally { positioning = false; }
            if (player.IsEnabled)
            {
                effects?.Stop();
                PrepareEffects();
                SpeakSlide();
            }
        }
        if (changed || !player.IsEnabled) UpdateTransport();
        else UpdatePosition();
        RenderPosition();
        if (playhead >= Seek.Maximum) StopPlayback();
    }

    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!initialized || !HasProject || writingSeek) return;
        if (Dirty)
        {
            UpdateTransport();
            Show("Save your changes before moving the playhead.", true);
            return;
        }
        StopPlayback(keepFrame: true);
        Locate(e.NewValue);
    }

    private void PreviousClick(object sender, RoutedEventArgs e)
    {
        if (timeline.Current.Steps.Take(StepIndex).LastOrDefault(s => !s.Hidden) is { } step) SelectStep(step.Id);
    }

    private void NextClick(object sender, RoutedEventArgs e)
    {
        if (timeline.Current.Steps.Skip(StepIndex + 1).FirstOrDefault(s => !s.Hidden) is { } step) SelectStep(step.Id);
    }

    private void RestartClick(object sender, RoutedEventArgs e) => Play(true);

    private void PreviewClick(object sender, RoutedEventArgs e)
    {
        if (player.IsEnabled) StopPlayback(keepFrame: true);
        else Play(playhead >= Seek.Maximum);
    }

    private void Play(bool restart)
    {
        if (!HasProject || editingImage) return;
        if (Dirty) { Show("Save your changes to preview them.", true); return; }
        if (reviewing || busy != null || recordingWorkflow) return;
        if (player.IsEnabled) StopPlayback();
        CancelPick();
        if (restart) SyncPlayer();
        Locate(restart ? 0 : playhead);
        ClearOcr();
        Properties.IsEnabled = GuidedActions.IsEnabled = false;
        PlayIcon.Data = Geometry.Parse("M0 0 H5 V16 H0 Z M9 0 H14 V16 H9 Z");
        AutomationProperties.SetName(PlayButton, "Pause preview");
        clock.Restart();
        effects?.Stop();
        PrepareEffects();
        PlayMusic(restart || playhead == 0);
        player.Start();
        RenderPosition();
        if (playhead - segment.Start < voiceLengths[Active.Id]) SpeakSlide();
    }

    private void StopPlayback(bool keepFrame = false)
    {
        bool wasNarrating = speaking;
        if (speaking && playhead - segment.Start >= voiceLengths[Active.Id])
            Retime(playhead - segment.Start + .1);
        player.Stop();
        if (!keepFrame) ResetCamera();
        musicPlayer?.Pause();
        effects?.Stop();
        StopVoice();
        clock.Reset();
        if (wasNarrating && HasProject) UpdateTransport();
        Properties.IsEnabled = GuidedActions.IsEnabled = true;
        PlayIcon.Data = Geometry.Parse("M0 0 L14 8 0 16 Z");
        AutomationProperties.SetName(PlayButton, playhead >= Seek.Maximum ? "Replay" : "Play preview");
    }

    private void PlayerKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat || !initialized) return;
        if (editingImage)
        {
            if (e.Key == Key.Escape) { CancelImageEdit(); e.Handled = true; }
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O)
        {
            OpenProjectClick(sender, e);
            e.Handled = true;
            return;
        }
        if (HasProject && Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Z or Key.Y &&
            Keyboard.FocusedElement is not (TextBoxBase or ComboBox or ComboBoxItem))
        {
            ChangeHistory(e.Key == Key.Y);
            e.Handled = true;
            return;
        }
        if (!HasProject || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.Escape && (pickPoint != null || cueDrag != null)) { CancelPick(); e.Handled = true; return; }
        if (e.Key == Key.Escape && player.IsEnabled) { StopPlayback(); e.Handled = true; return; }
        if (Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem or Slider or ButtonBase or TabItem) return;
        switch (e.Key)
        {
            case Key.Space: PreviewClick(PlayButton, e); break;
            case Key.Left: PreviousClick(sender, e); break;
            case Key.Right: NextClick(sender, e); break;
            default: return;
        }
        e.Handled = true;
    }
}
