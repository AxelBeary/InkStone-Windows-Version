using InkStone.App.Controls.Input;

namespace InkStone.App.Views;

public sealed partial class FloatingPanelWindow
{
    private NativeUiPenSurface? _nativeUiPen;

    internal void SetNativeUiPen(NativeUiPenBindings bindings, Action<string> onFailure) =>
        _nativeUiPen ??= new NativeUiPenSurface(this, PanelHost, bindings, onFailure);

    internal void StopNativeUiPen()
    {
        _nativeUiPen?.Dispose();
        _nativeUiPen = null;
    }
}
