using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.System;

namespace InkStone.App.Controls.Input;

internal enum PenEvent { Entered, Pressed, Moved, Released, Exited, Canceled }

// Independent PointerPoint getters can return RPC_E_WRONG_THREAD after dispatch.
// Read the complete sample on the dispatcher that received it.
internal readonly record struct CanvasPoint(
    Point Position, uint PointerId, uint FrameId, ulong Timestamp, PointerDeviceType PointerDeviceType,
    bool IsInContact, bool IsInRange, bool IsCanceled, bool IsLeftButtonPressed, bool IsMiddleButtonPressed,
    bool IsEraser, float Pressure, float XTilt, float YTilt, float Twist,
    bool IsRightButtonPressed = false, bool IsBarrelButtonPressed = false, bool IsInverted = false)
{
    public static CanvasPoint Read(PointerPoint point)
    {
        var p = point.Properties;
        bool inverted = p.IsInverted;
        bool eraser = p.IsEraser || inverted;
        return new(point.Position, point.PointerId, point.FrameId, point.Timestamp, point.PointerDeviceType,
            point.IsInContact, p.IsInRange, p.IsCanceled, p.IsLeftButtonPressed, p.IsMiddleButtonPressed,
            eraser, p.Pressure, p.XTilt, p.YTilt, p.Twist,
            p.IsRightButtonPressed, p.IsBarrelButtonPressed, inverted);
    }
}

// XAML owns explicit captures on the routed path. InputPointerSource owns its pen
// contact stream and reports capture loss or redirection as terminal events.
internal readonly struct CanvasPointerEvent
{
    private readonly SwapChainPanel? _panel;
    private readonly PointerRoutedEventArgs? _routed;
    private readonly CanvasPoint[]? _history;
    public CanvasPoint Current { get; }
    public VirtualKeyModifiers Modifiers { get; }

    public CanvasPointerEvent(SwapChainPanel panel, PointerRoutedEventArgs routed)
    {
        _panel = panel;
        _routed = routed;
        Current = CanvasPoint.Read(routed.GetCurrentPoint(panel));
        Modifiers = routed.KeyModifiers;
    }

    public CanvasPointerEvent(CanvasPoint current, VirtualKeyModifiers modifiers, CanvasPoint[] history)
    {
        Current = current;
        Modifiers = modifiers;
        _history = history;
    }

    public void Capture() { if (_routed != null) _panel!.CapturePointer(_routed.Pointer); }
    public void Release() { if (_routed != null) _panel!.ReleasePointerCapture(_routed.Pointer); }
    public void MarkHandled() { if (_routed != null) _routed.Handled = true; }
    public CanvasPoint[] GetHistory() => _history ??
        _routed!.GetIntermediatePoints(_panel).Select(CanvasPoint.Read).ToArray();

    public IEnumerable<CanvasPoint> ContactHistory(CanvasPoint[] history)
    {
        // Both APIs can coalesce packets. Emit only contact history followed by
        // the actual event (also covers a tap with empty history and the lift endpoint).
        bool newestFirst = history.Length > 1 && (history[0].Timestamp > history[^1].Timestamp ||
            (history[0].Timestamp == history[^1].Timestamp && history[0].FrameId == Current.FrameId));
        int count = history.Length;
        for (int i = 0; i < count; i++)
        {
            CanvasPoint p = history[newestFirst ? count - i - 1 : i];
            if (!p.IsInContact || p.IsCanceled || p.Timestamp > Current.Timestamp || p == Current) continue;
            yield return p;
        }
        yield return Current;
    }
}
