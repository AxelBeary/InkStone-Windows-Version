using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Windows.Foundation;

namespace InkStone.App.Controls;

public sealed partial class CanvasControl
{
    private sealed partial class NativePenSurface
    {
        // A touch whose original hit test has no device type can also land on this
        // HWND. Windows captures that touch here for its lifetime.
        private readonly Dictionary<uint, Point> _touches = [];
        private uint? _touchFrame;
        private bool _multiTouch;
        private bool _ignoreTouchUntilLift;

        private void ResetTouch()
        {
            _touches.Clear();
            _touchFrame = null;
            _multiTouch = false;
            _ignoreTouchUntilLift = false;
        }

        private void CancelTouchStroke()
        {
            if (_touches.Count == 0) return;
            _multiTouch = true;
            if (_canvas._activePointerId is uint id && _touches.ContainsKey(id))
                _canvas.CancelActiveGesture();
        }

        private bool EndTouch(uint id, bool canceled)
        {
            if (!_touches.Remove(id)) return false;
            if (canceled && _canvas._activePointerId == id) _canvas.CancelActiveGesture();
            if (_touches.Count == 0) ResetTouch();
            return true;
        }

        private void ReceiveTouch(uint message, PointerInfo pointer)
        {
            uint id = pointer.Id;
            if ((pointer.Flags & 0x8000) != 0) { EndTouch(id, canceled: true); return; }
            if (message == PointerDown)
            {
                _touches[id] = Position(pointer);
                if (_contact.HasValue) _ignoreTouchUntilLift = true;
                if (_touches.Count > 1 || _ignoreTouchUntilLift) CancelTouchStroke();
                else DispatchTouch(PenEvent.Pressed, pointer);
                return;
            }
            if (!_touches.ContainsKey(id)) return;
            if (message == PointerUp)
            {
                if (!_multiTouch) DispatchTouch(PenEvent.Released, pointer);
                EndTouch(id, canceled: false);
            }
            else if (message == PointerUpdate)
            {
                if (_touches.Count >= 2 && !_ignoreTouchUntilLift) ApplyTouchFrame(pointer);
                else
                {
                    _touches[id] = Position(pointer);
                    if (!_multiTouch) DispatchTouch(PenEvent.Moved, pointer);
                }
            }
        }

        private CanvasPoint TouchPoint(PointerInfo p)
        {
            ulong us = p.Counter == 0 ? (ulong)p.Time * 1000 : (ulong)(p.Counter * (1_000_000d / Stopwatch.Frequency));
            return new CanvasPoint(Position(p), p.Id, p.Frame, us, PointerDeviceType.Touch,
                (p.Flags & 4) != 0, (p.Flags & 2) != 0, (p.Flags & 0x8000) != 0, (p.Flags & 16) != 0,
                false, false, 0.5f, 0, 0, 0);
        }

        private unsafe void DispatchTouch(PenEvent kind, PointerInfo p)
        {
            CanvasPoint[] history = [];
            if (p.History > 1)
            {
                uint count = Math.Min(4096u, p.History);
                var samples = new PointerInfo[count];
                fixed (PointerInfo* buffer = samples)
                {
                    if (GetPointerInfoHistory(p.Id, ref count, buffer) && count <= samples.Length)
                    {
                        history = new CanvasPoint[count];
                        for (int i = 0; i < history.Length; i++) history[i] = TouchPoint(samples[i]);
                    }
                }
            }
            _canvas.DispatchPen(kind, new CanvasPointerEvent(TouchPoint(p), Modifiers(p.KeyStates), history));
        }

        private unsafe void ApplyTouchFrame(PointerInfo pointer)
        {
            if (_touchFrame == pointer.Frame) return;
            using var contacts = _touches.GetEnumerator();
            contacts.MoveNext();
            var first = contacts.Current;
            contacts.MoveNext();
            var second = contacts.Current;

            // Both positions must come from the same hardware frame. Processing X/Y
            // one finger at a time introduces false rotation in a straight pinch.
            const int capacity = 32;
            PointerInfo* frame = stackalloc PointerInfo[capacity];
            uint count = capacity;
            if (!GetPointerFrameInfo(pointer.Id, ref count, frame) || count > capacity) return;
            _touchFrame = pointer.Frame;
            for (int i = 0; i < count; i++)
                if (_touches.ContainsKey(frame[i].Id)) _touches[frame[i].Id] = Position(frame[i]);

            Point a = _touches[first.Key], b = _touches[second.Key];
            double dx = second.Value.X - first.Value.X, dy = second.Value.Y - first.Value.Y;
            double nx = b.X - a.X, ny = b.Y - a.Y;
            double oldDistance = double.Hypot(dx, dy), newDistance = double.Hypot(nx, ny);
            if (oldDistance < 1 || newDistance < 1) return;
            var before = new Point((first.Value.X + second.Value.X) / 2, (first.Value.Y + second.Value.Y) / 2);
            var after = new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            double rotation = Math.Atan2(dx * ny - dy * nx, dx * nx + dy * ny);
            _canvas.ApplyCameraGesture(before, after, newDistance / oldDistance, rotation);
        }

        [DllImport("user32")] private static extern unsafe bool GetPointerInfoHistory(uint id, ref uint count, PointerInfo* info);
        [DllImport("user32")] private static extern unsafe bool GetPointerFrameInfo(uint id, ref uint count, PointerInfo* info);
    }
}
