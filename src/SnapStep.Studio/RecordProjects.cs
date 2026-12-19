using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SnapStep.Core;

namespace SnapStep.Studio;

internal enum SourceMode { Screen, Window, Region, CleanBrowser }

internal sealed record RecordingPreferences(SourceMode Source = SourceMode.Window, bool Screenshots = true,
    bool TextEntry = true, bool Shortcuts = true, bool Narration = true, bool Microphone = false);

internal sealed class RecordingChoices
{
    internal string ParentFolder { get; set; } = "";
    internal string ProjectName { get; set; } = DateTime.Now.ToString("'Recording 'yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture);
    internal SourceMode Source { get; set; }
    internal CleanBrowserSession? BrowserSession { get; set; }
    internal CheckBox Screenshots { get; }
    internal CheckBox TextEntry { get; }
    internal CheckBox Shortcuts { get; }
    internal CheckBox Narration { get; }
    internal CheckBox Microphone { get; }

    internal RecordingChoices(RecordingPreferences? preferences = null)
    {
        preferences ??= new();
        Source = Enum.IsDefined(preferences.Source) ? preferences.Source : SourceMode.Window;
        Screenshots = Option("Screenshots", preferences.Screenshots);
        TextEntry = Option("Record text entry", preferences.TextEntry);
        Shortcuts = Option("Record keyboard shortcuts", preferences.Shortcuts);
        Narration = Option("Generate narration", preferences.Narration);
        Microphone = Option("Transcribe microphone", preferences.Microphone);
    }

    private static CheckBox Option(string title, bool enabled)
    {
        var option = new CheckBox
        {
            Content = title, IsChecked = enabled, FontWeight = FontWeights.SemiBold, Margin = new(0, 9, 0, 1)
        };
        option.SetResourceReference(Control.ForegroundProperty, "Ink");
        return option;
    }

    internal RecordingOptions Selected => new(Screenshots.IsChecked == true, TextEntry.IsChecked == true,
        Shortcuts.IsChecked == true, Microphone.IsChecked == true);

    internal RecordingPreferences Preferences => new(Source, Screenshots.IsChecked == true, TextEntry.IsChecked == true,
        Shortcuts.IsChecked == true, Narration.IsChecked == true, Microphone.IsChecked == true);
}

public partial class MainWindow
{
    private LocalProfile? folderStore;
    private ProjectFile? projectFile;
    private Recording? recording;
    private Dictionary<int, byte[]> localImages = [];
    private bool recordingWorkflow;
    private RecordingPreferences? recordingPreferences;

    private Window PanelWindow(string title, int width, int height, out DockPanel content)
    {
        content = new DockPanel { Margin = new(24, 18, 24, 20) };
        var dialog = new Window
        {
            Owner = this, Width = width, Height = height, Title = title, FontFamily = FontFamily, FontSize = 14,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, MinWidth = width, MinHeight = height,
            Content = content
        };
        StudioTheme.Watch(dialog);
        return dialog;
    }

    private Button ActionButton(string caption, bool primary = false) => new()
    {
        Content = caption, Style = (Style)FindResource(primary ? "Primary" : typeof(Button)),
        Margin = new(8, 0, 0, 0), Padding = new(14, 7, 14, 7)
    };

    private static void DockChild(DockPanel panel, FrameworkElement child, Dock edge = Dock.Top)
    {
        DockPanel.SetDock(child, edge);
        panel.Children.Add(child);
    }

    private static StackPanel Actions(DockPanel root, params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        foreach (var button in buttons) row.Children.Add(button);
        DockChild(root, row, Dock.Bottom);
        return row;
    }

    private bool CanSwitch()
    {
        if (busy != null || reviewing || recordingWorkflow) { Show("Finish the active request before switching projects.", true); return false; }
        if (openTimeline?.Pending != null) { Show("Apply or dismiss the current suggestion first.", true); return false; }
        if (!ConfirmDiscard()) return false;
        StopPlayback();
        return true;
    }

    private async void NewRecordingClick(object sender, RoutedEventArgs e)
    {
        if (!CanSwitch()) return;
        recordingWorkflow = true;
        CleanBrowserSession? browser = null;
        bool browserCleanupFailed = false;
        try
        {
            try { recordingPreferences ??= profile.ReadRecordingPreferences(); }
            catch (Exception ex) when (ProjectFailure(ex))
            { Show("Could not load previous recording choices. This dialog uses the initial settings.", true); }
            var choices = new RecordingChoices(recordingPreferences ?? new(Narration: voiceEnabled))
                { ParentFolder = profile.ProjectsDirectory };
            Directory.CreateDirectory(choices.ParentFolder);
            if (ChooseSource(choices) is not { } window) return;
            browser = choices.BrowserSession;
            recordingPreferences = choices.Preferences;
            bool preferencesSaved = true;
            try { profile.SaveRecordingPreferences(recordingPreferences); }
            catch (Exception ex) when (ProjectFailure(ex)) { preferencesSaved = false; }
            mcp.Revoke();
            using var context = choices.Selected.Microphone ? new SpokenContext() : null;
            var bar = ShowRecordingBar(window, choices.Selected, context);
            await bar.MicrophoneStopped;
            if (bar.Events.Count == 0)
            {
                Show("No supported actions were recorded. Try clicking inside the selected source." +
                    (preferencesSaved ? "" : " Recording choices could only be kept for this session."), true);
                return;
            }
            var project = (await bar.FinishAsync()).WithTitleCard(choices.ProjectName).WithTrainingNarration();
            if (browser != null)
            {
                browserCleanupFailed = !await browser.CloseAsync();
                browser = null;
            }
            if (closed) return;
            string? recovery = SaveAndOpenRecording(choices, project, new(bar.Images), context?.Text);
            PrepareRecordingVoice(choices);
            SetTypingCrops(project, bar);
            int unresolved = project.Timeline.Steps.Count(step => project.At(step).Gesture == Gesture.TypeText &&
                string.IsNullOrEmpty(step.Demo?.Input));
            bool missingScreenshots = choices.Selected.Screenshots && bar.Images.Count == 0;
            var summaryText = $"Saved {project.Timeline.Steps.Length} steps and {bar.Images.Count} screenshots on this device.";
            if (missingScreenshots)
                summaryText = $"Saved {project.Timeline.Steps.Length} steps. No screenshots were captured. Restore the selected window or screen and try a short recording again.";
            else if (choices.Selected.Screenshots && !project.HasResult) summaryText += " No final frame was available.";
            if (unresolved > 0) summaryText += $" Missing text in {unresolved} of the steps. Look for “Review typing”.";
            if (context != null)
                summaryText += context.Failed ? " Microphone or dictation unavailable. Check Windows speech and microphone settings. The transcript may be incomplete." :
                    context.Full ? " Transcript limit reached. Review the partial transcript in Assistant." :
                    context.Text == null ? " No speech was recognized." : " Review the microphone transcript in Assistant.";
            if (!preferencesSaved) summaryText += " Recording choices could only be kept for this session.";
            if (recovery != null) summaryText = recovery + " " + summaryText;
            Show(summaryText, recovery != null || missingScreenshots || !preferencesSaved ||
                context != null && (context.Failed || context.Full || context.Text == null));
        }
        catch (Exception ex) when (ProjectFailure(ex))
        { Show("Could not save or reopen the recording. Check disk space and access to the local profile.", true); }
        finally
        {
            if (browser != null) browserCleanupFailed = !await browser.CloseAsync();
            if (browserCleanupFailed) Show("SnapStep could not remove its temporary browser profile.", true);
            recordingWorkflow = false;
            UpdateMcp();
        }
    }

    private RecordingBar ShowRecordingBar(WindowTarget window, RecordingOptions options, SpokenContext? context = null)
    {
        var bar = new RecordingBar(window, options, context);
        bar.PlaceOnTargetDisplay();
        Hide();
        try { bar.ShowDialog(); }
        finally { Show(); Activate(); }
        return bar;
    }

    internal string? SaveAndOpenRecording(RecordingChoices choices, Recording project, Dictionary<int, byte[]> images, string? transcript)
    {
        ProjectFile Save(string folder, string name) => ProjectFile.Create(ProjectFile.NewPath(folder, name),
            project, images, MusicSelection.NewGuide, defaultVoice, transcript: transcript);

        ProjectFile file;
        string? notice = null;
        try { file = Save(choices.ParentFolder, choices.ProjectName); }
        catch (Exception ex) when (ProjectFailure(ex))
        {
            try
            {
                Directory.CreateDirectory(profile.ProjectsDirectory);
                string name = FormattableString.Invariant($"Recovered {project.Created.LocalDateTime:yyyy-MM-dd HH-mm-ss} {project.Id:N}");
                file = Save(profile.ProjectsDirectory, name);
                notice = "Could not save to the chosen location. Saved a recovery .snapstep file in the local Projects folder.";
            }
            catch (Exception recoveryError) when (ProjectFailure(recoveryError))
            {
                profile.SaveRecording(project, images);
                if (transcript != null) profile.SaveTranscript(project.Id, transcript);
                SwitchTo(project.Id);
                return "Recovered the recording in this session. Use Settings → Projects → Save a copy… to save a .snapstep file before closing.";
            }
        }
        OpenPortable(file);
        return notice;
    }

    internal void PrepareRecordingVoice(RecordingChoices choices)
    {
        Music.Selection = MusicSelection.NewGuide;
        SaveMusicSelection();
        voiceEnabled = choices.Narration.IsChecked == true;
        UpdateVoiceToggle();
        if (voiceEnabled) PrepareNarration();
    }

    private static BitmapImage Decode(byte[] bytes, int pixelWidth = 1440)
    {
        using var stream = new MemoryStream(bytes, false);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.DecodePixelWidth = pixelWidth;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static bool ProjectFailure(Exception ex) => ex is IOException or InvalidDataException or JsonException
        or UnauthorizedAccessException or CryptographicException or NotSupportedException or FileFormatException or StudioException;

    internal void OpenProjectFolder(string path)
    {
        if (folderStore?.IsFolder(path) == true) return;
        if (profile.IsFolder(path)) throw new InvalidDataException();
        var (store, id) = ProjectFolders.Open(path);
        try { SwitchTo(id, store); }
        finally { if (folderStore != store) store.Dispose(); }
    }

    private void CloseProjectClick(object sender, RoutedEventArgs e)
    {
        CloseSettings();
        if (!CanSwitch()) return;
        CloseScrubPreview();
        EndInlineEdit();
        mcp.SelectProject(null);
        ClearOcr();
        CancelPick();
        typingCrops.Clear();
        CancelPreparation();
        audioCache = null;
        musicPlayer?.Dispose();
        openTimeline = null;
        Seek.SetSteps([]);
        SetTranscript(null);
        recording = null;
        folderStore?.Dispose();
        folderStore = null;
        projectFile?.Dispose();
        projectFile = null;
        preferredVoice = defaultVoice;
        volumePopup.IsOpen = false;
        UpdateVoiceToggle();
        localImages = [];
        displayed = null;
        recordingBubble = recordingMarker = null;
        inputDisplay = null;
        foreach (var panel in new Panel[] { Navigation, RecordedCanvas, SampleArt, RecordingOverlay, SampleOverlay, Differences })
            panel.Children.Clear();
        ClearAssistantChat();
        foreach (var box in new[] { CueInput, Instruction, TitleInput, Narration }) box.Clear();
        foreach (var label in new[] { ProjectName, StepTitle, Source, AssistantIntro, Notice, AutoNarration })
            label.Text = "";
        Title = "SnapStep";
        SetProjectVisibility();
        UpdateMcp();
    }

    private void SetProjectVisibility()
    {
        ProjectActions.Visibility = ProjectTools.Visibility = PlayerView.Visibility =
            CurrentProjectCard.Visibility = SettingsMusicCard.Visibility = CloseProject.Visibility =
            EditorView.Visibility = Visible(HasProject);
        HomeView.Visibility = Visible(!HasProject);
        SaveCopy.Visibility = Visible(recording != null);
        RenameProject.Visibility = ShowProjectFile.Visibility = Visible(projectFile != null);
        HomeNotice.Text = "";
        GrantLevel.SelectedIndex = 0;
    }

    internal void SwitchTo(Guid? id, LocalProfile? folder = null, ProjectFile? file = null)
    {
        CloseScrubPreview();
        Seek.ResetCards();
        volumePopup.IsOpen = false;
        EndInlineEdit();
        StopPlayback();
        if (id.HasValue)
        {
            (recording, openTimeline, localImages) = file == null ? (folder ?? profile).OpenRecording(id.Value)
                : (file.Recording, file.Editor, file.Images);
            selected = timeline.Current.Steps[0].Id;
            mode = Mode.Guided;
        }
        else
        {
            openTimeline = profile.OpenTimeline();
            recording = null;
            localImages = [];
            selected = timeline.Current.Steps.FirstOrDefault(s => s.Id == "step-4")?.Id ?? timeline.Current.Steps[0].Id;
            mode = Mode.Assistant;
        }
        CancelPreparation();
        preferredVoice = file?.Voice ?? defaultVoice;
        UpdateVoiceToggle();
        var cacheRoot = profile.NarrationDirectory(id);
        if (file != null)
        {
            // An imported project can supply any recording ID. Keep its pruning
            // and synthesis separate from protected recordings and other copies.
            var key = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(file.FilePath));
            cacheRoot = System.IO.Path.Combine(cacheRoot, Convert.ToHexString(key));
        }
        audioCache = new NarrationCache(cacheRoot, synthesize, file?.Audio);
        audioRevision = timeline.Current.Revision;
        typingCrops.Clear();
        mcp.SelectProject(openTimeline);
        folderStore?.Dispose();
        folderStore = folder;
        projectFile?.Dispose();
        projectFile = file;
        bool transcriptUnavailable = false;
        SetTranscript(file?.Transcript);
        if (file == null && id.HasValue)
        {
            try { SetTranscript((folder ?? profile).ReadTranscript(id.Value)); }
            catch (Exception ex) when (ProjectFailure(ex)) { transcriptUnavailable = true; }
        }
        ClearAssistantChat();
        AllSteps.IsChecked = false;
        IncludeActions.IsChecked = true;
        IncludeScreens.IsChecked = true;
        SetProjectVisibility();
        Refresh();
        Show("Project opened.");
        LoadMusic(id);
        if (transcriptUnavailable) Show("Could not read this project’s transcript. Copies will omit it.", true);
    }

    private void DrawRecording(Recording project)
    {
        var step = Active;
        var point = project.At(step);
        int index = step.SourceIndex;
        RecordedCanvas.Children.Clear();
        var scale = Math.Min(900d / point.Width, 560d / point.Height);
        double width = point.Width * scale, height = point.Height * scale;
        double x0 = (900 - width) / 2, y0 = (560 - height) / 2;
        void Add(FrameworkElement element, double left, double top)
        {
            Canvas.SetLeft(element, left);
            Canvas.SetTop(element, top);
            RecordedCanvas.Children.Add(element);
        }
        if (step.IsTitleCard)
        {
            recordingBubble = recordingMarker = null;
            Add(new Image { Source = TitleArtwork.Draw(TitleInput.Text, Instruction.Text, draftDesign),
                Width = width, Height = height, Stretch = Stretch.Fill }, x0, y0);
            StepDetails.Text = $"Title card · {step.Seconds} sec" + (step.Hidden ? " · Hidden" : "");
            return;
        }
        if (step.Visual is { } art)
        {
            Add(new Image { Source = Compose(art), Width = width, Height = height, Stretch = Stretch.Fill }, x0, y0);
        }
        else if (localImages.TryGetValue(index, out var bytes))
        {
            Add(new Image { Source = Decode(bytes), Width = width, Height = height, Stretch = Stretch.Fill }, x0, y0);
        }
        else
        {
            Add(new Rectangle { Width = width, Height = height, Fill = Palette("TileFill"), Stroke = Palette("Edge") }, x0, y0);
            for (int i = 1; i < 6; i++)
            {
                Add(new Line { X2 = width, Stroke = Palette("Line") }, x0, y0 + height * i / 6);
                Add(new Line { Y2 = height, Stroke = Palette("Line") }, x0 + width * i / 6, y0);
            }
            Add(Text("Pointer map   ·   No snapshot saved", 16, true, Muted), 20, 16);
        }
        AddRecordingLabel(CurrentDemo);
    }

    private Border? recordingBubble;
    private Border? recordingMarker;
    private void AddRecordingLabel(Demonstration demo, string? instruction = null)
    {
        var step = DisplayStep;
        instruction ??= Instruction.Text;
        var point = Frame;
        if (point.Gesture == Gesture.Result)
        {
            recordingBubble = recordingMarker = null;
            StepDetails.Text = $"{step.Evidence} · Final screen · {point.Width} × {point.Height}" + (step.Hidden ? " · Hidden" : "");
            if (instruction != Recording.ResultInstruction)
            {
                var caption = new Border { Background = Palette("Surface"), Padding = new(12, 7, 12, 7),
                    MaxWidth = 850, Child = Text(instruction, 16, true), CornerRadius = new(6) };
                Canvas.SetBottom(caption, 12);
                Canvas.SetLeft(caption, 12);
                RecordedCanvas.Children.Add(recordingBubble = caption);
            }
            return;
        }
        void Add(FrameworkElement item, double left, double top)
        {
            Canvas.SetLeft(item, left);
            Canvas.SetTop(item, top);
            RecordedCanvas.Children.Add(item);
        }
        var label = Text(instruction, 16, true);
        label.MaxWidth = 284;
        label.MaxHeight = 200;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        var bubble = new Border
        {
            Child = label, Background = Palette("Surface"), BorderBrush = Palette("Edge"), BorderThickness = new(1),
            Padding = new(42, 9, 10, 9), CornerRadius = new(8), MaxWidth = 338, MinHeight = 40,
            ToolTip = instruction
        };
        bubble.Measure(new(338, 510));
        var area = InteractionArea(demo);
        area.Union(InteractionArea(demo, outline: true));
        var card = InstructionCard(area, bubble.DesiredSize, step.Placement);
        Add(recordingBubble = bubble, card.X, card.Y);
        // Keep the step number in the card gutter. The actual hit point stays transparent.
        var number = Text((StepIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), 13, true, Brushes.White);
        number.HorizontalAlignment = HorizontalAlignment.Center;
        number.VerticalAlignment = VerticalAlignment.Center;
        number.TextWrapping = TextWrapping.NoWrap;
        Add(recordingMarker = new Border { Child = number, Width = 26, Height = 26, Background = ColorBrush("#6542A8"),
            CornerRadius = new(13), IsHitTestVisible = false }, card.X + 8, card.Y + (card.Height - 26) / 2);
        StepDetails.Text = $"{step.Evidence} · {ActionName(demo.Action)} · {point.Milliseconds / 1000d:0.0} s · {point.Width} × {point.Height}" +
            (step.Hidden ? " · Hidden" : "");
    }
}
