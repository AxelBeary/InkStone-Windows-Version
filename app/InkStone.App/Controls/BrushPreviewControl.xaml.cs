using System;
using System.Collections.Concurrent;
using System.Threading;
using InkStone.App.Models;
using InkStone.App.Native;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace InkStone.App.Controls;

internal static class PanelThemeHelper
{
    public static Brush GetBrush(FrameworkElement host, string key)
    {
        bool isHighContrast = new AccessibilitySettings().HighContrast;
        string dictKey = isHighContrast
            ? "HighContrast"
            : (host.ActualTheme == ElementTheme.Dark ? "Dark" : "Light");

        if (TryLookupRecursive(Application.Current.Resources, dictKey, key, out Brush? found) && found != null)
        {
            return found;
        }

        if (isHighContrast)
        {
            string hcKey = key switch
            {
                "LayerSelectedBrush" or "AccentFillColorDefaultBrush" => "SystemColorHighlightColorBrush",
                "AccentTextFillColorPrimaryBrush" => "SystemColorHotlightColorBrush",
                "ControlFillColorDefaultBrush" => "SystemColorButtonFaceColorBrush",
                "CardSurfaceBrush" or "CardBackgroundFillColorSecondaryBrush" => "SystemColorWindowColorBrush",
                _ => "SystemColorWindowTextColorBrush",
            };
            if (Application.Current.Resources.TryGetValue(hcKey, out object? hcVal) && hcVal is Brush hcBrush)
            {
                return hcBrush;
            }
        }

        bool dark = host.ActualTheme == ElementTheme.Dark;
        return key switch
        {
            "SubtleFillColorTransparentBrush" => new SolidColorBrush(Colors.Transparent),
            "ControlStrokeColorDefaultBrush" or "DividerStrokeColorDefaultBrush" =>
                new SolidColorBrush(dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0)),
            "ControlStrongStrokeColorDefaultBrush" =>
                new SolidColorBrush(dark ? Color.FromArgb(140, 255, 255, 255) : Color.FromArgb(140, 0, 0, 0)),
            "ControlFillColorDefaultBrush" =>
                new SolidColorBrush(dark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0)),
            "CardBackgroundFillColorSecondaryBrush" =>
                new SolidColorBrush(dark ? Color.FromArgb(255, 42, 43, 47) : Color.FromArgb(255, 242, 243, 246)),
            "AccentFillColorDefaultBrush" or "AccentTextFillColorPrimaryBrush" =>
                new SolidColorBrush(dark ? Color.FromArgb(255, 76, 194, 255) : Color.FromArgb(255, 0, 103, 192)),
            _ => Application.Current.Resources.TryGetValue(key, out object? fallback) && fallback is Brush fb
                ? fb
                : new SolidColorBrush(Colors.Transparent),
        };
    }

    private static bool TryLookupRecursive(ResourceDictionary dict, string dictKey, string key, out Brush? brush)
    {
        if (dict.ThemeDictionaries.TryGetValue(dictKey, out object? tdObj) && tdObj is ResourceDictionary td &&
            td.TryGetValue(key, out object? val))
        {
            if (val is Brush b)
            {
                brush = b;
                return true;
            }
        }
        foreach (var merged in dict.MergedDictionaries)
        {
            if (TryLookupRecursive(merged, dictKey, key, out brush))
            {
                return true;
            }
        }
        brush = null;
        return false;
    }
}

public sealed partial class BrushPreviewControl : UserControl
{
    private readonly record struct PreviewKey(InkBrushFamily Family, float Size, float Opacity, InkBrushProfile Profile, bool IsDark, int Width, int Height);

    private static readonly ConcurrentDictionary<PreviewKey, WriteableBitmap> s_cache = new();
    private static readonly SemaphoreSlim s_renderGate = new(1);

    private StudioViewModel? _viewModel;
    private BrushPresetModel? _preset;
    private int _renderWidth = 220;
    private int _renderHeight = 44;
    private PreviewKey? _displayedPreview;
    private bool _refreshPending;
    private bool _refreshScheduled;
    private bool _trackLiveActiveBrush;

    public BrushPreviewControl()
    {
        InitializeComponent();
        EffectiveViewportChanged += (_, _) =>
        {
            if (_viewModel is { } viewModel && _displayedPreview != GetPreviewKey(viewModel)) Refresh();
        };
    }

    public StudioViewModel? ViewModel
    {
        get => _viewModel;
        set
        {
            if (ReferenceEquals(_viewModel, value)) return;
            if (_viewModel != null)
            {
                _viewModel.BrushPreviewInvalidated -= OnBrushPreviewInvalidated;
            }
            _viewModel = value;
            if (_viewModel != null && IsLoaded && TrackLiveActiveBrush)
            {
                _viewModel.BrushPreviewInvalidated += OnBrushPreviewInvalidated;
            }
            Refresh();
        }
    }

    public BrushPresetModel? Preset
    {
        get => _preset;
        set
        {
            _preset = value;
            Refresh();
        }
    }

    public int RenderWidth
    {
        get => _renderWidth;
        set { _renderWidth = Math.Clamp(value, 64, 512); Refresh(); }
    }

    public int RenderHeight
    {
        get => _renderHeight;
        set { _renderHeight = Math.Clamp(value, 16, 128); Refresh(); }
    }

    public bool TrackLiveActiveBrush
    {
        get => _trackLiveActiveBrush;
        set
        {
            if (_trackLiveActiveBrush == value) return;
            _trackLiveActiveBrush = value;
            if (_viewModel != null && IsLoaded)
            {
                if (value) _viewModel.BrushPreviewInvalidated += OnBrushPreviewInvalidated;
                else _viewModel.BrushPreviewInvalidated -= OnBrushPreviewInvalidated;
            }
            Refresh();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null && TrackLiveActiveBrush)
        {
            _viewModel.BrushPreviewInvalidated -= OnBrushPreviewInvalidated;
            _viewModel.BrushPreviewInvalidated += OnBrushPreviewInvalidated;
        }
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.BrushPreviewInvalidated -= OnBrushPreviewInvalidated;
        }
        _refreshPending = false;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        Refresh();
    }

    private void OnControlSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 24 && e.NewSize.Height > 12)
        {
            Refresh();
        }
    }

    private void OnBrushPreviewInvalidated() => Refresh();

    public void Refresh()
    {
        if (_viewModel == null || !IsLoaded) return;
        _refreshPending = true;
        if (_refreshScheduled) return;
        _refreshScheduled = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, ProcessRefreshes);
    }

    private bool IsVisibleForPreview()
    {
        if (!IsLoaded || ActualWidth <= 24 || ActualHeight <= 12) return false;
        for (DependencyObject? element = this; element != null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is UIElement { Visibility: Visibility.Collapsed }) return false;
        }
        return true;
    }

    private PreviewKey GetPreviewKey(StudioViewModel viewModel)
    {
        // The renderer supplies a theme-colored stroke, independent of the current foreground and pigment settings.
        var settings = _preset?.ToNativeSettings(default) ?? viewModel.BuildNativeBrushSettings();
        return new PreviewKey(settings.Brush, settings.Size, settings.Opacity, settings.Profile,
            ActualTheme == ElementTheme.Dark, Math.Max(80, _renderWidth), Math.Max(24, _renderHeight));
    }

    private async void ProcessRefreshes()
    {
        try
        {
            while (_refreshPending)
            {
                _refreshPending = false;
                if (_viewModel is not { } viewModel || !IsVisibleForPreview()) continue;

                var key = GetPreviewKey(viewModel);
                if (_displayedPreview == key) continue;
                if (!TrackLiveActiveBrush && s_cache.TryGetValue(key, out var cached))
                {
                    ShowPreview(key, cached);
                    continue;
                }

                // Rendering takes the session lock and reads back from the GPU. Submit one preview at a time.
                await s_renderGate.WaitAsync();
                try
                {
                    if (!ReferenceEquals(_viewModel, viewModel) || !IsVisibleForPreview()) continue;
                    key = GetPreviewKey(viewModel);
                    if (_displayedPreview == key) continue;
                    if (!TrackLiveActiveBrush && s_cache.TryGetValue(key, out cached))
                    {
                        ShowPreview(key, cached);
                        continue;
                    }

                    var rendered = await viewModel.RenderBrushPreviewAsync(_preset, key.Width, key.Height, key.IsDark);
                    if (rendered == null || !ReferenceEquals(_viewModel, viewModel) ||
                        !IsVisibleForPreview() || GetPreviewKey(viewModel) != key)
                    {
                        continue;
                    }

                    var bitmap = ImageBufferHelper.CreateWriteableBitmapFromBgra(rendered.BgraPixels, rendered.Width, rendered.Height);
                    if (!TrackLiveActiveBrush)
                    {
                        if (s_cache.Count >= 128) s_cache.Clear();
                        s_cache[key] = bitmap;
                    }
                    ShowPreview(key, bitmap);
                }
                finally
                {
                    s_renderGate.Release();
                }
            }
        }
        finally
        {
            _refreshScheduled = false;
        }
    }

    private void ShowPreview(PreviewKey key, WriteableBitmap bitmap)
    {
        _displayedPreview = key;
        PreviewImage.Source = bitmap;
    }
}
