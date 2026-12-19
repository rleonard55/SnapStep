using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow : Window
{
    private enum Mode { Guided, Assistant }
    private Timeline? openTimeline;
    internal bool HasProject => openTimeline != null;
    private Timeline timeline => openTimeline ?? throw new InvalidOperationException("No project is open.");
    private readonly LocalProfile profile;
    private readonly StudioMcp mcp;
    private readonly HttpClient http;
    private readonly Assistant assistant;
    private ChatGptAccount? account;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly bool useMcp;
    private CancellationTokenSource? busy;
    private Mode mode = Mode.Assistant;
    private string selected = "step-4";
    private int lastIndex;
    private bool attached;
    private bool reviewing;
    private bool initialized;
    private bool started;
    private bool closed;
    private Step Active => timeline.Current.Get(selected);
    private int StepIndex => timeline.Current.Steps.IndexOf(Active);
    private Brush Palette(string key) => (Brush)Resources[key];
    private Brush Accent => Palette("AccentFill");
    private Brush Light => Palette("Tint");
    private Brush Muted => Palette("Muted");

    public MainWindow(LocalProfile profile, bool useMcp) : this(profile, useMcp, new(null, TimeProvider.System)) { }

    internal MainWindow(LocalProfile profile, bool useMcp, StudioMcp session,
        HttpMessageHandler? transport = null, Func<RequestPreview, bool>? reviewRequest = null,
        Func<EdgeVoice, string, double, Task<bool>>? speak = null,
        Func<EdgeVoice, string, CancellationToken, Task<byte[]>>? synthesize = null,
        Func<CancellationToken, Task<EdgeVoice[]>>? loadVoices = null)
    {
        InitializeComponent();
        StudioTheme.Watch(this);
        this.profile = profile;
        this.useMcp = useMcp;
        mcp = session;
        TitleInput.MaxLength = EditStepText.Describe(TextPart.Title).Limit;
        Instruction.MaxLength = EditStepText.Describe(TextPart.Instruction).Limit;
        Narration.MaxLength = EditStepText.Describe(TextPart.Narration).Limit;
        http = new HttpClient(transport ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = System.Net.DecompressionMethods.All
        })
        {
            Timeout = TimeSpan.FromSeconds(90), MaxResponseContentBufferSize = 2_097_152
        };
        this.reviewRequest = reviewRequest ?? ConfirmTransfer;
        assistant = new(http);
        RequestButtons.IsEnabled = false;
        Position.ItemsSource = new[] { "left", "above", "below" };
        this.synthesize = synthesize ?? ((voice, script, ct) => reader.SynthesizeAsync(voice, script, 1, ct));
        this.loadVoices = loadVoices ?? reader.LoadVoicesAsync;
        playNarration = speak ?? ((voice, script, rate) => reader.SpeakAsync(voice, script, rate,
            cache: stepPreview == null || script == SlideNarration.Script(Active) ? audioCache : null));
        try { preferredVoice = profile.ReadVoice() ?? preferredVoice; }
        catch (Exception ex) when (ProjectFailure(ex))
        { Show("Could not load the saved voice. Using Microsoft Ava."); }
        defaultVoice = preferredVoice;
        ReadCachedVoices();
        ConfigurePlayer();
        ConfigureEditorCommands();
        tick.Tick += Tick;
        initialized = true;
        UpdateVoiceToggle();
        UpdateMcp();
        ResizePanes();
    }

    private void WindowLoaded(object sender, RoutedEventArgs e)
    {
        if (started) return;
        started = true;
        tick.Start();
        if (useMcp) _ = StartServerAsync();
    }

    private void WindowClosed(object? sender, EventArgs e)
    {
        closed = true;
        ClearOcr();
        tick.Stop();
        player.Stop();
        effects?.Dispose();
        musicPlayer?.Dispose();
        CancelPreparation();
        StopVoice();
        reader.Dispose();
        lifetime.Cancel();
        mcp.Revoke();
        folderStore?.Dispose();
        projectFile?.Dispose();
        http.Dispose();
    }

    private void WindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!initialized) return;
        ResizePanes();
        if (HasProject && e.WidthChanged) RefreshNavigation();
    }

    private void ResizePanes()
    {
        double width = ActualWidth > 0 ? ActualWidth : Width;
        NavigatorWidth.Width = new(width < 1180 ? 185 : width < 1330 ? 214 : 248);
        InspectorWidth.Width = new(width < 1180 ? 320 : 360);
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height);
        MaxWidth = Math.Max(MinWidth, SystemParameters.WorkArea.Width);
    }

    private static SolidColorBrush ColorBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static Visibility Visible(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    private TextBlock Text(string content, double size, bool bold = false, Brush? foreground = null) => new()
    {
        Text = content, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = foreground ?? Palette("Ink"), TextWrapping = TextWrapping.Wrap
    };

    private void Show(string message, bool warning = false)
    {
        if (!HasProject) { HomeNotice.Text = message; return; }
        NoticeBox.Visibility = Visible(message.Length > 0);
        NoticeBox.SetResourceReference(Border.BackgroundProperty, warning ? "Warning" : "NoticeFill");
        Notice.Text = message;
    }

    private bool Dirty => HasProject && mode == Mode.Guided && (TitleInput.Text != Active.Title ||
        Instruction.Text != Active.Instruction || Narration.Text != Active.Narration ||
        Seconds.Text != Active.Seconds.ToString(CultureInfo.InvariantCulture) ||
        Position.SelectedItem as string != Active.Placement || HideStep.IsChecked != Active.Hidden || CueDirty ||
        Active.IsTitleCard && (invalidDesign || draftDesign != (Active.Design ?? TitleDesign.Default)));

    private bool ConfirmDiscard()
    {
        if (!Dirty) return true;
        return MessageBox.Show(this, "Discard the unsaved fields in Guided? Use Save changes to keep them.",
            "Unsaved edits", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (recordingWorkflow && !editingImage)
        {
            e.Cancel = true;
            Show("Finish recording before closing SnapStep.", true);
        }
        else if (initialized && (editingImage ? !DiscardImage() : !ConfirmDiscard())) e.Cancel = true;
        base.OnClosing(e);
    }

    private void UpdateProjectName()
    {
        ProjectName.Text = projectFile != null ? Path.GetFileNameWithoutExtension(projectFile.FilePath) :
            folderStore != null ? folderStore.FolderName : recording == null ? "Create a configuration item" : $"Recording  ·  {recording.Created.LocalDateTime:g}";
        Title = "SnapStep  •  " + ProjectName.Text;
        ProjectName.ToolTip = projectFile?.FilePath ?? ProjectName.Text;
        SettingsProjectName.Text = ProjectName.Text;
    }

    private void Refresh()
    {
        if (!HasProject) return;
        if (stepPreview != null) StopPlayback();
        if (projectFile != null) (recording, localImages) = (projectFile.Recording, projectFile.Images);
        var snapshot = timeline.Current;
        if (snapshot.Revision != audioRevision)
            PrepareNarration(snapshot.History.LastOrDefault()?.Source != Origin.Mcp);
        if (!snapshot.Steps.Any(s => s.Id == selected))
            selected = snapshot.Steps[Math.Min(lastIndex, snapshot.Steps.Length - 1)].Id;
        lastIndex = StepIndex;
        EndInlineEdit();
        var step = Active;
        QuestionButton.Content = step.Question == null ? "Add question…" : "Edit question…";
        QuestionSummary.Text = step.Question?.Prompt ?? "";
        QuestionSummary.ToolTip = step.Question?.Prompt;
        QuestionSummary.Visibility = Visible(step.Question != null);
        UpdateProjectName();
        LocalProjectStatus.Visibility = Visible(projectFile == null);
        ProjectKind.Text = recording == null ? "Synthetic tutorial" : "Local recording";
        AllSteps.Content = $"Include all {snapshot.Steps.Length} steps";
        AllSteps.Visibility = Visible(snapshot.Steps.Length > 1);
        SampleView.Visibility = Visible(recording == null);
        RecordedView.Visibility = Visible(recording != null);
        Revision.ToolTip = $"View revision history · Revision {snapshot.Revision}";
        UndoButton.IsEnabled = timeline.CanUndo && timeline.Pending == null;
        RedoButton.IsEnabled = timeline.CanRedo && timeline.Pending == null;
        StepNumber.Text = $"{StepIndex + 1:00} / {snapshot.Steps.Length:00}";
        StepTitle.Text = step.Title;
        Source.Text = "";
        StepDetails.Text = $"{step.Evidence} · {step.Target} · {step.Seconds} sec" + (step.Hidden ? " · Hidden" : "");
        loadingCue = true;
        EditImage.Visibility = PositionPanel.Visibility = Visible(!step.IsTitleCard);
        DesignPanel.Visibility = DesignExample.Visibility = Visible(step.IsTitleCard);
        PositionExample.Visibility = Visible(!step.IsTitleCard);
        LoadDesign(step.Design ?? TitleDesign.Default);
        PromptHint.Text = step.IsTitleCard ? "Try a teal gradient and draw a compass on the right…" : "Make this clearer for new staff…";
        UpdateRequestAction();
        TitleLabel.Text = step.IsTitleCard ? "Tutorial title" : "Step title";
        InstructionLabel.Text = step.IsTitleCard ? "What viewers will learn" : "On-screen instruction";
        System.Windows.Automation.AutomationProperties.SetName(TitleInput, TitleLabel.Text);
        System.Windows.Automation.AutomationProperties.SetName(Instruction, InstructionLabel.Text);
        Instruction.ToolTip = step.IsTitleCard ? "Describe the goal and what viewers will be able to do." :
            "Edit here or click the instruction on the canvas. Save changes keeps both in sync.";
        TitleInput.Text = step.Title;
        Instruction.Text = step.Instruction;
        Narration.Text = step.Narration;
        Seconds.Text = step.Seconds.ToString(CultureInfo.InvariantCulture);
        Seconds.ToolTip = step.IsTitleCard
            ? "Minimum title time. The former 7-second default plays as 3 seconds. Longer narration finishes before advancing."
            : "Playback shortens the idle hold on standard 4-second actions and 3-second scrolls. Typing keeps its full duration.";
        Position.SelectedItem = step.Placement;
        HideStep.IsChecked = step.Hidden;
        AssistantIntro.Text = $"Step {StepIndex + 1:00} · {step.Title}";
        AssistantIntro.ToolTip = $"{AssistantIntro.Text} · {step.Target}";
        LoadCue(CurrentDemo);
        SyncPlayer();
        RefreshNavigation();
        if (recording == null) DrawSample();
        else DrawRecording(recording);
        DrawOverlay(CurrentDemo);
        RefreshReview();
        SetPane(mode);
    }

    internal void PaletteChanged()
    {
        if (!initialized || !HasProject || editingImage) return;
        Seek.ResetCards();
        // Rebuild the generated visuals, preserving unsaved form values and prompt text.
        RefreshNavigation();
        if (recording != null) DrawRecording(recording);
        PreviewCue();
        RefreshReview();
    }

    private void RefreshNavigation()
    {
        var snapshot = timeline.Current;
        AddTitleCard.Visibility = Visible(recording != null && !snapshot.Steps.Any(s => s.IsTitleCard));
        AddTitleCard.IsEnabled = timeline.Pending == null && snapshot.Steps.Length < Timeline.MaxSteps;
        ClearStepDrag();
        Navigation.Children.Clear();
        for (int i = 0; i < snapshot.Steps.Length; i++)
        {
            var item = snapshot.Steps[i];
            bool active = item.Id == selected;
            var line = new Grid();
            line.ColumnDefinitions.Add(new() { Width = new(35) });
            line.ColumnDefinitions.Add(new());
            line.ColumnDefinitions.Add(new() { Width = new(25) });
            var number = Text($"{i + 1:00}", 12, true, active ? Brushes.White : Muted);
            number.HorizontalAlignment = HorizontalAlignment.Center;
            line.Children.Add(new Border
            {
                Background = active ? Accent : Palette("Canvas"), Width = 28, Height = 30,
                CornerRadius = new(6), Child = number, HorizontalAlignment = HorizontalAlignment.Left
            });
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };

            var title = Text(item.Title, 13, true);
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            info.Children.Add(title);
            var gesture = item.Demo?.Action ?? recording?.At(item).Gesture ?? Demonstration.SampleFrame(item).Gesture;
            string action = item.IsTitleCard ? TitleCard.Target :
                recording != null && gesture == Gesture.TypeText && string.IsNullOrEmpty(item.Demo?.Input)
                ? "Review typing" : gesture == Gesture.Click ? "Left-click" : ActionName(gesture);
            string actionLabel = action.Equals(item.Title, StringComparison.OrdinalIgnoreCase) ? "" : action;
            info.Children.Add(ActionSummary(item, gesture, actionLabel));
            Grid.SetColumn(info, 1);
            line.Children.Add(info);
            var button = new Button
            {
                Content = line, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new(5, 4, 4, 4), MinHeight = 62,
                Background = active ? Light : Palette("TileFill"), BorderBrush = active ? Accent : Palette("Line"),
                ToolTip = $"{item.Title}{(actionLabel.Length == 0 ? "" : $"  ·  {actionLabel}")}  ·  " +
                    $"{(item.Hidden ? "Hidden" : $"{DisplaySeconds(item)} sec")}\nDrag to reorder or right-click for step actions."
            };
            System.Windows.Automation.AutomationProperties.SetName(button, $"Step {i + 1}. {item.Title}. {action}." + (item.Hidden ? " Hidden." : ""));
            button.Click += (_, _) => SelectStep(item.Id);
            Navigation.Children.Add(StepCard(button, item, i));
            if (i + 1 < snapshot.Steps.Length)
                Navigation.Children.Add(InsertBetween(item, i));
            if (active && IsLoaded) button.Loaded += (_, _) => button.BringIntoView();
        }
    }

    private void DrawSample()
    {
        var step = Active;
        int n = step.SourceIndex + 1;
        FormTitle.Text = n switch { 5 => "TRAIN-01 created", 6 => "Configuration list", _ => "New configuration item" };
        FormAction.Text = n >= 5 ? "Close" : "Save";
        Breadcrumb.Text = n >= 5 ? "Configuration    ›    TRAIN-01" : "Configuration    ›    New configuration item";
        SampleFields.Children.Clear();
        foreach (var (field, value) in new[]
        {
            ("Name", n > 2 ? "TRAIN-01" : ""), ("Class", n > 1 ? "Server" : "Select a class"),
            ("Environment", "Training"), ("Status", "Installed"), ("Location", "Lab 04"), ("Reference", "")
        })
        {
            var box = new StackPanel { Margin = new(8, 5, 8, 0) };
            box.Children.Add(Text(field, 12, false, ColorBrush("#52657B")));
            box.Children.Add(new Border
            {
                Child = Text(value, 14, false, ColorBrush("#162035")), BorderThickness = new(1), CornerRadius = new(4), Padding = new(10, 0, 0, 0),
                Height = 35, Margin = new(0, 4, 0, 0), BorderBrush = ColorBrush("#C2D2E5"), Background = Brushes.White
            });
            SampleFields.Children.Add(box);
        }
        BubbleHeader.Text = $"STEP {StepIndex + 1} OF {timeline.Current.Steps.Length}";
        BubbleText.Text = step.Instruction;
        Bubble.ToolTip = step.Instruction;
        PositionSample(CurrentDemo);
        DrawSampleArt();
    }

    private void PositionSample(Demonstration demo)
    {
        var (x, y) = demo.Target;
        var step = DisplayStep;
        int n = step.SourceIndex + 1;
        Bubble.Measure(new(294, double.PositiveInfinity));
        var height = Bubble.DesiredSize.Height;
        // Leave space for the full button group beside the hotspot, including Cancel.
        var beside = n is 4 or 6 ? x - 490 : x > 330 ? x - 340 : x + 32;
        var left = step.Placement == "left" ? beside : x - 147;
        var top = step.Placement switch
        {
            "above" => y - height - 28,
            "below" => y + 28,
            _ => y - height * .65
        };
        if (demo.Action == Gesture.TypeText && demo.Input.Length > 0)
        {
            left = x - 147;
            top = step.Placement == "below" && y + height + 42 < 510 || y < height + 42 ? y + 42 : y - height - 42;
        }
        if (left < x + 20 && left + 294 > x - 20 && (top < 0 || top + height > 510))
            left = beside;
        Canvas.SetLeft(Bubble, Math.Clamp(left, 0, 510));
        Canvas.SetTop(Bubble, Math.Clamp(top, 0, Math.Max(0, 510 - height)));
    }

    private void SetPane(Mode next)
    {
        mode = next;
        Properties.Visibility = GuidedActions.Visibility = Visible(next == Mode.Guided);
        UpdateChatLayout();
        string assistantLabel = timeline.Pending == null ? "Assistant" : "Review edits";
        AssistantTabLabel.Text = assistantLabel;
        System.Windows.Automation.AutomationProperties.SetName(AssistantTab, assistantLabel);
        InspectorTabs.SelectedItem = next == Mode.Guided ? Guided : AssistantTab;
        if (next == Mode.Guided) PaneScroll.ScrollToHome();
        UpdateMcp();
        UpdateOcr();
        if (next == Mode.Assistant && timeline.Pending == null) RestoreAssistant();
        UpdateGuidedDraft();
    }

    private void SelectStep(string id)
    {
        if (!ConfirmDiscard()) return;
        StopPlayback();
        selected = id;
        Refresh();
    }

    private void GuidedClick(object sender, RoutedEventArgs e)
    {
        if (timeline.Pending != null) { Show("Apply or dismiss the pending edits in Assistant first.", true); return; }
        StopPlayback();
        SetPane(Mode.Guided);
    }
    private void AssistantClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        StopPlayback();
        SetPane(Mode.Assistant);
        Refresh();
    }
    private void InspectorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || !HasProject) return;
        if (Guided.IsSelected && mode != Mode.Guided) GuidedClick(sender, e);
        else if (AssistantTab.IsSelected && mode != Mode.Assistant) AssistantClick(sender, e);
        InspectorTabs.SelectedItem = mode == Mode.Guided ? Guided : AssistantTab;
    }

    private void Run(Action operation)
    {
        try { operation(); }
        catch (StudioException ex) { Show(ex.Message, true); }
        catch (Exception ex) when (ProjectFailure(ex))
        { Show("Could not save. Check that the project is writable and hasn’t moved or changed. The timeline is unchanged.", true); }
    }

    private void Commit(IReadOnlyList<Edit> edits)
    {
        StopPlayback();
        timeline.Execute(timeline.Current.Revision, edits);
        Refresh();
        Show("Changes saved. Use Undo to restore the prior revision.");
    }

    private Edit Field(string name, string value) => new(selected, Active.Evidence, name, value);

    private StepCommand[] GuidedCommands() => [
        new EditStepText(selected, Active.Evidence, TextPart.Title, TitleInput.Text),
        new EditStepText(selected, Active.Evidence, TextPart.Instruction, Instruction.Text),
        new EditStepText(selected, Active.Evidence, TextPart.Narration, Narration.Text),
        new StepCommand.Property(selected, Active.Evidence, "seconds", Seconds.Text),
        new StepCommand.Property(selected, Active.Evidence, "placement", (string)Position.SelectedItem),
        new StepCommand.Property(selected, Active.Evidence, "hidden", HideStep.IsChecked == true ? "true" : "false"),
        .. DesignChanges()
    ];

    private void SaveClick(object sender, RoutedEventArgs e) => Run(() => SaveGuidance(GuidedCommands()));

    private void DiscardGuidedClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        StopPlayback();
        var offset = PaneScroll.VerticalOffset;
        Refresh();
        PaneScroll.ScrollToVerticalOffset(offset);
        SaveButton.Focus();
        Show("");
    }

    private void ExampleDuration(object sender, RoutedEventArgs e) => Run(() => Commit([Field("seconds", "6")]));
    private void ExamplePosition(object sender, RoutedEventArgs e) => Run(() =>
        Commit([Field("placement", Active.Placement == "above" ? "left" : "above")]));
    private void RefreshReview()
    {
        var p = timeline.Pending;
        ReviewPanel.Visibility = Visible(p != null);
        UpdateChatLayout();
        Differences.Children.Clear();
        if (p == null) return;
        ProposalTitle.Text = (p.Source == Origin.Mcp ? "MCP" : p.Source == Origin.ChatGPT ? "ChatGPT" : "Local suggestion") +
            $"  ·  {p.Changes.Length} proposed " + (p.Changes.Length == 1 ? "edit" : "edits");
        ProposalNote.Text = p.Note;
        ApplyButton.Tag = p.Id;
        var proposed = p.Result.FirstOrDefault(s => s.Id == selected);
        foreach (var card in p.Result.Where(s => s.IsTitleCard && !timeline.Current.Steps.Contains(s)))
        {
            Differences.Children.Add(Text("Proposed title card", 14, true));
            Differences.Children.Add(new Image { Source = TitleArtwork.Draw(card.Title, card.Instruction, card.Design),
                MaxHeight = 186, Margin = new(0, 6, 0, 12) });
        }
        if (proposed?.Visual is { } visual && visual != Active.Visual)
        {
            Differences.Children.Add(Text("Proposed screenshot", 14, true));
            Differences.Children.Add(new Image { Source = Compose(visual), MaxHeight = 186, Margin = new(0, 6, 0, 12) });
        }
        foreach (var change in p.Changes)
        {
            var stack = new StackPanel();
            string label = change.Field switch
            {
                "titleArtwork" => "Title illustration", "titleBackground" => "Title background",
                "titleBadge" => "Label above title", _ => $"Step {timeline.Current.Steps.IndexOf(timeline.Current.Get(change.StepId)) + 1}  /  {change.Field}"
            };
            string Display(string value) => change.Field == "titleArtwork" && value.StartsWith("Draw|", StringComparison.Ordinal)
                ? "Custom illustration" : value == "" ? "(empty)" : value;
            stack.Children.Add(Text(label, 13, true, Muted));
            var before = Text("Current", 12, true, Muted);
            before.Margin = new(0, 10, 0, 4);
            stack.Children.Add(before);
            stack.Children.Add(Text(Display(change.Before), 14));
            var after = Text("Suggested", 12, true, Palette("Good"));
            after.Margin = new(0, 12, 0, 4);
            stack.Children.Add(after);
            stack.Children.Add(Text(Display(change.After), 14, true));
            Differences.Children.Add(new Border { Style = (Style)FindResource("Tile"), Child = stack, Margin = new(0, 0, 0, 12) });
        }
        ScrollChatToLatest();
    }

    private void ApplyClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        mcp.CheckExpiry();
        StopPlayback();
        if (timeline.Pending == null) { Refresh(); Show("The proposal expired.", true); return; }
        var accepted = timeline.Pending;
        var step = accepted.Changes[0].StepId;
        timeline.Apply((Guid)ApplyButton.Tag);
        selected = step;
        Refresh();
        AddChatMessage($"{accepted.Note}\n\nChanges applied. Use Undo to restore the previous revision.".TrimStart());
        Show("");
    });

    private void DismissClick(object sender, RoutedEventArgs e)
    {
        var dismissed = timeline.Pending;
        timeline.Dismiss();
        Refresh();
        if (dismissed != null) AddChatMessage($"{dismissed.Note}\n\nSuggestion dismissed.".TrimStart());
        Show("");
    }

    private void UndoClick(object sender, RoutedEventArgs e) => ChangeHistory(false);
    private void RedoClick(object sender, RoutedEventArgs e) => ChangeHistory(true);

    private void ChangeHistory(bool redo) => Run(() =>
    {
        if (!HasProject || editingImage || recordingWorkflow || reviewing || timeline.Pending != null ||
            !(redo ? timeline.CanRedo : timeline.CanUndo)) return;
        if (!ConfirmDiscard()) return;
        StopPlayback();
        if (redo) timeline.Redo(timeline.Current.Revision);
        else timeline.Undo(timeline.Current.Revision);
        Refresh();
        Show(redo ? "Last edit redone." : "Last edit undone.");
    });

    private void Tick(object? sender, EventArgs args)
    {
        var pending = openTimeline?.Pending;
        mcp.CheckExpiry();
        if (pending != openTimeline?.Pending) { Refresh(); Show("MCP access expired. Pending edits were discarded."); }
        UpdateMcp();
    }
}
