using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private async void ReRecord(string stepId, bool range)
    {
        if (projectFile is not { } file || recordingWorkflow || reviewing || busy != null || timeline.Pending != null || Dirty)
        {
            Show("Save your edits and finish the current review before re-recording.", true);
            return;
        }
        StopPlayback();
        CancelPick();
        recordingWorkflow = true;
        CleanBrowserSession? browser = null;
        bool browserCleanupFailed = false;
        try
        {
            var snapshot = timeline.Current;
            int first = snapshot.Steps.IndexOf(snapshot.Get(stepId));
            int count = range ? ChooseRetakeRange(snapshot, first) : 1;
            if (count == 0) return;
            var originals = snapshot.Steps.Skip(first).Take(count).ToArray();
            bool final = originals.Any(step => file.Recording.At(step).Gesture == Gesture.Result);
            RecordingPreferences preferences;
            try { preferences = recordingPreferences ?? profile.ReadRecordingPreferences() ?? new(); }
            catch (Exception ex) when (ProjectFailure(ex)) { preferences = new(); }
            var choices = new RecordingChoices(preferences with
            {
                Microphone = false, Narration = false, Screenshots = final || preferences.Screenshots
            });
            if (final) choices.Screenshots.IsEnabled = false;
            string span = count == 1 ? $"step {first + 1}" : $"steps {first + 1}–{first + count}";
            if (ChooseSource(choices, replacement: $"Record a replacement for {span}") is not { } target) return;
            browser = choices.BrowserSession;
            mcp.Revoke();
            var bar = ShowRecordingBar(target, choices.Selected);
            if (bar.Events.Count == 0)
            {
                Show("No actions were recorded. The original steps are still in the guide.", true);
                return;
            }
            var capture = (await bar.FinishAsync()).WithTrainingNarration();
            if (browser != null)
            {
                browserCleanupFailed = !await browser.CloseAsync();
                browser = null;
            }
            if (closed) return;
            var steps = file.ReplacementSteps(originals, capture);
            var images = new Dictionary<int, byte[]>(bar.Images);
            if (!ReviewRetake(first, originals, steps, images)) return;
            selected = file.ReplaceSteps(snapshot.Revision, first, count, capture, images);
            mode = Mode.Guided;
            Refresh();
            Show("Replacement saved. Undo restores the original steps.");
        }
        catch (StudioException ex) { Show(ex.Message, true); }
        catch (Exception ex) when (ProjectFailure(ex)) { Show("Could not finish the replacement. Check project access and try again.", true); }
        finally
        {
            if (browser != null) browserCleanupFailed = !await browser.CloseAsync();
            if (browserCleanupFailed) Show("SnapStep could not remove its temporary browser profile.", true);
            recordingWorkflow = false;
            UpdateMcp();
        }
    }

    private int ChooseRetakeRange(Snapshot snapshot, int first)
    {
        var dialog = PanelWindow("Re-record a range", 505, 253, out var root);
        var cancel = ActionButton("Cancel");
        cancel.IsCancel = true;
        var next = ActionButton("Choose recording source", true);
        next.IsDefault = true;
        next.Click += (_, _) => dialog.DialogResult = true;
        Actions(root, cancel, next);
        DockChild(root, Text($"From step {first + 1} · {snapshot.Steps[first].Title}", 16, true));
        var label = Text("Through step", 13, true);
        label.Margin = new(0, 14, 0, 5);
        DockChild(root, label);
        var picker = StudioTheme.Styled(new ComboBox
        {
            ItemsSource = snapshot.Steps.Skip(first + 1).TakeWhile(step => !step.IsTitleCard)
                .Select((step, index) => $"{first + index + 2:00} · {step.Title}").ToArray(),
            SelectedIndex = 0
        });
        AutomationProperties.SetName(picker, "Last step in the replacement range");
        DockChild(root, picker);
        return dialog.ShowDialog() == true && picker.SelectedIndex >= 0 ? picker.SelectedIndex + 2 : 0;
    }

    internal bool ReviewRetake(int first, IReadOnlyList<Step> originals, IReadOnlyList<Step> steps,
        IReadOnlyDictionary<int, byte[]> images)
    {
        var dialog = PanelWindow("Review replacement", 880, 570, out var root);
        var discard = ActionButton("Discard recording");
        discard.IsCancel = true;
        var apply = ActionButton("Apply replacement", true);
        apply.Click += (_, _) => dialog.DialogResult = true;
        Actions(root, discard, apply);
        DockChild(root, Text("Review replacement", 22, true));
        string span = originals.Count == 1 ? $"step {first + 1}" : $"steps {first + 1}–{first + originals.Count}";
        var summary = Text($"Replace {span} with {steps.Count} captured {(steps.Count == 1 ? "step" : "steps")}. Undo restores the original steps.", 13, false, Muted);
        summary.Margin = new(0, 5, 0, 15);
        DockChild(root, summary);
        var body = new DockPanel();
        root.Children.Add(body);
        var side = new DockPanel { Width = 230, Margin = new(0, 0, 16, 0) };
        DockChild(body, side, Dock.Left);
        var prior = Text($"Original {span}", 13, true);
        DockChild(side, prior);
        var titles = Text(string.Join("\n", originals.Take(3).Select(step => step.Title)) +
            (originals.Count > 3 ? $"\n+ {originals.Count - 3} more" : ""), 12, false, Muted);
        titles.Margin = new(0, 4, 0, 12);
        DockChild(side, titles);
        DockChild(side, Text("Replacement steps", 13, true));
        var list = StudioTheme.Styled(new ListBox { Margin = new(0, 5, 0, 0) });
        AutomationProperties.SetName(list, "Replacement steps");
        foreach (var (step, index) in steps.Select((step, index) => (step, index)))
            list.Items.Add(new ListBoxItem { Content = Text($"{index + 1:00} · {step.Title}", 13), Padding = new(6) });
        side.Children.Add(list);
        var preview = new DockPanel();
        body.Children.Add(preview);
        var title = Text("", 16, true);
        DockChild(preview, title);
        var instruction = Text("", 13);
        instruction.Margin = new(0, 5, 0, 9);
        DockChild(preview, instruction);
        var image = new Image { Stretch = Stretch.Uniform };
        var empty = Text("No screenshot captured for this step.", 13, false, Muted);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        var canvas = new Grid { Children = { image, empty } };
        canvas.SetResourceReference(BackgroundProperty, "Canvas");
        preview.Children.Add(canvas);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            var step = steps[list.SelectedIndex];
            title.Text = step.Title;
            instruction.Text = step.Instruction + (step.Demo?.Input is { Length: > 0 } value ? $"\nTyped text: {value}" : "");
            image.Source = images.TryGetValue(step.SourceIndex, out var bytes) ? Decode(bytes) : null;
            empty.Visibility = Visible(image.Source == null);
        };
        list.SelectedIndex = 0;
        return dialog.ShowDialog() == true;
    }
}
