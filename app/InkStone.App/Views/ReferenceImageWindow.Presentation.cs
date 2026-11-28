using Microsoft.UI.System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InkStone.App.Views;

public sealed partial class ReferenceImageWindow
{
    private void InitializeReferenceChrome()
    {
        ExtendsContentIntoTitleBar = true;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }
        SetTitleBar(ReferenceTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;

        var themeSettings = ThemeSettings.CreateForWindowId(AppWindow.Id);
        void ApplyColors() => MainWindow.ApplyCaptionColors(AppWindow.TitleBar, Root.ActualTheme, themeSettings.HighContrast);
        void OnSystemThemeChanged(ThemeSettings sender, object args) => DispatcherQueue.TryEnqueue(ApplyColors);
        themeSettings.Changed += OnSystemThemeChanged;
        Root.ActualThemeChanged += (_, _) => ApplyColors();
        Closed += (_, _) => themeSettings.Changed -= OnSystemThemeChanged;
        ApplyColors();
    }

    private void ResetImageView()
    {
        // At 100% the image fits the current viewport, including after a window resize.
        ImageViewport.ZoomTo(1.0f, null,
            new ScrollingZoomOptions(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore));
        ImageViewport.ScrollTo(0, 0,
            new ScrollingScrollOptions(ScrollingAnimationMode.Disabled, ScrollingSnapPointsMode.Ignore));
    }
}
