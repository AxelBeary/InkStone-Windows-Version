using InkStone.App.Controls.Input;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace InkStone.App.Controls;

public sealed partial class GradientRampControl
{
    internal void BindNativePen(NativeUiPenBindings bindings) => bindings.RegisterDrag(this, BeginNativeStopDrag,
        point => InsertStopAt(NativeUiPenActions.ToLocal(this, point)));

    private NativeUiPenActions.Gesture BeginNativeStopDrag(Point start)
    {
        Focus(FocusState.Pointer);
        int hit = HitTestStop(NativeUiPenActions.ToLocal(this, start));
        bool moveStop = false;
        if (hit >= 0)
        {
            moveStop = SelectStop(hit);
            RenderStopMarkers();
        }

        void Move(Point point)
        {
            if (moveStop && hit < _stops.Count - 1)
                StopPositionChanged?.Invoke(hit, PositionFromX(NativeUiPenActions.ToLocal(this, point).X));
        }
        return new NativeUiPenActions.Gesture(Move, _ => { });
    }
}
