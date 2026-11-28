using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace InkStone.App.Controls.Input;

// A compatibility window over the editor chrome. Unsupported targets and devices
// that Windows identifies during hit testing fall through to their regular windows.
internal sealed class NativeUiPenSurface : IDisposable
{
    internal const string WindowTitle = "InkStone UI Pen Surface";

    private readonly FrameworkElement _coverage;
    private readonly NativeUiPenActions _actions;
    private readonly AppWindow _appWindow;
    private readonly nint _owner;
    private readonly SubclassProcedure _procedure;
    private readonly Action<string> _onFailure;
    private readonly Func<bool>? _isEnabled;
    private nint _window;
    private Rect? _bounds;
    private Pixel _clientOrigin;
    private double _scale;
    private uint? _contact;
    private NativeUiPenActions.Gesture? _gesture;
    private bool _failed;

    internal NativeUiPenSurface(Window owner, FrameworkElement coverage, NativeUiPenBindings bindings,
        Action<string> onFailure, Func<bool>? isEnabled = null, MenuBar? menuBar = null)
    {
        _coverage = coverage;
        _actions = new NativeUiPenActions((FrameworkElement)owner.Content, bindings, menuBar);
        _appWindow = owner.AppWindow;
        _owner = WinRT.Interop.WindowNative.GetWindowHandle(owner);
        _procedure = WindowMessage;
        _onFailure = onFailure;
        _isEnabled = isEnabled;
        // WS_EX_NOACTIVATE | WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW; WS_POPUP | SS_NOTIFY.
        _window = CreateWindowExW(0x08200080, "STATIC", WindowTitle, 0x80000100,
            0, 0, 0, 0, _owner, 0, 0, 0);
        if (_window == 0 || !SetWindowSubclass(_window, _procedure, 1, 0))
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            Dispose();
            throw error;
        }
        _coverage.LayoutUpdated += LayoutChanged;
        _appWindow.Changed += WindowChanged;
        try { UpdateBounds(); }
        catch { Dispose(); throw; }
    }

    private void LayoutChanged(object? sender, object args) => RefreshBounds();

    private void WindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidSizeChange || args.DidVisibilityChange || args.DidPresenterChange)
            RefreshBounds();
    }

    private void RefreshBounds()
    {
        try { UpdateBounds(); }
        catch (Exception ex) { ReportFailure(ex); }
    }

    private void UpdateBounds()
    {
        if (_window == 0 || _failed) return;
        Pixel origin = default;
        if (_isEnabled?.Invoke() == false || !_coverage.IsLoaded || _coverage.Visibility != Visibility.Visible ||
            _coverage.XamlRoot is not { IsHostVisible: true } root || IsIconic(_owner) ||
            _coverage.ActualWidth < 1 || _coverage.ActualHeight < 1 || !ClientToScreen(_owner, ref origin))
        {
            EndContact(null);
            if (_bounds.HasValue) ShowWindow(_window, 0);
            _bounds = null;
            return;
        }

        _clientOrigin = origin;
        _scale = root.RasterizationScale;
        var area = _coverage.TransformToVisual(null).TransformBounds(new Rect(0, 0, _coverage.ActualWidth, _coverage.ActualHeight));
        int left = (int)Math.Floor(origin.X + area.Left * _scale);
        int top = (int)Math.Floor(origin.Y + area.Top * _scale);
        int width = (int)Math.Ceiling(origin.X + area.Right * _scale) - left;
        int height = (int)Math.Ceiling(origin.Y + area.Bottom * _scale) - top;
        var bounds = new Rect(left, top, width, height);
        if (bounds == _bounds) return;
        bool visible = _bounds.HasValue;
        _bounds = bounds;
        if (!SetWindowPos(_window, 0, left, top, width, height, 0x50u | (visible ? 4u : 0u)))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private nint WindowMessage(nint window, uint message, nuint wp, nint lp, nuint subclass, nuint data)
    {
        try
        {
            if (message == 0x84) // WM_NCHITTEST
            {
                // Windows may report an unavailable device while hit-testing a first pen contact.
                if (_failed || !_bounds.HasValue ||
                    (GetCurrentInputMessageSource(out var source) && source.Device is 2 or 4 or 16)) return -1;
                if (_contact.HasValue) return 1;
                return _actions.Find(HostPoint(lp)) is null ? -1 : 1;
            }
            if (message == 0x21) return 3; // WM_MOUSEACTIVATE / MA_NOACTIVATE
            if (message == 0x2cc) return 1; // Suppress the tablet press-and-hold gesture on this HWND.
            if (!_failed && _bounds.HasValue && message is 0x20a or 0x20e or 0x24e or 0x24f &&
                _actions.Scroll(HostPoint(lp), (short)(wp >> 16), message is 0x20e or 0x24f)) return 0;
            uint id = (uint)(wp & 0xffff);
            uint device = 0;
            if (message == 0x24c && _contact == id) // WM_POINTERCAPTURECHANGED
            {
                EndContact(null);
                return 0;
            }
            // WM_NCHITTEST can be sent without a device type, even for a mouse
            // contact. When Windows selects this HWND, handle the original mouse
            // pointer here so its subsequent button message cannot be lost.
            if (!_failed && message is 0x245 or 0x246 or 0x247 or 0x249 or 0x24a &&
                (_contact == id || (GetPointerType(id, out device) && device is 3 /* PT_PEN */ or 4 /* PT_MOUSE */)))
            {
                if (((wp >> 16) & 0x8000) != 0) // POINTER_MESSAGE_FLAG_CANCELED
                {
                    if (_contact == id) EndContact(null);
                    return 0;
                }

                Point point = HostPoint(lp);
                switch (message)
                {
                    case 0x246: // WM_POINTERDOWN
                        if (_contact.HasValue) break;
                        if (device == 4 && ((wp >> 16) & 0x30) == 0) break; // Left or right mouse button.
                        var target = _actions.Find(point);
                        if (target is null) break;
                        if (GetForegroundWindow() != _owner) SetForegroundWindow(_owner);
                        _contact = id;
                        _gesture = _actions.Begin(target, point, ((wp >> 16) & 0x20) != 0, allowPan: device == 3);
                        break;
                    case 0x245 when _contact == id: // WM_POINTERUPDATE
                        _gesture?.Move?.Invoke(point);
                        break;
                    case 0x247 when _contact == id: // WM_POINTERUP
                        EndContact(point);
                        break;
                }
                return 0;
            }
        }
        catch (Exception ex)
        {
            ReportFailure(ex);
            return message == 0x84 ? -1 : 0;
        }
        return DefSubclassProc(window, message, wp, lp);
    }

    private Point HostPoint(nint lp) => new(
        ((short)(lp.ToInt64() & 0xffff) - _clientOrigin.X) / _scale,
        ((short)((lp.ToInt64() >> 16) & 0xffff) - _clientOrigin.Y) / _scale);

    private void EndContact(Point? point)
    {
        var gesture = _gesture;
        _gesture = null;
        _contact = null;
        gesture?.End(point);
    }

    private void ReportFailure(Exception ex)
    {
        if (_failed) return;
        _failed = true;
        _coverage.DispatcherQueue.TryEnqueue(() => { if (_window != 0) _onFailure(ex.Message); });
    }

    public void Dispose()
    {
        _coverage.LayoutUpdated -= LayoutChanged;
        _appWindow.Changed -= WindowChanged;
        if (_window == 0) return;
        var window = _window;
        _window = 0;
        RemoveWindowSubclass(window, _procedure, 1);
        DestroyWindow(window);
        EndContact(null);
    }

    [StructLayout(LayoutKind.Sequential)] private struct Pixel { internal int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MessageSource { internal uint Device, Origin; }
    private delegate nint SubclassProcedure(nint window, uint msg, nuint wp, nint lp, nuint id, nuint data);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, nint owner, nint menu, nint module, nint param);
    [DllImport("comctl32", SetLastError = true)] private static extern bool SetWindowSubclass(nint window, SubclassProcedure procedure, nuint id, nuint data);
    [DllImport("comctl32")] private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure procedure, nuint id);
    [DllImport("comctl32")] private static extern nint DefSubclassProc(nint window, uint message, nuint wp, nint lp);
    [DllImport("user32")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32", SetLastError = true)] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] private static extern bool ClientToScreen(nint window, ref Pixel point);
    [DllImport("user32")] private static extern bool GetCurrentInputMessageSource(out MessageSource source);
    [DllImport("user32")] private static extern bool GetPointerType(uint id, out uint type);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
}
