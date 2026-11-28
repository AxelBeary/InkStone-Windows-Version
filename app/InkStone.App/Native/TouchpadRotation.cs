using System.Runtime.InteropServices;
using Windows.Foundation;
using static InkStone.App.Native.SwapChainPanelInterop;

namespace InkStone.App.Native;

/// <summary>Recognizes twist from two physical contacts alongside the compositor's pan and pinch.</summary>
internal sealed class TouchpadRotation : IDisposable
{
    private readonly nint _window;
    private readonly Func<Point, bool> _isOverCanvas;
    private readonly Func<nint, bool> _isNativeCanvas;
    private readonly Action<double> _rotate;
    private readonly IDisposable? _input;
    private nint _device;
    private uint _first, _second;
    private bool _startedOnCanvas;
    private double _lastAngle, _pendingAngle;
    private bool _tracking, _rotating, _ignorePair;

    internal TouchpadRotation(nint window, Func<Point, bool> isOverCanvas, Action<double> rotate, Func<nint, bool> isNativeCanvas)
    {
        _window = window;
        _isOverCanvas = isOverCanvas;
        _isNativeCanvas = isNativeCanvas;
        _rotate = rotate;
        _input = HidTouchpad.TryAttach(window, OnContacts);
    }

    private bool StartsOnCanvas()
    {
        if (GetForegroundWindow() != _window || !GetCursorPos(out var point)) return false;
        // A floating inspector or a window covering the canvas owns its own gestures.
        nint target = GetAncestor(WindowFromPoint(point), 2 /* GA_ROOT */);
        if ((target != _window && !_isNativeCanvas(target)) ||
            !ScreenToClient(_window, ref point)) return false;
        return _isOverCanvas(new Point(point.X, point.Y));
    }

    internal void OnContacts(nint device, int count, HidTouchpadContact a, HidTouchpadContact b)
    {
        if (count != 2)
        {
            if (!_tracking || device == _device)
            {
                Reset();
                _device = device;
                _ignorePair = count > 2;
            }
            return;
        }
        if (_ignorePair && device == _device) return;
        if (a.Id > b.Id) (a, b) = (b, a);
        double dx = b.X - a.X, dy = b.Y - a.Y;
        // Almost coincident fingers have an unstable axis. Rebase after they separate.
        if (dx * dx + dy * dy < 200 * 200)
        {
            Reset();
            return;
        }
        double angle = Math.Atan2(dy, dx);
        if (!_tracking || device != _device || a.Id != _first || b.Id != _second)
        {
            _tracking = true;
            _device = device;
            _first = a.Id;
            _second = b.Id;
            _startedOnCanvas = StartsOnCanvas();
            _lastAngle = angle;
            _pendingAngle = 0;
            _rotating = false;
            return;
        }
        if (!_startedOnCanvas) return;
        double delta = Math.IEEERemainder(angle - _lastAngle, 2 * Math.PI);
        _lastAngle = angle;
        if (!_rotating)
        {
            // Ignore tiny twists during a straight pan, without dropping slow intentional turns.
            const double slop = Math.PI / 120; // 1.5 degrees, applied only on entry
            _pendingAngle += delta;
            if (Math.Abs(_pendingAngle) <= slop) return;
            delta = _pendingAngle - Math.CopySign(slop, _pendingAngle);
            _rotating = true;
        }
        if (delta != 0) _rotate(delta);
    }

    internal void Reset()
    {
        _tracking = _rotating = _ignorePair = false;
        _startedOnCanvas = false;
    }

    public void Dispose() => _input?.Dispose();

    [DllImport("user32")] private static extern nint WindowFromPoint(PointInt32Native point);
    [DllImport("user32")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool ScreenToClient(nint window, ref PointInt32Native point);
}
