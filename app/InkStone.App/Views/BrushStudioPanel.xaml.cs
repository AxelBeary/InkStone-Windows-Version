using System;
using System.ComponentModel;
using System.Globalization;
using InkStone.App.Controls;
using InkStone.App.Models;
using InkStone.App.Native;
using InkStone.App.Shortcuts;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace InkStone.App.Views;

public sealed partial class BrushStudioPanel : UserControl
{
    private StudioViewModel? _viewModel;
    private bool _syncQueued;
    private bool _syncing;
    private bool _draggingDial;
    private InkBrushTipShape? _displayedTip;

    public BrushStudioPanel()
    {
        InitializeComponent();
    }

    public StudioViewModel? ViewModel
    {
        get => _viewModel;
        set
        {
            if (ReferenceEquals(_viewModel, value)) return;
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                _viewModel.InteractiveTipResized -= OnInteractiveTipResized;
                _viewModel.ShortcutsDisplayChanged -= OnShortcutsDisplayChanged;
            }
            _viewModel = value;
            LivePreviewControl.ViewModel = _viewModel;
            if (_viewModel != null && IsLoaded)
            {
                _viewModel.PropertyChanged += OnViewModelPropertyChanged;
                _viewModel.InteractiveTipResized += OnInteractiveTipResized;
                _viewModel.ShortcutsDisplayChanged += OnShortcutsDisplayChanged;
                UpdateShortcutTooltips();
                SyncFromViewModel();
            }
        }
    }

    public void FocusTipControl()
    {
        TipRoundBtn.Focus(FocusState.Programmatic);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.InteractiveTipResized -= OnInteractiveTipResized;
            _viewModel.InteractiveTipResized += OnInteractiveTipResized;
            _viewModel.ShortcutsDisplayChanged -= OnShortcutsDisplayChanged;
            _viewModel.ShortcutsDisplayChanged += OnShortcutsDisplayChanged;
        }
        LivePreviewControl.ViewModel = _viewModel;
        UpdateShortcutTooltips();
        SyncFromViewModel();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.InteractiveTipResized -= OnInteractiveTipResized;
            _viewModel.ShortcutsDisplayChanged -= OnShortcutsDisplayChanged;
        }
    }

    private void OnShortcutsDisplayChanged()
    {
        if (!IsLoaded) return;
        DispatcherQueue.TryEnqueue(UpdateShortcutTooltips);
    }

    private void UpdateShortcutTooltips()
    {
        ToolTipService.SetToolTip(
            OpenLibraryButton,
            ColorSwatch.FormatDynamicTooltipWithParens(_viewModel, "打开笔刷库", ShortcutAction.PanelBrushLibrary));
    }

    private void OnInteractiveTipResized()
    {
        if (!IsLoaded || _viewModel == null) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!IsLoaded || _viewModel == null) return;
            _syncing = true;
            var p = _viewModel.BrushProfile;
            HardnessSlider.Value = p.Hardness * 100.0;
            HardnessValueText.Text = $"{(int)MathF.Round(p.Hardness * 100f)}%";
            UpdateDialVisual(p);
            _syncing = false;
        });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsLoaded || _viewModel == null) return;
        if (e.PropertyName == nameof(StudioViewModel.LiveTipDirectionRadians))
        {
            UpdateDialRotation(_viewModel.BrushProfile);
            return;
        }
        if (_syncQueued || e.PropertyName is not (nameof(StudioViewModel.SelectedPresetTitle)
            or nameof(StudioViewModel.StrokeOptimizationHeaderTitle)
            or nameof(StudioViewModel.ActiveTool)
            or nameof(StudioViewModel.BrushProfile))) return;

        _syncQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _syncQueued = false;
            if (IsLoaded) SyncFromViewModel();
        });
    }

    private void SyncFromViewModel()
    {
        if (_viewModel == null) return;
        _syncing = true;

        string headerTitle = _viewModel.StrokeOptimizationHeaderTitle;
        PresetNameText.Text = headerTitle;
        ToolTipService.SetToolTip(PresetNameText, headerTitle);
        var p = _viewModel.BrushProfile;

        TipRoundBtn.IsChecked = p.TipShape == InkBrushTipShape.Round;
        TipFlatBtn.IsChecked = p.TipShape == InkBrushTipShape.Flat;
        TipBristleBtn.IsChecked = p.TipShape == InkBrushTipShape.Bristle;
        TipGrainBtn.IsChecked = p.TipShape == InkBrushTipShape.Grain;
        TipTriangleBtn.IsChecked = p.TipShape == InkBrushTipShape.ObtuseTriangle;

        RoundnessSlider.Value = p.Roundness * 100.0;
        RoundnessValueText.Text = $"{(int)MathF.Round(p.Roundness * 100f)}%";

        float normAngle = (p.Angle % 360f + 360f) % 360f;
        AngleSlider.Value = normAngle;
        AngleValueText.Text = $"{(int)MathF.Round(normAngle)}°";

        FollowDirectionCheck.IsChecked = p.IsFollowDirection;

        HardnessSlider.Value = p.Hardness * 100.0;
        HardnessValueText.Text = $"{(int)MathF.Round(p.Hardness * 100f)}%";

        SpacingSlider.Value = p.Spacing * 100.0;
        SpacingValueText.Text = $"{(int)MathF.Round(p.Spacing * 100f)}%";

        FlowSlider.Value = p.Flow * 100.0;
        FlowValueText.Text = $"{(int)MathF.Round(p.Flow * 100f)}%";

        bool showGrain = p.TipShape == InkBrushTipShape.Grain;
        GrainControlsPanel.Visibility = showGrain ? Visibility.Visible : Visibility.Collapsed;
        GrainIntensitySlider.Value = p.GrainIntensity * 100.0;
        GrainIntensityValueText.Text = $"{(int)MathF.Round(p.GrainIntensity * 100f)}%";
        GrainSizeSlider.Value = p.GrainSize;
        GrainSizeValueText.Text = p.GrainSize.ToString("F1", CultureInfo.CurrentCulture) + " px";

        PressureSizeCheck.IsChecked = p.IsPressureSizeEnabled;
        MinSizeSlider.IsEnabled = p.IsPressureSizeEnabled;
        SizeCurveSlider.IsEnabled = p.IsPressureSizeEnabled;
        MinSizeSlider.Value = p.SizePressureMin * 100.0;
        MinSizeValueText.Text = $"{(int)MathF.Round(p.SizePressureMin * 100f)}%";
        SizeCurveSlider.Value = p.SizePressureCurve;
        SizeCurveValueText.Text = p.SizePressureCurve.ToString("F2", CultureInfo.CurrentCulture);

        PressureOpacityCheck.IsChecked = p.IsPressureOpacityEnabled;

        PressureFlowCheck.IsChecked = p.IsPressureFlowEnabled;
        MinFlowSlider.IsEnabled = p.IsPressureFlowEnabled;
        FlowCurveSlider.IsEnabled = p.IsPressureFlowEnabled;
        MinFlowSlider.Value = p.FlowPressureMin * 100.0;
        MinFlowValueText.Text = $"{(int)MathF.Round(p.FlowPressureMin * 100f)}%";
        FlowCurveSlider.Value = p.FlowPressureCurve;
        FlowCurveValueText.Text = p.FlowPressureCurve.ToString("F2", CultureInfo.CurrentCulture);

        TiltCheck.IsChecked = p.IsTiltEnabled;

        UpdateDialVisual(p);
        _syncing = false;
    }

    private void UpdateDialVisual(InkBrushProfile p)
    {
        if (_displayedTip != p.TipShape)
        {
            _displayedTip = p.TipShape;
            // All silhouettes share the canvas cursor's origin at the nib center.
            DialTexture.Data = null;
            DialSilhouette.Opacity = 1;
            switch (p.TipShape)
            {
                case InkBrushTipShape.Flat:
                case InkBrushTipShape.Bristle:
                    double corner = p.TipShape == InkBrushTipShape.Flat ? 6 : 12;
                    DialSilhouette.Data = OverlayRenderer.CreateRoundedRectGeometry(24, 24, corner);
                    if (p.TipShape == InkBrushTipShape.Bristle)
                    {
                        DialSilhouette.Opacity = 0.25;
                        var strands = new GeometryGroup();
                        (double y, double x, double width, double height)[] bundles =
                            [(-18, -15, 30, 2), (-12, -20, 40, 4), (-6, -11, 28, 2),
                             (-1, -23, 46, 4), (6, -18, 25, 2), (11, -16, 36, 3), (17, -14, 28, 2)];
                        foreach (var (y, x, width, height) in bundles)
                            strands.Children.Add(new EllipseGeometry { Center = new Point(x + width / 2, y), RadiusX = width / 2, RadiusY = height / 2 });
                        DialTexture.Data = strands;
                    }
                    break;
                case InkBrushTipShape.ObtuseTriangle:
                    DialSilhouette.Data = OverlayRenderer.CreateObtuseTriangleGeometry(24, 1);
                    break;
                default:
                    DialSilhouette.Data = new EllipseGeometry { RadiusX = 24, RadiusY = 24 };
                    if (p.TipShape == InkBrushTipShape.Grain)
                    {
                        DialSilhouette.Opacity = 0.2;
                        var grains = new GeometryGroup();
                        for (int i = 0; i < 28; i++)
                        {
                            double a = i * 2.3999632;
                            double d = Math.Sqrt((i + 0.5) / 28) * 21;
                            double r = i % 3 == 0 ? 2.1 : 1.4;
                            grains.Children.Add(new EllipseGeometry { Center = new Point(d * Math.Cos(a), d * Math.Sin(a)), RadiusX = r, RadiusY = r });
                        }
                        DialTexture.Data = grains;
                    }
                    break;
            }
            DialSilhouette.Data.Transform = new TranslateTransform { X = 24, Y = 24 };
            if (DialTexture.Data != null) DialTexture.Data.Transform = new TranslateTransform { X = 24, Y = 24 };
        }
        DialTipScale.ScaleY = Math.Clamp(p.Roundness, 0.10f, 1f);
        DialTipPreview.Opacity = 0.28 + 0.56 * Math.Clamp(p.Hardness, 0f, 1f);
        UpdateDialRotation(p);
    }

    private void UpdateDialRotation(InkBrushProfile p)
    {
        float direction = p.IsFollowDirection ? _viewModel?.LiveTipDirectionRadians ?? 0 : 0;
        DialRotation.Angle = p.Angle + direction * (180.0 / Math.PI);
        int degrees = ((int)Math.Round(DialRotation.Angle) % 360 + 360) % 360;
        AutomationProperties.SetItemStatus(DialHost, $"{degrees}°");
    }

    private void MutateProfile(Func<InkBrushProfile, InkBrushProfile> edit)
    {
        if (_syncing || _viewModel == null) return;
        _viewModel.EditBrushProfile(edit);
    }

    private void OnTipShapeClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton btn && int.TryParse(btn.Tag?.ToString(), out int idx))
        {
            MutateProfile(p => { p.TipShape = (InkBrushTipShape)idx; return p; });
        }
    }

    private void OnRoundnessChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.Roundness = Math.Clamp((float)(e.NewValue / 100.0), 0.10f, 1.0f); return p; });

    private void OnAngleChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.Angle = Math.Clamp((float)e.NewValue, 0f, 360f); return p; });

    private void OnFollowDirectionChanged(object sender, RoutedEventArgs e) =>
        MutateProfile(p => { p.IsFollowDirection = FollowDirectionCheck.IsChecked == true; return p; });

    private void OnHardnessChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.Hardness = Math.Clamp((float)(e.NewValue / 100.0), 0f, 1f); return p; });

    private void OnSpacingChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.Spacing = Math.Clamp((float)(e.NewValue / 100.0), 0.02f, 1.50f); return p; });

    private void OnFlowChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.Flow = Math.Clamp((float)(e.NewValue / 100.0), 0.01f, 1.0f); return p; });

    private void OnGrainIntensityChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.GrainIntensity = Math.Clamp((float)(e.NewValue / 100.0), 0f, 1f); return p; });

    private void OnGrainSizeChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.GrainSize = Math.Clamp((float)e.NewValue, 1.0f, 4.0f); return p; });

    private void OnPressureSizeToggled(object sender, RoutedEventArgs e) =>
        MutateProfile(p => { p.IsPressureSizeEnabled = PressureSizeCheck.IsChecked == true; return p; });

    private void OnMinSizeChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.SizePressureMin = Math.Clamp((float)(e.NewValue / 100.0), 0f, 1f); return p; });

    private void OnSizeCurveChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.SizePressureCurve = Math.Clamp((float)e.NewValue, 0.4f, 2.2f); return p; });

    private void OnPressureOpacityToggled(object sender, RoutedEventArgs e) =>
        MutateProfile(p => { p.IsPressureOpacityEnabled = PressureOpacityCheck.IsChecked == true; return p; });

    private void OnPressureFlowToggled(object sender, RoutedEventArgs e) =>
        MutateProfile(p => { p.IsPressureFlowEnabled = PressureFlowCheck.IsChecked == true; return p; });

    private void OnMinFlowChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.FlowPressureMin = Math.Clamp((float)(e.NewValue / 100.0), 0f, 1f); return p; });

    private void OnFlowCurveChanged(object sender, RangeBaseValueChangedEventArgs e) =>
        MutateProfile(p => { p.FlowPressureCurve = Math.Clamp((float)e.NewValue, 0.4f, 2.2f); return p; });

    private void OnTiltToggled(object sender, RoutedEventArgs e) =>
        MutateProfile(p => { p.IsTiltEnabled = TiltCheck.IsChecked == true; return p; });

    private void OnResetPresetClick(object sender, RoutedEventArgs e) => _viewModel?.ResetCurrentBrushPreset();
    private void OnOpenLibraryClick(object sender, RoutedEventArgs e) => _viewModel?.RequestShowBrushLibrary();

    private void OnDialPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        DialHost.Focus(FocusState.Pointer);
        _draggingDial = true;
        DialHost.CapturePointer(e.Pointer);
        UpdateDialAngle(e.GetCurrentPoint(DialCanvas).Position);
        e.Handled = true;
    }

    private void OnDialPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingDial) return;
        UpdateDialAngle(e.GetCurrentPoint(DialCanvas).Position);
        e.Handled = true;
    }

    private void OnDialPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingDial) return;
        _draggingDial = false;
        DialHost.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnDialPointerCaptureLost(object sender, PointerRoutedEventArgs e) => _draggingDial = false;

    private void UpdateDialAngle(Point pt)
    {
        double dx = pt.X - 45.0;
        double dy = pt.Y - 45.0;
        float deg = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);
        if (deg < 0f) deg += 360f;
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (shift)
        {
            deg = MathF.Round(deg / 15f) * 15f;
            if (deg >= 360f) deg -= 360f;
        }
        MutateProfile(p => { p.Angle = Math.Clamp(deg, 0f, 360f); return p; });
    }

    private void OnDialKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        float step = shift ? 15f : 5f;
        switch (e.Key)
        {
            case VirtualKey.Left:
            case VirtualKey.Down:
                MutateProfile(p => { p.Angle = (p.Angle - step + 360f) % 360f; return p; });
                e.Handled = true;
                break;
            case VirtualKey.Right:
            case VirtualKey.Up:
                MutateProfile(p => { p.Angle = (p.Angle + step) % 360f; return p; });
                e.Handled = true;
                break;
        }
    }
}
