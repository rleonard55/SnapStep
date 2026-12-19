using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private bool CanDelete(Step item) => item.Hidden || timeline.Current.Steps.Any(s => !s.Hidden && !s.IsTitleCard && s.Id != item.Id);

    private void AddTitleCardClick(object sender, RoutedEventArgs e) =>
        EditStep(timeline.Current.Steps[0].Id, "insertStep", "title");

    private void MoveStep(string id, int index) =>
        EditStep(id, "moveTo", (index + 1).ToString(CultureInfo.InvariantCulture));

    private void EditStep(string id, string field, string value) => Run(() =>
    {
        if (!HasProject || recordingWorkflow || reviewing || busy != null || timeline.Pending != null || Dirty)
        {
            Show("Finish the request or save your draft before changing the step list.", true);
            return;
        }
        StopPlayback();
        CancelPick();
        var snapshot = timeline.Current;
        var item = snapshot.Get(id);
        int index = snapshot.Steps.IndexOf(item);
        timeline.Execute(snapshot.Revision, [new(id, item.Evidence, field, value)]);
        var revised = timeline.Current.Steps;
        selected = field switch
        {
            "insertStep" or "duplicateStep" => revised[index + (value == "after" ? 1 : 0)].Id,
            "deleteStep" when selected == id => revised[Math.Min(index, revised.Length - 1)].Id,
            "deleteStep" => selected,
            _ => id
        };
        if (field == "insertStep") mode = Mode.Guided;
        Refresh();
        if (field == "insertStep") { TitleInput.Focus(); TitleInput.SelectAll(); }
        Show(field switch
        {
            "insertStep" when value == "title" => "Edit the tutorial title and learning objective in Guided.",
            "insertStep" => "Step inserted. Edit the title, directions and click target in Guided.",
            "duplicateStep" => "Step duplicated. You can edit the copy independently.",
            "deleteStep" => "Step deleted from the guide. Undo restores it.",
            _ => $"Moved to step {StepIndex + 1}. Undo restores the previous order."
        });
    });

    private Button InsertBetween(Step preceding, int index)
    {
        var insert = new Button
        {
            Style = (Style)FindResource("InsertGap"),
            ToolTip = $"Insert step between {index + 1} and {index + 2}",
            IsEnabled = timeline.Pending == null && timeline.Current.Steps.Length < Timeline.MaxSteps
        };
        insert.Click += (_, _) => EditStep(preceding.Id, "insertStep", "after");
        return insert;
    }

    private Grid StepCard(Button select, Step step, int index)
    {
        var menu = ConfigureStepRow(select, step, index);
        var more = new Button
        {
            Style = (Style)FindResource("StepActions"), ContextMenu = menu,
            ToolTip = "More actions", IsEnabled = timeline.Pending == null
        };
        more.Content = OutlineIcon(more, "M4,6 L8,10 L12,6");
        AutomationProperties.SetName(more, $"More actions for step {index + 1}");
        more.Click += (_, _) =>
        {
            menu.PlacementTarget = more;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        menu.Closed += (_, _) =>
        {
            menu.ClearValue(ContextMenu.PlacementTargetProperty);
            menu.ClearValue(ContextMenu.PlacementProperty);
        };
        // The grid also hosts the insertion marker while dragging.
        return new Grid { Children = { select, more } };
    }

    private bool draggingStep;
    private Border? dropMarker;

    private void ClearStepDrag()
    {
        if (dropMarker?.Parent is Grid parent)
        {
            parent.Children.Remove(dropMarker);
            parent.ClearValue(Panel.ZIndexProperty);
        }
        dropMarker = null;
        draggingStep = false;
    }

    internal static int DropIndex(int from, int gap) => gap > from ? gap - 1 : gap;

    private ContextMenu ConfigureStepRow(Button button, Step step, int index)
    {
        var menu = new ContextMenu { FontFamily = FontFamily };
        void Option(string label, string icon, Action run, bool enabled = true)
        {
            var option = new MenuItem { Header = label, IsEnabled = enabled && timeline.Pending == null };
            option.Icon = OutlineIcon(option, icon);
            option.Click += (_, _) => run();
            menu.Items.Add(option);
        }
        bool room = timeline.Current.Steps.Length < Timeline.MaxSteps;
        Option("Insert before", "M5,4 H11 M8,1 V7 M2,10 H14 V14 H2 Z",
            () => EditStep(step.Id, "insertStep", "before"), room);
        Option("Insert after", "M2,2 H14 V6 H2 Z M5,12 H11 M8,9 V15",
            () => EditStep(step.Id, "insertStep", "after"), room);
        Option("Duplicate step", "M5,5 H14 V14 H5 Z M2,11 V2 H11",
            () => EditStep(step.Id, "duplicateStep", "after"), room);
        if (projectFile != null && !step.IsTitleCard)
        {
            menu.Items.Add(new Separator());
            Option("Re-record step…", "M13.5,2.5 V6 H10 M13.5,6 A5.75,5.75 0 1 0 13.3,10.5 " +
                "M9.25,8 A1.25,1.25 0 1 1 6.75,8 A1.25,1.25 0 1 1 9.25,8", () => ReRecord(step.Id, range: false));
            Option("Re-record range…", "M2,10 V2 H11 M6,5 H14 V14 H6 Z " +
                "M11.5,9.5 A1.5,1.5 0 1 1 8.5,9.5 A1.5,1.5 0 1 1 11.5,9.5", () => ReRecord(step.Id, range: true),
                index + 1 < timeline.Current.Steps.Length && !timeline.Current.Steps[index + 1].IsTitleCard);
        }
        menu.Items.Add(new Separator());
        Option("Move up", "M3,7 L8,2 L13,7 M8,2 V14", () => MoveStep(step.Id, index - 1), index > 0);
        Option("Move down", "M3,9 L8,14 L13,9 M8,2 V14", () => MoveStep(step.Id, index + 1), index < timeline.Current.Steps.Length - 1);
        menu.Items.Add(new Separator());
        Option("Delete step", "M2,4 H14 M6,4 V2 H10 V4 M4,4 L5,14 H11 L12,4 M8,7 V11",
            () => EditStep(step.Id, "deleteStep", "delete"), CanDelete(step));
        button.ContextMenu = menu;

        // Keep the drag inside Studio. The button already captures the mouse for a normal click.
        Point start = default;
        int gap = index;
        button.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(StepScroll);
        button.PreviewMouseMove += (_, e) =>
        {
            if (!button.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed || timeline.Pending != null) return;
            var p = e.GetPosition(StepScroll);
            if (!draggingStep && Math.Abs(p.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            draggingStep = true;
            if (p.Y < 16) StepScroll.LineUp();
            if (p.Y > StepScroll.ActualHeight - 16) StepScroll.LineDown();
            var rows = Navigation.Children.OfType<Grid>().ToArray();
            if (rows.Length == 0) return;
            gap = Array.FindIndex(rows, row => e.GetPosition(row).Y < row.ActualHeight / 2);
            if (gap == -1) gap = rows.Length;
            var target = rows[Math.Min(gap, rows.Length - 1)];
            dropMarker ??= new Border { Height = 3, Background = Palette("Blue"), IsHitTestVisible = false };
            if (dropMarker.Parent is Grid prior)
            {
                prior.Children.Remove(dropMarker);
                prior.ClearValue(Panel.ZIndexProperty);
            }
            Panel.SetZIndex(target, 1);
            dropMarker.VerticalAlignment = gap == rows.Length ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            dropMarker.Margin = gap > 0 && gap < rows.Length ? new Thickness(0, -11, 0, 0) : default;
            target.Children.Add(dropMarker);
        };
        button.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!draggingStep) return;
            e.Handled = true;
            ClearStepDrag();
            button.ReleaseMouseCapture();
            int destination = DropIndex(index, gap);
            if (destination != index && new Rect(StepScroll.RenderSize).Contains(e.GetPosition(StepScroll)))
                MoveStep(step.Id, destination);
        };
        button.LostMouseCapture += (_, _) => ClearStepDrag();
        return menu;
    }
}
