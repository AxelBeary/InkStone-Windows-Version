using System.Runtime.InteropServices;
using Windows.Foundation;
using static InkStone.App.Native.SwapChainPanelInterop;

namespace InkStone.App.Native;

/// <summary>Recognizes twist from two physical contacts alongside the compositor's pan and pinch.</summary>
internal sealed class TouchpadRotation : IDisposable
{
    private readonly nint _window;
    private readonly Func<Point, Point?> _canvasAnchor;
    private readonly Action<double, Point?> _rotate;
    private readonly IDisposable? _input;
    private nint _device;
    private uint _first, _second;
    private Point? _anchor;
    private double _lastAngle, _pendingAngle;
    private bool _tracking, _rotating, _ignorePair;

    internal TouchpadRotation(nint window, Func<Point, Point?> canvasAnchor, Action<double, Point?> rotate)
    {
        _window = window;
        _canvasAnchor = canvasAnchor;
        _rotate = rotate;
        _input = HidTouchpad.TryAttach(window, OnContacts);
    }

    private Point? InitialAnchor()
    {
        if (GetForegroundWindow() != _window || !GetCursorPos(out var point)) return null;
        // A floating inspector or a window covering the canvas owns its own gestures.
        if (GetAncestor(WindowFromPoint(point), 2 /* GA_ROOT */) != _window ||
            !ScreenToClient(_window, ref point)) return null;
        return _canvasAnchor(new Point(point.X, point.Y));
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
            _anchor = InitialAnchor();
            _lastAngle = angle;
            _pendingAngle = 0;
            _rotating = false;
            return;
        }
        if (_anchor is not Point pivot) return;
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
        if (delta != 0) _rotate(delta, pivot);
    }

    internal void TransformAnchor(Point before, Point after, double scale)
    {
        if (_anchor is Point pivot)
            _anchor = new Point(after.X + (pivot.X - before.X) * scale, after.Y + (pivot.Y - before.Y) * scale);
    }

    internal void Reset()
    {
        _tracking = _rotating = _ignorePair = false;
        _anchor = null;
    }

    public void Dispose() => _input?.Dispose();

    [DllImport("user32")] private static extern nint WindowFromPoint(PointInt32Native point);
    [DllImport("user32")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern bool ScreenToClient(nint window, ref PointInt32Native point);
}
