using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private readonly Popup volumePopup = new() { Placement = PlacementMode.Top, AllowsTransparency = true };
    internal readonly Slider MasterVolumeSlider = VolumeLevel(0);
    internal readonly Slider NarrationVolumeSlider = VolumeLevel(1);
    internal readonly Slider MusicVolumeSlider = VolumeLevel(1);
    internal readonly Slider EffectsVolumeSlider = VolumeLevel(0);
    internal double MasterGain => MasterVolumeSlider.Value / 100;
    internal double EffectsGain => MasterGain * EffectsVolumeSlider.Value / 100;
    private PlaybackVolume savedPlaybackVolume = new();
    private bool settingVolume;
    internal readonly ComboBox TrackPicker = new() { ItemsSource = MusicSelection.AvailableTracks };
    internal readonly ComboBox VoicePicker = new() { MaxDropDownHeight = 255 };
    private readonly TextBlock voiceHint = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new(0, 7, 0, 4) };
    private readonly StackPanel voiceControls = new();
    private bool updatingVoice;

    private static Slider VolumeLevel(int minimum) => new()
    {
        Minimum = minimum, Maximum = 100, TickFrequency = 1, IsSnapToTickEnabled = true,
        IsMoveToPointEnabled = true, SmallChange = 1, LargeChange = 5, Value = 100
    };

    private sealed record VoiceOption(EdgeVoice Voice)
    {
        public override string ToString()
        {
            string name = Voice.Name.Split(" Online (Natural)", StringSplitOptions.None)[0];
            if (name.StartsWith("Microsoft ", StringComparison.Ordinal)) name = name[10..];
            return $"{name}   ·   {Voice.Lang}";
        }
    }

    private void UpdateVoiceHint() => voiceHint.Text = voiceEnabled
        ? "Changing voice sends uncached scripts to Microsoft for narration."
        : "Narration is off. Choose a voice now and turn it on when ready.";

    private void SyncVoicePicker()
    {
        updatingVoice = true;
        try
        {
            var options = VoiceChoices().Select(v => new VoiceOption(v)).ToArray();
            VoicePicker.ItemsSource = options;
            VoicePicker.SelectedItem = options.First(v => v.Voice.Id == preferredVoice.Id);
        }
        finally { updatingVoice = false; }
    }

    internal async Task LoadPopupVoicesAsync()
    {
        if (catalog.Length > 0 || closed || !HasProject) return;
        voiceHint.Text = "Loading Microsoft Edge voices…";
        bool loaded = await EnsureVoiceCatalogAsync();
        if (closed || !HasProject) return;
        if (!loaded) voiceHint.Text = "Could not load Edge voices. Reopen this list to retry.";
    }

    private void ConfigurePickers()
    {
        foreach (var picker in new[] { TrackPicker, VoicePicker })
        {
            picker.Style = (Style)FindResource(typeof(ComboBox));
            picker.Margin = new(0, 10, 0, 0);
            picker.PreviewMouseWheel += (_, e) => { if (!picker.IsDropDownOpen) e.Handled = true; };
            picker.PreviewKeyDown += (_, e) =>
            {
                if (picker.IsDropDownOpen || e.Key is not (Key.Up or Key.Down or Key.Enter or Key.Space)) return;
                picker.IsDropDownOpen = true;
                e.Handled = true;
            };
        }
        AutomationProperties.SetName(TrackPicker, "Background music track");
        AutomationProperties.SetName(VoicePicker, "Narrator voice");
        TrackPicker.SelectionChanged += (_, _) =>
        {
            if (!HasProject || TrackPicker.SelectedItem is not string track || track == Music.Selection.DisplayTrack) return;
            Music.SelectTrack(track);
            SaveMusicSelection();
        };
        VoicePicker.DropDownOpened += async (_, _) => await LoadPopupVoicesAsync();
        VoicePicker.SelectionChanged += (_, _) =>
        {
            if (updatingVoice || VoicePicker.SelectedItem is not VoiceOption option || option.Voice.Id == preferredVoice.Id) return;
            if (!CanChangeVoice()) { SyncVoicePicker(); return; }
            if (player.IsEnabled) StopPlayback(keepFrame: true);
            if (!SaveNarrator(option.Voice))
            {
                SyncVoicePicker();
                voiceHint.Text = "Could not save this voice. Check local storage and retry.";
            }
        };
        voiceControls.Children.Add(VoicePicker);
        voiceHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        voiceControls.Children.Add(voiceHint);
        var settings = ActionButton("Voice settings…");
        settings.Margin = new(0, 4, 0, 0);
        settings.Click += VoiceOptionsClick;
        voiceControls.Children.Add(settings);
    }

    private void ConfigureVolume()
    {
        var body = new StackPanel();
        var sliders = new[] { MasterVolumeSlider, NarrationVolumeSlider, MusicVolumeSlider, EffectsVolumeSlider };
        void Row(string label, Slider slider)
        {
            AutomationProperties.SetName(slider, label + " volume");
            var header = new DockPanel { Margin = new(0, 0, 0, 6) };
            var value = new TextBlock { Text = $"{(int)slider.Value}%" };
            value.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(value, Dock.Right);
            header.Children.Add(value);
            header.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold });
            slider.ValueChanged += (_, _) => value.Text = $"{(int)slider.Value}%";
            body.Children.Add(header);
            body.Children.Add(slider);
        }
        void Divider()
        {
            var divider = new Border { Height = 1, Margin = new(0, 10, 0, 10) };
            divider.SetResourceReference(Border.BackgroundProperty, "Line");
            body.Children.Add(divider);
        }
        ConfigurePickers();
        Row("Master volume", MasterVolumeSlider);
        AutomationProperties.SetName(MasterVolumeSlider, "Master volume");
        Divider();
        Row("Narration", NarrationVolumeSlider);
        body.Children.Add(voiceControls);
        Divider();
        Row("Effects", EffectsVolumeSlider);
        if (MusicSelection.AvailableTracks.Length > 1)
        {
            Divider();
            Row("Music", MusicVolumeSlider);
            body.Children.Add(TrackPicker);
        }
        var panel = new Border { Child = body, Width = 300, CornerRadius = new(9), Padding = new(14, 12, 14, 14),
            BorderThickness = new(1), Margin = new(0, 0, 0, 4) };
        panel.SetResourceReference(Border.BackgroundProperty, "Surface");
        panel.SetResourceReference(Border.BorderBrushProperty, "Edge");
        panel.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        volumePopup.Child = panel;
        // Keep the popup in the window resource tree for theme and high-contrast changes.
        ((Panel)MasterVolume.Parent).Children.Add(volumePopup);
        var leave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
        leave.Tick += (_, _) =>
        {
            leave.Stop();
            if (panel.IsMouseOver || volumePopup.PlacementTarget?.IsMouseOver == true ||
                panel.IsMouseCaptureWithin || panel.IsKeyboardFocusWithin ||
                TrackPicker.IsDropDownOpen || VoicePicker.IsDropDownOpen) return;
            volumePopup.IsOpen = false;
        };
        void CheckLeave(object sender, MouseEventArgs args) => leave.Start();
        ToolTipService.SetIsEnabled(MasterVolume, false);
        MasterVolume.MouseEnter += (_, _) => OpenVolume();
        MasterVolume.MouseLeave += CheckLeave;
        MasterVolume.Click += (_, _) =>
        {
            OpenVolume();
            MasterVolumeSlider.Focus();
        };
        MasterVolume.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Up && e.Key != Key.Down) return;
            OpenVolume();
            MasterVolumeSlider.Focus();
            e.Handled = true;
        };
        panel.MouseLeave += CheckLeave;
        panel.LostKeyboardFocus += (_, _) => leave.Start();
        foreach (var picker in new[] { TrackPicker, VoicePicker })
            picker.DropDownClosed += (_, _) =>
            {
                if (volumePopup.IsOpen && Mouse.PrimaryDevice.DirectlyOver != null &&
                    InputManager.Current.MostRecentInputDevice is MouseDevice) volumePopup.PlacementTarget?.Focus();
                leave.Start();
            };
        panel.PreviewKeyDown += (_, e) =>
        {
            if (TrackPicker.IsDropDownOpen || VoicePicker.IsDropDownOpen) return;
            if (e.Key != Key.Escape && !(e.Key == Key.Enter && sliders.Any(slider => slider.IsKeyboardFocusWithin))) return;
            volumePopup.PlacementTarget?.Focus();
            volumePopup.IsOpen = false;
            e.Handled = true;
        };
        MasterVolumeSlider.ValueChanged += (_, _) =>
        {
            MasterVolumeIcon.Text = MasterGain == 0 ? "\uE74F" : "\uE767";
            ApplyPlaybackLevels();
        };
        NarrationVolumeSlider.ValueChanged += (_, _) =>
        {
            if (settingVolume || !HasProject) return;
            int value = (int)NarrationVolumeSlider.Value;
            Music.Selection = Music.Selection with { SpeechLevel = value == 100 ? null : value };
        };
        MusicVolumeSlider.ValueChanged += (_, _) =>
        {
            if (!settingVolume && HasProject)
                Music.Selection = Music.Selection with { Level = (int)MusicVolumeSlider.Value };
        };
        EffectsVolumeSlider.ValueChanged += (_, _) => ApplyPlaybackLevels();
        volumePopup.Closed += (_, _) =>
        {
            TrackPicker.IsDropDownOpen = VoicePicker.IsDropDownOpen = false;
            leave.Stop();
            SaveVolumes();
        };
        // Apply to live audio immediately, but write the ZIP only when adjustment finishes.
        foreach (var slider in sliders)
        {
            slider.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler((_, _) =>
            {
                SaveVolumes();
                if (slider.IsKeyboardFocusWithin) MasterVolume.Focus();
                leave.Start();
            }), true);
            slider.KeyUp += (_, _) => SaveVolumes();
        }
        try { savedPlaybackVolume = profile.ReadPlaybackVolume(); }
        catch (Exception ex) when (ProjectFailure(ex)) { savedPlaybackVolume = new(); }
        MasterVolumeSlider.Value = savedPlaybackVolume.Master;
        EffectsVolumeSlider.Value = savedPlaybackVolume.Effects;
        PlaybackSounds.IsChecked = savedPlaybackVolume.ActionSounds;
        Deactivated += (_, _) => volumePopup.IsOpen = false;
        Closed += (_, _) => { leave.Stop(); volumePopup.IsOpen = false; };
    }

    private void ApplyPlaybackLevels()
    {
        reader.Volume = Music.Selection.SpeechVolume * MasterGain;
        musicPlayer?.SetVolume(Music.Selection.Volume * MasterGain);
        if (effects != null) effects.MasterGain = EffectsGain;
    }

    internal void SaveVolumes()
    {
        SaveMusicSelection();
        SavePlaybackVolume();
    }

    private void SavePlaybackVolume()
    {
        var volume = new PlaybackVolume((int)MasterVolumeSlider.Value, (int)EffectsVolumeSlider.Value, PlaybackSounds.IsChecked == true);
        if (volume == savedPlaybackVolume) return;
        try
        {
            profile.SavePlaybackVolume(volume);
            savedPlaybackVolume = volume;
        }
        catch (Exception ex) when (ProjectFailure(ex))
        { Show("Playback settings changed for this session. Could not save them on this device.", true); }
    }

    private void SyncVolumeSliders(MusicSelection mix)
    {
        settingVolume = true;
        try
        {
            NarrationVolumeSlider.Value = mix.SpeechLevel ?? 100;
            MusicVolumeSlider.Value = mix.Level;
        }
        finally { settingVolume = false; }
    }

    internal void OpenVolume()
    {
        if (!HasProject || volumePopup.IsOpen) return;
        volumePopup.PlacementTarget = MasterVolume;
        volumePopup.HorizontalOffset = MasterVolume.ActualWidth - ((Border)volumePopup.Child).Width;
        SyncVoicePicker();
        UpdateVoiceHint();
        SyncVolumeSliders(Music.Selection);
        if (IsVisible) volumePopup.IsOpen = true;
    }
}
