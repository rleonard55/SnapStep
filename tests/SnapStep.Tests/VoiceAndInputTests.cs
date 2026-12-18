using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using SnapStep.Core;
using SnapStep.Studio;

namespace SnapStep.Tests;

[CollectionDefinition("DesktopInput", DisableParallelization = true)]
public sealed class DesktopInputCollection : ICollectionFixture<SyntheticDesktop> { }

// Keep one foreground surface for the whole collection. After the first surface closes,
// Windows can return focus to another process and refuse a subsequent activation.
public sealed class SyntheticDesktop : IAsyncLifetime
{
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    private readonly TaskCompletionSource<Window> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task InitializeAsync()
    {
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            try
            {
                var window = new Window { Title = "SnapStep synthetic test", Width = 360, Height = 240,
                    Topmost = true, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = SystemParameters.WorkArea.Right - 410, Top = SystemParameters.WorkArea.Top + 100,
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize };
                window.Show();
                ready.SetResult(window);
                Dispatcher.Run();
            }
            catch (Exception ex) { ready.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    internal async Task Run(Func<Window, WindowTarget, Task> test)
    {
        var window = await ready.Task;
        var operation = window.Dispatcher.InvokeAsync(async () =>
        {
            var target = new WindowTarget(new WindowInteropHelper(window).Handle, (uint)Environment.ProcessId,
                GetCurrentThreadId(), "Synthetic");
            try
            {
                target.Activate();
                // A desktop launched by a background test runner may need an
                // explicit activation by the operator before the first assertion.
                for (int attempt = 0; attempt < 120 && !target.InFocus; attempt++)
                    await Task.Delay(100);
                await test(window, target);
            }
            finally { window.Content = null; }
        });
        await operation.Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(50));
    }

    public async Task DisposeAsync()
    {
        var window = await ready.Task;
        await window.Dispatcher.InvokeAsync(() => { window.Close(); window.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); });
    }
}

[Collection("DesktopInput")]
public sealed class VoiceAndInputTests(SyntheticDesktop desktop)
{
    [Fact, Trait("Category", "Desktop")]
    public Task RichDocumentTypingUsesWritableTextPattern() => desktop.Run(async (window, target) =>
    {
        var edit = new RichTextBox { Height = 100 };
        AutomationProperties.SetName(edit, "Training notes");
        window.Content = edit;
        window.UpdateLayout();
        edit.Focus();
        var bar = new RecordingBar(target, new(false, true, false)) { ShowActivated = false, Left = 20 };
        bar.Show();
        try
        {
            for (int i = 0; i < 80 && !bar.WatchingField; i++) await Task.Delay(50);
            Assert.True(bar.WatchingField && target.InFocus, "Waiting for a writable rich document.");
            var times = new List<long>();
            foreach (char c in "123+456")
            {
                await Task.Delay(75);
                times.Add(bar.ElapsedMilliseconds);
                TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, edit, c.ToString()));
            }
            Console.WriteLine($"Rich text gaps in ms {string.Join(",", times.Zip(times.Skip(1), (a,b) => b-a))}");
            // RichTextBox can defer the final composition until its next dispatcher turn.
            await Task.Delay(350);
            Assert.Equal("123+456", new TextRange(edit.Document.ContentStart, edit.Document.ContentEnd).Text.TrimEnd());
        }
        finally { bar.Close(); }
        var session = await bar.FinishAsync();
        Assert.Equal("123+456", Assert.Single(session.Timeline.Steps).Demo?.Input);
        Assert.Empty(bar.Images);
    });

    [Fact, Trait("Category", "Desktop")]
    public Task TypingActivityNeedsAnEditAndInvalidFinalTextClearsEarlierValue() => desktop.Run(async (window, target) =>
    {
        var edit = new TextBox { Height = 45, Text = "Unchanged" };
        AutomationProperties.SetName(edit, "Training amount");
        window.Content = edit;
        window.UpdateLayout();
        edit.Focus();
        var values = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var reader = new TrainingText(target, Stopwatch.StartNew(), (_, value, _) => values.Enqueue(value), () => { });
        for (int i = 0; i < 80 && reader.Status != "Listening"; i++) await Task.Delay(50);
        Assert.Equal("Listening", reader.Status);
        reader.Activity();
        await Task.Delay(120);
        Assert.Empty(values);
        edit.Text = "123";
        for (int i = 0; i < 40 && values.IsEmpty; i++) await Task.Delay(50);
        Assert.Equal("123", Assert.Single(values));
        edit.Text = new string('a', Demonstration.InputLimit + 1);
        for (int i = 0; i < 40 && values.Count < 2; i++) await Task.Delay(50);
        Assert.Equal(["123", ""], values.ToArray());
        reader.Dispose();
        edit.Text = "456";
        reader.Activity();
        await Task.Delay(150);
        Assert.Equal(2, values.Count);
    });

    [Fact, Trait("Category", "Desktop")]
    public Task RapidFieldCorrectionsBeforeImmediateClick() => desktop.Run(async (window, target) =>
    {
        var panel = new StackPanel();
        var edit = new TextBox { Height = 40 };
        AutomationProperties.SetName(edit, "Training code");
        var next = new Button { Content = "Next", Height = 40 };
        panel.Children.Add(edit);
        panel.Children.Add(next);
        window.Content = panel;
        window.UpdateLayout();
        foreach (int delay in new[] { 110, 65, 35 })
        {
            edit.Text = "Original";
            edit.Focus();
            var bar = new RecordingBar(target, new(true, true, false)) { ShowActivated = false, Left = 20 };
            bar.Show();
            try
            {
                for (int i = 0; i < 80 && !bar.WatchingField; i++) await Task.Delay(50);
                Assert.True(bar.WatchingField && target.InFocus);
                Assert.Empty(bar.Events);
                var times = new List<long>();
                edit.SelectAll();
                foreach (char c in "129\b3+456")
                {
                    await Task.Delay(delay);
                    times.Add(bar.ElapsedMilliseconds);
                    if (c == '\b') EditingCommands.Backspace.Execute(null, edit);
                    else TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, edit, c.ToString()));
                }
                Assert.Equal("123+456", edit.Text);
                long ms = bar.ElapsedMilliseconds;
                var point = next.PointToScreen(new Point(40, 20));
                var box = target.KeyboardPoint(ms, Gesture.TypeText, null, new Rect(point, new Size(1, 1)))!;
                var p = new PointerSample(ms, box.X, box.Y, box.Width, box.Height, false, false, box.Dpi);
                bar.ObservePointer(p, point, target);
                bar.ObservePointer(p with { Left = true }, point, target);
                next.Focus();
                bar.ObservePointer(p, point, target);
                await Task.Delay(500);
                Console.WriteLine($"WPF gaps in ms {string.Join(",", times.Zip(times.Skip(1), (a,b) => b-a))}");
            }
            finally { bar.Close(); }
            var session = await bar.FinishAsync();
            session.Validate(session.Id);
            Assert.Equal([Gesture.TypeText, Gesture.Click, Gesture.Result], session.Events.Select(e => e.Gesture));
            Assert.Equal("123+456", session.Timeline.Steps[0].Demo?.Input);
            Assert.Equal(3, bar.Images.Count);
        }
    });

    [Fact, Trait("Category", "Desktop")]
    public Task RapidNumericBurstsKeepBothOperandsAcrossClicks() => desktop.Run(async (window, target) =>
    {
        // Exercise real UIA display changes and the recorder. Supply pointer samples
        // in-process so an external automation round trip cannot slow down typing.
        var panel = new StackPanel();
        var focus = new Button { Content = "Focus", Height = 32 };
        var expression = new TextBlock { Height = 32 };
        var result = new TextBlock { Height = 32 };
        var plus = new Button { Content = "Plus", Height = 42 };
        var equals = new Button { Content = "Equals", Height = 42 };
        AutomationProperties.SetAutomationId(expression, "CalculatorExpression");
        AutomationProperties.SetAutomationId(result, "CalculatorResults");
        panel.Children.Add(focus);
        panel.Children.Add(expression);
        panel.Children.Add(result);
        panel.Children.Add(plus);
        panel.Children.Add(equals);
        window.Content = panel;
        window.UpdateLayout();
        focus.Focus();
        Assert.True(target.InFocus && focus.IsKeyboardFocused);
        var failures = new List<string>();
        var speeds = new[] { (100, 50), (60, 20), (35, 10), (35, 0) };
        foreach (var (interval, clickDelay) in Enumerable.Repeat(speeds, 3).SelectMany(s => s))
        {
            expression.Text = "Expression is ";
            result.Text = "Display is 0";
            var bar = new RecordingBar(target, new(true, true, false)) { ShowActivated = false, Left = 20 };
            var times = new List<long>();
            void Click(Button button)
            {
                long ms = bar.ElapsedMilliseconds;
                times.Add(ms);
                var point = button.PointToScreen(new Point(40, 20));
                var box = target.KeyboardPoint(ms, Gesture.TypeText, null, new Rect(point, new Size(1, 1)));
                Assert.NotNull(box);
                var p = new PointerSample(ms, box.X, box.Y, box.Width, box.Height, false, false, box.Dpi);
                bar.ObservePointer(p, point, target);
                bar.ObservePointer(p with { Left = true }, point, target);
                bar.ObservePointer(p, point, target);
            }
            async Task Type(string digits)
            {
                for (int n = 1; n <= digits.Length; n++)
                {
                    await Task.Delay(interval);
                    times.Add(bar.ElapsedMilliseconds);
                    result.Text = "Display is " + digits[..n];
                }
                await Task.Delay(clickDelay);
            }
            bar.Show();
            try
            {
                for (int i = 0; i < 80 && !bar.WatchingDisplay; i++) await Task.Delay(50);
                Assert.True(bar.WatchingDisplay && target.InFocus, "Numeric display did not receive focus.");
                await Type("123");
                Click(plus);
                expression.Text = "Expression is 123 +";
                await Type("456");
                Click(equals);
                expression.Text = "Expression is 123 + 456=";
                result.Text = "Display is 579";
                await Task.Delay(450);
            }
            finally { bar.Close(); }
            var session = await bar.FinishAsync();
            session.Validate(session.Id);
            var steps = session.Timeline.Steps.Select(s => s.Demo?.Input ?? s.Title).ToArray();
            string report = $"Target {interval} ms, measured gaps {string.Join(",", times.Zip(times.Skip(1), (a,b) => b-a))} ms. {string.Join(" / ", steps)}";
            Console.WriteLine(report);
            if (!steps.SequenceEqual(["123", "Click Plus", "456", "Click Equals", "Final screen"]) ||
                bar.Images.Count != 5) failures.Add($"{report}, images {bar.Images.Count}");
        }
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    });

    [Fact, Trait("Category", "Desktop")]
    public Task DelayedNumericDisplayAndReplacedControlsRecover() => desktop.Run(async (window, target) =>
    {
        var panel = new StackPanel();
        var button = new Button { Content = "Focus", Height = 32 };
        panel.Children.Add(button);
        window.Content = panel;
        window.UpdateLayout();
        button.Focus();
        Assert.True(target.InFocus && button.IsKeyboardFocused);
        var values = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var observer = new TrainingText(target, Stopwatch.StartNew(), (_, value, label) =>
        {
            if (label == "expression") values.Enqueue(value);
        }, () => { });
        await Task.Delay(1100);
        TextBlock AddDisplay(string id, string name)
        {
            var block = new TextBlock { Text = name, Height = 32 };
            AutomationProperties.SetAutomationId(block, id);
            panel.Children.Add(block);
            window.UpdateLayout();
            return block;
        }
        var expression = AddDisplay("CalculatorExpression", "Expression is ");
        var result = AddDisplay("CalculatorResults", "Display is 0");
        async Task WaitFor(Func<bool> ready)
        {
            for (int i = 0; i < 100 && !ready(); i++) await Task.Delay(60);
            Assert.True(ready(), observer.Status);
        }
        await WaitFor(() => observer.Status == "Watching numeric display");
        Assert.Empty(values);
        foreach (var number in new[] { "1", "12", "123" })
        {
            result.Text = "Display is " + number;
            await Task.Delay(35);
        }
        await WaitFor(() => values.Contains("123"));
        panel.Children.Remove(result);
        window.UpdateLayout();
        await Task.Delay(400);
        expression.Text = "Expression is 123 plus";
        result = AddDisplay("CalculatorResults", "Display is 123");
        await WaitFor(() => observer.Status == "Watching numeric display");
        result.Text = "Display is 456";
        await WaitFor(() => values.Contains("123 + 456"));
        expression.Text = "Expression is 123 + 456=";
        result.Text = "Display is 579";
        await Task.Delay(220);
        Assert.DoesNotContain("579", values);
    });

    [Fact, Trait("Category", "Desktop")]
    public Task ControlBoundsMatchTheSelectedAutomationElement() => desktop.Run(async (window, target) =>
    {
        var button = new Button { Content = "Apply", Width = 125, Height = 42 };
        AutomationProperties.SetAutomationId(button, "SyntheticApply");
        window.Content = button;
        window.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var origin = window.PointToScreen(new Point());
        var click = button.PointToScreen(new Point(16, 10));
        var topLeft = button.PointToScreen(new Point());
        var bottomRight = button.PointToScreen(new Point(button.ActualWidth, button.ActualHeight));
        var extent = window.PointToScreen(new Point(window.ActualWidth, window.ActualHeight));
        var press = new PointerSample(1, (int)(click.X - origin.X), (int)(click.Y - origin.Y),
            (int)(extent.X - origin.X), (int)(extent.Y - origin.Y), true, false);
        var hit = await Task.Run(() =>
        {
            var root = AutomationElement.FromHandle(target.Handle);
            var element = root.FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "SyntheticApply"));
            Assert.NotNull(element);
            return ClickedControlReader.ResolveHit(target, click, element, () => target.SameWindow, target.Handle);
        });
        Assert.NotNull(hit);
        var control = hit.Local(click, press);
        Assert.Equal("Apply", control.Name);
        var box = Assert.IsType<ControlBounds>(control.Bounds);
        Assert.InRange(Math.Abs(box.X - (topLeft.X - origin.X)), 0, 1);
        Assert.InRange(Math.Abs(box.Y - (topLeft.Y - origin.Y)), 0, 1);
        Assert.InRange(Math.Abs(box.Width - (bottomRight.X - topLeft.X)), 0, 1);
        Assert.InRange(Math.Abs(box.Height - (bottomRight.Y - topLeft.Y)), 0, 1);
    });

    [Fact, Trait("Category", "Desktop")]
    public Task ClickLookupUsesItemAndButtonNamesFromTheSelectedWindow() => desktop.Run(async (window, target) =>
    {
        var panel = new StackPanel();
        var button = new Button { Height = 38, Content = new TextBlock { Text = "New folder" } };
        AutomationProperties.SetName(button, "New folder");
        var files = new ListBox { Height = 62 };
        var filename = new TextBox { Text = "Synthetic file name", IsReadOnly = true, MinHeight = 28 };
        var item = new ListBoxItem { Content = filename, MinHeight = 30 };
        AutomationProperties.SetName(item, "Training Files");
        files.Items.Add(item);
        var secret = new PasswordBox { Height = 40 };
        AutomationProperties.SetName(secret, "Synthetic password");
        panel.Children.Add(button);
        panel.Children.Add(files);
        panel.Children.Add(secret);
        window.Content = panel;
        AutomationProperties.SetAutomationId(button, "CaptureButton");
        AutomationProperties.SetAutomationId(item, "CaptureFile");
        AutomationProperties.SetAutomationId(filename, "CaptureFilenameCell");
        AutomationProperties.SetAutomationId(secret, "CapturePassword");
        window.UpdateLayout();
        for (int attempt = 0; attempt < 8 && !target.InFocus; attempt++)
        {
            window.Activate();
            target.Activate();
            await Task.Delay(150);
        }
        Assert.True(target.InFocus, "Synthetic window must be foreground before a pointer lookup.");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Assert.Equal(target.Handle, target.PointerSurfaceAt(button.PointToScreen(new Point(50, 18))));
        Assert.Equal(target.Handle, target.PointerSurfaceAt(filename.PointToScreen(new Point(30, 12))));
        var reader = new ClickedControlReader(target);
        var first = reader.Capture(button.PointToScreen(new Point(50, 18)));
        var second = reader.Capture(filename.PointToScreen(new Point(30, 12)));
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(new ClickedControl("New folder", ClickedRole.Button), await first);
        var row = await second;
        if (row == null)
        {
            Assert.True(target.InFocus, "Test window lost focus during the rapid lookup.");
            var cell = filename.PointToScreen(new Point(30, 12));
            Assert.Equal(target.Handle, target.PointerSurfaceAt(cell));
            var direct = await Task.Run(() => ClickedControlReader.Resolve(target, cell,
                AutomationElement.FromPoint(cell), () => target.InFocus));
            Assert.True(direct != null, "UI Automation did not resolve the synthetic filename cell to a row.");
        }
        Assert.Equal(new ClickedControl("Training Files", ClickedRole.Item), row);
        var origin = window.PointToScreen(new Point());
        var click = button.PointToScreen(new Point(50, 18));
        var sample = new PointerSample(1, (int)(click.X - origin.X), (int)(click.Y - origin.Y),
            (int)window.PointToScreen(new Point(window.ActualWidth, 0)).X - (int)origin.X,
            (int)window.PointToScreen(new Point(0, window.ActualHeight)).Y - (int)origin.Y, true, false);
        var measured = await reader.Capture(click, false, sample)!;
        Assert.Equal("New folder", measured?.Name);
        var actual = Assert.IsType<ControlBounds>(measured!.Bounds);
        var buttonOrigin = button.PointToScreen(new Point());
        var opposite = button.PointToScreen(new Point(button.ActualWidth, button.ActualHeight));
        Assert.InRange(Math.Abs(actual.X - (buttonOrigin.X - origin.X)), 0, 1);
        Assert.InRange(Math.Abs(actual.Y - (buttonOrigin.Y - origin.Y)), 0, 1);
        Assert.InRange(Math.Abs(actual.Width - (opposite.X - buttonOrigin.X)), 0, 1);
        Assert.InRange(Math.Abs(actual.Height - (opposite.Y - buttonOrigin.Y)), 0, 1);
        await Task.Run(() =>
        {
            var root = AutomationElement.FromHandle(target.Handle);
            ClickedControl? Read(string id)
            {
                var element = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                Assert.NotNull(element);
                var bounds = element.Current.BoundingRectangle;
                var point = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                return ClickedControlReader.Resolve(target, point, element, () => target.SameWindow);
            }
            Assert.Equal(new ClickedControl("New folder", ClickedRole.Button), Read("CaptureButton"));
            Assert.Equal(new ClickedControl("Training Files", ClickedRole.Item), Read("CaptureFile"));
            Assert.Equal(new ClickedControl("Training Files", ClickedRole.Item), Read("CaptureFilenameCell"));
            Assert.Null(Read("CapturePassword"));
        });
    });

    [Fact, Trait("Category", "Desktop")]
    public Task FocusedSyntheticEditAndProtectedControl() => desktop.Run(async (window, target) =>
    {
        var panel = new StackPanel();
        var edit = new TextBox { Height = 42 };
        AutomationProperties.SetName(edit, "Training code");
        var password = new PasswordBox { Height = 42 };
        panel.Children.Add(edit);
        panel.Children.Add(password);
        window.Content = panel;
        window.UpdateLayout();
        for (int attempt = 0; attempt < 8 && !(target.InFocus && edit.IsKeyboardFocused); attempt++)
        {
            window.Activate();
            target.Activate();
            edit.Focus();
            await Task.Delay(140);
        }
        Assert.True(target.InFocus && edit.IsKeyboardFocused, "Synthetic text box could not receive foreground focus.");
        var entry = new TaskCompletionSource<(Observation, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        using var observer = new TrainingText(target, Stopwatch.StartNew(), (point, value, _) =>
        {
            Interlocked.Increment(ref count);
            if (value == "TRAIN-07") entry.TrySetResult((point, value));
        }, () => entry.TrySetException(new InvalidOperationException("Text observer unavailable.")));
        for (int i = 0; i < 40 && observer.Status != "Listening"; i++) await Task.Delay(75);
        Assert.Equal("Listening", observer.Status);
        edit.Text = "TRA";
        await Task.Delay(100);
        edit.Text = "TRAIN-07";
        await Task.WhenAny(entry.Task, Task.Delay(4000));
        Assert.True(entry.Task.IsCompleted, observer.Status);
        var (point, value) = await entry.Task;
        Assert.Equal(Gesture.TypeText, point.Gesture);
        Assert.Equal("TRAIN-07", value);
        password.Focus();
        await Task.Delay(200);
        int before = count;
        password.Password = "EXCLUDED-SYNTHETIC-TEST";
        await Task.Delay(400);
        Assert.Equal(before, count);
    });

}
