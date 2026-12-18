using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using SnapStep.Core;

namespace SnapStep.Studio;

// Explorer can replace its Details row or close its menu as soon as a click invokes it.
internal sealed class ExplorerControlSnapshot(WindowTarget target)
{
    private static readonly TimeSpan Freshness = TimeSpan.FromMilliseconds(850);
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(250);
    private sealed record Entry(Rect Bounds, ClickedControl Control);
    private sealed record Surface(nint Handle, Entry[] Entries);
    private sealed record Snapshot(long At, int Generation, Surface[] Surfaces);
    private volatile Snapshot? current;
    private int busy;
    private int generation;
    private long lastRefresh;
    private nint requestedSurface;

    internal void Clear()
    {
        Interlocked.Increment(ref generation);
        current = null;
        RefreshSoon();
    }

    internal void RefreshSoon() => lastRefresh = 0;

    internal void Refresh(Point pointer)
    {
        nint surface = target.PointerSurfaceAt(pointer);
        if (surface == 0) return;
        long now = Stopwatch.GetTimestamp();
        if (surface == requestedSurface && lastRefresh != 0 && Stopwatch.GetElapsedTime(lastRefresh, now) < RefreshInterval)
            return;
        if (Interlocked.Exchange(ref busy, 1) != 0) return;
        lastRefresh = now;
        requestedSurface = surface;
        int requestGeneration = Volatile.Read(ref generation);
        _ = Task.Run(() =>
        {
            try
            {
                // A popup opens below the pointer. Read it before the pointer moves into it.
                var windows = target.OwnedPointerSurfaces().Prepend(target.Handle).Distinct();
                var surfaces = windows.Select(handle => new Surface(handle, Read(handle))).ToArray();
                if (Stopwatch.GetElapsedTime(now) < Freshness &&
                    requestGeneration == Volatile.Read(ref generation) && target.PointerActive)
                    current = new(now, requestGeneration, surfaces);
            }
            catch (Exception ex) when (ClickedControlReader.Unavailable(ex)) { }
            finally { Volatile.Write(ref busy, 0); }
        });
    }

    internal ControlHit? Find(nint surface, Point point)
    {
        var snapshot = current;
        if (snapshot == null || snapshot.Generation != Volatile.Read(ref generation) ||
            Stopwatch.GetElapsedTime(snapshot.At) > Freshness) return null;
        var direct = snapshot.Surfaces.FirstOrDefault(entry => entry.Handle == surface)?.Entries
            .FirstOrDefault(entry => entry.Bounds.Contains(point));
        if (direct != null) return new(direct.Control, direct.Bounds);
        if (surface == target.Handle) return null;

        // A XAML menu can use an owned HWND but expose its items under the Explorer window's UIA tree.
        // A control behind the popup is never a suitable fallback.
        var menu = snapshot.Surfaces.FirstOrDefault(entry => entry.Handle == target.Handle)?.Entries
            .FirstOrDefault(entry => entry.Control.Role == ClickedRole.MenuItem && entry.Bounds.Contains(point));
        return menu == null ? null : new(menu.Control, menu.Bounds);
    }

    private Entry[] Read(nint surface)
    {
        if (!target.PointerActive || !target.IsPointerSurface(surface)) return [];
        var root = AutomationElement.FromHandle(surface);
        var cache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.None };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.IsPasswordProperty);
        cache.Add(AutomationElement.ProcessIdProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        PropertyCondition[] roles =
        [
            .. new[]
            {
                ControlType.ListItem, ControlType.DataItem, ControlType.TreeItem, ControlType.MenuItem,
                ControlType.Button, ControlType.SplitButton, ControlType.RadioButton, ControlType.TabItem,
                ControlType.HeaderItem, ControlType.CheckBox, ControlType.Hyperlink
            }.Select(type => new PropertyCondition(AutomationElement.ControlTypeProperty, type)),
            new PropertyCondition(AutomationElement.AutomationIdProperty, ClickedControlReader.ExplorerSearchId),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "PART_BreadcrumbBar"),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "PART_AutoSuggestBox")
        ];
        var filter = new AndCondition(new OrCondition(roles), new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
        using var activate = cache.Activate();
        var elements = root.FindAll(TreeScope.Descendants, filter);
        var entries = new List<Entry>();
        foreach (AutomationElement element in elements)
        {
            var hit = element.Cached;
            if (hit.ProcessId != target.ProcessId || hit.IsPassword || hit.BoundingRectangle.IsEmpty) continue;
            if (surface == target.Handle && hit.AutomationId == ClickedControlReader.ExplorerSearchId)
                entries.Add(new(hit.BoundingRectangle, new("Search", ClickedRole.Field)));
            else if (ClickedControlReader.Role(hit.ControlType) is { } role && ClickedControl.CleanLabel(hit.Name) is { } name)
                entries.Add(new(hit.BoundingRectangle, new(name, role)));
            else if (surface == target.Handle && ClickedControlReader.IsAddressContainer(hit.AutomationId))
                entries.Add(new(hit.BoundingRectangle, new("address bar", ClickedRole.AddressBar)));
            if (entries.Count == 384) break;
        }

        // Visible menu items take precedence over the file row underneath. The address band is
        // a fallback for empty space and never displaces a specific breadcrumb button.
        return [.. entries.OrderBy(entry => entry.Control.Role == ClickedRole.MenuItem ? 0 :
                entry.Control.Role is ClickedRole.AddressBar or ClickedRole.Field ? 2 : 1)
            .ThenBy(entry => entry.Bounds.Width * entry.Bounds.Height)];
    }
}
