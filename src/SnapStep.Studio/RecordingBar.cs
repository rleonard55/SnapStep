using System.Diagnostics;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SnapStep.Core;

namespace SnapStep.Studio;

internal readonly record struct RecordingOptions(bool Screenshots, bool TextEntry, bool Shortcuts, bool Microphone = false);

internal sealed class RecordingBar : Window
{
    private const int CaptureAttempts = 4;
    private WindowTarget target;
    private ClickedControlReader controlReader;
    private RegionOutline? regionOutline;
    private readonly PointerRecorder recorder = new();
    private readonly Stopwatch elapsed = new();
    private readonly DispatcherTimer timer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly TextBlock status = new() { FontWeight = FontWeights.SemiBold, FontSize = 15 };
    private readonly TextBlock details = new() { FontSize = 12, Margin = new(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button pause = new() { Content = "Pause", MinWidth = 82, Margin = new(0, 0, 8, 0) };
    private readonly int doubleClick = (int)WindowTarget.GetDoubleClickTime();
    private readonly Dictionary<int, byte[]> images = [];
    private readonly Dictionary<int, string> entries = [];
    private readonly HashSet<int> arithmeticAfterClick = [];
    private readonly Dictionary<int, (int Start, CompletedCalculation Calculation)> completions = [];
    private int textSession;
    private int fieldId;
    private (FieldUpdate Edit, int Start)? inFlight;
    private readonly Dictionary<Observation, Observation> beforeAction = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Observation, Pixel> ocrFields = new(ReferenceEqualityComparer.Instance);
    internal IReadOnlyDictionary<Observation, Pixel> OcrFields => ocrFields;
    private readonly RecordingOptions options;
    private readonly Func<WindowTarget, WindowImages> createCapture;
    private TrainingText? training;
    private bool typingUnavailable;
    private readonly NavigationShortcuts shortcuts = new();
    private int lastEntry = -1;
    private long refreshEntryAt;
    private long lastForegroundAt;
    private long lastPointerUp = -1000;
    private WindowImages? capture;
    private bool unavailable;
    private int captureFailures;
    private long retryCaptureAt;
    private long awaitUntil;
    private int imageRequests;
    private int imageBytes;
    private long pausedAt;
    private int nextPress;
    private Task<byte[]?>? pendingImage;
    private Task<ClickedControl?>? pressedControl;
    private readonly Dictionary<int, Task<ClickedControl?>> clickedControls = [];
    private int imageEpoch;
    private readonly Dictionary<int, Task<byte[]?>> latestImage = [];
    private long lastFrameAt;
    private Task<byte[]?>? finalImage;
    private Observation? finalScreen;
    private bool closed;
    private MouseButtonEvents? mouse;

    internal IReadOnlyList<Observation> Events => recorder.Events;
    internal IReadOnlyDictionary<int, byte[]> Images => images;

    private readonly SpokenContext? microphone;
    internal Task MicrophoneStopped { get; private set; } = Task.CompletedTask;

    internal RecordingBar(WindowTarget target, RecordingOptions options, SpokenContext? context = null,
        Func<WindowTarget, WindowImages>? createCapture = null)
    {
        microphone = options.Microphone ? context : null;
        this.target = target;
        controlReader = new(target);
        this.options = options;
        this.createCapture = createCapture ?? (source => new WindowImages(source));
        Title = "SnapStep  •  Recording controls";
        Topmost = true;
        // Keep a compact caption without the tool-window flag, which hides Stop from some clients.
        WindowStyle = WindowStyle.None;
        ShowInTaskbar = true;
        ResizeMode = ResizeMode.NoResize;
        Width = 580;
        Height = 112;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 14;
        StudioTheme.Watch(this);
        var panel = new DockPanel { Margin = new(14, 9, 14, 10) };
        var stop = new Button
        {
            Content = "■  Stop", Background = new SolidColorBrush(Color.FromRgb(175, 35, 52)),
            Foreground = Brushes.White, Padding = new(14, 8, 14, 8), FontWeight = FontWeights.SemiBold
        };
        System.Windows.Automation.AutomationProperties.SetName(stop, "Stop recording");
        System.Windows.Automation.AutomationProperties.SetAutomationId(stop, "StopRecording");
        stop.Click += (_, _) => Close();
        pause.Click += (_, _) =>
        {
            if (recorder.State == CaptureState.Paused)
            {
                // Clicking the toolbar itself may just have triggered automatic focus-loss pause.
                if (elapsed.ElapsedMilliseconds - pausedAt < 350) return;
                recorder.Resume();
                Arm();
            }
            else Pause();
        };
        foreach (var button in new[] { stop, pause })
        {
            DockPanel.SetDock(button, Dock.Right);
            button.VerticalAlignment = VerticalAlignment.Center;
            button.MinHeight = 39;
            panel.Children.Add(button);
        }
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 10, 0) };
        info.Children.Add(status);
        info.Children.Add(details);
        panel.Children.Add(info);
        var surface = new DockPanel();
        var caption = new DockPanel { Height = 26, Background = Brushes.Transparent };
        var close = new Button
        {
            Content = "×", Width = 30, FontSize = 14, BorderThickness = new(0), Padding = new(0),
            Background = Brushes.Transparent, ToolTip = "Stop recording"
        };
        System.Windows.Automation.AutomationProperties.SetName(close, "Close recording controls");
        close.SetResourceReference(ForegroundProperty, "Muted");
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        caption.Children.Add(close);
        var title = new TextBlock
        {
            Text = Title, Margin = new(7, 0, 0, 0), FontSize = 12, VerticalAlignment = VerticalAlignment.Center
        };
        title.SetResourceReference(ForegroundProperty, "Muted");
        caption.Children.Add(title);
        caption.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed) DragMove();
        };
        DockPanel.SetDock(caption, Dock.Top);
        surface.Children.Add(caption);
        surface.Children.Add(panel);
        var border = new Border { Child = surface, BorderThickness = new(1) };
        border.SetResourceReference(Border.BorderBrushProperty, "Line");
        Content = border;
        timer.Tick += (_, _) => Sample(0);
        ContentRendered += (_, _) =>
        {
            if (elapsed.IsRunning) return;
            if (target.Area != null && options.Screenshots && !WindowImages.TryExcludeFromCapture(new WindowInteropHelper(this).Handle))
                details.ToolTip = "The recording bar may appear in screenshots.";
            elapsed.Start();
            mouse = new MouseButtonEvents((HwndSource)PresentationSource.FromVisual(this), Sample,
                options.TextEntry ? () => training?.Activity() : null);
            timer.Start();
            Arm();
        };
        Closing += (_, _) =>
        {
            timer.Stop();
            mouse?.Dispose();
            closed = true;
            MicrophoneStopped = microphone?.StopAsync() ?? Task.CompletedTask;
            ReleaseKeyboard();
            recorder.Stop();
            ReleaseImages();
            HideRegionOutline();
        };
    }

    // WPF finalizes the initial HWND location before Loaded.
    internal void PlaceOnTargetDisplay() => Loaded += (_, _) => RecordingBarPlacement.Place(this, target);

    private void Arm()
    {
        if (mouse?.Start() == false)
            status.ToolTip = "Wheel recording unavailable. Very brief clicks may be missed.";
        else status.ToolTip = null;
        finalImage = null;
        finalScreen = null;
        lastFrameAt = 0;
        captureFailures = 0;
        retryCaptureAt = 0;
        unavailable = false;
        pause.Content = "Pause";
        awaitUntil = elapsed.ElapsedMilliseconds + 10_000;
        if (target.Area is { IsRegion: true } region)
            regionOutline ??= RegionOutline.TryShow(region);
        if (target.Area == null) target.Activate();
        else WindowTarget.Available().FirstOrDefault(w => (w with { Area = target.Area }).IntersectsArea)?.Activate();
        Display();
    }

    private void Pause()
    {
        pausedAt = elapsed.ElapsedMilliseconds;
        microphone?.Pause();
        mouse?.Dispose();
        recorder.Pause();
        HideRegionOutline();
        ReleaseKeyboard();
        ReleaseImages();
        pressedControl = null;
        controlReader.Reset();
        pause.Content = "Resume";
        Display();
    }

    private void HideRegionOutline()
    {
        regionOutline?.Dispose();
        regionOutline = null;
    }

    private void ReleaseImages()
    {
        pendingImage = null;
        if (capture is { Lost: false } source && imageBytes < 16_000_000 &&
            Recording.FinalScreen(Events, lastFrameAt) is { } result)
        {
            finalScreen = result;
            finalImage = source.FinishAsync(result.Width, result.Height);
        }
        else capture?.Dispose();
        capture = null;
    }

    private void ReleaseKeyboard(bool retainShortcuts = false)
    {
        textSession++;
        training?.Dispose();
        training = null;
        fieldId = 0;
        inFlight = null;
        typingUnavailable = false;
        if (!retainShortcuts) shortcuts.Reset();
        lastEntry = -1;
        lastPointerUp = -1000;
        refreshEntryAt = 0;
    }

    private void SampleText()
    {
        if (!options.TextEntry || training != null) return;
        int epoch = recorder.Epoch;
        int session = textSession, start = Events.Count;
        bool Eligible() => !closed && epoch == recorder.Epoch && session == textSession &&
            target.InFocus && recorder.State == CaptureState.Recording;
        training = new TrainingText(target, elapsed, (point, value, label) => Dispatcher.InvokeAsync(() =>
        {
            if (!Eligible() || recorder.InGesture || elapsed.ElapsedMilliseconds - point.Milliseconds > 750) return;
            typingUnavailable = false;
            // Changes caused by clicking a keypad button already have a pointer step.
            bool expression = label == "expression";
            if (expression && point.Milliseconds - lastPointerUp < 180 && lastEntry != Events.Count - 1)
            {
                // A matching operator already has a click. Its changing right operand
                // can be real typing even before the keypad's repaint settles.
                if (!clickedControls.TryGetValue(Events.Count - 1, out var click) || !click.IsCompletedSuccessfully ||
                    ArithmeticDisplay.AfterClick(value, click.Result) == value) return;
            }
            if (fieldId == 0 && lastEntry >= 0 && lastEntry == Events.Count - 1 && Events[lastEntry] is { } prior &&
                (expression || prior.X == point.X && prior.Y == point.Y) &&
                prior.Width == point.Width && prior.Height == point.Height)
            {
                entries[lastEntry] = value;
                refreshEntryAt = elapsed.ElapsedMilliseconds + 180;
            }
            else if ((Events.Count == 0 || Events[^1].Milliseconds <= point.Milliseconds) && recorder.AddKeyboard(point))
            {
                fieldId = 0;
                entries[lastEntry = Events.Count - 1] = value;
                if (expression && lastPointerUp >= 0 && lastEntry > 0 && Events[lastEntry - 1].Gesture == Gesture.Click)
                    arithmeticAfterClick.Add(lastEntry);
                if (label != null) clickedControls[lastEntry] = Task.FromResult<ClickedControl?>(new(label, ClickedRole.Field));
                SaveStepImage(point);
                refreshEntryAt = elapsed.ElapsedMilliseconds + 180;
            }
        }), () => Dispatcher.InvokeAsync(() => { if (Eligible()) typingUnavailable = true; }),
        equation => Dispatcher.InvokeAsync(() =>
        {
            if (!Eligible() || elapsed.ElapsedMilliseconds - equation.Display.Milliseconds > 750) return;
            int index = recorder.InGesture ? Events.Count : Events.Count - 1;
            if (index < start || !recorder.InGesture && elapsed.ElapsedMilliseconds - lastPointerUp > 1000) return;
            completions[index] = (start, equation);
        }), edit => Dispatcher.InvokeAsync(() =>
        {
            if (Eligible() && elapsed.ElapsedMilliseconds - edit.Point.Milliseconds <= 750)
                RecordField(edit, start);
        }));
    }

    private void RecordField(FieldUpdate edit, int start)
    {
        typingUnavailable = false;
        var point = edit.Point;
        bool same = fieldId == edit.Id && lastEntry >= start;
        var prior = Events.Count > start ? Events[^1] : null;
        bool late = prior is { Gesture: Gesture.Click or Gesture.RightClick or Gesture.DoubleClick or Gesture.Shortcut } &&
            prior.Milliseconds >= edit.AttachedAt && (point.Milliseconds < prior.Milliseconds || edit.Leaving && point.Milliseconds - prior.Milliseconds <= 250);
        // Final notifications can arrive after Tab or a mouse-down. Preserve the
        // original field identity, even if the next field occupies the same pixels.
        if (same && (lastEntry == Events.Count - 1 || late && lastEntry == Events.Count - 2))
        {
            entries[lastEntry] = edit.Value;
        }
        else
        {
            if (recorder.InGesture) { inFlight = (edit, start); return; }
            if (late) point = point with { Milliseconds = Math.Min(point.Milliseconds, prior!.Milliseconds) };
            if (!recorder.AddKeyboard(point)) return;
            fieldId = edit.Id;
            entries[lastEntry = Events.Count - 1] = edit.Value;
            if (late) beforeAction[point] = prior!;
            if (edit.Label != null)
                clickedControls[lastEntry] = Task.FromResult<ClickedControl?>(new(edit.Label, ClickedRole.Field));
            if (!late) SaveStepImage(point);
        }
        var saved = Events[lastEntry];
        if (edit.OcrSize is Pixel size && saved.X == point.X && saved.Y == point.Y && !edit.Leaving)
            ocrFields[saved] = size;
        else ocrFields.Remove(saved);
        refreshEntryAt = !late && !edit.Leaving ? elapsed.ElapsedMilliseconds + 150 : 0;
    }

    private void SampleShortcuts(long ms, bool contextMenu)
    {
        if (!target.WholeWindowInArea && training?.InsideArea != true) { shortcuts.Reset(); return; }
        if (target.NavigationCommand(shortcuts, ms, contextMenu) is { } command &&
            target.KeyboardPoint(ms, Gesture.Shortcut, command, contextMenu: contextMenu) is { } action)
        {
            if (Events.LastOrDefault() is { } previous && previous.Width == action.Width && previous.Height == action.Height)
                action = action with { X = previous.EndX, EndX = previous.EndX, Y = previous.EndY, EndY = previous.EndY };
            if (recorder.AddKeyboard(action))
            {
                controlReader.Reset();
                SaveStepImage(action);
            }
        }
    }

    private void SaveStepImage(Observation action)
    {
        if (StartImage(action.Width, action.Height) is { } task)
            _ = RetainAsync(task, Events.Count - 1, recorder.Epoch);
    }

    private void Display()
    {
        bool live = recorder.State == CaptureState.Recording;
        status.SetResourceReference(TextBlock.ForegroundProperty, live ? "RecordInk" : "Ink");
        var state = live ? "●  Recording" : recorder.State == CaptureState.Waiting
            ? target.Area?.IsRegion == true ? "Click an app inside the region" : "Focus selected window" : "Paused";
        status.Text = $"{state}   {elapsed.Elapsed:mm\\:ss}   ·   {Events.Count} steps";
        if (microphone != null) status.Text += $"   ·   {microphone.Status}";
        var visual = !options.Screenshots ? "Images off" : captureFailures >= CaptureAttempts || unavailable ? "Images unavailable" :
            captureFailures > 0 ? "Retrying screenshots" : $"{images.Count} images";
        var inputs = !options.TextEntry ? "Text off" : typingUnavailable ? "Text unavailable" : $"Text on · {entries.Count} fields";
        inputs += options.Shortcuts ? " · Shortcuts on" : " · Shortcuts off";
        details.Text = recorder.State == CaptureState.Paused ? "Select Resume to continue in the same window." :
            $"{inputs}   ·   {visual}   ·   {target.Area?.Name ?? target.Title}";
    }

    private void Sample(int edge, Gesture? wheel = null)
    {
        if (closed || (edge != 0 || wheel.HasValue) && recorder.State != CaptureState.Recording) return;
        var ms = elapsed.ElapsedMilliseconds;
        if (ms >= PointerRecorder.MaxMinutes * 60_000 || !(target.Area?.Display.Current ?? target.SameWindow) || capture?.Lost == true ||
            Events.Count >= PointerRecorder.MaxActions)
        {
            if (edge == 0 && !wheel.HasValue) Close();
            return;
        }
        if (recorder.State == CaptureState.Paused) return;
        if (target.Area is { } area)
        {
            var active = WindowTarget.ForegroundIn(area, out var switching);
            if (active == null)
            {
                if (switching && ms - lastForegroundAt <= 200) return;
                if (recorder.State == CaptureState.Recording || !area.IsRegion && ms >= awaitUntil) Pause();
                return;
            }
            lastForegroundAt = ms;
            if (active.Handle != target.Handle || active.ThreadId != target.ThreadId || active.ProcessId != target.ProcessId)
            {
                if (recorder.InGesture && active.AreaRelease(ms) is { } release)
                {
                    int count = Events.Count;
                    var previous = Events.LastOrDefault()?.Gesture;
                    recorder.FinishAreaClick(release, doubleClick);
                    if (!recorder.InGesture) CompletePointer(count, previous);
                }
                recorder.Pause();
                recorder.Resume();
                ReleaseKeyboard();
                capture?.DiscardFrame();
                lastFrameAt = 0;
                pendingImage = null;
                pressedControl = null;
                controlReader.Reset();
                target = active;
                controlReader = new(active);
            }
        }
        if (!target.PointerActive)
        {
            if (target.Area != null)
            {
                if (recorder.State == CaptureState.Waiting) microphone?.Pause();
                return; // Re-evaluate a foreground transition on the next tick.
            }
            if (recorder.State == CaptureState.Recording || ms >= awaitUntil) Pause();
            return;
        }
        if (recorder.State == CaptureState.Waiting)
        {
            recorder.Focus(true);
            if (regionOutline == null && target.Area is { IsRegion: true } region)
                regionOutline = RegionOutline.TryShow(region);
            microphone?.Start();
        }
        if (options.TextEntry || options.Shortcuts)
        {
            // An owned context menu can briefly take foreground focus. Keep the
            // shortcut sampler armed for Escape, never the editable field reader.
            bool contextMenu = options.Shortcuts && target.Area == null && recorder.LastWasRightClick;
            bool focused = target.InFocus;
            if (!focused) ReleaseKeyboard(retainShortcuts: contextMenu);
            else if (options.TextEntry) SampleText();
            if (options.Shortcuts && (focused || contextMenu)) SampleShortcuts(ms, contextMenu);
        }
        if (options.Screenshots && captureFailures < CaptureAttempts && ms >= retryCaptureAt && target.InFocus)
        {
            try
            {
                capture ??= createCapture(target);
                if (capture.Update())
                {
                    captureFailures = 0;
                    unavailable = false;
                    lastFrameAt = !recorder.InGesture && target.InFocus ? ms : 0;
                    if (refreshEntryAt > 0 && lastFrameAt >= refreshEntryAt)
                    {
                        bool fresh = lastFrameAt - refreshEntryAt < 350;
                        refreshEntryAt = 0;
                        if (fresh && lastEntry >= 0 && lastEntry == Events.Count - 1 && training?.Editing == true)
                            SaveStepImage(Events[lastEntry]);
                    }
                }
            }
            catch (Exception ex) when (WindowImages.Unavailable(ex))
            {
                // A focus change during graphics startup can fail a single attempt.
                // Retry on the same selected source, with a gap to avoid a busy loop.
                captureFailures++;
                retryCaptureAt = ms + 400;
                lastFrameAt = 0;
                capture?.Dispose();
                capture = null;
            }
        }

        if (target.Read(ms, out var screen, out var pointerOwner) is not { } point)
        {
            if (target.Area != null && !target.PointerActive) return;
            recorder.LeaveSurface();
            pendingImage = null;
            pressedControl = null;
            if (!target.PointerActive) Pause();
            else Display();
            return;
        }
        point = MouseButtonEvents.Apply(point, edge);
        if (wheel.HasValue)
        {
            controlReader.Reset();
            if (recorder.Scroll(point, wheel.Value))
            {
                lastEntry = -1;
                refreshEntryAt = 0;
                SaveStepImage(Events[^1]);
                Display();
            }
            return;
        }
        if (!recorder.InGesture && !point.Left && !point.Right && !pointerOwner.IsTaskbar) controlReader.ObserveIdle(screen);
        ObservePointer(point, screen, pointerOwner);
        Display();
    }

    internal void ObservePointer(PointerSample point, Point screen, WindowTarget pointerOwner)
    {
        bool down = recorder.InGesture;
        int before = Events.Count;
        var priorGesture = Events.LastOrDefault()?.Gesture;
        recorder.Observe(point, doubleClick);
        if (!down && recorder.InGesture)
        {
            var reader = pointerOwner.IsTaskbar ? new ClickedControlReader(pointerOwner) : controlReader;
            pressedControl = reader.Capture(screen, point.Right, point);
            nextPress = before;
            imageEpoch = recorder.Epoch;
            pendingImage = StartImage(point.Width, point.Height);
        }
        if (down && !recorder.InGesture) CompletePointer(before, priorGesture);
    }

    internal bool WatchingField => training?.Status == "Listening";
    internal bool WatchingDisplay => training?.Status == "Watching numeric display";
    internal long ElapsedMilliseconds => elapsed.ElapsedMilliseconds;

    private void CompletePointer(int before, Gesture? priorGesture)
    {
        lastPointerUp = elapsed.ElapsedMilliseconds;
        bool completed = Events.Count > before;
        bool doubleClicked = before > 0 && priorGesture == Gesture.Click && Events[^1].Gesture == Gesture.DoubleClick;
        if (doubleClicked) controlReader.Reset();
        else if (completed) controlReader.LayoutMayChange();
        if (pressedControl != null)
        {
            if (completed) clickedControls[before] = pressedControl;
            else if (doubleClicked &&
                (!clickedControls.TryGetValue(before - 1, out var first) || first.IsCompletedSuccessfully && first.Result == null))
                clickedControls[before - 1] = pressedControl;
            pressedControl = null;
        }
        if (pendingImage is { } task && completed && nextPress == before)
            _ = RetainAsync(task, before, imageEpoch);
        pendingImage = null;
        if (inFlight is (var update, var start))
        {
            inFlight = null;
            if (target.InFocus && elapsed.ElapsedMilliseconds - update.Point.Milliseconds <= 750)
                RecordField(update with { Leaving = true }, start);
        }
    }

    internal async Task<Recording> FinishAsync()
    {
        // Let a lookup already in flight finish without letting a slow provider delay the save.
        try { await Task.WhenAll(clickedControls.Values).WaitAsync(ClickedControlReader.LookupBudget); }
        catch (TimeoutException) { }
        var targets = new Dictionary<int, ClickedControl>();
        foreach (var (index, lookup) in clickedControls)
            if (lookup.IsCompletedSuccessfully && lookup.Result is { } control) targets[index] = control;
        // Resolve after the asynchronous button lookup, once for the final corrected value.
        foreach (int index in arithmeticAfterClick)
            entries[index] = ArithmeticDisplay.AfterClick(entries[index], targets.GetValueOrDefault(index - 1));
        Recording Complete(IReadOnlyList<Observation> events)
        {
            if (options.TextEntry)
                events = CompletedCalculation.Reconcile(events, completions, targets, entries, images);
            if (beforeAction.Count > 0)
                events = OrderFields(events, beforeAction, targets, entries, images);
            var project = Recording.Create(events, targets);
            return options.TextEntry ? project.WithFieldValues(entries) : project;
        }
        if (finalScreen != null && finalImage != null)
        {
            try
            {
                if (await finalImage.WaitAsync(TimeSpan.FromSeconds(2)) is { } bytes && imageBytes + bytes.Length <= 16_000_000)
                {
                    images[Events.Count] = bytes;
                    return Complete([.. Events, finalScreen]);
                }
            }
            catch (TimeoutException) { /* Preserve the completed steps if final frame encoding stalls. */ }
        }
        return Complete(Events);
    }

    internal static IReadOnlyList<Observation> OrderFields(IReadOnlyList<Observation> source,
        Dictionary<Observation, Observation> before, Dictionary<int, ClickedControl> labels,
        Dictionary<int, string> values, Dictionary<int, byte[]> frames)
    {
        var ordered = source.ToList();
        foreach (var (field, action) in before)
        {
            int i = ordered.FindIndex(e => ReferenceEquals(e, field));
            if (i < 1 || !ReferenceEquals(ordered[i - 1], action)) continue;
            (ordered[i - 1], ordered[i]) = (field, action);
            Swap(labels, i);
            Swap(values, i);
            Swap(frames, i);
            if (frames.TryGetValue(i, out var image) && field.Width == action.Width && field.Height == action.Height &&
                frames.Values.Sum(b => b.Length) + image.Length <= 16_000_000) frames[i - 1] = image;
        }
        return ordered;

        static void Swap<T>(Dictionary<int, T> map, int index)
        {
            bool left = map.Remove(index - 1, out var a);
            if (map.Remove(index, out var b)) map[index - 1] = b;
            if (left) map[index] = a!;
        }
    }

    private Task<byte[]?>? StartImage(int width, int height) =>
        target.InFocus && capture != null && imageRequests < 2 && imageBytes < 16_000_000
            ? CollectAsync(capture, width, height) : null;

    private async Task<byte[]?> CollectAsync(WindowImages source, int width, int height)
    {
        imageRequests++;
        try { return await source.TakeAsync(width, height); }
        catch (Exception ex) when (WindowImages.Unavailable(ex)) { unavailable = true; return null; }
        finally { imageRequests--; }
    }

    private async Task RetainAsync(Task<byte[]?> task, int index, int epoch)
    {
        latestImage[index] = task;
        var bytes = await task;
        if (latestImage.GetValueOrDefault(index) != task) return;
        latestImage.Remove(index);
        // Monitor frames were acquired and cropped for the same source before the switch.
        // Window captures must still match the foreground window and recording epoch.
        if (bytes == null || closed || recorder.State == CaptureState.Paused ||
            target.Area == null && (epoch != recorder.Epoch || !target.InFocus)) return;
        int oldLength = images.GetValueOrDefault(index)?.Length ?? 0;
        if (imageBytes - oldLength + bytes.Length > 16_000_000) return;
        images[index] = bytes;
        imageBytes += bytes.Length - oldLength;
    }
}
