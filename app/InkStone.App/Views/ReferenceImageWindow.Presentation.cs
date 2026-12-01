using Microsoft.UI.System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace InkStone.App.Views;

public sealed partial class ReferenceImageWindow
{
    private ThemeSettings? _themeSettings;
    private bool _themeSettingsSubscribed;
    private bool _chromeClosed;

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

        _themeSettings = ThemeSettings.CreateForWindowId(AppWindow.Id);
        _themeSettings.Changed += OnSystemThemeChanged;
        _themeSettingsSubscribed = true;
        Root.ActualThemeChanged += OnReferenceActualThemeChanged;
        AppWindow.Destroying += OnReferenceAppWindowDestroying;
        Closed += OnReferenceChromeClosed;
        ApplyReferenceCaptionColors();
    }

    private void OnSystemThemeChanged(ThemeSettings sender, object args) =>
        DispatcherQueue.TryEnqueue(ApplyReferenceCaptionColors);

    private void OnReferenceActualThemeChanged(FrameworkElement sender, object args) =>
        ApplyReferenceCaptionColors();

    private void ApplyReferenceCaptionColors()
    {
        if (_chromeClosed || _themeSettings == null) return;
        MainWindow.ApplyCaptionColors(AppWindow.TitleBar, Root.ActualTheme, _themeSettings.HighContrast);
    }

    private void OnReferenceAppWindowDestroying(AppWindow sender, object args) =>
        DetachReferenceThemeSettings();

    private void DetachReferenceThemeSettings()
    {
        if (!_themeSettingsSubscribed) return;
        _themeSettingsSubscribed = false;
        if (_themeSettings != null)
        {
            _themeSettings.Changed -= OnSystemThemeChanged;
        }
    }

    private void OnReferenceChromeClosed(object sender, WindowEventArgs args)
    {
        _chromeClosed = true;
        Root.ActualThemeChanged -= OnReferenceActualThemeChanged;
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
