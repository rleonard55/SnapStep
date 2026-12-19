using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
    private AnnotationViewport? annotationViewport;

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

    private void ScreenshotEditorKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true } or ComboBoxItem) return;
            if (annotationViewport?.CancelPan() != true && annotationViewport?.Surface.CancelGesture() != true)
                CancelImageEdit();
            e.Handled = true;
        }
        else if (Keyboard.FocusedElement is not TextBoxBase { IsUndoEnabled: true })
        {
            var modifiers = Keyboard.Modifiers;
            bool redo = modifiers == ModifierKeys.Control && e.Key == Key.Y ||
                modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z;
            if (!redo && (modifiers != ModifierKeys.Control || e.Key != Key.Z)) return;
            annotationViewport?.Surface.ChangeHistory(redo);
            e.Handled = true;
        }
    }

    private void ScreenshotZoomChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ScreenshotZoom.SelectedItem is ComboBoxItem { Tag: string value } &&
            int.TryParse(value, out int percent))
            annotationViewport?.SetZoom(percent == 0 ? null : percent / 100d);
    }

    private void ImageMode(bool editing)
    {
        ProjectActions.IsEnabled = ProjectTools.IsEnabled = Settings.IsEnabled =
            PlayerView.IsEnabled = StepList.IsEnabled = !editing;
        PlayerView.Opacity = editing ? .32 : 1;
        Inspector.Visibility = StepHeader.Visibility = StepDetailsPanel.Visibility = Visible(!editing);
        AnnotationInspector.Visibility = CanvasEditor.Visibility = DrawingToolbar.Visibility =
            ScreenshotControls.Visibility = Source.Visibility = Visible(editing);
    }

    private void EndImageEdit()
    {
        recordingWorkflow = editingImage = imageChanged = false;
        CanvasEditor.Children.Clear();
        AnnotationInspector.Children.Clear();
        DrawingToolbar.Child = null;
        ScreenshotControls.Children.RemoveRange(0, ScreenshotControls.Children.Count - 1);
        annotationViewport = null;
        ImageMode(false);
        Refresh();
    }

    private void EditScreenshot()
    {
        var current = Active.Visual ?? Screenshot.Original;
        var source = Underlay();
        var frame = Frame;
        var surface = new AnnotationSurface(current);
        var viewport = annotationViewport = new AnnotationViewport(surface);
        viewport.Template = (ControlTemplate)FindResource("AnnotationViewportTemplate");
        CanvasEditor.Children.Add(viewport);
        ScreenshotZoom.SelectedIndex = 0;
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
        DrawingToolbar.Child = toolbar;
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
            button.Content = caption == null ? OutlineIcon(button, outline) : IconLabel(button, outline, new TextBlock { Text = caption });
            button.Width = caption == null ? 35 : double.NaN;
            button.Height = 35;
            button.Margin = new(5, 0, 0, 0);
            button.Padding = caption == null ? new(0) : new(10, 0, 10, 0);
            button.ToolTip = label;
            AutomationProperties.SetName(button, label);
            ToolTipService.SetShowOnDisabled(button, true);
            return button;
        }

        var select = IconAction("Select annotation", "M3,1 L13,9 H8 L6,14 Z");
        select.Margin = new Thickness(0);
        select.Click += (_, _) => { surface.Select(surface.Selected); surface.Focus(); };
        toolbar.Children.Add(select);
        var tools = new Dictionary<MarkKind, Button>();
        foreach (var (tool, icon) in new[]
        {
            (MarkKind.Arrow, "M2,14 L14,2 M7,2 H14 V9"), (MarkKind.Outline, "M2,3 H14 V13 H2 Z"),
            (MarkKind.Text, "M3,5 V2 H13 V5 M8,2 V14 M5,14 H11"),
            (MarkKind.Cover, "M2,3 H14 V13 H2 Z M5,6 H11 M5,8 H11 M5,10 H11")
        })
        {
            var button = IconAction("Draw " + AnnotationLabel(tool), icon);
            button.Click += (_, _) => { surface.Arm(tool); surface.Focus(); };
            tools.Add(tool, button);
            toolbar.Children.Add(button);
        }
        var more = IconAction("More annotation tools", "M4,6 L8,10 L12,6", caption: "More");
        var menu = new ContextMenu { FontFamily = FontFamily, PlacementTarget = more, Placement = PlacementMode.Bottom };
        foreach (var (tool, outline) in new[]
        {
            (MarkKind.Highlight, "M2,12 L8,3 L13,6 L7,15 H2 Z M6,11 L10,14"),
            (MarkKind.Number, "M8,1 A7,7 0 1 1 8,15 A7,7 0 1 1 8,1 M6,6 L8,4 V12 M6,12 H10"),
            (MarkKind.Underline, "M4,2 V8 A4,4 0 0 0 12,8 V2 M2,15 H14")
        })
        {
            var option = new MenuItem { Header = AnnotationLabel(tool) };
            option.Icon = OutlineIcon(option, outline);
            option.Click += (_, _) => surface.Arm(tool);
            menu.Items.Add(option);
        }
        menu.Closed += (_, _) => surface.Focus();
        more.ContextMenu = menu;
        more.Click += (_, _) => menu.IsOpen = true;
        toolbar.Children.Add(more);

        var save = IconAction("Save to step", SaveOutline, true, "Save");
        const string closeOutline = "M3,3 L13,13 M13,3 L3,13";
        var close = IconAction("Close screenshot editor", closeOutline, caption: "Close");
        save.Name = "SaveScreenshot";
        var draftStatus = Text("Unsaved changes", 12, false, Muted);
        AutomationProperties.SetLiveSetting(draftStatus, AutomationLiveSetting.Polite);
        var footer = new DockPanel();
        DockChild(footer, save, Dock.Right);
        DockChild(footer, close, Dock.Right);
        footer.Children.Add(draftStatus);

        var undo = IconAction("Undo annotation edit (Ctrl+Z)", "M6,2 L1,7 L6,12 M1,7 H10 A4,4 0 0 1 10,15 H7");
        var redo = IconAction("Redo annotation edit (Ctrl+Y)", "M10,2 L15,7 L10,12 M15,7 H6 A4,4 0 0 0 6,15 H9");
        ScreenshotControls.Children.Insert(0, undo);
        ScreenshotControls.Children.Insert(1, redo);
        undo.Click += (_, _) => surface.ChangeHistory(false);
        redo.Click += (_, _) => surface.ChangeHistory(true);

        var export = IconAction("Export flattened PNG…", ExportOutline, caption: "Export PNG…");
        var header = new DockPanel { Margin = new(0, 0, 0, 12) };
        DockChild(header, export, Dock.Right);
        header.Children.Add(Text("Screenshot", 20, true));
        DockChild(root, header);
        var coverNotice = Text("Share the flattened PNG to keep covered areas hidden. The project keeps the original image.", 12, false, Muted);
        coverNotice.Margin = new Thickness(0, 0, 0, 12);
        AutomationProperties.SetLiveSetting(coverNotice, AutomationLiveSetting.Polite);
        DockChild(root, coverNotice);
        var footerBorder = new Border { Child = footer, Name = "ScreenshotActions", Padding = new(0, 8, 0, 0), BorderThickness = new(0, 1, 0, 0) };
        footerBorder.SetResourceReference(BorderBrushProperty, "Line");
        DockChild(root, footerBorder, Dock.Bottom);
        DockChild(root, notice, Dock.Bottom);
        var editor = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = editor, Style = (Style)FindResource("InsetVerticalScroll") });
        T FieldControl<T>(Panel panel, string label, T control) where T : Control
        {
            var title = Text(label, 13, true);
            title.Margin = new(0, 9, 0, 4);
            control.Style = (Style)FindResource(typeof(T));
            AutomationProperties.SetName(control, label);
            panel.Children.Add(new StackPanel { Children = { title, control } });
            return control;
        }
        TextBox Entry(Panel panel, string name, int limit, string content) =>
            FieldControl(panel, name, new TextBox { MaxLength = limit, Text = content });
        var layers = new ListBox { Background = Palette("Field"), Foreground = Palette("Ink"), BorderBrush = Palette("Edge"),
            Margin = new(0, 6, 0, 7), MaxHeight = 174, Padding = new(4) };
        AutomationProperties.SetName(layers, "Layers, front to back");
        ScrollViewer.SetHorizontalScrollBarVisibility(layers, ScrollBarVisibility.Disabled);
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
        var properties = new StackPanel { Margin = new(0, 4, 0, 0) };
        editor.Children.Add(properties);
        var colorLabel = Text("Color", 13, true);
        properties.Children.Add(colorLabel);
        var swatches = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(-5, 4, 0, 0) };
        var colors = new Dictionary<MarkColor, Button>();
        foreach (var ink in Enum.GetValues<MarkColor>())
        {
            var swatch = ActionButton("");
            swatch.Width = swatch.Height = 33;
            swatch.Padding = new Thickness(0);
            swatch.Margin = new(5, 0, 0, 0);
            swatch.ToolTip = ink.ToString();
            AutomationProperties.SetName(swatch, $"{ink} annotation color");
            swatch.Content = new Border { Width = 16, Height = 16, CornerRadius = new(8), Background = SlideImage.MarkInk(ink) };
            swatches.Children.Add(swatch);
            colors.Add(ink, swatch);
        }
        properties.Children.Add(swatches);
        var caption = Entry(properties, "Caption", 96, "");
        caption.IsUndoEnabled = false;
        caption.LostKeyboardFocus += (_, _) => surface.EndCaptionEdit();
        var backgroundFields = new StackPanel();
        editor.Children.Add(new Expander { Header = "Background", Content = backgroundFields,
            Style = (Style)FindResource("ChatExpander"), Margin = new(0, 12, 0, 0) });
        var kind = FieldControl(backgroundFields, "Type", new ComboBox { ItemsSource = Enum.GetNames<ScreenKind>(), SelectedIndex = (int)current.Kind });
        var heading = Entry(backgroundFields, "Screen title", 72, current.Title.Length == 0 ? Active.Title : current.Title);
        var field = Entry(backgroundFields, "Label or message", 48, current.Field.Length == 0 ? "Name" : current.Field);
        var value = Entry(backgroundFields, "Example", 96, current.Value);
        var action = Entry(backgroundFields, "Button text", 32, current.Button.Length == 0 ? "Continue" : current.Button);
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
            SetSelected(select, !surface.DrawNext);
            foreach (var (tool, button) in tools) SetSelected(button, surface.DrawNext && surface.Tool == tool);
            SetSelected(more, surface.DrawNext && !tools.ContainsKey(surface.Tool));
            Source.Text = surface.DrawNext ? $"Drag to add {AnnotationLabel(surface.Tool).ToLowerInvariant()}." :
                surface.Active != null ? "Drag to move or use arrow keys to nudge." : "";
        }
        void SetSelected(Button button, bool selected)
        {
            button.SetResourceReference(BackgroundProperty, selected ? "Tint" : "Surface");
            button.SetResourceReference(BorderBrushProperty, selected ? "Blue" : "Surface");
            AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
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
                    viewport.SetBackground(SlideImage.Render(Collect(false), frame.Width, frame.Height, source));
                }
                var design = Collect();
                imageChanged = current with { Marks = design.Marks } != design || !current.Marks.SequenceEqual(design.Marks);
                save.IsEnabled = imageChanged;
                export.IsEnabled = true;
                SetNotice(design.Marks.Length == Screenshot.MaxMarks ? "All eight layers are in use." : "");
            }
            catch (StudioException ex)
            {
                imageChanged = true;
                SetNotice(ex.Message);
                save.IsEnabled = export.IsEnabled = false;
            }
            draftStatus.Visibility = Visible(imageChanged);
            coverNotice.Visibility = Visible(surface.DrawNext && surface.Tool == MarkKind.Cover ||
                surface.Layers.Any(mark => mark.Kind == MarkKind.Cover));
            string label = imageChanged ? "Discard" : "Close";
            if (close.Tag as string != label)
            {
                close.Tag = label;
                SetCommandIcon(close, label, closeOutline);
                string description = imageChanged ? "Discard screenshot changes" : "Close screenshot editor";
                close.ToolTip = description;
                AutomationProperties.SetName(close, description);
            }
        }
        void Sync()
        {
            updating = true;
            int index = 0;
            ListBoxItem? selectedLayer = null;
            foreach (var item in surface.Layers.Reverse())
            {
                ListBoxItem layer;
                if (index < layers.Items.Count) layer = (ListBoxItem)layers.Items[index];
                else
                {
                    layer = new ListBoxItem { Padding = new(8, 5, 8, 5) };
                    layers.Items.Add(layer);
                }
                index++;
                layer.Tag = item.Slot;
                string label = string.IsNullOrWhiteSpace(item.Caption)
                    ? $"{AnnotationLabel(item.Kind)}  ·  {item.Color}" : $"{AnnotationLabel(item.Kind)}  ·  {item.Caption}";
                if (layer.Content is not TextBlock text)
                {
                    text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
                    layer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    layer.Content = text;
                }
                text.Text = label;
                AutomationProperties.SetName(layer, label);
                if (item.Slot == surface.Selected) selectedLayer = layer;
            }
            while (layers.Items.Count > index) layers.Items.RemoveAt(layers.Items.Count - 1);
            layers.SelectedItem = selectedLayer;
            layers.Visibility = row.Visibility = Visible(layers.Items.Count > 0);
            noLayers.Visibility = Visible(layers.Items.Count == 0);
            var mark = surface.Active;
            if (mark != null) surface.Color = mark.Color;
            properties.Visibility = Visible(mark != null || surface.DrawNext);
            colorLabel.Visibility = swatches.Visibility = Visible((mark?.Kind ?? surface.Tool) != MarkKind.Cover ||
                (mark?.Caption.Length ?? 0) > 0);
            foreach (var (ink, button) in colors) SetSelected(button, surface.Color == ink);
            caption.Text = mark?.Caption ?? "";
            ((FrameworkElement)caption.Parent).Visibility = Visible(mark != null);
            remove.IsEnabled = mark != null;
            up.IsEnabled = layers.SelectedIndex > 0;
            down.IsEnabled = mark != null && layers.SelectedIndex < layers.Items.Count - 1;
            undo.IsEnabled = surface.CanUndo;
            redo.IsEnabled = surface.CanRedo;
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
        foreach (var (ink, button) in colors)
            button.Click += (_, _) =>
            {
                bool drawing = surface.Active == null;
                surface.SetStyle(ink, caption.Text);
                if (drawing) Sync();
            };
        caption.TextChanged += (_, _) =>
        {
            if (updating) return;
            surface.SetStyle(surface.Color, caption.Text, captionEdit: true);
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
    }

    private static string AnnotationLabel(MarkKind kind) => kind == MarkKind.Outline ? "Box" : kind.ToString();
}
