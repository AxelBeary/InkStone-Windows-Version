using InkStone.App.Controls.Input;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace InkStone.App.Views;

public sealed partial class BrushStudioPanel
{
    internal void BindNativePen(NativeUiPenBindings bindings) => bindings.RegisterDrag(DialHost, start =>
    {
        DialHost.Focus(FocusState.Pointer);
        void Move(Point point) => UpdateDialAngle(NativeUiPenActions.ToLocal(DialCanvas, point));
        Move(start);
        return new NativeUiPenActions.Gesture(Move, point => { if (point.HasValue) Move(point.Value); });
    });
}
