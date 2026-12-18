using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using SnapStep.Core;

namespace SnapStep.Studio;

// One visible, user-started session. Observe field-change notifications under the chosen window,
// never clipboard contents, printable keys or the contents of unrelated controls.
internal sealed class TrainingText : IDisposable
{
    private readonly WindowTarget target;
    private readonly Stopwatch clock;
    private readonly Action<Observation, string, string?> changed;
    private readonly AutoResetEvent wake = new(false);
    private readonly Action<FieldUpdate>? fieldChanged;
    private int fieldSequence;
    private long lastActivity = -1;
    private volatile bool closing;
    private readonly Thread observer;
    private readonly Action unavailable;
    private readonly Action<CompletedCalculation>? completed;
    private readonly bool windowsSearch;
    internal volatile string Status = "Starting";
    internal volatile bool InsideArea;
    internal volatile bool Editing;

    internal TrainingText(WindowTarget target, Stopwatch clock, Action<Observation, string, string?> changed, Action unavailable,
        Action<CompletedCalculation>? completed = null, Action<FieldUpdate>? fieldChanged = null)
    {
        this.target = target;
        windowsSearch = target.IsWindowsSearch;
        this.clock = clock;
        this.changed = changed;
        this.unavailable = unavailable;
        this.completed = completed;
        this.fieldChanged = fieldChanged;
        observer = new Thread(Observe) { IsBackground = true, Name = "SnapStep field changes" };
        observer.SetApartmentState(ApartmentState.MTA);
        observer.Start();
    }

    public void Dispose()
    {
        closing = true;
        Signal();
    }

    private void Signal()
    {
        try { wake.Set(); }
        catch (ObjectDisposedException) when (closing) { /* A late provider callback raced shutdown. */ }
    }

    // A header is a reason to sample sooner, never evidence of a printable key.
    internal void Activity()
    {
        if (closing || !target.InFocus) return;
        Interlocked.Exchange(ref lastActivity, clock.ElapsedMilliseconds);
        Signal();
    }

    private static bool Inaccessible(Exception ex) => ex is ElementNotAvailableException or ElementNotEnabledException
        or InvalidOperationException or COMException or UnauthorizedAccessException or ArgumentException
        or NotSupportedException or TimeoutException or System.ComponentModel.Win32Exception;

    private void Observe()
    {
        using var lifetime = wake;
        AutomationElement? root = null;
        // Wake on a focus transition inside the selected window, even when
        // the previous control does not send a final text-change event.
        void FocusChanged(object sender, AutomationPropertyChangedEventArgs args)
        {
            if (!closing && target.InFocus) Signal();
        }
        try
        {
            try
            {
                var window = AutomationElement.FromHandle(target.Handle);
                Automation.AddAutomationPropertyChangedEventHandler(window, TreeScope.Subtree, FocusChanged,
                    AutomationElement.HasKeyboardFocusProperty);
                root = window;
            }
            catch (Exception ex) when (Inaccessible(ex)) { /* Poll focus when a provider lacks events. */ }
            ObserveFocus();
        }
        finally
        {
            closing = true;
            try { if (root != null) Automation.RemoveAutomationPropertyChangedEventHandler(root, FocusChanged); }
            catch (Exception ex) when (Inaccessible(ex)) { /* The application may already have closed. */ }
        }
    }

    private void ObserveFocus()
    {
        ArithmeticDisplay? keypad = null;
        int retryMs = 125;
        long nextProbe = 0;
        void ResetDisplay()
        {
            keypad = null;
            nextProbe = 0;
            retryMs = 125;
            Editing = InsideArea = false;
        }
        // A number of WPF controls instantiate their automation peer only when focused.
        // Attach to that verified edit alone. Subscribe and unsubscribe on this MTA.
        while (!closing && target.SameWindow)
        {
            // A foreground transition can begin and end between two recorder ticks.
            // Stay dormant until focus returns or the owner disposes us. Never reuse
            // a field or display baseline across a focus boundary.
            if (!target.InFocus)
            {
                ResetDisplay();
                Interlocked.Exchange(ref lastActivity, -1);
                Status = "Waiting for focus";
                wake.WaitOne(60);
                continue;
            }
            try
            {
                Status = "Checking focus";
                var field = AutomationElement.FocusedElement;
                if (field != null && IsScopedEdit(field, out var label))
                {
                    ResetDisplay();
                    if (Listen(field, label)) continue;
                }
                else if (field != null && field.Current.ControlType != ControlType.Edit &&
                    !field.Current.IsPassword && target.OwnsProvider(field.Current.ProcessId))
                {
                    long now = clock.ElapsedMilliseconds;
                    if (keypad == null && now >= nextProbe)
                    {
                        // Hosted controls can appear well after their window. Back off
                        // on other surfaces instead of permanently abandoning discovery.
                        if (closing || !target.InFocus) continue;
                        keypad = ArithmeticDisplay.Find(target);
                        nextProbe = clock.ElapsedMilliseconds + retryMs;
                        retryMs = Math.Min(3000, retryMs * 2);
                    }
                    if (keypad != null)
                    {
                        if (!keypad.TryRead(target, clock.ElapsedMilliseconds, out var entry, completed))
                        {
                            keypad = null;
                            Editing = false;
                            nextProbe = clock.ElapsedMilliseconds + 250;
                        }
                        else
                        {
                            Status = "Watching numeric display";
                            retryMs = 125;
                            if (entry is { } update && !closing && target.InFocus)
                            {
                                Editing = true;
                                changed(update.Point, update.Value, "expression");
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (Inaccessible(ex))
            {
                // A provider may replace its elements without changing the window handle.
                if (keypad != null) nextProbe = clock.ElapsedMilliseconds + 250;
                keypad = null;
                Editing = false;
                if (!closing) unavailable();
            }
            wake.WaitOne(35);
        }
    }

    private bool IsScopedEdit(AutomationElement field, out string? label, bool leaving = false)
    {
        label = null;
        if (closing || !target.InFocus || !target.OwnsProvider(field.Current.ProcessId) ||
            !leaving && !field.Current.HasKeyboardFocus ||
            field.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is not false ||
            !field.Current.IsEnabled || field.Current.IsOffscreen || !TextSurface(field) ||
            target.Area?.Contains(field.Current.BoundingRectangle) == false) return false;
        // Fetch ancestor metadata in the same round trip as navigation. Deep
        // browser trees otherwise delay attaching to the next field.
        var metadata = new CacheRequest { TreeScope = TreeScope.Element };
        metadata.Add(AutomationElement.IsPasswordProperty);
        metadata.Add(AutomationElement.NativeWindowHandleProperty);
        metadata.Add(AutomationElement.ProcessIdProperty);
        metadata.Add(AutomationElement.AutomationIdProperty);
        var node = field.GetUpdatedCache(metadata);
        bool explorer = target.IsExplorer;
        label = windowsSearch ? "Windows Search" : ClickedControlReader.FieldLabel(field.Current.AutomationId);
        for (int depth = 0; depth < ClickedControlReader.AncestorLimit && node != null; depth++)
        {
            var info = node.Cached;
            if (info.IsPassword) return false;
            if (info.NativeWindowHandle == target.Handle ||
                info.ProcessId != target.ProcessId &&
                target.HostsChild(info.NativeWindowHandle, info.ProcessId)) return target.InFocus;
            if (explorer && info.ProcessId == target.ProcessId &&
                info.AutomationId == ClickedControlReader.ExplorerSearchId) label = "Search";
            node = TreeWalker.RawViewWalker.GetParent(node, metadata);
        }
        return false;
    }

    internal static bool AllowedField(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return false;
        string name = string.Concat(label.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        return name.Length > 0 && !new[] { "password", "passwd", "passcode", "passphrase", "pwd", "secret", "token",
            "credential", "apikey", "securitycode", "verificationcode", "authorization", "onetime", "otp",
            "signin", "login", "username", "creditcard", "cvv", "ssn", "socialsecurity", "pin", "patient", "medicalrecord" }
            .Any(name.Contains);
    }

    private static bool TextSurface(AutomationElement field)
    {
        var kind = field.Current.ControlType;
        if (kind == ControlType.Edit) return true;
        // A browser page also exposes a Document. Only accept an explicitly
        // writable text provider, never a general document or mixed read-only page.
        return (kind == ControlType.Document || kind == ControlType.Custom) &&
            field.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) && pattern is TextPattern text &&
            text.DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is false;
    }

    private bool Listen(AutomationElement field, string? label)
    {
        int id = ++fieldSequence;
        long pending = -1;
        void Notify()
        {
            if (closing) return;
            Interlocked.CompareExchange(ref pending, clock.ElapsedMilliseconds, -1);
            Signal();
        }
        void Value(object sender, AutomationPropertyChangedEventArgs args) => Notify();
        void Text(object sender, AutomationEventArgs args) => Notify();
        bool valueAttached = false, textAttached = false;
        try
        {
            // Take a baseline before subscribing. A second read covers the gap
            // between baseline and subscription, even for silent providers.
            if (!ReadField(field, false, out var baseline)) return false;
            string? previous = baseline.Value;
            // Registering two handlers per field can block the reader longer
            // than a short edit. Readable fields already have a baseline and
            // activity/focus wakeups. Only opaque fields require a change signal.
            if (previous == null)
            {
                try
                {
                    Automation.AddAutomationPropertyChangedEventHandler(field, TreeScope.Element, Value, ValuePattern.ValueProperty);
                    valueAttached = true;
                }
                catch (Exception ex) when (Inaccessible(ex)) { /* Bounded sampling remains available. */ }
                try
                {
                    Automation.AddAutomationEventHandler(TextPattern.TextChangedEvent, field, TreeScope.Element, Text);
                    textAttached = true;
                }
                catch (Exception ex) when (Inaccessible(ex)) { /* Some providers only implement ValuePattern. */ }
            }
            Status = "Listening";
            bool emitted = false;
            long lastRead = baseline.Point.Milliseconds;
            long fastUntil = lastRead + 350;
            while (!closing && target.InFocus)
            {
                long notification = Interlocked.Exchange(ref pending, -1);
                long now = clock.ElapsedMilliseconds;
                bool leaving = !field.Current.HasKeyboardFocus;
                long activity = Interlocked.Read(ref lastActivity);
                bool signaled = notification >= 0;
                long at = signaled ? notification : activity > lastRead && activity <= now ? activity : now;
                if (!ReadField(field, leaving, out var sample))
                {
                    if (signaled && !closing && target.InFocus && !leaving && IsScopedEdit(field, out _))
                        Emit(baseline.Point with { Milliseconds = at }, "", null, false);
                    return false;
                }
                InsideArea = target.Area != null;
                bool changedValue = sample.Value != previous;
                if (changedValue || (signaled && sample.Value == null && (!emitted || sample.OcrSize != null)))
                {
                    Emit(sample.Point with { Milliseconds = at }, sample.Value ?? "", sample.OcrSize, leaving);
                    previous = sample.Value;
                    emitted = true;
                    fastUntil = now + 350;
                }
                if (leaving) return true;
                lastRead = now;
                wake.WaitOne(now < fastUntil ? 20 : 85);
            }

            return false;

            void Emit(Observation point, string value, Pixel? size, bool leaving)
            {
                if (closing || !target.InFocus) return;
                Editing = true;
                Status = value.Length == 0 ? "Placeholder" : "Value received";
                if (fieldChanged != null) fieldChanged(new(id, point, value, label, size, leaving, baseline.Point.Milliseconds));
                else changed(point, value, label);
            }
        }
        finally
        {
            Editing = InsideArea = false;
            try { if (textAttached) Automation.RemoveAutomationEventHandler(TextPattern.TextChangedEvent, field, Text); }
            finally { if (valueAttached) Automation.RemoveAutomationPropertyChangedEventHandler(field, Value); }
        }
    }

    private bool ReadField(AutomationElement field, bool leaving, out (Observation Point, string? Value, Pixel? OcrSize) sample)
    {
        sample = default;
        if (closing || !target.InFocus || !target.OwnsProvider(field.Current.ProcessId) ||
            field.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is not false ||
            field.Current.IsOffscreen || !field.Current.IsEnabled) return false;
        var bounds = field.Current.BoundingRectangle;
        var point = target.KeyboardPoint(clock.ElapsedMilliseconds, Gesture.TypeText, null, bounds);
        if (point == null || leaving && !IsScopedEdit(field, out _, true)) return false;
        bool allowed = AllowedField(field.Current.Name + " " + field.Current.AutomationId);
        string? value = null;
        Pixel? crop = null;
        if (allowed)
        {
            if (field.TryGetCurrentPattern(ValuePattern.Pattern, out var p) && p is ValuePattern edit)
            {
                if (edit.Current.IsReadOnly) return false;
                value = edit.Current.Value;
            }
            else if (field.TryGetCurrentPattern(TextPattern.Pattern, out var t) && t is TextPattern text)
            {
                var range = text.DocumentRange;
                if (range.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is not false) return false;
                string textValue = range.GetText(Demonstration.InputLimit + 3);
                // A document provider can include a terminal paragraph marker.
                // Reject a truncated range, even if its last characters are whitespace.
                if (textValue.Length < Demonstration.InputLimit + 3)
                    value = textValue.EndsWith("\r\n", StringComparison.Ordinal) ? textValue[..^2] : textValue;
            }
            else if (field.Current.ControlType == ControlType.Edit && bounds.Width is >= 24 and <= 900 &&
                bounds.Height is >= 12 and <= 100)
                crop = new((int)bounds.Width, (int)bounds.Height);
            if (value != null)
            {
                try { Contract.Clean(value, Demonstration.InputLimit, true); }
                catch (StudioException) { value = null; }
            }
        }
        if (closing || !target.InFocus || field.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is not false)
            return false;
        sample = (point, value, crop);
        return true;
    }
}

internal sealed record FieldUpdate(int Id, Observation Point, string Value, string? Label, Pixel? OcrSize, bool Leaving, long AttachedAt);
