using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private readonly EdgeNarrator reader = new();
    private EdgeVoice preferredVoice = new("en-US-AvaNeural", "Microsoft Ava Online (Natural)", "en-US");
    private EdgeVoice defaultVoice;
    private EdgeVoice[] catalog = [];
    private DateTimeOffset catalogFetchedAt;
    private static readonly TimeSpan CatalogLifetime = TimeSpan.FromDays(7);
    private readonly Func<CancellationToken, Task<EdgeVoice[]>> loadVoices;
    private Task<EdgeVoice[]>? loadingVoices;
    private bool voiceEnabled = true;
    private int utterance;
    private readonly Func<EdgeVoice, string, double, Task<bool>> playNarration;
    private readonly Func<EdgeVoice, string, CancellationToken, Task<byte[]>> synthesize;
    private NarrationCache? audioCache;
    private long audioRevision;
    private CancellationTokenSource? preparation;
    private (string Voice, HashSet<string> Scripts)? preparing;
    internal Task AudioPreparation { get; private set; } = Task.CompletedTask;

    private void CancelPreparation()
    {
        preparation?.Cancel();
        preparation = null;
        preparing = null;
        VoiceDisclosure.Text = "";
    }

    internal void PrepareNarration(bool generate = true)
    {
        var snapshot = timeline.Current;
        audioRevision = snapshot.Revision;
        var scripts = snapshot.Steps.Where(s => !s.Hidden).Select(SlideNarration.Script).Distinct().ToArray();
        var voice = preferredVoice;
        generate &= voiceEnabled;
        if (generate && preparing is { } pending && pending.Voice == voice.Id && pending.Scripts.SetEquals(scripts))
            return;

        CancelPreparation();
        var job = new CancellationTokenSource();
        preparation = job;
        if (generate) preparing = (voice.Id, scripts.ToHashSet());
        AudioPreparation = PrepareAsync(audioCache!, voice, scripts, generate, job);
    }

    private async Task PrepareAsync(NarrationCache cache, EdgeVoice voice, string[] scripts, bool generate,
        CancellationTokenSource job)
    {
        try
        {
            await cache.PruneAsync(voice, scripts, job.Token);
            if (!generate) return;
            var clips = new Dictionary<string, byte[]>();
            long clipBytes = 0;
            for (int i = 0; i < scripts.Length; i++)
            {
                job.Token.ThrowIfCancellationRequested();
                VoiceDisclosure.Text = $"Preparing narration {i + 1}/{scripts.Length}";
                var clip = await cache.GetAsync(voice, scripts[i], job.Token);
                if (projectFile != null)
                {
                    if ((clipBytes += clip.Length) > ProjectFile.AudioLimit)
                        throw new System.IO.InvalidDataException("Narration exceeds the project limit.");
                    clips.Add(NarrationCache.Key(voice, scripts[i]), clip);
                }
            }
            if (preparation == job)
            {
                projectFile?.SaveAudio(clips);
                VoiceDisclosure.Text = "Narration ready";
                if (!closed && HasProject && !player.IsEnabled && !previewPosition) SyncPlayer();
            }
        }
        catch (Exception ex) when (EdgeNarrator.Unavailable(ex))
        {
            if (preparation != job || job.IsCancellationRequested || closed) return;
            VoiceDisclosure.Text = "Retry narration on play";
            Show("Project saved. Could not prepare the audio. Check your connection and local storage. Playback will retry.", true);
        }
        finally
        {
            if (preparation == job) { preparation = null; preparing = null; }
            job.Dispose();
        }
    }

    private void StopVoice()
    {
        if (speaking && stepPreview is { } preview) preview.Narration = Math.Max(preview.Narration, preview.Elapsed);
        speaking = false;
        utterance++;
        reader.Cancel();
    }

    private void DisableVoice()
    {
        CancelPreparation();
        StopVoice();
        voiceEnabled = false;
        if (HasProject) UpdateTransport();
        UpdateVoiceToggle();
    }

    private void UpdateVoiceToggle()
    {
        VoiceDisclosure.Visibility = Visible(voiceEnabled);
        Narrate.IsChecked = voiceEnabled;
        UpdateVoiceHint();
        Narrate.ToolTip = voiceEnabled ? $"Turn off {preferredVoice.Name} and stop preparing audio on save." :
            "Turn on Edge narration. Microsoft processes uncached scripts on save and playback.";
        SaveButton.ToolTip = voiceEnabled ? "Save edits and prepare missing narration with Microsoft Edge." : "Save edits locally.";
    }

    private void NarrationToggled(object sender, RoutedEventArgs e)
    {
        if (Narrate.IsChecked == voiceEnabled) return;
        if (voiceEnabled)
        {
            DisableVoice();
            Show("Narration off.");
            return;
        }

        voiceEnabled = true;
        UpdateVoiceToggle();
        Show(player.IsEnabled ? "Narration resumes on the next step." :
            "Narration on. Microsoft processes missing scripts on save and playback.");
    }

    private async void SpeakSlide()
    {
        if (!voiceEnabled || !player.IsEnabled) return;

        int id = ++utterance;
        speaking = true;
        UpdateTransport();
        bool success = await playNarration(preferredVoice, SlideNarration.Script(DisplayStep), Rates[Math.Max(0, Speed.SelectedIndex)]);
        if (id != utterance || closed || !player.IsEnabled) return;
        speaking = false;
        SpeechFinished();
        if (!success)
        {
            if (stepPreview == null) DisableVoice();
            Show("Edge could not finish narration. Check the connection or choose another voice in Voice settings.", true);
        }
    }

    private void ReadCachedVoices()
    {
        try
        {
            if (profile.ReadVoiceCatalog() is not { } saved) return;
            catalog = EdgeNarrator.NormalizeVoices(saved.Voices);
            catalogFetchedAt = saved.FetchedAt;
        }
        catch (Exception ex) when (ProjectFailure(ex)) { /* An unreadable cache can be rebuilt from the catalog. */ }
    }

    internal async Task<bool> RefreshVoiceCatalogAsync()
    {
        var now = DateTimeOffset.UtcNow;
        if (closed || catalog.Length > 0 && now >= catalogFetchedAt && now - catalogFetchedAt < CatalogLifetime)
            return catalog.Length > 0;
        Task<EdgeVoice[]>? request = null;
        try
        {
            request = loadingVoices ??= loadVoices(lifetime.Token);
            var loaded = EdgeNarrator.NormalizeVoices(await request);
            if (closed || loaded.Length == 0) return catalog.Length > 0;
            if (loadingVoices != request) return catalog.Length > 0;
            catalog = loaded;
            catalogFetchedAt = DateTimeOffset.UtcNow;
            try { profile.SaveVoiceCatalog(new(catalogFetchedAt, catalog)); }
            catch (Exception ex) when (ProjectFailure(ex)) { /* Use the list in memory when the cache cannot be written. */ }
            if (HasProject)
            {
                SyncVoicePicker();
                UpdateVoiceHint();
            }
            return true;
        }
        catch (Exception ex) when (EdgeNarrator.Unavailable(ex)) { return catalog.Length > 0; }
        finally { if (request != null && loadingVoices == request) loadingVoices = null; }
    }

    private Task<bool> EnsureVoiceCatalogAsync() => catalog.Length == 0 ? RefreshVoiceCatalogAsync() : Task.FromResult(true);

    private bool CanChangeVoice()
    {
        if (closed || !HasProject) return false;
        if (Dirty) { Show("Save your step changes before editing voice settings.", true); return false; }
        if (busy != null || recordingWorkflow || reviewing) { Show("Finish the current review first."); return false; }
        return true;
    }

    private bool SaveNarrator(EdgeVoice voice)
    {
        try
        {
            projectFile?.SaveVoice(voice);
            profile.SaveVoice(voice);
            defaultVoice = voice;
        }
        catch (Exception ex) when (ProjectFailure(ex))
        {
            if (projectFile?.Voice != voice) return false;
            Show("Voice saved in this project only. Could not update the default voice.", true);
        }
        preferredVoice = voice;
        UpdateVoiceToggle();
        PrepareNarration();
        return true;
    }

    private async void VoiceOptionsClick(object sender, RoutedEventArgs e)
    {
        volumePopup.IsOpen = false;
        if (!CanChangeVoice()) return;
        StopPlayback();
        reviewing = true;
        try
        {
            if (catalog.Length == 0) Show("Loading Microsoft Edge voices…");
            if (!await EnsureVoiceCatalogAsync() && !closed)
                Show("The online voice list did not load. Reopen the voice list to retry.", true);
            if (!closed) ChooseVoice();
        }
        finally { reviewing = false; }
    }

    private EdgeVoice[] VoiceChoices() => catalog.Any(v => v.Id == preferredVoice.Id)
        ? catalog : [preferredVoice, .. catalog];

    private void ChooseVoice()
    {
        var dialog = PanelWindow("Voice settings", 644, 548, out var root);
        DockChild(root, Text("Microsoft Edge online voices", 21, true));
        var options = VoiceChoices();
        var picker = new ComboBox
        {
            Style = (Style)FindResource(typeof(ComboBox)), Margin = new(0, 12, 0, 8),
            ItemsSource = options, SelectedItem = options.FirstOrDefault(v => v.Id == preferredVoice.Id) ?? options[0]
        };
        AutomationProperties.SetName(picker, "Narrator voice");
        DockChild(root, picker);
        var info = Text("With Voice on, saving prepares audio for visible steps. Microsoft processes missing scripts. Audio is cached on this device.", 13, false, Muted);
        DockChild(root, info);

        var edit = ActionButton("Edit current script");
        edit.IsEnabled = timeline.Pending == null;
        var hear = ActionButton("Listen to slide");
        hear.IsEnabled = !Active.Hidden;
        var save = ActionButton("Save voice", true);
        Actions(root, edit, hear, save);
        var list = new StackPanel();
        foreach (var step in timeline.Current.Steps.Where(s => !s.Hidden))
        {
            var tile = new StackPanel();
            tile.Children.Add(Text($"{timeline.Current.Steps.IndexOf(step) + 1:00}    {step.Title}   ·   {(string.IsNullOrWhiteSpace(step.Narration) ? "Automatic" : "Custom")}", 13, true, Muted));
            var line = Text(SlideNarration.Script(step), 15);
            line.Margin = new(0, 5, 0, 0);
            tile.Children.Add(line);
            list.Children.Add(new Border { Child = tile, Style = (Style)FindResource("Tile"), Margin = new(0, 10, 8, 0) });
        }
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        picker.SelectionChanged += (_, _) => reader.Cancel();
        save.Click += (_, _) =>
        {
            if (picker.SelectedItem is not EdgeVoice selectedVoice) return;
            if (!SaveNarrator(selectedVoice))
            {
                info.Text = "Could not save the voice. Check local storage and try again.";
                return;
            }
            dialog.DialogResult = true;
        };
        hear.Click += async (_, _) =>
        {
            if (picker.SelectedItem is not EdgeVoice selectedVoice || Active.Hidden) return;
            hear.IsEnabled = false;
            bool success = await reader.SpeakAsync(selectedVoice, SlideNarration.Script(Active), Rates[Speed.SelectedIndex],
                cache: selectedVoice.Id == preferredVoice.Id ? audioCache : null);
            if (!dialog.IsVisible) return;
            hear.IsEnabled = true;
            if (!success && Equals(picker.SelectedItem, selectedVoice))
                info.Text = "The voice could not play this slide. Check the connection or choose another voice.";
        };
        bool editScript = false;
        edit.Click += (_, _) => { editScript = true; dialog.DialogResult = false; };
        try
        {
            if (dialog.ShowDialog() == true && preferredVoice == defaultVoice) Show($"Voice selected · {preferredVoice.Name}");
        }
        finally { reader.Cancel(); }
        if (editScript)
        {
            SetPane(Mode.Guided);
            NarrationSection.IsExpanded = true;
            Narration.Focus();
            Narration.BringIntoView();
        }
    }
}
