using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using SnapStep.Core;

namespace SnapStep.Studio;

public partial class MainWindow
{
    internal WindowTarget? ChooseSource(RecordingChoices choices, Func<Window, CaptureDisplay, CaptureArea?>? drawRegion = null,
        string? replacement = null)
    {
        var dialog = PanelWindow(replacement == null ? "New recording" : "Re-record steps", 940, 625, out var form);
        dialog.Height = Math.Max(dialog.MinHeight, Math.Min(725, SystemParameters.WorkArea.Height - 24));
        var mode = choices.Source;
        var owner = new WindowInteropHelper(this).Handle;
        var windows = WindowTarget.Available();
        var displays = CaptureDisplay.Available();
        var display = CaptureDisplay.Preferred(displays, owner);
        var selectedMonitor = display?.Handle;
        WindowTarget? selected = null;
        CaptureArea? region = null;
        using var launch = new CancellationTokenSource();
        var launchToken = launch.Token;
        dialog.Closed += (_, _) => launch.Cancel();
        bool launching = false;
        bool drawingRegion = false;
        int page = mode == SourceMode.Window || display == null ? 0 : displays.IndexOf(display) / 4;

        var heading = Text(replacement ?? "What do you want to record?", 22, true);
        heading.Margin = new(0, 0, 0, 12);
        DockChild(form, heading);
        var cancel = ActionButton("Cancel");
        cancel.IsCancel = true;
        var start = ActionButton("●  Start recording", true);
        var draw = ActionButton("Select region");
        Actions(form, cancel, start);

        var location = new DockPanel { Margin = new(0, 12, 0, 0), Visibility = Visible(replacement == null) };
        DockChild(form, location, Dock.Bottom);
        DockChild(location, Text("Project name", 13, true), Dock.Left);
        var name = StudioTheme.Styled(new TextBox { Text = choices.ProjectName, Width = 245, MaxLength = 80,
            VerticalContentAlignment = VerticalAlignment.Center, Margin = new(10, 0, 18, 0) });
        AutomationProperties.SetName(name, "New .snapstep project name");
        if (replacement == null)
        {
            FocusManager.SetFocusedElement(dialog, name);
            dialog.ContentRendered += (_, _) => { name.Focus(); name.SelectAll(); };
        }
        DockChild(location, name, Dock.Left);
        var browse = ActionButton("Browse…");
        DockChild(location, browse, Dock.Right);
        var destination = Text(choices.ParentFolder, 13, false, Muted);
        destination.TextWrapping = TextWrapping.NoWrap;
        destination.TextTrimming = TextTrimming.CharacterEllipsis;
        destination.VerticalAlignment = VerticalAlignment.Center;
        destination.ToolTip = choices.ParentFolder;
        location.Children.Add(destination);
        browse.Click += (_, _) =>
        {
            var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where to save the .snapstep file",
                InitialDirectory = choices.ParentFolder, Multiselect = false };
            if (picker.ShowDialog(dialog) == true)
                destination.ToolTip = destination.Text = choices.ParentFolder = picker.FolderName;
        };

        var options = new StackPanel { Width = 243 };
        options.Children.Add(Text("Include in recording", 16, true));
        void AddChoice(CheckBox option, string caption)
        {
            options.Children.Add(option);
            var note = Text(caption, 12, false, Muted);
            note.Margin = new(0, 2, 0, 5);
            options.Children.Add(note);
        }
        AddChoice(choices.Screenshots, "Includes the final screen. Visible text may appear even with text entry off.");
        AddChoice(choices.TextEntry, "Saves final values including existing text. Excludes password fields.");
        AddChoice(choices.Shortcuts, "Tab, Shift+Tab, Enter, Escape, arrows and Ctrl+S.");
        if (replacement == null)
        {
            AddChoice(choices.Narration, "Send visible scripts to Microsoft Edge on save. Audio travels with the project.");
            AddChoice(choices.Microphone, "Windows dictation saves text only. Review and share it in Assistant.");
        }
        var limits = Text("120 actions or 30 minutes. Starting ends active MCP access.", 12, false, Muted);
        limits.Margin = new(0, 18, 0, 0);
        options.Children.Add(limits);
        var side = new Border { Padding = new(16, 14, 16, 12), CornerRadius = new(9), Margin = new(22, 0, 0, 0),
            Child = new ScrollViewer { Content = options, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        side.SetResourceReference(BackgroundProperty, "TileFill");
        DockChild(form, side, Dock.Right);

        var body = new DockPanel();
        form.Children.Add(body);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        DockChild(body, tabs);
        var tabButtons = new Dictionary<SourceMode, Button>();
        var refresh = ActionButton("");
        refresh.Width = refresh.Height = 35;
        refresh.Padding = new(0);
        refresh.Margin = new(4, 0, 0, 0);
        refresh.Content = ButtonIcon(refresh, "M13,1 V5 H9 M13,5 A5.5,5.5 0 1 0 13,10");
        var description = Text("", 13, false, Muted);
        description.Margin = new(0, 10, 0, 6);
        description.MinHeight = 36;
        DockChild(body, description);
        var footer = new DockPanel { Margin = new(0, 8, 0, 0) };
        var back = ActionButton("Previous");
        var next = ActionButton("Next");
        DockChild(footer, draw, Dock.Right);
        DockChild(footer, next, Dock.Right);
        DockChild(footer, back, Dock.Right);
        var summary = Text("", 13, true);
        summary.TextWrapping = TextWrapping.NoWrap;
        summary.TextTrimming = TextTrimming.CharacterEllipsis;
        summary.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(summary);
        DockChild(body, footer, Dock.Bottom);
        var grid = new UniformGrid { Rows = 2 };
        var browsers = RecordingBrowser.Installed();
        var browserSelector = StudioTheme.Styled(new ComboBox
        {
            ItemsSource = browsers, DisplayMemberPath = nameof(RecordingBrowser.Name), SelectedIndex = 0,
            Width = 240, HorizontalAlignment = HorizontalAlignment.Left
        });
        AutomationProperties.SetName(browserSelector, "Browser for this recording");
        var browserLabel = Text("Browser", 13, true);
        browserLabel.Margin = new(0, 0, 0, 6);
        var browserStatus = Text(browsers.Count == 0 ? "Install Microsoft Edge or Google Chrome to use this source." : "", 13, false, Muted);
        browserStatus.Margin = new(0, 14, 0, 0);
        AutomationProperties.SetLiveSetting(browserStatus, AutomationLiveSetting.Polite);
        var browserPanel = new StackPanel { Margin = new(0, 10, 0, 0), Children = { browserStatus } };
        if (browsers.Count != 0)
        {
            browserPanel.Children.Insert(0, browserLabel);
            browserPanel.Children.Insert(1, browserSelector);
        }
        DockChild(body, browserPanel);
        body.Children.Add(grid);
        var tiles = new List<(Button Button, object Source)>();

        int SourcePage() => mode == SourceMode.Window
            ? selected == null ? 0 : Math.Max(0, windows.IndexOf(selected)) / 6
            : display == null ? 0 : Math.Max(0, displays.IndexOf(display)) / 4;

        void Select()
        {
            foreach (var (button, source) in tiles)
            {
                bool current = source is WindowTarget window ? window == selected : source == (object?)display;
                button.SetResourceReference(BackgroundProperty, current ? "Tint" : "Field");
                button.SetResourceReference(BorderBrushProperty, current ? "Blue" : "Edge");
                var name = (string)button.ToolTip;
                AutomationProperties.SetName(button, current ? $"{name}, selected" : name);
            }
            start.IsEnabled = mode switch
            {
                SourceMode.Window => selected is { Alive: true },
                SourceMode.Screen => display is { Current: true },
                SourceMode.CleanBrowser => !launching && browserSelector.SelectedItem is RecordingBrowser,
                _ => region?.Display.Current == true
            };
            draw.Visibility = Visible(mode == SourceMode.Region);
            draw.IsEnabled = display != null;
            draw.Content = region == null ? "Select region" : "Redraw region";
            summary.Text = mode switch
            {
                SourceMode.Window => selected?.Title ?? (windows.Count == 0 ? "Restore a window and refresh." : "Select a window"),
                SourceMode.Region => region?.Name ?? "Draw the area you want to record",
                SourceMode.CleanBrowser => "",
                _ => display?.Name ?? "No screens available"
            };
            summary.ToolTip = summary.Text;
        }

        void Render()
        {
            grid.Children.Clear();
            tiles.Clear();
            var windowMode = mode == SourceMode.Window;
            bool browserMode = mode == SourceMode.CleanBrowser;
            grid.Visibility = refresh.Visibility = Visible(!browserMode);
            browserPanel.Visibility = Visible(browserMode);
            foreach (var (key, button) in tabButtons)
            {
                button.Style = (Style)FindResource(key == mode ? "Primary" : typeof(Button));
                AutomationProperties.SetItemStatus(button, key == mode ? "Selected" : "");
            }
            var refreshText = mode switch
            {
                SourceMode.Window => "Refresh window previews",
                SourceMode.Screen => "Refresh screen previews",
                _ => "Refresh region previews"
            };
            refresh.ToolTip = refreshText;
            AutomationProperties.SetName(refresh, refreshText);
            description.Text = mode switch
            {
                SourceMode.Window => "Only the selected window is recorded. Switching away pauses capture. Use sample content only.",
                SourceMode.Region => "Choose a screen or Select region, then drag around the area to record. Everything inside the outline can appear in screenshots.",
                SourceMode.CleanBrowser => "Opens a fresh browser profile. Use the address bar to start your workflow. SnapStep records that window and removes the temporary profile when you stop.",
                _ => "Use sample data only. Other windows and notifications inside the selected area can appear in screenshots."
            };
            if (browserMode)
            {
                back.Visibility = next.Visibility = Visibility.Collapsed;
                Select();
                return;
            }
            var items = windowMode ? windows.Cast<object>().ToList() : displays.Cast<object>().ToList();
            grid.Columns = windowMode ? 3 : 2;
            int count = grid.Columns * grid.Rows;
            back.Visibility = next.Visibility = Visible(items.Count > count);
            back.IsEnabled = page > 0;
            next.IsEnabled = (page + 1) * count < items.Count;
            foreach (var item in items.Skip(page * count).Take(count))
            {
                var tile = ActionButton("");
                tile.Padding = new(4);
                tile.Margin = new(3);
                var stack = new StackPanel { Width = windowMode ? 173 : 265 };
                var placeholder = Text("Preview unavailable", 12, false, Muted);
                placeholder.HorizontalAlignment = HorizontalAlignment.Center;
                placeholder.VerticalAlignment = VerticalAlignment.Center;
                var host = new Border { Height = windowMode ? 100 : 113, Child = placeholder, ClipToBounds = true };
                host.SetResourceReference(BackgroundProperty, "Canvas");
                stack.Children.Add(host);
                string caption;
                if (item is WindowTarget window)
                {
                    caption = window.Title;
                    SourcePreviews.Attach(dialog, host, window);
                    tile.Click += (_, _) => { selected = window; Select(); };
                }
                else
                {
                    var monitor = (CaptureDisplay)item;
                    caption = $"{monitor.Name}   ·   {monitor.Bounds.Width} × {monitor.Bounds.Height}" +
                        (monitor.Handle == selectedMonitor ? "   ·   SnapStep" : "");
                    if (monitor.Preview(mode == SourceMode.Region ? region : null) is { } preview)
                    {
                        host.Child = new Image { Source = preview, Stretch = Stretch.Uniform };
                        AutomationProperties.SetName(host.Child, mode == SourceMode.Region && monitor == region?.Display
                            ? "Selected region on " + monitor.Name : "Preview of " + monitor.Name);
                    }
                    tile.Click += async (_, _) =>
                    {
                        bool clearRegion = display != monitor && region != null;
                        if (clearRegion) region = null;
                        display = monitor;
                        if (clearRegion) Render(); else Select();
                        if (mode == SourceMode.Region && region == null) await SelectRegionAsync();
                    };
                }
                tile.ToolTip = caption;
                var label = Text(caption, 12, true);
                label.Margin = new(3, 7, 3, 1);
                label.TextWrapping = TextWrapping.NoWrap;
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                stack.Children.Add(label);
                tile.Content = stack;
                grid.Children.Add(tile);
                tiles.Add((tile, item));
            }
            Select();
        }

        foreach (var key in Enum.GetValues<SourceMode>())
        {
            var button = ActionButton("");
            var icon = key switch
            {
                SourceMode.Screen => "M1,2 H15 V11 H1 Z M8,11 V14 M5,14 H11",
                SourceMode.Window => "M1,2 H15 V14 H1 Z M1,5 H15",
                SourceMode.CleanBrowser => "M1,2 H15 V14 H1 Z M1,6 H15 M4,4 H4.1 M7,4 H7.1",
                _ => "M1,5 V1 H5 M11,1 H15 V5 M15,11 V15 H11 M5,15 H1 V11 M8,6 V10 M6,8 H10"
            };
            var caption = key == SourceMode.CleanBrowser ? "Clean browser" : key.ToString();
            button.Content = new StackPanel { Orientation = Orientation.Horizontal, Children =
                { ButtonIcon(button, icon), new TextBlock { Text = caption, Margin = new(7, 0, 0, 0) } } };
            AutomationProperties.SetName(button, caption);
            button.MinWidth = 98;
            button.Margin = new(0, 0, 7, 0);
            button.Click += (_, _) =>
            {
                if (mode == key) return;
                mode = key;
                page = SourcePage();
                Render();
            };
            tabs.Children.Add(button);
            tabButtons.Add(key, button);
        }
        tabs.Children.Add(refresh);
        back.Click += (_, _) => { page--; Render(); };
        next.Click += (_, _) => { page++; Render(); };
        void RefreshSources()
        {
            if (mode == SourceMode.Window)
            {
                windows = WindowTarget.Available();
                if (selected is { } previous)
                    selected = windows.Find(window => window.Handle == previous.Handle &&
                        window.ProcessId == previous.ProcessId && window.ThreadId == previous.ThreadId);
            }
            else
            {
                displays = CaptureDisplay.Available();
                var preferred = CaptureDisplay.Preferred(displays, owner);
                selectedMonitor = preferred?.Handle;
                display = displays.Find(monitor => monitor.Handle == display?.Handle) ?? preferred;
                if (region != null)
                    region = display is { } monitor && monitor.Handle == region.Display.Handle && monitor.Bounds == region.Display.Bounds
                        ? new CaptureArea(monitor, region.Bounds) : null;
            }
            page = SourcePage();
            Render();
        }
        refresh.Click += (_, _) => RefreshSources();
        async Task SelectRegionAsync()
        {
            if (drawingRegion) return;
            if (display == null || !display.Current) { RefreshSources(); return; }
            var screen = display;
            var studioOpacity = Opacity;
            drawingRegion = true;
            try
            {
                dialog.Opacity = Opacity = 0;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                if (dialog.IsVisible && mode == SourceMode.Region && display == screen &&
                    (drawRegion ?? SourcePreviews.DrawRegion)(dialog, screen) is { } drawn)
                {
                    region = drawn;
                }
            }
            finally
            {
                drawingRegion = false;
                Opacity = studioOpacity;
                dialog.Opacity = 1;
                if (dialog.IsVisible) Render();
            }
        }
        draw.Click += async (_, _) => await SelectRegionAsync();
        browserSelector.SelectionChanged += (_, _) => { browserStatus.Text = ""; Select(); };
        start.Click += async (_, _) =>
        {
            if (launching) return;
            try
            {
                if (replacement == null)
                {
                    choices.ProjectName = name.Text.Trim();
                    var path = ProjectFile.NewPath(choices.ParentFolder, choices.ProjectName);
                    choices.ProjectName = System.IO.Path.GetFileNameWithoutExtension(path);
                }
            }
            catch (Exception ex) when (ProjectFailure(ex))
            {
                MessageBox.Show(dialog, "Choose an existing local folder and a valid, unused project name.", "Project file");
                name.Focus();
                return;
            }
            if (mode == SourceMode.CleanBrowser && browserSelector.SelectedItem is RecordingBrowser browser)
            {
                launching = true;
                foreach (var button in tabButtons.Values) button.IsEnabled = false;
                name.IsEnabled = browse.IsEnabled = browserSelector.IsEnabled = false;
                browserStatus.Text = $"Opening a fresh {browser.Name} window…";
                Select();
                try
                {
                    var session = await CleanBrowserSession.StartAsync(browser, launchToken);
                    if (launchToken.IsCancellationRequested)
                    {
                        if (!await session.CloseAsync()) Show("SnapStep could not remove its temporary browser profile.", true);
                        return;
                    }
                    choices.BrowserSession = session;
                    dialog.DialogResult = true;
                }
                catch (OperationCanceledException) when (launchToken.IsCancellationRequested) { }
                catch (StudioException ex)
                {
                    if (dialog.IsVisible) browserStatus.Text = ex.Message;
                    else if (ex.Code == "clean_browser_cleanup") Show(ex.Message, true);
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        launching = false;
                        foreach (var button in tabButtons.Values) button.IsEnabled = true;
                        name.IsEnabled = browse.IsEnabled = browserSelector.IsEnabled = true;
                        Select();
                    }
                }
                return;
            }
            if (mode == SourceMode.Window && selected is { Alive: true } ||
                mode == SourceMode.Screen && display?.Current == true ||
                mode == SourceMode.Region && region?.Display.Current == true) dialog.DialogResult = true;
            else RefreshSources();
        };
        Render();
        if (dialog.ShowDialog() != true) return null;
        choices.Source = mode;
        return mode switch
        {
            SourceMode.Window => selected,
            SourceMode.Screen => WindowTarget.ForArea(new CaptureArea(display!, display!.Bounds)),
            SourceMode.CleanBrowser => choices.BrowserSession!.Target,
            _ => WindowTarget.ForArea(region!)
        };
    }

    private static Viewbox ButtonIcon(Button button, string path)
    {
        var outline = new Path { Data = Geometry.Parse(path), StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        outline.SetBinding(Shape.StrokeProperty, new Binding(nameof(Foreground)) { Source = button });
        return new Viewbox { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center,
            Child = new Canvas { Width = 16, Height = 16, Children = { outline } } };
    }
}
