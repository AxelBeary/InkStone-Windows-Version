using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using InkStone.App.Shortcuts;
using InkStone.App.Shortcuts.Win32;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace InkStone.App.Controls.Input;

// Windows chooses a target at contact and implicitly captures the rest of the stroke.
// Keep the target in place between strokes, including when the pen leaves proximity.
internal sealed partial class NativePenSurface : IDisposable
{
    private readonly CanvasControl.InputTarget _target;
    private readonly Action<NativePenSurface, string> _onFailure;
    private readonly FrameworkElement _toolbar;
    private readonly AppWindow _appWindow;
    private readonly nint _owner;
    private readonly SubclassProcedure _procedure;
    private readonly AltGrFilter _altGrFilter = new();
    private WintabPenBridge? _wintab;
    private nint _window;
    internal bool OwnsWindow(nint target) => _window != 0 && _window == target;
    private RectInt? _bounds;
    private RectInt? _toolbarHole;
    private uint? _contact;
    private double _scale;
    private Point _origin;
    private bool _failed;

    private const uint PointerUpdate = 0x245, PointerDown = 0x246, PointerUp = 0x247,
        PointerEnter = 0x249, PointerLeave = 0x24a, CaptureChanged = 0x24c;
    private readonly record struct RectInt(int X, int Y, int Width, int Height);

    internal NativePenSurface(CanvasControl.InputTarget target, Window owner, FrameworkElement toolbar,
        Action<NativePenSurface, string> onFailure)
    {
        _target = target;
        _onFailure = onFailure;
        _toolbar = toolbar;
        _appWindow = owner.AppWindow;
        _owner = WinRT.Interop.WindowNative.GetWindowHandle(owner);
        _procedure = WindowMessage;
        // NOACTIVATE | NOREDIRECTIONBITMAP | TOOLWINDOW, POPUP | SS_NOTIFY.
        // A window without a redirection surface can receive input without
        // blending even a single level of color over the artwork beneath it.
        _window = CreateWindowExW(0x08200080, "STATIC", "InkStone Pen Surface",
            0x80000100, 0, 0, 0, 0, _owner, 0, 0, 0);
        if (_window == 0 || !SetWindowSubclass(_window, _procedure, 1, 0))
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            Dispose();
            throw error;
        }
        _wintab = WintabPenBridge.TryCreate(_window, ScreenToDip, DeliverWintabPacket);
        _target.Surface.LayoutUpdated += LayoutChanged;
        _appWindow.Changed += WindowChanged;
    }

    private Point ScreenToDip(int screenX, int screenY) =>
        _scale > 0 ? new Point((screenX - _origin.X) / _scale, (screenY - _origin.Y) / _scale) : default;

    private void DeliverWintabPacket(PenEvent kind, CanvasPoint point)
    {
        if (!_bounds.HasValue) return;
        if (kind == PenEvent.Pressed)
        {
            if (_touches.Count != 0) _ignoreTouchUntilLift = true;
            CancelTouchStroke();
            _contact = point.PointerId;
        }
        _target.Deliver(kind, new CanvasPointerEvent(point, CurrentFilteredModifiers(), []));
        if ((kind is PenEvent.Released or PenEvent.Canceled) && _contact == point.PointerId)
            _contact = null;
    }

    private void LayoutChanged(object? sender, object args) => UpdateBounds();
    private void WindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange || args.DidVisibilityChange)
            UpdateBounds();
    }

    internal void Hide()
    {
        _contact = null;
        _wintab?.ResetState(emitCancel: false);
        _altGrFilter.Reset();
        ResetTouch();
        if (_bounds != null && _window != 0) ShowWindow(_window, 0);
        _bounds = null;
    }

    internal void UpdateBounds()
    {
        if (_window == 0 || _failed) return;
        try { PositionWindow(); }
        catch (Exception ex) { ReportFailure(ex); }
    }

    private void PositionWindow()
    {
        var panel = _target.Surface;
        if (!_target.CanReceive || panel.XamlRoot is not { } root ||
            !root.IsHostVisible || panel.ActualWidth < 1 || panel.ActualHeight < 1 ||
            VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.IsLightDismissEnabled || p.Child is ContentDialog))
        {
            if (_contact.HasValue || _touches.Count != 0) _target.CancelGesture();
            Hide();
            return;
        }
        Pixel screen = default;
        if (!ClientToScreen(_owner, ref screen)) { Hide(); return; }
        _scale = root.RasterizationScale;
        var bounds = panel.TransformToVisual(null).TransformBounds(new Rect(0, 0, panel.ActualWidth, panel.ActualHeight));
        _origin = new Point(screen.X + bounds.X * _scale, screen.Y + bounds.Y * _scale);
        int x = (int)Math.Floor(_origin.X), y = (int)Math.Floor(_origin.Y);
        var next = new RectInt(x, y, (int)Math.Ceiling(_origin.X + bounds.Width * _scale) - x,
            (int)Math.Ceiling(_origin.Y + bounds.Height * _scale) - y);

        RectInt? hole = null;
        if (_toolbar.Visibility == Visibility.Visible && _toolbar.IsLoaded && _toolbar.ActualWidth > 0)
        {
            var bar = _toolbar.TransformToVisual(null).TransformBounds(new Rect(0, 0, _toolbar.ActualWidth, _toolbar.ActualHeight));
            int left = (int)Math.Floor(screen.X + bar.Left * _scale) - x;
            int top = (int)Math.Floor(screen.Y + bar.Top * _scale) - y;
            hole = new RectInt(left, top, (int)Math.Ceiling(screen.X + bar.Right * _scale) - x - left,
                (int)Math.Ceiling(screen.Y + bar.Bottom * _scale) - y - top);
        }
        if (_bounds == next && _toolbarHole == hole) return;
        if (_bounds?.Width != next.Width || _bounds?.Height != next.Height || _toolbarHole != hole)
            SetHitRegion(next, hole);
        bool alreadyVisible = _bounds.HasValue;
        _bounds = next;
        _toolbarHole = hole;
        // Preserve the ordering of floating panels once the surface is visible.
        if (!SetWindowPos(_window, 0, x, y, next.Width, next.Height, 0x50u | (alreadyVisible ? 4u : 0u)))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private void SetHitRegion(RectInt bounds, RectInt? hole)
    {
        nint region = CreateRectRgn(0, 0, bounds.Width, bounds.Height);
        if (region == 0) throw new Win32Exception();
        try
        {
            if (hole is { } h)
            {
                nint cut = CreateRectRgn(h.X, h.Y, h.X + h.Width, h.Y + h.Height);
                if (cut == 0) throw new Win32Exception();
                try { if (CombineRgn(region, region, cut, 4 /* RGN_DIFF */) == 0) throw new Win32Exception(); }
                finally { DeleteObject(cut); }
            }
            if (SetWindowRgn(_window, region, false) == 0) throw new Win32Exception();
            region = 0; // The window now owns this region.
        }
        finally { if (region != 0) DeleteObject(region); }
    }

    private nint WindowMessage(nint window, uint message, nuint wp, nint lp, nuint subclass, nuint data)
    {
        try { return ProcessMessage(window, message, wp, lp); }
        catch (Exception ex)
        {
            ReportFailure(ex);
            return 0;
        }
    }

    private void ReportFailure(Exception error)
    {
        if (_failed) return;
        _failed = true;
        _target.Surface.DispatcherQueue.TryEnqueue(() => _onFailure(this, error.Message));
    }

    private nint ProcessMessage(nint window, uint message, nuint wp, nint lp)
    {
        if (message == 0x21) return 3; // WM_MOUSEACTIVATE / MA_NOACTIVATE
        if (message == 0x2cc) return 1; // WM_TABLET_QUERYSYSTEMGESTURESTATUS / TABLET_DISABLE_PRESSANDHOLD
        if (_wintab is not null && _wintab.TryProcessMessage(message, wp, lp)) return 0;
        if (message == 0x84) // WM_NCHITTEST
        {
            // The system also hit-tests an incoming pen with IMDT_UNAVAILABLE.
            // Passing that query through would send a first contact back to WinUI.
            if (GetCurrentInputMessageSource(out var source) && source.Device is 2 or 4 or 16)
                return -1; // Mouse, touch, touchpad.
            return _bounds.HasValue ? 1 : -1;
        }
        if (message == 0x20 && _target.SuppressSystemCursor) { SetCursor(0); return 1; }
        if (message is 0x20a or 0x20e or 0x24e or 0x24f && _bounds.HasValue)
        {
            // Wheel scrolling targets the window under the mouse on systems with
            // inactive-window scrolling. Handle it here even when the owner has focus.
            int x = (short)(lp.ToInt64() & 0xffff), y = (short)((lp.ToInt64() >> 16) & 0xffff);
            var position = new Point((x - _origin.X) / _scale, (y - _origin.Y) / _scale);
            int delta = (short)((wp >> 16) & 0xffff);
            if (_target.ApplyWheel(position, delta, message is 0x20e or 0x24f)) return 0;
        }
        uint id = (uint)(wp & 0xffff);
        if (message == CaptureChanged && _contact == id)
        {
            _contact = null;
            _wintab?.ResetState(emitCancel: false);
            if (_target.ActivePointerId == id) _target.CancelGesture();
            return 0;
        }
        if (message == CaptureChanged && EndTouch(id, canceled: true)) return 0;
        if (message is PointerDown or PointerUp or PointerUpdate or PointerEnter or PointerLeave && _bounds.HasValue)
        {
            if (GetPointerPenInfo(id, out var pen))
            {
                // GUARD-2: Suppress duplicate WM_POINTER pen frames while an active Wintab
                // driver is delivering WT_PACKET frames in the current proximity session.
                if (_wintab?.IsActiveStream == true) return 0;
                Receive(message, pen);
                return 0;
            }
            if (GetPointerInfo(id, out var pointer) && pointer.Type == 2 /* PT_TOUCH */)
            {
                ReceiveTouch(message, pointer);
                return 0;
            }
        }
        return DefSubclassProc(window, message, wp, lp);
    }

    private unsafe void Receive(uint message, PenInfo pen)
    {
        var point = ToCanvasPoint(pen);
        PenEvent kind = message switch
        {
            PointerDown => PenEvent.Pressed, PointerUp => PenEvent.Released,
            PointerEnter => PenEvent.Entered, PointerLeave => PenEvent.Exited, _ => PenEvent.Moved,
        };
        if (point.IsCanceled) kind = PenEvent.Canceled;
        if (kind == PenEvent.Pressed)
        {
            if (_touches.Count != 0) _ignoreTouchUntilLift = true;
            CancelTouchStroke();
            _contact = point.PointerId;
        }
        CanvasPoint[] history = [];
        if (pen.Pointer.History > 1 && (point.IsInContact || kind == PenEvent.Released))
        {
            uint count = Math.Min(4096u, pen.Pointer.History);
            var native = new PenInfo[count];
            fixed (PenInfo* buffer = native)
            {
                if (GetPointerPenInfoHistory(point.PointerId, ref count, buffer) && count <= native.Length)
                {
                    history = new CanvasPoint[count];
                    for (int i = 0; i < history.Length; i++) history[i] = ToCanvasPoint(native[i]);
                }
            }
        }
        _target.Deliver(kind, new CanvasPointerEvent(point, Modifiers(pen.Pointer.KeyStates), history));
        if ((kind is PenEvent.Released or PenEvent.Canceled) && _contact == point.PointerId) _contact = null;
    }

    private CanvasPoint ToCanvasPoint(PenInfo pen)
    {
        var p = pen.Pointer;
        ulong us = p.Counter == 0 ? (ulong)p.Time * 1000 : (ulong)(p.Counter * (1_000_000d / Stopwatch.Frequency));
        bool isLeft = (p.Flags & 0x10) != 0;
        bool isRight = (p.Flags & 0x20) != 0;
        bool isMiddle = (p.Flags & 0x40) != 0;
        bool isBarrel = (pen.Flags & 0x1) != 0;
        bool isInverted = (pen.Flags & 0x2) != 0;
        bool isEraser = (pen.Flags & 0x6) != 0; // PEN_FLAG_INVERTED | PEN_FLAG_ERASER
        return new CanvasPoint(Position(p), p.Id, p.Frame, us, PointerDeviceType.Pen,
            (p.Flags & 4) != 0, (p.Flags & 2) != 0, (p.Flags & 0x8000) != 0, isLeft, isMiddle,
            isEraser, (pen.Mask & 1) != 0 ? pen.Pressure / 1024f : 0.5f,
            (pen.Mask & 4) != 0 ? pen.TiltX : 0, (pen.Mask & 8) != 0 ? pen.TiltY : 0,
            (pen.Mask & 2) != 0 ? pen.Rotation : 0,
            isRight, isBarrel, isInverted);
    }

    private Point Position(PointerInfo p) =>
        new((p.Location.X - _origin.X) / _scale, (p.Location.Y - _origin.Y) / _scale);

    private VirtualKeyModifiers CurrentFilteredModifiers()
    {
        var snap = Win32KeyboardLayout.ReadPhysicalModifierSnapshot();
        var filtered = _altGrFilter.SyncModifierSnapshot(
            snap.LeftCtrl, snap.RightCtrl, snap.LeftAlt, snap.RightAlt,
            snap.LeftShift, snap.RightShift, snap.LeftWin, snap.RightWin,
            Win32KeyboardLayout.CurrentLayoutHasAltGr());
        var modifiers = VirtualKeyModifiers.None;
        if (filtered.HasFlag(WinModifiers.Shift)) modifiers |= VirtualKeyModifiers.Shift;
        if (filtered.HasFlag(WinModifiers.Control)) modifiers |= VirtualKeyModifiers.Control;
        if (filtered.HasFlag(WinModifiers.Alt)) modifiers |= VirtualKeyModifiers.Menu;
        return modifiers;
    }

    private VirtualKeyModifiers Modifiers(uint keyStates)
    {
        // Filter synthetic ISO AltGr (LeftCtrl + RightAlt) consistently in Compatibility Mode too.
        var filtered = CurrentFilteredModifiers();
        if ((keyStates & 4) != 0) filtered |= VirtualKeyModifiers.Shift;
        return filtered;
    }

    public void Dispose()
    {
        _target.Surface.LayoutUpdated -= LayoutChanged;
        _appWindow.Changed -= WindowChanged;
        _wintab?.Dispose();
        _wintab = null;
        if (_window == 0) return;
        RemoveWindowSubclass(_window, _procedure, 1);
        DestroyWindow(_window);
        _window = 0;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Pixel { internal int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MessageSource { internal uint Device, Origin; }
    [StructLayout(LayoutKind.Sequential)] private struct PointerInfo
    {
        internal uint Type, Id, Frame, Flags;
        internal nint Device, Target;
        internal Pixel Location, Himetric, Raw, RawHimetric;
        internal uint Time, History;
        internal int InputData;
        internal uint KeyStates;
        internal ulong Counter;
        internal uint ButtonChange;
    }
    [StructLayout(LayoutKind.Sequential)] private struct PenInfo
    {
        internal PointerInfo Pointer;
        internal uint Flags, Mask, Pressure, Rotation;
        internal int TiltX, TiltY;
    }
    private delegate nint SubclassProcedure(nint window, uint message, nuint wp, nint lp, nuint subclass, nuint data);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, nint owner, nint menu, nint module, nint param);
    [DllImport("comctl32")] private static extern bool SetWindowSubclass(nint window, SubclassProcedure procedure, nuint id, nuint data);
    [DllImport("comctl32")] private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure procedure, nuint id);
    [DllImport("comctl32")] private static extern nint DefSubclassProc(nint window, uint msg, nuint wp, nint lp);
    [DllImport("user32")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32")] private static extern bool ShowWindow(nint window, int cmd);
    [DllImport("user32", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] private static extern bool ClientToScreen(nint window, ref Pixel point);
    [DllImport("user32")] private static extern bool GetCurrentInputMessageSource(out MessageSource source);
    [DllImport("user32")] private static extern bool GetPointerPenInfo(uint id, out PenInfo info);
    [DllImport("user32")] private static extern bool GetPointerInfo(uint id, out PointerInfo info);
    [DllImport("user32")] private static extern unsafe bool GetPointerPenInfoHistory(uint id, ref uint count, PenInfo* buffer);
    [DllImport("user32")] private static extern nint SetCursor(nint cursor);
    [DllImport("gdi32")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32")] private static extern int CombineRgn(nint dest, nint src, nint other, int mode);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint obj);
    [DllImport("user32")] private static extern int SetWindowRgn(nint window, nint region, bool redraw);
}
