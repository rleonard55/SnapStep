using System.Runtime.InteropServices;
using System.Text;
using SnapStep.Core;

namespace SnapStep.Studio;

// Window identity, titles and screen coordinates exist only during the attended session.
internal sealed record WindowTarget(nint Handle, uint ProcessId, uint ThreadId, string Title)
{
    public override string ToString() => Title;
    internal CaptureArea? Area { get; init; }
    internal static WindowTarget ForArea(CaptureArea area) => new(0, 0, 0, area.Name) { Area = area };

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { internal int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left, Top, Right, Bottom; }
    private delegate bool Enumerate(nint handle, nint arg);

    [DllImport("user32.dll")] private static extern bool EnumWindows(Enumerate callback, nint arg);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, Enumerate callback, nint arg);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder title, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll", EntryPoint = "WindowFromPhysicalPoint")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int mouseButton);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] internal static extern uint GetDoubleClickTime();
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out Rect rect, int length);
    [DllImport("dwmapi.dll", EntryPoint="DwmGetWindowAttribute")]
    private static extern int Cloaked(nint hwnd, int attribute, out int value, int length);

    internal static List<WindowTarget> Available()
    {
        var candidates = new List<WindowTarget>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd) || hwnd == GetShellWindow()) return true;
            uint thread = GetWindowThreadProcessId(hwnd, out var pid);
            if (thread == 0 || pid == 0 || pid == Environment.ProcessId ||
                Cloaked(hwnd, 14, out var hidden, sizeof(int)) != 0 || hidden != 0) return true;
            var title = new StringBuilder(190);
            if (GetWindowText(hwnd, title, title.Capacity) > 0)
            {
                var item = new WindowTarget(hwnd, pid, thread, title.ToString());
                if (item.Alive) candidates.Add(item);
            }
            return true;
        }, 0);
        return candidates;
    }

    internal bool SameWindow => Handle != 0 && GetWindowThreadProcessId(Handle, out uint pid) == ThreadId && pid == ProcessId;
    internal bool Alive => SameWindow && IsWindowVisible(Handle) && !IsIconic(Handle);
    internal bool InFocus => GetForegroundWindow() == Handle && Alive;
    // Modern apps can put their accessible controls in another process under a
    // native child window. A matching title or a shared PID is not proof of containment.
    internal bool OwnsProvider(int provider)
    {
        if (provider <= 0 || !SameWindow) return false;
        if (provider == ProcessId) return true;
        bool found = false;
        EnumChildWindows(Handle, (child, _) =>
        {
            found = GetWindowThreadProcessId(child, out var process) != 0 && process == provider &&
                GetAncestor(child, 2) == Handle && IsWindowVisible(child);
            return !found;
        }, 0);
        return found && SameWindow;
    }

    internal bool HostsChild(nint child, int provider) => child != 0 && child != Handle &&
        GetWindowThreadProcessId(child, out var process) != 0 && process == provider &&
        GetAncestor(child, 2) == Handle && IsWindowVisible(child) && SameWindow;
    internal bool PointerActive => Alive && (IsTaskbar || IsPointerSurface(GetForegroundWindow()));
    internal bool IsTaskbar { get; private init; }
    internal bool IsWindowsSearch
    {
        get
        {
            if (Area == null || !SameWindow) return false;
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById((int)ProcessId);
                return process.ProcessName is "SearchHost" or "SearchApp" or "SearchUI" or "StartMenuExperienceHost";
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { return false; }
        }
    }
    internal bool IsExplorer
    {
        get
        {
            var name = new StringBuilder(64);
            return GetClassName(Handle, name, name.Capacity) > 0 && name.ToString() == "CabinetWClass";
        }
    }
    internal void Activate() { if (Alive) SetForegroundWindow(Handle); }

    private static bool FrameBounds(nint handle, out Rect bounds) =>
        DwmGetWindowAttribute(handle, 9, out bounds, Marshal.SizeOf<Rect>()) == 0 &&
        bounds.Right > bounds.Left && bounds.Bottom > bounds.Top;

    internal System.Windows.Int32Rect? VisibleFrame => FrameBounds(Handle, out var frame)
        ? new(frame.Left, frame.Top, frame.Right - frame.Left, frame.Bottom - frame.Top) : null;

    internal static WindowTarget? ForegroundIn(CaptureArea area, out bool switching)
    {
        var handle = GetForegroundWindow();
        switching = handle == 0;
        if (handle == 0) return null;
        var thread = GetWindowThreadProcessId(handle, out var process);
        if (thread == 0 || process == 0 || process == Environment.ProcessId) return null;
        var target = new WindowTarget(handle, process, thread, "") { Area = area };
        switching = !target.InFocus;
        return !switching && target.IntersectsArea ? target : null;
    }

    // Start belongs to the shell, even while a different application has keyboard focus.
    // This target is only used for the pointer hit test. It never becomes a keyboard source.
    internal static WindowTarget? TaskbarAt(CaptureArea? area, nint root, int x, int y)
    {
        if (area == null || root == 0 || !area.Contains(new System.Windows.Rect(x, y, 1, 1))) return null;
        var name = new StringBuilder(64);
        if (GetClassName(root, name, name.Capacity) == 0 ||
            name.ToString() is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) return null;
        var thread = GetWindowThreadProcessId(root, out var pid);
        if (thread == 0 || pid == 0 || GetWindowThreadProcessId(GetShellWindow(), out var shell) == 0 ||
            pid != shell || !IsWindowVisible(root)) return null;
        return new(root, pid, thread, "") { Area = area, IsTaskbar = true };
    }

    internal PointerSample? AreaRelease(long elapsed)
    {
        if (Area == null || !InFocus || !GetCursorPos(out var point) || !RecordingBounds(out var bounds) ||
            !Area.Contains(new System.Windows.Rect(point.X, point.Y, 1, 1))) return null;
        var surface = GetAncestor(WindowFromPoint(point), 2);
        if (GetWindowThreadProcessId(surface, out var pid) == 0 || pid == 0 || pid == Environment.ProcessId ||
            GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 || !InFocus) return null;
        return new(elapsed, point.X - bounds.Left, point.Y - bounds.Top, bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top, false, false, (int)GetDpiForWindow(Handle));
    }

    internal bool IntersectsArea => Area is { Bounds: var bounds } && FrameBounds(Handle, out var frame) &&
        frame.Left < bounds.X + bounds.Width && frame.Right > bounds.X &&
        frame.Top < bounds.Y + bounds.Height && frame.Bottom > bounds.Y;

    private bool RecordingBounds(out Rect bounds)
    {
        if (Area == null) return FrameBounds(Handle, out bounds);
        var b = Area.Bounds;
        bounds = new Rect { Left = b.X, Top = b.Y, Right = b.X + b.Width, Bottom = b.Y + b.Height };
        return Area.Display.Current;
    }

    internal bool WholeWindowInArea => Area == null || FrameBounds(Handle, out var frame) &&
        Area.Contains(new System.Windows.Rect(frame.Left, frame.Top, frame.Right - frame.Left, frame.Bottom - frame.Top));

    internal Observation? KeyboardPoint(long elapsed, Gesture type, string? shortcut, System.Windows.Rect? field = null,
        bool contextMenu = false)
    {
        bool Eligible() => contextMenu && type == Gesture.Shortcut && shortcut == "Esc" && Area == null
            ? PointerActive : InFocus;
        if (!Eligible() || !RecordingBounds(out Rect bounds)) return null;
        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;
        int x = width / 2, y = height / 2;
        if (field is { } box)
        {
            if (box.IsEmpty || box.Width < 1 || box.Height < 1 || Area?.Contains(box) == false) return null;
            x = (int)(box.Left + box.Width / 2) - bounds.Left;
            y = (int)(box.Top + box.Height / 2) - bounds.Top;
        }
        var observation = new Observation(elapsed, type, x, y, x, y, width, height, (int)GetDpiForWindow(Handle))
            { Shortcut = shortcut };
        if (type == Gesture.TypeText && field is { } boundsOfField &&
            boundsOfField.Width >= 1 && boundsOfField.Width <= width &&
            boundsOfField.Height >= 1 && boundsOfField.Height <= height)
            observation = observation with { FieldSize = new((int)boundsOfField.Width, (int)boundsOfField.Height) };
        return observation.Valid && Eligible() ? observation : null;
    }

    // Only named tutorial commands are recognized. No keyboard hook, key buffer, or character translation.
    internal string? NavigationCommand(NavigationShortcuts shortcuts, long ms, bool contextMenu = false)
    {
        bool menu = contextMenu && Area == null;
        bool focused = InFocus;
        if (focused || menu && PointerActive)
        {
            var result = shortcuts.Sample(ms, GetAsyncKeyState);
            if (focused && InFocus) return result;
            if (menu && PointerActive) return result == "Esc" ? result : null;
        }
        shortcuts.Reset();
        return null;
    }

    // An Explorer menu may have its own HWND. Admit a popup only when Windows gives it
    // an explicit owner chain back to the selected window in the same process.
    internal bool IsPointerSurface(nint root)
    {
        const uint owner = 4;
        for (int depth = 0; depth < 8 && root != 0; depth++, root = GetWindow(root, owner))
        {
            if (root == Handle) return SameWindow;
            if (GetWindowThreadProcessId(root, out uint pid) == 0 || pid != ProcessId) return false;
        }
        return false;
    }

    internal nint PointerSurfaceAt(System.Windows.Point point)
    {
        if (!PointerActive) return 0;
        var surface = GetAncestor(WindowFromPoint(new Point { X = (int)point.X, Y = (int)point.Y }), 2);
        return IsPointerSurface(surface) ? surface : 0;
    }

    internal nint[] OwnedPointerSurfaces()
    {
        var popups = new List<nint>();
        EnumWindows((window, _) =>
        {
            if (window != Handle && IsWindowVisible(window) && IsPointerSurface(window))
                popups.Add(window);
            return popups.Count < 3;
        }, 0);
        return [.. popups];
    }

    internal PointerSample? Read(long elapsed, out System.Windows.Point screen, out WindowTarget pointerOwner)
    {
        screen = default;
        pointerOwner = this;
        const uint root = 2;
        if (!PointerActive || !GetCursorPos(out var point) ||
            !RecordingBounds(out Rect bounds)) return null;
        var surface = GetAncestor(WindowFromPoint(point), root);
        if (!IsPointerSurface(surface))
        {
            if (TaskbarAt(Area, surface, point.X, point.Y) is not { } taskbar) return null;
            pointerOwner = taskbar;
        }
        int x = point.X - bounds.Left, y = point.Y - bounds.Top;
        var sample = new PointerSample(elapsed, x, y, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top,
            false, false, (int)GetDpiForWindow(Handle));
        if (!sample.Eligible || !PointerActive) return null;
        // Query the two physical mouse buttons only, after the foreground and hit tests pass.
        var result = sample with { Left = GetAsyncKeyState(1) < 0, Right = GetAsyncKeyState(2) < 0 };
        if (!PointerActive || !GetCursorPos(out var end) || !pointerOwner.IsPointerSurface(GetAncestor(WindowFromPoint(end), root)) ||
            end.X < bounds.Left || end.X >= bounds.Right || end.Y < bounds.Top || end.Y >= bounds.Bottom) return null;
        screen = new System.Windows.Point(point.X, point.Y);
        return result;
    }
}
