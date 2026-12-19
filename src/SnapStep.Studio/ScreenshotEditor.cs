using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    private BitmapSource? Underlay() => Underlay(Active);

    private BitmapSource? Underlay(Step step, int pixelLimit = 1440)
    {
        if (step.IsTitleCard) return null;
        if (recording != null)
        {
            int index = step.SourceIndex;
            return localImages.TryGetValue(index, out var bytes) ? Decode(bytes, pixelLimit) : null;
        }
        SampleImage.UpdateLayout();
        double scale = Math.Min(1, pixelLimit / 804d);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(scale, scale));
            context.DrawRectangle(Palette("Canvas"), null, new(0, 0, 804, 510));
            context.DrawRectangle(new VisualBrush(SampleImage), null, new(10, 35, 784, 440));
            context.Pop();
        }
        var result = new RenderTargetBitmap((int)Math.Ceiling(804 * scale), (int)Math.Ceiling(510 * scale),
            96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return result;
    }

    private BitmapSource Compose(Screenshot design) => SlideImage.Render(design, Frame.Width, Frame.Height,
        design.Kind == ScreenKind.Original ? Underlay() : null);

    private void DrawSampleArt()
    {
        SampleArt.Children.Clear();
        if (Active.Visual is not { } art || art.Kind == ScreenKind.Original && art.Marks.Length == 0) return;
        SampleArt.Children.Add(new Image { Width = 804, Height = 510, Source = Compose(art) });
    }

    private bool editingImage;
    private bool imageChanged;

    private void EditImageClick(object sender, RoutedEventArgs e)
    {
        if (Active.IsTitleCard) return;
        if (Dirty) { Show("Save your step changes before editing the screenshot.", true); return; }
        if (!CanSwitch()) return;
        CancelPick();
        recordingWorkflow = editingImage = true;
        ClearOcr();
        try { EditScreenshot(); }
        catch (Exception ex) when (ProjectFailure(ex))
        {
            EndImageEdit();
            Show("The image could not be opened. The previous version is intact.", true);
        }
    }

    private bool DiscardImage() => !imageChanged || MessageBox.Show(this,
        "Discard your unsaved screenshot changes?", "Edit screenshot", MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void CancelImageEdit()
    {
        if (DiscardImage()) EndImageEdit();
    }

    private void ImageMode(bool editing)
    {
        ProjectActions.IsEnabled = ProjectTools.IsEnabled = Settings.IsEnabled =
            PlayerView.IsEnabled = StepList.IsEnabled = !editing;
        PlayerView.Opacity = editing ? .32 : 1;
        Inspector.Visibility = StepHeader.Visibility = StepDetailsPanel.Visibility = Visible(!editing);
        AnnotationInspector.Visibility = CanvasEditor.Visibility = DrawingToolbar.Visibility = Source.Visibility = Visible(editing);
    }

    private void EndImageEdit()
    {
        recordingWorkflow = editingImage = imageChanged = false;
        CanvasEditor.Children.Clear();
        AnnotationInspector.Children.Clear();
        DrawingToolbar.Child = null;
        ImageMode(false);
        Refresh();
    }

    private void EditScreenshot()
    {
        var current = Active.Visual ?? Screenshot.Original;
        var source = Underlay();
        var frame = Frame;
        var surface = new AnnotationSurface(current);
        CanvasEditor.Children.Add(new Viewbox { Child = surface, Stretch = Stretch.Uniform, Margin = new(5) });
        var toolbar = new WrapPanel();
        DrawingToolbar.Child = toolbar;
        var drawingTools = new StackPanel { Orientation = Orientation.Horizontal };
        toolbar.Children.Add(drawingTools);
        var tools = new Dictionary<MarkKind, Button>();
        foreach (var (tool, glyph) in new[] { (MarkKind.Arrow, "↗"), (MarkKind.Outline, "□"), (MarkKind.Highlight, "▨"),
                 (MarkKind.Number, "①"), (MarkKind.Text, "T"), (MarkKind.Underline, "U"), (MarkKind.Cover, "■") })
        {
            var button = ActionButton(glyph);
            if (tool == MarkKind.Underline)
                button.Content = new TextBlock { Text = "U", TextDecorations = TextDecorations.Underline };
            button.FontFamily = new("Segoe UI Symbol");
            button.FontSize = 19;
            button.Width = 39;
            button.Padding = new(0);
            button.Margin = new(2, 0, 2, 0);
            button.ToolTip = "Draw " + tool;
            System.Windows.Automation.AutomationProperties.SetName(button, "Draw " + tool);
            button.Click += (_, _) =>
            {
                surface.Tool = tool;
                surface.Select(0);
                surface.DrawNext = true;
                surface.InvalidateVisual();
                UpdateTools();
            };
            tools.Add(tool, button);
            drawingTools.Children.Add(button);
        }
        var root = AnnotationInspector;
        var notice = Text("", 13, false, Muted);
        notice.Margin = new(0, 8, 0, 0);
        void SetNotice(string message)
        {
            notice.Text = message;
            notice.Visibility = Visible(message.Length > 0);
        }

        Button IconAction(string label, string outline, bool primary = false, string? caption = null)
        {
            var button = ActionButton("", primary);
            var icon = OutlineIcon(button, outline);
            button.Content = caption == null ? icon : new StackPanel { Orientation = Orientation.Horizontal, Children =
                { icon, new TextBlock { Text = caption, Margin = new(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center } } };
            button.Width = caption == null ? 35 : double.NaN;
            button.Height = 35;
            button.Margin = new(5, 0, 0, 0);
            button.Padding = caption == null ? new(0) : new(10, 0, 10, 0);
            button.ToolTip = label;
            AutomationProperties.SetName(button, label);
            ToolTipService.SetShowOnDisabled(button, true);
            return button;
        }

        var save = IconAction("Save to step", "M2,1 H12 L15,4 V15 H1 V1 Z M4,1 V6 H11 V1 M4,15 V9 H12 V15", true, "Save");
        var close = IconAction("Cancel screenshot editing", "M3,3 L13,13 M13,3 L3,13", caption: "Cancel");
        save.Name = "SaveScreenshot";
        toolbar.Children.Add(new StackPanel { Orientation = Orientation.Horizontal,
            Margin = new(5, 0, 0, 0), Children = { close, save } });

        var export = IconAction("Save image as PNG…", "M15,8 V14 H1 V2 H7 M1,12 L5,8 L8,11 L11,9 L15,13 M9,5 L14,1 M10,1 H14 V5");
        var header = new DockPanel { Margin = new(0, 0, 0, 12) };
        DockChild(header, export, Dock.Right);
        header.Children.Add(Text("Screenshot", 20, true));
        DockChild(root, header);
        var editLock = Text("Use Save or Cancel above the screenshot to resume playback and switch steps.", 13, true);
        var lockPanel = new Border { CornerRadius = new(6), Padding = new(10, 8, 10, 8),
            Margin = new(0, 0, 0, 12), Child = editLock };
        lockPanel.SetResourceReference(BackgroundProperty, "Tint");
        AutomationProperties.SetLiveSetting(editLock, AutomationLiveSetting.Polite);
        DockChild(root, lockPanel);
        DockChild(root, notice, Dock.Bottom);
        var editor = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = editor, Style = (Style)FindResource("InsetVerticalScroll") });
        T FieldControl<T>(string label, T control) where T : Control
        {
            var title = Text(label, 13, true);
            title.Margin = new(0, 9, 0, 4);
            control.Style = (Style)FindResource(typeof(T));
            AutomationProperties.SetName(control, label);
            editor.Children.Add(new StackPanel { Children = { title, control } });
            return control;
        }
        TextBox Entry(string name, int limit, string content) => FieldControl(name, new TextBox { MaxLength = limit, Text = content });
        var layers = new ListBox { Background = Palette("Field"), Foreground = Palette("Ink"), BorderBrush = Palette("Edge"),
            Margin = new(0, 6, 0, 7), MaxHeight = 174, Padding = new(4) };
        AutomationProperties.SetName(layers, "Layers, front to back");
        editor.Children.Add(Text("Layers", 13, true));
        editor.Children.Add(layers);
        var noLayers = Text("Choose a tool and draw on the screenshot.", 12, false, Muted);
        noLayers.Margin = new(0, 4, 0, 6);
        editor.Children.Add(noLayers);
        var up = IconAction("Move layer forward", "M3,7 L8,2 13,7 M8,2 V14");
        var down = IconAction("Move layer back", "M3,9 L8,14 13,9 M8,14 V2");
        var remove = IconAction("Remove layer", "M2,4 H14 M5,4 V2 H11 V4 M4,4 V14 H12 V4 M7,7 V11 M9,7 V11");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(-5, 0, 0, 6), Children = { up, down, remove } };
        editor.Children.Add(row);
        var color = FieldControl("Color", new ComboBox { ItemsSource = Enum.GetNames<MarkColor>(), SelectedIndex = 0 });
        var caption = Entry("Caption", 96, "");
        var kind = FieldControl("Background", new ComboBox { ItemsSource = Enum.GetNames<ScreenKind>(), SelectedIndex = (int)current.Kind });
        var heading = Entry("Screen title", 72, current.Title.Length == 0 ? Active.Title : current.Title);
        var field = Entry("Label or message", 48, current.Field.Length == 0 ? "Name" : current.Field);
        var value = Entry("Example", 96, current.Value);
        var action = Entry("Button text", 32, current.Button.Length == 0 ? "Continue" : current.Button);
        bool updating = false;
        Screenshot Collect(bool includeMarks = true)
        {
            var background = (ScreenKind)kind.SelectedIndex;
            var shot = background == ScreenKind.Original ? Screenshot.Original :
                new Screenshot(background, heading.Text, field.Text, value.Text, action.Text, []);
            if (includeMarks) shot = shot with { Marks = [.. surface.Layers] };
            shot.Validate();
            return shot;
        }
        void UpdateTools()
        {
            foreach (var (tool, button) in tools)
            {
                button.SetResourceReference(BackgroundProperty, surface.Tool == tool ? "Tint" : "Surface");
                button.SetResourceReference(BorderBrushProperty, surface.Tool == tool ? "Blue" : "Surface");
            }
            Source.Text = surface.DrawNext ? $"Drag to add {surface.Tool}. Choose a layer to edit it." :
                "Drag to move, pull a handle to resize, or draw in empty space.";
        }
        void Validate(bool background)
        {
            if (updating) return;
            try
            {
                if (background)
                {
                    foreach (var box in new[] { heading, field, value, action })
                        ((FrameworkElement)box.Parent).Visibility = Visible(kind.SelectedIndex != 0);
                    surface.SetBackground(SlideImage.Render(Collect(false), frame.Width, frame.Height, source));
                }
                var design = Collect();
                imageChanged = current with { Marks = design.Marks } != design || !current.Marks.SequenceEqual(design.Marks);
                save.IsEnabled = imageChanged;
                export.IsEnabled = true;
                SetNotice(design.Marks.Length == Screenshot.MaxMarks ? "All eight layers are in use. Select one to edit or remove." :
                    surface.Tool == MarkKind.Cover || design.Marks.Any(mark => mark.Kind == MarkKind.Cover)
                    ? "Covers hide pixels in exports. Your original image stays in the project." : "");
            }
            catch (StudioException ex)
            {
                imageChanged = true;
                SetNotice(ex.Message);
                save.IsEnabled = export.IsEnabled = false;
            }
        }
        void Sync()
        {
            updating = true;
            layers.Items.Clear();
            foreach (var item in surface.Layers.Reverse())
            {
                var layer = new ListBoxItem { Tag = item.Slot, Content = $"{item.Slot:00}    {item.Kind}   ·   {item.Color}", Padding = new(8, 5, 8, 5) };
                layers.Items.Add(layer);
                if (item.Slot == surface.Selected) layers.SelectedItem = layer;
            }
            layers.Visibility = row.Visibility = Visible(layers.Items.Count > 0);
            noLayers.Visibility = Visible(layers.Items.Count == 0);
            var mark = surface.Active;
            if (mark != null) surface.Color = mark.Color;
            color.SelectedIndex = (int)surface.Color;
            caption.Text = mark?.Caption ?? "";
            ((FrameworkElement)caption.Parent).Visibility = Visible(mark != null);
            remove.IsEnabled = mark != null;
            up.IsEnabled = layers.SelectedIndex > 0;
            down.IsEnabled = mark != null && layers.SelectedIndex < layers.Items.Count - 1;
            updating = false;
            UpdateTools();
            Validate(false);
        }
        surface.Changed = Sync;
        layers.SelectionChanged += (_, _) =>
        {
            if (!updating && layers.SelectedItem is ListBoxItem { Tag: int key }) surface.Select(key);
        };
        up.Click += (_, _) => surface.Reorder(1);
        down.Click += (_, _) => surface.Reorder(-1);
        remove.Click += (_, _) => surface.Remove();
        color.SelectionChanged += (_, _) =>
        {
            if (updating) return;
            surface.SetStyle((MarkColor)color.SelectedIndex, caption.Text);
            Sync();
        };
        caption.TextChanged += (_, _) =>
        {
            if (updating) return;
            surface.SetStyle(surface.Color, caption.Text);
            Validate(false);
        };
        kind.SelectionChanged += (_, _) => Validate(true);
        foreach (var box in new[] { heading, field, value, action }) box.TextChanged += (_, _) => Validate(true);
        close.Click += (_, _) => CancelImageEdit();
        save.Click += (_, _) =>
        {
            try
            {
                timeline.EditScreenshot(timeline.Current.Revision, selected, Collect());
                EndImageEdit();
                Show("Screenshot saved. Undo restores the previous image.");
            }
            catch (StudioException ex) { SetNotice(ex.Message); }
            catch (Exception ex) when (ProjectFailure(ex)) { SetNotice("Could not save to this project. Your edits are still open."); }
        };
        export.Click += (_, _) =>
        {
            var file = new SaveFileDialog { Title = "Save image and annotations", Filter = "PNG image|*.png",
                FileName = $"Step-{StepIndex + 1:00}.png", DefaultExt = ".png", OverwritePrompt = true };
            if (file.ShowDialog(this) != true) return;
            try
            {
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(SlideImage.Render(Collect(), frame.Width, frame.Height, source)));
                using var stream = File.Create(file.FileName);
                png.Save(stream);
                SetNotice("PNG saved. Save to step to keep changes in the project.");
            }
            catch (Exception ex) when (ProjectFailure(ex)) { SetNotice("Could not write the PNG. Choose a writable location."); }
        };
        ImageMode(true);
        Sync();
        Validate(true);
        imageChanged = false;
    }
}
