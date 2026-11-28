using InkStone.App.Controls.Input;

namespace InkStone.App.Views;

public sealed partial class ColorStudioPanel
{
    internal void BindNativePen(NativeUiPenBindings bindings)
    {
        ColorWheel.BindNativePen(bindings);
        foreach (var slider in new[] { HsbHSlider, HsbSSlider, HsbBSlider, RSlider, GSlider, BSlider,
                     HslHSlider, HslSSlider, HslLSlider, LabLSlider, LabASlider, LabBSlider })
            bindings.RegisterSlider(slider, null, CommitSliderColor);
    }
}
