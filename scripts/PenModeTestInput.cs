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

    [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32")] public static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32")] public static extern void SwitchToThisWindow(IntPtr window, bool altTab);
    [DllImport("user32")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] private static extern IntPtr WindowFromPoint(long point);
    [DllImport("user32")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
    [DllImport("user32", SetLastError = true)]
    private static extern IntPtr CreateSyntheticPointerDevice(uint type, uint count, uint feedback);
    [DllImport("user32", SetLastError = true)]
    private static extern bool InjectSyntheticPointerInput(IntPtr device, ref PenPacket packet, uint count);
    [DllImport("user32")] private static extern void DestroySyntheticPointerDevice(IntPtr device);

    public static IntPtr FindNativeSurface(IntPtr owner)
    {
        IntPtr window = IntPtr.Zero;
        while ((window = FindWindowEx(IntPtr.Zero, window, "Static", "InkStone Pen Surface")) != IntPtr.Zero)
            if (GetWindow(window, 4 /* GW_OWNER */) == owner) return window;
        return IntPtr.Zero;
    }

    public static void Stroke(IntPtr owner, int x, int y)
    {
        var device = CreateSyntheticPointerDevice(3 /* PT_PEN */, 1, 3 /* no feedback */);
        if (device == IntPtr.Zero) throw new Win32Exception();
        try
        {
            // Direct contact without a preceding hover. Keep all samples on the test window.
            for (int i = 0; i <= 9; i++)
            {
                int px = x + 4 * Math.Min(i, 8);
                var hit = WindowFromPoint(((long)y << 32) | (uint)px);
                if (GetForegroundWindow() != owner || GetAncestor(hit, 3 /* GA_ROOTOWNER */) != owner)
                    throw new InvalidOperationException("The test canvas must be visible and in the foreground.");
                var packet = new PenPacket {
                    Type = 3, PointerType = 3, Id = 1, X = px, Y = y, PenMask = 1,
                    Flags = i == 0 ? 0x10016u : i == 9 ? 0x40000u : 0x20016u,
                    Pressure = i == 9 ? 0u : 800u
                };
                if (!InjectSyntheticPointerInput(device, ref packet, 1)) throw new Win32Exception();
                Thread.Sleep(15);
            }
        }
        finally { DestroySyntheticPointerDevice(device); }
    }
}
