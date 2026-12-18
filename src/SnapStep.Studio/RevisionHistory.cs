using System.Windows;
using System.Windows.Controls;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private void HistoryClick(object sender, RoutedEventArgs e)
    {
        if (Dirty || timeline.Pending != null || busy != null || recordingWorkflow)
        {
            Show("Save your edits and finish any pending review before opening history.", true);
            return;
        }
        StopPlayback();
        var current = timeline.Current;
        var dialog = PanelWindow("Revision history", 570, 530, out var root);
        DockChild(root, Text($"Revision {current.Revision}   ·   Current", 21, true));
        var hint = Text("Restore creates a new revision you can undo. Earlier content stays available only while this project is open. The change log remains after closing.", 14, false, Muted);
        hint.Margin = new(0, 8, 0, 14);
        DockChild(root, hint);
        var close = ActionButton("Close");
        close.IsCancel = true;
        var restore = ActionButton("Restore selected", true);
        restore.IsEnabled = false;
        Actions(root, close, restore);
        var list = new ListBox { Background = Palette("Field"), BorderBrush = Palette("Edge"), Foreground = Palette("Ink") };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        System.Windows.Automation.AutomationProperties.SetName(list, "Project versions");
        root.Children.Add(list);
        var available = timeline.RestorableRevisions.ToHashSet();
        foreach (var revision in current.History.Select(r => r.Revision).Union(available).OrderDescending())
        {
            var entry = current.History.FirstOrDefault(r => r.Revision == revision);
            string state = revision == current.Revision ? "Current" : available.Contains(revision) ? "Available to restore" : "Log only";
            string detail = entry == null ? "At open" : $"{entry.Time.LocalDateTime:g}   ·   {entry.Source} {entry.Model}\n{entry.Fields}";
            var label = new TextBlock { Text = $"Revision {revision}   ·   {state}\n{detail}", TextWrapping = TextWrapping.Wrap, Margin = new(8, 6, 8, 6) };
            list.Items.Add(new ListBoxItem { Tag = revision, Content = label, ToolTip = entry?.Correlation.ToString() });
        }
        if (list.Items.Count == 0) list.Items.Add("No edits yet. Save an edit to make this version available.");
        list.SelectionChanged += (_, _) => restore.IsEnabled = list.SelectedItem is ListBoxItem { Tag: long n } && available.Contains(n);
        restore.Click += (_, _) => dialog.DialogResult = true;
        reviewing = true;
        try
        {
            if (dialog.ShowDialog() == true && list.SelectedItem is ListBoxItem { Tag: long target })
                Run(() =>
                {
                    timeline.Restore(current.Revision, target);
                    Refresh();
                    Show($"Restored revision {target} as revision {timeline.Current.Revision}. You can undo this change.");
                });
        }
        finally { reviewing = false; }
    }
}
