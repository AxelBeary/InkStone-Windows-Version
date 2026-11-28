using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace InkStone.App.Controls;

public sealed partial class ColorWheelControl
{
    internal bool BeginNativePenDrag(Point hostPoint)
    {
        if (_dragMode != DragMode.None) return false;
        var point = ToWheelPoint(hostPoint);
        _dragMode = HitWheel(point);
        if (_dragMode == DragMode.None) return false;
        Focus(FocusState.Pointer);
        UpdateColorAtPoint(point, _dragMode);
        return true;
    }

    internal void MoveNativePenDrag(Point hostPoint)
    {
        if (IsLoaded && _dragMode != DragMode.None && _pointerId == 0)
            QueueDragPoint(ToWheelPoint(hostPoint));
    }

    internal void EndNativePenDrag(Point? hostPoint)
    {
        if (_dragMode != DragMode.None && _pointerId == 0)
            FinishDrag(IsLoaded && hostPoint.HasValue ? ToWheelPoint(hostPoint.Value) : null);
    }

    private Point ToWheelPoint(Point hostPoint) => WheelCanvas.TransformToVisual(null).Inverse.TransformPoint(hostPoint);
}
