using Microsoft.UI.Xaml.Controls;

namespace InkStone.App.Views;

public sealed partial class ReferenceImageWindow
{
    private void ResetImageView()
    {
        // At 100% the image fits the current viewport, including after a window resize.
        ImageViewport.ZoomTo(1.0f, null,
            new ScrollingZoomOptions(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore));
        ImageViewport.ScrollTo(0, 0,
            new ScrollingScrollOptions(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore));
    }
}
