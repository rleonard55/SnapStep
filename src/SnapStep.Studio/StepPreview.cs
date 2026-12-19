using System.Windows;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private sealed class StepPreview(Step step, Demonstration demo, double narration,
        bool priorPosition, double priorAction, double priorFraction)
    {
        internal Step Step { get; } = step;
        internal Demonstration Demo { get; } = demo;
        internal double Narration { get; set; } = narration;
        internal double Elapsed { get; set; }
        internal bool PriorPosition { get; } = priorPosition;
        internal double PriorAction { get; } = priorAction;
        internal double PriorFraction { get; } = priorFraction;
    }

    private StepPreview? stepPreview;
    private Step DisplayStep => stepPreview?.Step ?? Active;

    private void UpdateStepPreviewCommand()
    {
        bool running = stepPreview != null;
        SetCommandIcon(PreviewCurrentStep, running ? "Stop preview" : "Preview this step", running ? StopOutline : PlayOutline);
        PreviewCurrentStep.ToolTip = running ? "Return to editing (Esc)" :
            "Preview the current step and its draft. With Voice on, Microsoft Edge processes uncached narration.";
    }

    private void PreviewCurrentStepClick(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (stepPreview != null) { StopPlayback(); return; }
        if (!HasProject || editingImage || reviewing || busy != null || recordingWorkflow || timeline.Pending != null) return;
        if (player.IsEnabled) StopPlayback(keepFrame: true);
        EndInlineEdit();
        CancelPick();
        var step = Active;
        var demo = CurrentDemo;
        if (Dirty)
        {
            demo = ReadCue();
            var cue = demo == CurrentDemo ? null : new CueEdit(selected, demo == OriginalDemo ? null : demo, Frame.Width, Frame.Height);
            step = timeline.PreviewGuidance(selected, GuidedCommands(), cue);
        }
        stepPreview = new(step, demo, voiceEnabled ? Forecast(step) : 0, previewPosition, ActionPosition, fraction);
        previewPosition = true;
        ActionPosition = fraction = 0;
        Seek.IsEnabled = false;
        UpdateStepPreviewCommand();
        DrawStepPreview(demo, step.Instruction);
        StartPlayback(restartMusic: false);
        UpdateTransport();
        if (voiceEnabled) SpeakSlide();
    });

    private void DrawStepPreview(Demonstration demo, string instruction)
    {
        if (recording == null)
        {
            BubbleText.Text = instruction;
            Bubble.ToolTip = instruction;
            PositionSample(demo);
        }
        else if (Active.IsTitleCard) DrawRecording(recording);
        else
        {
            if (recordingBubble != null) RecordedCanvas.Children.Remove(recordingBubble);
            if (recordingMarker != null) RecordedCanvas.Children.Remove(recordingMarker);
            AddRecordingLabel(demo, instruction);
        }
        DrawOverlay(demo);
    }

    internal void AdvanceStepPreview(double elapsed, double rate)
    {
        if (stepPreview is not { } preview) return;
        double next = preview.Elapsed + elapsed;
        if (speaking)
        {
            preview.Elapsed = next;
            RenderPosition();
            return;
        }
        var step = preview.Step;
        double end = step.IsTitleCard ? TitleCard.Duration(step.Seconds, preview.Narration) :
            preview.Narration + ActionSounds.Duration(preview.Demo, step.Seconds);
        next = Math.Min(next, end);
        if (PlaybackSounds.IsChecked == true)
            foreach (var cue in cues)
            {
                double at = preview.Narration + cue.At;
                if (preview.Elapsed <= at && next > at) effects?.Play(cue, rate);
            }
        preview.Elapsed = next;
        ActionPosition = Math.Max(0, next - preview.Narration);
        fraction = Math.Min(1, ActionPosition / step.Seconds);
        RenderPosition();
        if (next >= end) StopPlayback();
    }

    private void RestoreStepPreview(StepPreview preview)
    {
        previewPosition = preview.PriorPosition;
        ActionPosition = preview.PriorAction;
        fraction = preview.PriorFraction;
        Seek.IsEnabled = true;
        UpdateStepPreviewCommand();
        if (!HasProject || !timeline.Current.Steps.Any(step => step.Id == selected)) return;
        DrawStepPreview(preview.Demo, Instruction.Text);
        UpdateTransport();
        UpdateOcr();
    }
}
