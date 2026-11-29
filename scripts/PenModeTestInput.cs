using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

// Desktop-only test fixture. POINTER_TYPE_INFO contains a union and is 152 bytes on x64.
public static class PenModeTestInput
{
    [StructLayout(LayoutKind.Explicit, Size = 152)]
    private struct PenPacket
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public uint PointerType;
        [FieldOffset(12)] public uint Id;
        [FieldOffset(20)] public uint Flags;
        [FieldOffset(40)] public int X;
        [FieldOffset(44)] public int Y;
        [FieldOffset(108)] public uint PenMask;
        [FieldOffset(112)] public uint Pressure;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct MouseOrKeyInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public int MouseX;
        [FieldOffset(12)] public int MouseY;
        [FieldOffset(8)] public ushort VirtualKey;
        [FieldOffset(12)] public uint KeyFlags;
        [FieldOffset(20)] public uint MouseFlags;
    }

    [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32")] public static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32")] public static extern void SwitchToThisWindow(IntPtr window, bool altTab);
    [DllImport("user32")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] private static extern IntPtr WindowFromPoint(long point);
    [DllImport("user32")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32", SetLastError = true)] private static extern uint SendInput(uint count, MouseOrKeyInput[] input, int size);
    [DllImport("user32")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32", SetLastError = true)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr window, uint msg, UIntPtr wp, IntPtr lp,
        uint flags, uint timeout, out IntPtr result);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
    [DllImport("user32", SetLastError = true)]
    private static extern IntPtr CreateSyntheticPointerDevice(uint type, uint count, uint feedback);
    [DllImport("user32", SetLastError = true)]
    private static extern bool InjectSyntheticPointerInput(IntPtr device, ref PenPacket packet, uint count);
    [DllImport("user32")] private static extern void DestroySyntheticPointerDevice(IntPtr device);

    public static IntPtr FindNativeSurface(IntPtr owner, string title = "InkStone Pen Surface")
    {
        IntPtr window = IntPtr.Zero;
        while ((window = FindWindowEx(IntPtr.Zero, window, "Static", title)) != IntPtr.Zero)
            if (GetWindow(window, 4 /* GW_OWNER */) == owner) return window;
        return IntPtr.Zero;
    }

    public static int HitTest(IntPtr surface, int x, int y)
    {
        var coordinates = new IntPtr((y << 16) | (x & 0xffff));
        if (SendMessageTimeoutW(surface, 0x84, UIntPtr.Zero, coordinates, 2, 2000, out IntPtr result) == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return result.ToInt32();
    }

    public static void MouseClick(IntPtr owner, int x, int y)
    {
        var hit = WindowFromPoint(((long)y << 32) | (uint)x);
        if (GetForegroundWindow() != owner || GetAncestor(hit, 3) != GetAncestor(owner, 3))
            throw new InvalidOperationException("The test control must be visible and in the foreground.");
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77);
        int width = GetSystemMetrics(78), height = GetSystemMetrics(79);
        Send(new MouseOrKeyInput
        {
            MouseX = (int)((x - left + 0.5) * 65536 / width),
            MouseY = (int)((y - top + 0.5) * 65536 / height),
            MouseFlags = 0xc001, // MOVE | ABSOLUTE | VIRTUALDESK
        });
        Thread.Sleep(60);
        Send(new MouseOrKeyInput { MouseFlags = 0x2 });
        Thread.Sleep(60);
        Send(new MouseOrKeyInput { MouseFlags = 0x4 });
    }

    public static void UndoShortcut(IntPtr owner)
    {
        if (GetForegroundWindow() != owner) throw new InvalidOperationException("The test window must be in the foreground.");
        Send(new MouseOrKeyInput { Type = 1, VirtualKey = 0x11 }, new MouseOrKeyInput { Type = 1, VirtualKey = 0x5a },
            new MouseOrKeyInput { Type = 1, VirtualKey = 0x5a, KeyFlags = 2 }, new MouseOrKeyInput { Type = 1, VirtualKey = 0x11, KeyFlags = 2 });
    }

    public static void PressKey(IntPtr owner, ushort key)
    {
        if (GetForegroundWindow() != owner) throw new InvalidOperationException("The test window must be in the foreground.");
        Send(new MouseOrKeyInput { Type = 1, VirtualKey = key },
            new MouseOrKeyInput { Type = 1, VirtualKey = key, KeyFlags = 2 });
    }

    private static void Send(params MouseOrKeyInput[] input)
    {
        if (SendInput((uint)input.Length, input, Marshal.SizeOf<MouseOrKeyInput>()) != input.Length)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    public static void Stroke(IntPtr owner, int x, int y, int dx = 32, int dy = 0, ushort interruptKey = 0)
    {
        var device = CreateSyntheticPointerDevice(3 /* PT_PEN */, 1, 3 /* no feedback */);
        if (device == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateSyntheticPointerDevice failed");
        try
        {
            // Direct contact without a preceding hover. Keep all samples on the test window.
            for (int i = 0; i <= 9; i++)
            {
                int px = x + dx * Math.Min(i, 8) / 8;
                int py = y + dy * Math.Min(i, 8) / 8;
                var hit = WindowFromPoint(((long)py << 32) | (uint)px);
                if (GetForegroundWindow() != owner || GetAncestor(hit, 3 /* GA_ROOTOWNER */) != GetAncestor(owner, 3))
                    throw new InvalidOperationException("The test canvas must be visible and in the foreground.");
                var packet = new PenPacket {
                    Type = 3, PointerType = 3, Id = 1, X = px, Y = py, PenMask = 1,
                    Flags = i == 0 ? 0x10016u : i == 9 ? 0x40000u : 0x20016u,
                    Pressure = i == 9 ? 0u : 800u
                };
                if (!InjectSyntheticPointerInput(device, ref packet, 1))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), $"InjectSyntheticPointerInput failed at sample {i}");
                Thread.Sleep(15);
                if (i == 3 && interruptKey != 0) PressKey(owner, interruptKey);
            }
        }
        finally { DestroySyntheticPointerDevice(device); }
    }
}
