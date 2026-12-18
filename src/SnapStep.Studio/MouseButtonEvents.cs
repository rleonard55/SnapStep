using System.Runtime.InteropServices;
using System.Windows.Interop;
using SnapStep.Core;

namespace SnapStep.Studio;

// The keyboard path reads only the device category from the header. It never
// requests a keyboard payload, translates a key or stores device identifiers.
internal sealed class MouseButtonEvents : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Device
    {
        public ushort Page, Usage;
        public uint Flags;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public uint Type, Size;
        public nint Device, Parameter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MousePacket
    {
        public Header Header;
        public uint FlagsAndPadding;
        public ushort Buttons, Data;
        public uint RawButtons;
        public int X, Y;
        public uint Extra;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterRawInputDevices(in Device device, uint count, uint size);
    [DllImport("user32.dll", EntryPoint = "GetRawInputData")]
    private static extern uint GetHeader(nint input, uint command, out Header header, ref uint size, uint headerSize);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(nint input, uint command, out MousePacket data,
        ref uint size, uint headerSize);
    [DllImport("user32.dll")] private static extern int GetMessageTime();

    private readonly HwndSource source;
    private readonly Action<int, Gesture?> sample;
    private readonly Action? wakeText;
    private bool keyboard;
    private int started;
    private bool listening;

    internal MouseButtonEvents(HwndSource source, Action<int, Gesture?> sample, Action? wakeText)
    {
        this.source = source;
        this.sample = sample;
        this.wakeText = wakeText;
    }

    private static bool Register(nint handle, ushort usage = 2) =>
        RegisterRawInputDevices(new Device { Page = 1, Usage = usage, Flags = handle == 0 ? 1u : 0x100u, Target = handle },
            1, (uint)Marshal.SizeOf<Device>());

    internal bool Start()
    {
        if (listening) return true;
        if (source.IsDisposed || !Register(source.Handle)) return false;
        keyboard = wakeText != null && Register(source.Handle, 6);
        started = Environment.TickCount;
        source.AddHook(Receive);
        listening = true;
        return true;
    }

    private nint Receive(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (!listening || message != 0x00ff) return 0; // WM_INPUT
        uint headerSize = (uint)Marshal.SizeOf<Header>(), size = headerSize;
        if (GetHeader(lParam, 0x10000005, out var header, ref size, headerSize) != headerSize) return 0;
        if (header.Type == 1)
        {
            int at = GetMessageTime();
            if (keyboard && unchecked(at - started) >= 0 && unchecked(Environment.TickCount - at) is >= 0 and <= 100)
                wakeText?.Invoke();
            return 0;
        }
        if (header.Type != 0) return 0;
        size = (uint)Marshal.SizeOf<MousePacket>();
        if (GetRawInputData(lParam, 0x10000003, out var packet, ref size, (uint)Marshal.SizeOf<Header>()) !=
            Marshal.SizeOf<MousePacket>() || packet.Header.Type != 0) return 0;
        int flags = packet.Buttons & 15;
        int time = GetMessageTime();
        Gesture? wheel = Wheel(packet.Buttons, unchecked((short)packet.Data));
        if ((flags is 1 or 2 or 4 or 8 || wheel != null) && unchecked(time - started) >= 0 &&
            unchecked(Environment.TickCount - time) is >= 0 and <= 80)
            sample(flags, wheel);
        return 0; // Let the window process the original message normally.
    }

    internal static Gesture? Wheel(ushort flags, short delta) => delta == 0 ? null : flags switch
    {
        0x0400 => delta > 0 ? Gesture.ScrollUp : Gesture.ScrollDown,
        0x0800 => delta > 0 ? Gesture.ScrollRight : Gesture.ScrollLeft,
        _ => null
    };

    internal static PointerSample Apply(PointerSample point, int flags) => flags switch
    {
        1 => point with { Left = true }, 2 => point with { Left = false },
        4 => point with { Right = true }, 8 => point with { Right = false },
        _ => point
    };

    public void Dispose()
    {
        if (!listening) return;
        listening = false;
        source.RemoveHook(Receive);
        if (keyboard) Register(0, 6);
        keyboard = false;
        Register(0);
    }
}
