using InkStone.App.Controls.Input;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace InkStone.App.Controls;

public sealed partial class ColorWheelControl
{
    internal void BindNativePen(NativeUiPenBindings bindings) =>
        bindings.RegisterDrag(this, BeginNativePenDrag);

    private NativeUiPenActions.Gesture? BeginNativePenDrag(Point hostPoint)
    {
        if (_dragMode != DragMode.None || !NativeUiPenActions.TryToLocal(WheelCanvas, hostPoint, out var point))
            return null;
        _dragMode = HitWheel(point);
        if (_dragMode == DragMode.None) return null;
        Focus(FocusState.Pointer);
        UpdateColorAtPoint(point, _dragMode);
        return new NativeUiPenActions.Gesture(MoveNativePenDrag, EndNativePenDrag);
    }

    private void MoveNativePenDrag(Point hostPoint)
    {
        if (_dragMode != DragMode.None && _pointerId == 0 && NativeUiPenActions.TryToLocal(WheelCanvas, hostPoint, out var point))
            QueueDragPoint(point);
    }

    private void EndNativePenDrag(Point? hostPoint)
    {
        if (_dragMode != DragMode.None && _pointerId == 0)
            FinishDrag(hostPoint.HasValue && NativeUiPenActions.TryToLocal(WheelCanvas, hostPoint.Value, out var point) ? point : null);
    }
}
