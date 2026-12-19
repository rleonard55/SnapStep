using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private bool loadingCue;
    private string? pickPoint;
    private Observation Frame => recording?.At(Active) ?? Demonstration.SampleFrame(Active);
    private Canvas Overlay => recording == null ? SampleOverlay : RecordingOverlay;
    private Border? InstructionBubble => recording == null ? Bubble : recordingBubble;
    private TextBox? inlineEditor;

    private Demonstration OriginalDemo => Demonstration.DefaultFor(Active, recording?.At(Active));
    private Demonstration CurrentDemo => Active.Demo ?? OriginalDemo;
    private static readonly Gesture[] EditableActions = Enum.GetValues<Gesture>().Where(action => action != Gesture.Result).ToArray();
    private Gesture SelectedAction => ActionKind.SelectedIndex < 0 ? Gesture.Result : EditableActions[ActionKind.SelectedIndex];
    private static string ActionName(Gesture gesture) => gesture switch
    {
        Gesture.DoubleClick => "Double-click", Gesture.RightClick => "Right-click",
        Gesture.TypeText => "Type text", Gesture.Shortcut => "Shortcut", _ => gesture.Label() ?? gesture.ToString()
    };

    private void ConfigureCueEditor()
    {
        foreach (var surface in new[] { SampleOverlay, RecordingOverlay })
        {
            surface.MouseMove += DragCue;
            surface.MouseLeftButtonUp += (_, e) =>
            {
                if (cueDrag == null) return;
                DragCue(surface, e);
                cueDrag = null;
                surface.ReleaseMouseCapture();
                Show("Point moved. Save changes to keep it.");
                e.Handled = true;
            };
            surface.LostMouseCapture += (_, _) => CancelDrag();
        }
        ActionKind.ItemsSource = EditableActions.Select(ActionName).ToArray();
        MotionKind.ItemsSource = new[] { "Smooth", "Recorded", "Straight", "Via point", "Instant" };
        ActionKind.SelectionChanged += (_, _) =>
        {
            if (loadingCue || ActionKind.SelectedIndex < 0) return;
            loadingCue = true;
            var action = SelectedAction;
            if (action == Gesture.Shortcut) CueInput.Text = CurrentDemo.Action == action ? CurrentDemo.Input : "Enter";
            else if (CueInput.MaxLength == 48) CueInput.Text = CurrentDemo.Action == action ? CurrentDemo.Input : "";
            if (action is Gesture.Drag or Gesture.Move && TargetX.Text == EndX.Text && TargetY.Text == EndY.Text)
                SetPoint(EndX, EndY, new(Frame.Width * 3 / 4, Frame.Height * 3 / 4));
            loadingCue = false;
            PreviewCue();
        };
        TitleInput.TextChanged += (_, _) => { if (HasProject && Active.IsTitleCard) PreviewCue(); };
        MotionKind.SelectionChanged += (_, _) => PreviewCue();
        foreach (var box in new[] { TargetX, TargetY, EndX, EndY, BendX, BendY, CueInput, Instruction })
            box.TextChanged += (_, _) => PreviewCue();
    }

    private void LoadCue(Demonstration demo)
    {
        loadingCue = true;
        CancelPick();
        CueEditor.Visibility = CuePrecision.Visibility = Visible(demo.Action != Gesture.Result);
        ActionKind.SelectedIndex = Array.IndexOf(EditableActions, demo.Action);
        MotionKind.SelectedIndex = (int)demo.Motion;
        SetPoint(TargetX, TargetY, demo.Target);
        SetPoint(EndX, EndY, demo.End);
        SetPoint(BendX, BendY, demo.Bend);
        CueInput.Text = demo.Input;
        FrameLabel.Text = $"{Frame.Width} × {Frame.Height} px";
        CueLayout();
        AutoNarration.Text = SlideNarration.Script(Active with { Narration = "", Demo = demo });
        loadingCue = false;
    }

    private static void SetPoint(TextBox x, TextBox y, Pixel point)
    {
        x.Text = point.X.ToString(CultureInfo.InvariantCulture);
        y.Text = point.Y.ToString(CultureInfo.InvariantCulture);
    }

    private void CueLayout()
    {
        var action = SelectedAction;
        var shortcut = action == Gesture.Shortcut;
        PickEnd.Visibility = EndRow.Visibility = Visible(action is Gesture.Drag or Gesture.Move);
        BendRow.Visibility = Visible((CursorMotion)MotionKind.SelectedIndex == CursorMotion.Via);
        CueCaption.Text = shortcut ? "Keyboard shortcut" :
            action == Gesture.TypeText ? "Text to type" : "Type after action (optional)";
        CueInput.MaxLength = shortcut ? 48 : Demonstration.InputLimit;
        CueHint.Text = shortcut ? "Example  Ctrl + S   ·   Included in exports." :
            action == Gesture.TypeText && string.IsNullOrWhiteSpace(CueInput.Text) ?
                "Check this step. Enter the missing example here before sharing." :
                "Use training text only. Saved typing appears in exports.";
    }

    private Demonstration ReadCue()
    {
        static int Number(TextBox box) => int.TryParse(box.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            ? n : throw new StudioException("invalid_point", "Enter whole numbers for X and Y.");
        var original = OriginalDemo;
        if (original.Action == Gesture.Result) return original;
        var action = SelectedAction;
        var route = (CursorMotion)MotionKind.SelectedIndex;
        var demo = new Demonstration(action, new(Number(TargetX), Number(TargetY)),
            action is Gesture.Drag or Gesture.Move ? new(Number(EndX), Number(EndY)) : original.End, route,
            route == CursorMotion.Via ? new(Number(BendX), Number(BendY)) : original.Bend, CueInput.Text);
        demo.Validate(Frame.Width, Frame.Height);
        return demo;
    }

    private bool CueDirty
    {
        get
        {
            try { return ReadCue() != CurrentDemo; }
            catch (StudioException) { return true; }
        }
    }

    private void SaveGuidance(IReadOnlyList<StepCommand> commands)
    {
        var demo = ReadCue();
        StopPlayback();
        var cue = demo == CurrentDemo ? null :
            new CueEdit(selected, demo == OriginalDemo ? null : demo, Frame.Width, Frame.Height);
        var plan = timeline.Dispatch(timeline.Current.Revision, commands, cue);
        Refresh();
        Show($"Saved {string.Join(", ", plan.Changes.Select(c => c.Field))}. Undo restores the prior revision.");
    }

    private void ResetCueClick(object sender, RoutedEventArgs e)
    {
        LoadCue(OriginalDemo);
        PreviewCue();
        Show("Restored the source action. Save changes to keep it.");
    }

    private void PreviewCue()
    {
        if (!initialized || !HasProject || loadingCue) return;
        UpdateGuidedDraft();
        CueLayout();
        Demonstration demo;
        try { demo = ReadCue(); }
        catch (StudioException) { return; } // A partially edited coordinate is checked again on save.
        AutoNarration.Text = SlideNarration.Script(Active with { Narration = "", Title = TitleInput.Text, Instruction = Instruction.Text, Demo = demo });
        if (mode == Mode.Guided && !player.IsEnabled) previewPosition = false;
        if (inlineEditor != null) return; // Keep the caret fixed while the draft grows.
        if (recording != null && Active.IsTitleCard) DrawRecording(recording);
        else if (recording == null)
        {
            BubbleText.Text = Instruction.Text;
            Bubble.ToolTip = Instruction.Text;
            PositionSample(demo);
        }
        else
        {
            if (recordingBubble != null) RecordedCanvas.Children.Remove(recordingBubble);
            if (recordingMarker != null) RecordedCanvas.Children.Remove(recordingMarker);
            AddRecordingLabel(demo);
        }
        DrawOverlay(demo);
    }

    private void NarrationChanged(object sender, TextChangedEventArgs e)
    {
        if (!initialized) return;
        bool automatic = string.IsNullOrWhiteSpace(Narration.Text);
        NarrationSource.Text = automatic ? "Automatic" : "Custom";
        AutoNarration.Visibility = Visible(automatic);
        NarrationHint.Visibility = Visible(Narration.Text.Length == 0);
        ResetNarration.Visibility = Visible(!automatic);
    }

    private void AutoNarrationClick(object sender, RoutedEventArgs e)
    {
        Narration.Focus();
        Narration.Clear();
    }

    private bool OverInstruction(Point point) =>
        HasProject && !recordingWorkflow && !reviewing && busy == null && timeline.Pending == null &&
        pickPoint == null && cueDrag == null && inlineEditor == null && InstructionBubble is { } bubble &&
        new Rect(bubble.TranslatePoint(new Point(), Overlay), bubble.RenderSize).Contains(point);

    internal bool EditInstructionAt(Point point)
    {
        if (!OverInstruction(point) || InstructionBubble is not { } bubble) return false;
        StopPlayback();
        SetPane(Mode.Guided);
        var layer = recording == null ? SampleTextLayer : RecordedTextLayer;
        var origin = bubble.TranslatePoint(new Point(), layer);
        var before = Instruction.Text;
        var box = new TextBox
        {
            Width = recording == null ? 294 : 338, MinHeight = 56, MaxHeight = 156, FontSize = 16,
            TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxLength = Instruction.MaxLength, BorderBrush = Palette("Blue"), BorderThickness = new(2),
            ToolTip = "Enter to finish, Shift+Enter for a new line, Esc to cancel. Save changes to keep the draft."
        };
        System.Windows.Automation.AutomationProperties.SetName(box, "Edit on-screen instruction");
        Canvas.SetLeft(box, Math.Clamp(origin.X, 0, Math.Max(0, layer.ActualWidth - box.Width)));
        void PositionBox(double height) => Canvas.SetTop(box, Math.Clamp(origin.Y, 0, Math.Max(0, layer.ActualHeight - height)));
        PositionBox(box.MinHeight);
        box.SizeChanged += (_, e) => PositionBox(e.NewSize.Height);
        inlineEditor = box;
        bubble.Opacity = 0;
        layer.Children.Add(box);
        box.SetBinding(TextBox.TextProperty, new Binding(nameof(TextBox.Text))
        {
            Source = Instruction, Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
        });
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape && (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None)) return;
            e.Handled = true;
            if (e.Key == Key.Escape) Instruction.Text = before;
            EndInlineEdit();
            Instruction.Focus();
        };
        box.LostKeyboardFocus += (_, _) => EndInlineEdit();
        box.Focus();
        box.SelectAll();
        return true;
    }

    private void EndInlineEdit()
    {
        if (inlineEditor is not { } box) return;
        inlineEditor = null;
        BindingOperations.ClearBinding(box, TextBox.TextProperty);
        ((Canvas)box.Parent).Children.Remove(box);
        if (InstructionBubble is { } bubble) bubble.Opacity = 1;
        PreviewCue();
    }

    private void PickPointClick(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        if (pickPoint == button.Tag as string) { CancelPick(); return; }
        pickPoint = (string)button.Tag;
        Overlay.Cursor = Cursors.Cross;
        var label = pickPoint == "Bend" ? "via point" : pickPoint == "End" ? "end point" : "target";
        Show($"Click the canvas to set the {label}. Esc cancels.");
    }

    private void CancelPick()
    {
        CancelDrag();
        pickPoint = null;
        SampleOverlay.Cursor = RecordingOverlay.Cursor = null;
    }

    private (string Key, Point Start, Pixel Original)? cueDrag;

    private void SetCuePoint(string key, Pixel point)
    {
        var (x, y) = key switch { "End" => (EndX, EndY), "Bend" => (BendX, BendY), _ => (TargetX, TargetY) };
        loadingCue = true;
        SetPoint(x, y, point);
        loadingCue = false;
        PreviewCue();
    }

    internal static Pixel ShiftPoint(Pixel original, Vector offset, double scale, Observation frame) =>
        new(Math.Clamp(original.X + (int)Math.Round(offset.X / scale), 0, frame.Width - 1),
            Math.Clamp(original.Y + (int)Math.Round(offset.Y / scale), 0, frame.Height - 1));

    private void CancelDrag()
    {
        if (cueDrag is not { } drag) return;
        cueDrag = null;
        Overlay.ReleaseMouseCapture();
        SetCuePoint(drag.Key, drag.Original);
        Overlay.Cursor = null;
    }

    private (string Key, Pixel Point)? HandleAt(Point position)
    {
        if (displayed is not { } demo || player.IsEnabled || timeline.Pending != null || recordingWorkflow) return null;
        if (demo.Motion == CursorMotion.Via && (position - MapToCanvas(demo.Bend)).Length <= 16) return ("Bend", demo.Bend);
        if (demo.HasDestination && (position - MapToCanvas(demo.End)).Length <= 21) return ("End", demo.End);
        if ((position - MapToCanvas(demo.Target)).Length <= 24) return ("Target", demo.Target);
        if (pointer.IsMouseOver) return demo.HasDestination ? ("End", demo.End) : ("Target", demo.Target);
        return null;
    }

    private void DragCue(object sender, MouseEventArgs e)
    {
        if (!HasProject || pickPoint != null) return;
        var pos = e.GetPosition(Overlay);
        if (cueDrag is not { } drag)
        {
            Overlay.Cursor = HandleAt(pos) != null ? Cursors.SizeAll : OverInstruction(pos) ? Cursors.IBeam : null;
            return;
        }
        SetCuePoint(drag.Key, ShiftPoint(drag.Original, pos - drag.Start, FrameMap.Scale, Frame));
        e.Handled = true;
    }

    private void CanvasPointClick(object sender, MouseButtonEventArgs e)
    {
        if (inlineEditor != null)
        {
            EndInlineEdit();
            e.Handled = true;
            return;
        }
        var position = e.GetPosition(Overlay);
        if (pickPoint == null)
        {
            if (HandleAt(position) is not { } handle)
            {
                e.Handled = EditInstructionAt(position);
                return;
            }
            if (!Overlay.CaptureMouse()) return;
            SetPane(Mode.Guided);
            cueDrag = (handle.Key, position, handle.Point);
            Overlay.Cursor = Cursors.SizeAll;
            e.Handled = true;
            return;
        }
        if (mode != Mode.Guided || player.IsEnabled) return;
        var (scale, left, top) = FrameMap;
        var point = new Pixel((int)Math.Floor((position.X - left) / scale), (int)Math.Floor((position.Y - top) / scale));
        if (!point.Inside(Frame.Width, Frame.Height)) { Show("Choose a point inside the recorded window.", true); return; }
        var key = pickPoint;
        CancelPick();
        SetCuePoint(key, point);
        Show("Point moved. Save changes to keep it.");
        e.Handled = true;
    }
}
