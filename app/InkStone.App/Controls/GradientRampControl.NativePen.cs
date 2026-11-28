using InkStone.App.Controls.Input;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace InkStone.App.Controls;

public sealed partial class GradientRampControl
{
    internal void BindNativePen(NativeUiPenBindings bindings) => bindings.RegisterDrag(this, BeginNativeStopDrag,
        point =>
        {
            if (NativeUiPenActions.TryToLocal(this, point, out var local)) InsertStopAt(local);
        });

    private NativeUiPenActions.Gesture? BeginNativeStopDrag(Point start)
    {
        if (!NativeUiPenActions.TryToLocal(this, start, out var localStart)) return null;
        Focus(FocusState.Pointer);
        int hit = HitTestStop(localStart);
        bool moveStop = false;
        if (hit >= 0)
        {
            moveStop = SelectStop(hit);
            RenderStopMarkers();
        }

        void Move(Point point)
        {
            if (moveStop && hit < _stops.Count - 1 && NativeUiPenActions.TryToLocal(this, point, out var local))
                StopPositionChanged?.Invoke(hit, PositionFromX(local.X));
        }
        return new NativeUiPenActions.Gesture(Move, _ => { });
    }
}
