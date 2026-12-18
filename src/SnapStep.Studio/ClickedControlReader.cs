using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using SnapStep.Core;

namespace SnapStep.Studio;

internal sealed record ControlHit(ClickedControl Control, Rect Bounds)
{
    // Both the pointer and UIA rectangle use physical desktop pixels. The press
    // fixes the capture origin even if the window moves before lookup completes.
    internal ClickedControl Local(Point screen, PointerSample press)
    {
        if (!press.Eligible || Bounds.IsEmpty || !Bounds.Contains(screen) ||
            !double.IsFinite(Bounds.Width + Bounds.Height) || Bounds.Width < 1 || Bounds.Height < 1)
            return Control;
        var box = Bounds;
        box.Offset(press.X - screen.X, press.Y - screen.Y);
        box.Intersect(new Rect(0, 0, press.Width, press.Height));
        if (box.IsEmpty || box.Width * box.Height >= .9 * press.Width * press.Height) return Control;
        int left = (int)Math.Floor(box.Left), top = (int)Math.Floor(box.Top);
        int right = (int)Math.Ceiling(box.Right), bottom = (int)Math.Ceiling(box.Bottom);
        return press.X >= right || press.Y >= bottom ? Control :
            Control with { Bounds = new(left, top, right - left, bottom - top) };
    }
}

internal sealed class ClickedControlReader(WindowTarget target)
{
    // Web menus can be nested below both the browser chrome and embedded documents.
    // The selected surface must still be reached before accepting a label.
    internal const int AncestorLimit = 48;
    internal static readonly TimeSpan LookupBudget = TimeSpan.FromMilliseconds(650);
    private int activeLookups;
    private readonly ExplorerControlSnapshot? explorer = target.IsExplorer ? new(target) : null;
    private (Point Point, nint Surface, long At, Task<ControlHit?> Lookup)? hover;
    private long lastHover;

    internal void ObserveIdle(Point point)
    {
        if (explorer != null) { explorer.Refresh(point); return; }
        // A transient search result or menu can disappear on mouse-down. Keep at most
        // one short-lived lookup for the precise control beneath a stationary pointer.
        if (lastHover != 0 && Stopwatch.GetElapsedTime(lastHover).TotalMilliseconds < 140 ||
            hover is { Lookup.IsCompleted: false }) return;
        lastHover = Stopwatch.GetTimestamp();
        nint surface = target.PointerSurfaceAt(point);
        if (surface != 0 && Lookup(point, surface) is { } task) hover = (point, surface, lastHover, task);
    }

    internal void Reset() { hover = null; explorer?.Clear(); }
    internal void LayoutMayChange() { hover = null; explorer?.RefreshSoon(); }

    // A slow provider must not consume the next click. Allow one overlapping lookup,
    // without queuing work against a view that could already have changed.
    internal Task<ClickedControl?>? Capture(Point point, bool rightClick = false, PointerSample? press = null)
    {
        async Task<ClickedControl?> Result(Task<ControlHit?> pending)
        {
            var hit = await pending.ConfigureAwait(false);
            return press is { } sample ? hit?.Local(point, sample) : hit?.Control;
        }
        return CaptureHit(point, rightClick) is { } pending ? Result(pending) : null;
    }

    private Task<ControlHit?>? CaptureHit(Point point, bool rightClick)
    {
        var surface = target.PointerSurfaceAt(point);
        if (surface == 0) return null;
        var captured = explorer?.Find(surface, point);
        if (captured != null) return Task.FromResult<ControlHit?>(captured);
        if (hover is { } prior && prior.Point == point && prior.Surface == surface &&
            Stopwatch.GetElapsedTime(prior.At).TotalMilliseconds < 220 &&
            prior.Lookup.IsCompletedSuccessfully && prior.Lookup.Result?.Control.Name != null)
            return prior.Lookup;
        return Lookup(point, surface, click: true, rightClick: rightClick);
    }

    private Task<ControlHit?>? Lookup(Point point, nint surface, bool click = false, bool rightClick = false)
    {
        if (Interlocked.Increment(ref activeLookups) > 2)
        {
            Interlocked.Decrement(ref activeLookups);
            return null;
        }
        long started = Stopwatch.GetTimestamp();
        return Task.Run(() =>
        {
            try
            {
                bool Eligible() => target.PointerActive && Stopwatch.GetElapsedTime(started) < LookupBudget;
                bool canRecover = click && surface == target.Handle && !target.IsTaskbar && explorer == null;
                var current = target.PointerSurfaceAt(point);
                if (current != surface)
                    return rightClick && canRecover && current != 0 && Eligible() ? ActionHit(target, point, Eligible) : null;
                // Windows can hit the taskbar's XAML host instead of the Start button.
                // Verify the actual button bounds beneath this point in the shell's own tree.
                if (target.IsTaskbar && surface == target.Handle)
                {
                    var bar = AutomationElement.FromHandle(surface);
                    var start = bar.FindFirst(TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                        new OrCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, "StartButton"),
                            new PropertyCondition(AutomationElement.NameProperty, "Start"))));
                    if (start != null && start.Current.ProcessId == target.ProcessId && !start.Current.IsOffscreen &&
                        start.Current.BoundingRectangle.Contains(point) && Eligible() &&
                        target.PointerSurfaceAt(point) == surface)
                        return new ControlHit(new("Start", ClickedRole.Button), start.Current.BoundingRectangle);
                }
                var hit = AutomationElement.FromPoint(point);
                var result = ResolveHit(target, point, hit, Eligible, surface);
                if (canRecover && result?.Control is { Role: ClickedRole.Item, Name: null } && Eligible())
                    return ActionHit(target, point, Eligible) ?? result;
                if (result?.Control is { Name: not null } or { Role: not ClickedRole.Field } ||
                    surface != target.Handle || !target.InFocus || !Eligible()) return result;

                // Some browser hit tests return an anonymous text run. Only accept a known
                // focused edit at this exact point, verified against the selected window.
                var edit = AutomationElement.FocusedElement;
                if (edit == null || !target.OwnsProvider(edit.Current.ProcessId) || edit.Current.ControlType != ControlType.Edit ||
                    !edit.Current.HasKeyboardFocus || edit.Current.IsOffscreen || !edit.Current.IsEnabled ||
                    edit.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, true) is not false ||
                    !edit.Current.BoundingRectangle.Contains(point) || !target.IsExplorer && FieldLabel(edit.Current.AutomationId) == null)
                    return result;
                var field = ResolveHit(target, point, edit, Eligible, surface);
                return field?.Control is { Role: ClickedRole.Field, Name: not null } && target.InFocus &&
                    target.PointerSurfaceAt(point) == surface ? field : result;
            }
            catch (Exception ex) when (Unavailable(ex)) { return null; }
            finally { Interlocked.Decrement(ref activeLookups); }
        });
    }

    // Menus can replace the hit test with an anonymous item. Search only
    // the originally pressed window. Fetch geometry first and resolve a name only
    // for one matching action, through the same ownership and password checks.
    internal static ClickedControl? ActionAt(WindowTarget target, Point point, Func<bool> eligible) =>
        ActionHit(target, point, eligible)?.Control;

    private static ControlHit? ActionHit(WindowTarget target, Point point, Func<bool> eligible)
    {
        if (!eligible() || !target.SameWindow) return null;
        var cache = new CacheRequest { TreeScope = TreeScope.Element };
        cache.Add(AutomationElement.BoundingRectangleProperty);
        var root = AutomationElement.FromHandle(target.Handle);
        AutomationElementCollection actions;
        using (cache.Activate())
            actions = root.FindAll(TreeScope.Descendants, new AndCondition(
                new OrCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
        AutomationElement? match = null;
        foreach (AutomationElement action in actions)
        {
            if (!eligible()) return null;
            if (!action.Cached.BoundingRectangle.Contains(point)) continue;
            if (match != null) return null;
            match = action;
        }
        if (match == null || !eligible()) return null;
        var result = ResolveHit(target, point, match, eligible, target.Handle);
        return result?.Control is { Role: ClickedRole.Link or ClickedRole.Button or ClickedRole.MenuItem, Name: not null } ? result : null;
    }

    internal static ClickedControl? Resolve(WindowTarget target, Point point, AutomationElement? hitElement,
        Func<bool> eligible, nint? capturedSurface = null) =>
        ResolveHit(target, point, hitElement, eligible, capturedSurface)?.Control;

    internal static ControlHit? ResolveHit(WindowTarget target, Point point, AutomationElement? hitElement,
        Func<bool> eligible, nint? capturedSurface)
    {
        var cache = new CacheRequest { TreeScope = TreeScope.Element, TreeFilter = Automation.RawViewCondition };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.NativeWindowHandleProperty);
        cache.Add(AutomationElement.ProcessIdProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.IsPasswordProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.IsInvokePatternAvailableProperty);

        ClickedControl? best = null;
        var bounds = Rect.Empty;
        var element = hitElement?.GetUpdatedCache(cache);
        for (int depth = 0; depth < AncestorLimit && element != null && eligible(); depth++)
        {
            var hit = element.Cached;
            if (hit.IsPassword || !target.OwnsProvider(hit.ProcessId)) return null;
            if (hit.BoundingRectangle.Contains(point))
            {
                void Consider(ClickedControl candidate)
                {
                    best = Prefer(best, candidate);
                    if (ReferenceEquals(best, candidate)) bounds = hit.BoundingRectangle;
                }
                if (hit.AutomationId == ExplorerSearchId && target.IsExplorer)
                    Consider(new("Search", ClickedRole.Field));
                else if ((Role(hit.ControlType) ?? (hit.ControlType != ControlType.Window &&
                    element.GetCachedPropertyValue(AutomationElement.IsInvokePatternAvailableProperty) is true
                    ? ClickedRole.Item : (ClickedRole?)null)) is { } role)
                {
                    // An edit can expose its value as Name. Only emit fixed words for known field IDs.
                    string? name = role is ClickedRole.Field ? FieldLabel(hit.AutomationId) : ClickedControl.CleanLabel(hit.Name);
                    Consider(new(name, role));
                }
                else if (best?.Name == null && IsAddressContainer(hit.AutomationId) && target.IsExplorer)
                {
                    best = new("address bar", ClickedRole.AddressBar);
                    bounds = hit.BoundingRectangle;
                }
            }

            // Stop at the selected window or an owned popup. The window's name is unused.
            if (hit.NativeWindowHandle != 0)
            {
                nint handle = hit.NativeWindowHandle;
                if (hit.ProcessId != target.ProcessId && target.HostsChild(handle, hit.ProcessId)) handle = target.Handle;
                if (target.IsPointerSurface(handle))
                    return best != null && eligible() && (!capturedSurface.HasValue || capturedSurface.Value == handle)
                        ? new(best, bounds) : null;
            }

            element = TreeWalker.RawViewWalker.GetParent(element, cache);
        }
        return null;
    }

    internal const string ExplorerSearchId = "FileExplorerSearchBox";

    internal static bool IsAddressContainer(string id) => id is "PART_BreadcrumbBar" or "PART_AutoSuggestBox";

    internal static string? FieldLabel(string? automationId) => automationId?.ToLowerInvariant() switch
    {
        "filter" or "filterinput" or "filter-input" => "Filter",
        "search" or "searchinput" or "search-input" or "searchbox" => "Search",
        _ => null
    };

    // Explorer's Details view contains Edit children for each column cell. Keep the
    // named row, and never read the editable value to infer the filename.
    internal static ClickedControl Prefer(ClickedControl? nearest, ClickedControl parent)
    {
        if (nearest is { Role: ClickedRole.Link, Name: { } link } &&
            parent is { Role: ClickedRole.Item, Name: { } row } &&
            link.StartsWith(row + " ", StringComparison.Ordinal) &&
            System.Text.RegularExpressions.Regex.IsMatch(link[(row.Length + 1)..], @"^[0-9]+ of [0-9]+$"))
            return nearest with { Name = row };
        if (nearest == null || nearest.Name == null && parent.Name != null &&
            (parent.Role == nearest.Role ||
             nearest.Role == ClickedRole.Item && parent.Role is ClickedRole.Button or ClickedRole.Link or ClickedRole.MenuItem ||
             nearest.Role == ClickedRole.Field && parent.Role is ClickedRole.Item or ClickedRole.MenuItem))
            return parent;
        return nearest;
    }

    internal static bool Unavailable(Exception ex) => ex is ElementNotAvailableException or ElementNotEnabledException or
        COMException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or
        NotSupportedException or System.ComponentModel.Win32Exception or TimeoutException;

    internal static ClickedRole? Role(ControlType type)
    {
        if (type == ControlType.ListItem || type == ControlType.DataItem || type == ControlType.TreeItem)
            return ClickedRole.Item;
        if (type == ControlType.Button || type == ControlType.SplitButton || type == ControlType.RadioButton)
            return ClickedRole.Button;
        if (type == ControlType.MenuItem) return ClickedRole.MenuItem;
        if (type == ControlType.TabItem) return ClickedRole.Tab;
        if (type == ControlType.CheckBox) return ClickedRole.CheckBox;
        if (type == ControlType.Hyperlink) return ClickedRole.Link;
        if (type == ControlType.ComboBox) return ClickedRole.List;
        if (type == ControlType.Edit) return ClickedRole.Field;
        if (type == ControlType.HeaderItem) return ClickedRole.ColumnHeader;
        return null;
    }
}
