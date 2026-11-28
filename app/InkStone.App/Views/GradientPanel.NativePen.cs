using InkStone.App.Controls.Input;

namespace InkStone.App.Views;

public sealed partial class GradientPanel
{
    internal void BindNativePen(NativeUiPenBindings bindings)
    {
        RampEditor.BindNativePen(bindings);
        StopColorWheel.BindNativePen(bindings);
    }
}
