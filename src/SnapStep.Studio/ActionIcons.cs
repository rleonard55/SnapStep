using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using SnapStep.Core;
using Path = System.Windows.Shapes.Path;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private const string MouseOutline = "M12 2 C6 2 4 5 4 10 V14 C4 24 20 24 20 14 V10 C20 5 18 2 12 2 Z M4 10 H20 M12 2 V10";
    private static readonly Dictionary<Gesture, (string Day, string Night, string Outline, string? Fill)> ActionIcons = new()
    {
        [Gesture.Click] = ("#075CB7", "#82C5FF", MouseOutline, "M12 2 C6 2 4 5 4 10 H12 Z"),
        [Gesture.RightClick] = ("#8030A5", "#D9A6FF", MouseOutline, "M12 2 C18 2 20 5 20 10 H12 Z"),
        [Gesture.DoubleClick] = ("#B23170", "#FFA1CE", "M5 6 L6 21 L10 17 L13 22 L16 20 L13 15 H19 Z M5 2 V1 M1 6 H2 M10 3 L12 1", null),
        [Gesture.ScrollUp] = ("#08704F", "#6DE5B1", "M5 11 L12 4 L19 11 M12 5 V21 M5 19 L12 12 L19 19", null),
        [Gesture.ScrollDown] = ("#066B78", "#6BDBEB", "M5 5 L12 12 L19 5 M12 3 V19 M5 13 L12 20 L19 13", null),
        [Gesture.ScrollLeft] = ("#836008", "#F9D777", "M11 5 L4 12 L11 19 M5 12 H21 M19 5 L12 12 L19 19", null),
        [Gesture.ScrollRight] = ("#A73B1A", "#FFA48B", "M5 5 L12 12 L5 19 M3 12 H19 M13 5 L20 12 L13 19", null),
        [Gesture.Drag] = ("#AC4C05", "#FFB068", "M5 14 V5 H20 M15 1 L20 5 L15 10 M2 17 H8 V23 H2 Z", null),
        [Gesture.Move] = ("#5340B0", "#B6A6FF", "M12 2 V22 M2 12 H22 M8 6 L12 2 L16 6 M8 18 L12 22 L16 18 M6 8 L2 12 L6 16 M18 8 L22 12 L18 16", null),
        [Gesture.TypeText] = ("#924150", "#FFADB5", "M4 8 V4 H16 V8 M10 4 V20 M6 20 H14 M20 8 V20", null),
        [Gesture.Shortcut] = ("#435BB2", "#A7BBFF", "M2 5 H22 V19 H2 Z M6 10 H7 M11 10 H12 M16 10 H17 M8 15 H16", null),
        [Gesture.Result] = ("#516724", "#BAE583", "M22 12 A10 10 0 1 1 2 12 A10 10 0 1 1 22 12 M7 12 L11 16 L17 9", null)
    };

    private Brush ActionColor(Gesture gesture, bool onDark)
    {
        var icon = ActionIcons[gesture];
        if (SystemParameters.HighContrast) return Palette("Ink");
        return ColorBrush(onDark ? icon.Night : icon.Day);
    }

    private static Viewbox ActionIcon(Gesture gesture, Brush ink, double size)
    {
        var icon = ActionIcons[gesture];
        var canvas = new Canvas { Width = 24, Height = 24 };
        if (icon.Fill != null) canvas.Children.Add(new Path { Data = Geometry.Parse(icon.Fill), Fill = ink });
        canvas.Children.Add(new Path
        {
            Data = Geometry.Parse(icon.Outline), Stroke = ink, StrokeThickness = 2.2,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        });
        return new Viewbox { Child = canvas, Width = size, Height = size, Margin = new(0, 0, 5, 0), IsHitTestVisible = false };
    }

    private static Viewbox OutlineIcon(Control control, string path)
    {
        var outline = new Path { Data = Geometry.Parse(path), StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        outline.SetBinding(Shape.StrokeProperty, new Binding(nameof(Foreground)) { Source = control });
        return new Viewbox { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas { Width = 16, Height = 16, Children = { outline } } };
    }

    private const string SaveOutline = "M2,1 H12 L15,4 V15 H1 V1 Z M4,1 V6 H11 V1 M4,15 V9 H12 V15";
    private const string ExportOutline = "M7,2 H2 V14 H14 V9 M7,9 L14,2 M10,2 H14 V6";
    private const string PlayOutline = "M4,2 L14,8 L4,14 Z";
    private const string StopOutline = "M3,3 H13 V13 H3 Z";
    private const string AssistantOutline = "M8,1 C8,5 11,8 15,8 C11,8 8,11 8,15 C8,11 5,8 1,8 C5,8 8,5 8,1 Z";

    private TextBlock AssistantTabLabel = null!;

    private static StackPanel IconLabel(Control control, string outline, TextBlock label)
    {
        label.Margin = new(6, 0, 0, 0);
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { OutlineIcon(control, outline), label } };
    }

    private static void SetCommandIcon(Button button, string label, string outline)
    {
        button.Content = IconLabel(button, outline, new TextBlock { Text = label });
        System.Windows.Automation.AutomationProperties.SetName(button, label);
    }

    private void ConfigureEditorCommands()
    {
        Guided.Header = IconLabel(Guided, "M2,2 H14 V14 H2 Z M5,6 L6,7 L8,5 M10,6 H12 M5,10 H12",
            new TextBlock { Text = "Guided" });
        System.Windows.Automation.AutomationProperties.SetName(Guided, "Guided");
        AssistantTabLabel = new TextBlock { Text = "Assistant" };
        AssistantTab.Header = IconLabel(AssistantTab, AssistantOutline, AssistantTabLabel);
        SetCommandIcon(ExportProject, "Export…", ExportOutline);
        SetCommandIcon(NewRecording, "New recording", "M8,2 A6,6 0 1 1 8,14 A6,6 0 1 1 8,2 M8,6 A2,2 0 1 1 8,10 A2,2 0 1 1 8,6");
        SetCommandIcon(SaveButton, "Save changes", SaveOutline);
        SetCommandIcon(AskAssistant, "Ask assistant", AssistantOutline);
        SetCommandIcon(PickTarget, "Set target", "M8,3 A5,5 0 1 1 8,13 A5,5 0 1 1 8,3 M8,1 V5 M8,11 V15 M1,8 H5 M11,8 H15");
        EditImage.Content = OutlineIcon(EditImage, "M7,2 H2 V14 H14 V9 M6,11 L7,8 L13,2 L15,4 L9,10 Z");
        UpdateStepPreviewCommand();
        Narration.TextChanged += (_, _) => UpdateGuidedDraft();
        TitleInput.TextChanged += (_, _) => UpdateGuidedDraft();
        Seconds.TextChanged += (_, _) => UpdateGuidedDraft();
        Position.SelectionChanged += (_, _) => UpdateGuidedDraft();
        HideStep.Checked += (_, _) => UpdateGuidedDraft();
        HideStep.Unchecked += (_, _) => UpdateGuidedDraft();
    }

    private void UpdateGuidedDraft()
    {
        if (!initialized || loadingCue || !HasProject) return;
        GuidedDraftBar.Visibility = Visible(Dirty);
    }

    private static int DisplaySeconds(Step step) => step.IsTitleCard ? TitleCard.MinimumSeconds(step.Seconds) : step.Seconds;

    private DockPanel ActionSummary(Step item, Gesture gesture, string action)
    {
        var ink = item.IsTitleCard ? Palette("Purple") : ActionColor(gesture, ((SolidColorBrush)Palette("Surface")).Color.R < 128);
        var line = new DockPanel { Margin = new(0, 4, 0, 0) };
        if (item.IsTitleCard)
            line.Children.Add(new Path { Stroke = ink, StrokeThickness = 1.5, Margin = new(1, 2, 5, 0),
                Data = Geometry.Parse("M1 1 H15 V13 H1 Z M4 5 H12 M4 9 H9") });
        else line.Children.Add(ActionIcon(gesture, ink, 16));
        var label = Text(action, 12, true, ink);
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        if (item.Hidden || NavigatorWidth.Width.Value > 200)
            label.Inlines.Add(new Run((action.Length == 0 ? "" : "  ·  ") + (item.Hidden ? "Hidden" : $"{DisplaySeconds(item)}s"))
                { Foreground = Muted, FontWeight = FontWeights.Normal });
        line.Children.Add(label);
        return line;
    }
}
