using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using InkStone.App.Controls;
using InkStone.App.Models;
using InkStone.App.Native;
using InkStone.App.Shortcuts;

namespace InkStone.App.Views;

/// <summary>
/// Contextual tool options floating above the lower edge of the canvas.
/// </summary>
public sealed partial class BottomBar : UserControl
{
    private StudioViewModel? _viewModel;
    private InkTool? _builtTool;
    private bool _builtSmudgeDrag;
    private bool _builtSelectionCmds;
    private bool _builtCompact;
    private bool _updatingValues;
    private readonly List<Action> _valueSyncActions = [];
    private readonly List<Action> _tooltipSyncActions = [];

    private bool _compact;

    public BottomBar()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) =>
        {
            _builtTool = null;
            Refresh();
        };
    }

    internal void SetCanvasWidth(double width)
    {
        bool compact = width < 920;
        if (_compact == compact) return;
        _compact = compact;
        Refresh();
    }

    public StudioViewModel? ViewModel
    {
        get => _viewModel;
        set
        {
            if (ReferenceEquals(_viewModel, value)) return;
            UnsubscribeViewModel();
            _viewModel = value;
            SubscribeViewModel();
            _builtTool = null;
            Refresh();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeViewModel();
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnsubscribeViewModel();
    }

    private void SubscribeViewModel()
    {
        if (_viewModel == null) return;
        _viewModel.StateSynced -= OnViewModelStateSynced;
        _viewModel.StateSynced += OnViewModelStateSynced;
        _viewModel.InteractiveTipResized -= OnInteractiveTipResized;
        _viewModel.InteractiveTipResized += OnInteractiveTipResized;
        _viewModel.ShortcutsDisplayChanged -= OnShortcutsDisplayChanged;
        _viewModel.ShortcutsDisplayChanged += OnShortcutsDisplayChanged;
    }

    private void UnsubscribeViewModel()
    {
        if (_viewModel == null) return;
        _viewModel.StateSynced -= OnViewModelStateSynced;
        _viewModel.InteractiveTipResized -= OnInteractiveTipResized;
        _viewModel.ShortcutsDisplayChanged -= OnShortcutsDisplayChanged;
    }

    private void OnViewModelStateSynced()
    {
        if (DispatcherQueue.HasThreadAccess) Refresh();
        else DispatcherQueue.TryEnqueue(Refresh);
    }

    private void OnInteractiveTipResized()
    {
        if (DispatcherQueue.HasThreadAccess) SyncValuesOnly();
        else DispatcherQueue.TryEnqueue(SyncValuesOnly);
    }

    private void OnShortcutsDisplayChanged()
    {
        if (DispatcherQueue.HasThreadAccess) RefreshTooltips();
        else DispatcherQueue.TryEnqueue(RefreshTooltips);
    }

    public void Refresh()
    {
        if (_viewModel == null) return;

        bool showsSmudgeDrag = _viewModel.ActiveTool == InkTool.Smudge && !_viewModel.SmudgeAxisLock;
        bool showsSelCmds = _viewModel.ActiveTool.HasSelectionCommands() && _viewModel.HasSelection;
        bool compact = _compact;

        if (_builtTool != _viewModel.ActiveTool || _builtSmudgeDrag != showsSmudgeDrag || _builtSelectionCmds != showsSelCmds || _builtCompact != compact)
        {
            _builtTool = _viewModel.ActiveTool;
            _builtSmudgeDrag = showsSmudgeDrag;
            _builtSelectionCmds = showsSelCmds;
            _builtCompact = compact;
            RebuildToolOptions();
        }

        SyncValuesOnly();
        RefreshTooltips();
    }

    private void SyncValuesOnly()
    {
        if (_viewModel == null) return;
        _updatingValues = true;
        try
        {
            foreach (var sync in _valueSyncActions) sync();
        }
        finally
        {
            _updatingValues = false;
        }
    }

    private void RefreshTooltips()
    {
        foreach (var sync in _tooltipSyncActions) sync();
    }

    private void RegisterDynamicTooltip(DependencyObject target, Func<string> computeTooltip)
    {
        void Apply() => ToolTipService.SetToolTip(target, computeTooltip());
        Apply();
        _tooltipSyncActions.Add(Apply);
    }

    private void RebuildToolOptions()
    {
        OptionsPanel.Children.Clear();
        _valueSyncActions.Clear();
        _tooltipSyncActions.Clear();
        if (_viewModel == null) return;
        var vm = _viewModel;
        bool compact = _builtCompact;
        OptionsPanel.Spacing = compact ? 6 : 8;

        if (!vm.ActiveTool.IsBrushStroke())
        {
            var badge = new TextBlock
            {
                Text = vm.ActiveTool.Title(),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 2, 0),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            };
            OptionsPanel.Children.Add(badge);
            AddDivider();
        }

        switch (vm.ActiveTool)
        {
            case InkTool.Liquify:
                AddLiquifyOptions(vm, compact);
                break;

            case InkTool.Brush:
            {
                var presetBtn = CreatePresetEntryButton("\uEE56", "BtnBottomBrushPreset", "打开笔刷库", compact, out var presetText);
                RegisterDynamicTooltip(presetBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "打开笔刷库", ShortcutAction.PanelBrushLibrary));
                presetBtn.Click += (_, _) => vm.RequestShowBrushLibrary();
                OptionsPanel.Children.Add(presetBtn);
                _valueSyncActions.Add(() => presetText.Text = vm.SelectedBrushPresetTitle);

                // Transparent Ink ("擦除") toggle synchronized bidirectionally with IsTransparentForeground (Trap #3)
                var eraseToggle = AddLabeledToggle(
                    "\uE75C", "擦除", "ToggleBrushTransparentErase", "透明色橡皮模式",
                    () => vm.IsTransparentForeground,
                    _ =>
                    {
                        vm.ToggleTransparentForeground();
                        vm.RequestFocusCanvas();
                    });
                RegisterDynamicTooltip(eraseToggle, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "透明色橡皮模式（保持当前笔刷质感）", ShortcutAction.ColorToggleTransparent));
                AddDivider();

                AddMetricSlider("笔尖", 1, 512, "px", true, 1, () => vm.BrushSize, v => vm.SetBrushSize((float)v), compact ? 76 : 104);
                var psBtn = AddIconToggle("\uE76D", "压感控制大小", "TogglePressureSize", () => vm.BrushProfile.IsPressureSizeEnabled,
                    v => vm.UpdateBrushProfile(p => { p.IsPressureSizeEnabled = v; return p; }));
                RegisterDynamicTooltip(psBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "压感控制大小", ShortcutAction.BrushTogglePressureSize));
                AddDivider();

                AddMetricSlider("不透明度", 1, 100, "%", false, 0, () => vm.BrushOpacity * 100.0, v => vm.SetActiveToolOpacity((float)(v / 100.0)), compact ? 76 : 96);
                var poBtn = AddIconToggle("\uE793", "压感控制不透明度", "TogglePressureOpacity", () => vm.BrushProfile.IsPressureOpacityEnabled,
                    v => vm.UpdateBrushProfile(p => { p.IsPressureOpacityEnabled = v; return p; }));
                RegisterDynamicTooltip(poBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "压感控制不透明度", ShortcutAction.BrushTogglePressureOpacity));
                AddDivider();

                AddMetricSlider("流量", 1, 100, "%", false, 0, () => vm.BrushProfile.Flow * 100.0,
                    v => vm.UpdateBrushProfile(p => { p.Flow = Math.Clamp((float)(v / 100.0), 0.01f, 1f); return p; }), compact ? 72 : 90);
                var pfBtn = AddIconToggle("\uEB42", "压感控制流量", "TogglePressureFlow", () => vm.BrushProfile.IsPressureFlowEnabled,
                    v => vm.UpdateBrushProfile(p => { p.IsPressureFlowEnabled = v; return p; }));
                RegisterDynamicTooltip(pfBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "压感控制流量", ShortcutAction.BrushTogglePressureFlow));
                AddDivider();

                var pigmentBtn = AddLabeledToggle(
                    "\uE790", "颜料混色", "TogglePigment", "模拟 Kubelka-Munk 颜料混色",
                    () => !vm.IsTransparentForeground && vm.PigmentMixing,
                    v =>
                    {
                        vm.PigmentMixing = v;
                        vm.ApplyActiveBrushToEngine();
                        vm.RequestFocusCanvas();
                    });
                _valueSyncActions.Add(() =>
                {
                    bool enabled = !vm.IsTransparentForeground;
                    pigmentBtn.IsEnabled = enabled;
                    ToolTipService.SetToolTip(
                        pigmentBtn,
                        enabled
                            ? ColorSwatch.FormatDynamicTooltipWithParens(vm, "模拟 Kubelka-Munk 颜料混色", ShortcutAction.BrushTogglePigment)
                            : "透明色擦除模式下暂不启用颜料混色");
                });
                _tooltipSyncActions.Add(() =>
                {
                    bool enabled = !vm.IsTransparentForeground;
                    ToolTipService.SetToolTip(
                        pigmentBtn,
                        enabled
                            ? ColorSwatch.FormatDynamicTooltipWithParens(vm, "模拟 Kubelka-Munk 颜料混色", ShortcutAction.BrushTogglePigment)
                            : "透明色擦除模式下暂不启用颜料混色");
                });
                break;
            }

            case InkTool.Eraser:
            {
                var presetBtn = CreatePresetEntryButton("\uE75C", "BtnBottomEraserPreset", "打开笔刷库选择橡皮笔刷", compact, out var presetText);
                RegisterDynamicTooltip(presetBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "打开笔刷库选择橡皮笔刷", ShortcutAction.PanelBrushLibrary));
                presetBtn.Click += (_, _) => vm.RequestShowBrushLibrary();
                OptionsPanel.Children.Add(presetBtn);
                _valueSyncActions.Add(() => presetText.Text = vm.SelectedEraserPresetTitle);
                AddDivider();

                AddMetricSlider("笔尖", 1, 512, "px", true, 1, () => vm.BrushSize, v => vm.SetBrushSize((float)v), compact ? 76 : 104);
                var epsBtn = AddIconToggle("\uE76D", "压感控制大小", "ToggleEraserPressureSize", () => vm.BrushProfile.IsPressureSizeEnabled,
                    v => vm.UpdateBrushProfile(p => { p.IsPressureSizeEnabled = v; return p; }));
                RegisterDynamicTooltip(epsBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "压感控制大小", ShortcutAction.BrushTogglePressureSize));
                AddDivider();

                AddMetricSlider("不透明度", 1, 100, "%", false, 0, () => vm.BrushOpacity * 100.0, v => vm.SetActiveToolOpacity((float)(v / 100.0)), compact ? 76 : 96);
                var epoBtn = AddIconToggle("\uE793", "压感控制不透明度", "ToggleEraserPressureOpacity", () => vm.BrushProfile.IsPressureOpacityEnabled,
                    v => vm.UpdateBrushProfile(p => { p.IsPressureOpacityEnabled = v; return p; }));
                RegisterDynamicTooltip(epoBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "压感控制不透明度", ShortcutAction.BrushTogglePressureOpacity));
                AddDivider();

                AddMetricSlider("流量", 1, 100, "%", false, 0, () => vm.BrushProfile.Flow * 100.0,
                    v => vm.UpdateBrushProfile(p => { p.Flow = Math.Clamp((float)(v / 100.0), 0.01f, 1f); return p; }), compact ? 70 : 88);
                var epfBtn = AddIconToggle("\uEB42", "压感控制流量", "ToggleEraserPressureFlow", () => vm.BrushProfile.IsPressureFlowEnabled,
                    v => vm.UpdateBrushProfile(p => { p.IsPressureFlowEnabled = v; return p; }));
                RegisterDynamicTooltip(epfBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "压感控制流量", ShortcutAction.BrushTogglePressureFlow));
                AddDivider();

                AddMetricSlider("硬度", 0, 100, "%", false, 0, () => vm.BrushProfile.Hardness * 100.0,
                    v => vm.UpdateBrushProfile(p => { p.Hardness = Math.Clamp((float)(v / 100.0), 0f, 1f); return p; }), compact ? 70 : 88);
                break;
            }

            case InkTool.Smudge:
            {
                AddMetricSlider("笔尖", 1, 512, "px", true, 1, () => vm.BrushSize, v => vm.SetBrushSize((float)v), compact ? 76 : 100);
                AddLabeledToggle("\uE8B9", "抖动", "ToggleSmudgeDither", "减轻 8 位色阶断层", () => vm.SmudgeDither,
                    v => { vm.SmudgeDither = v; vm.ApplyActiveBrushToEngine(); });
                AddDivider();
                AddMetricSlider("不透明度", 1, 100, "%", false, 0, () => vm.BrushOpacity * 100.0, v => vm.SetActiveToolOpacity((float)(v / 100.0)), compact ? 76 : 96);
                var smudgePigment = AddLabeledToggle("\uE790", "颜料混色", "ToggleSmudgePigment", "颜料混色涂抹", () => vm.PigmentMixing,
                    v => { vm.PigmentMixing = v; vm.ApplyActiveBrushToEngine(); });
                RegisterDynamicTooltip(smudgePigment, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "颜料混色涂抹", ShortcutAction.BrushTogglePigment));
                AddDivider();
                AddMetricSlider("融合", 1, 100, "%", false, 0, () => vm.SmudgeStrength * 100.0,
                    v => { vm.SmudgeStrength = (float)(v / 100.0); vm.ApplyActiveBrushToEngine(); }, compact ? 72 : 90);
                var axisLock = AddLabeledToggle("\uE72E", "双轴锁定", "ToggleAxisLock", "解除后沿笔向拖带", () => vm.SmudgeAxisLock,
                    v => { vm.SmudgeAxisLock = v; vm.ApplyActiveBrushToEngine(); Refresh(); });
                RegisterDynamicTooltip(axisLock, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "解除后沿笔向拖带", ShortcutAction.SmudgeToggleAxisLock));
                if (!vm.SmudgeAxisLock)
                {
                    AddMetricSlider("拖带", 0, 100, "%", false, 0, () => vm.SmudgeDrag * 100.0,
                        v => { vm.SmudgeDrag = (float)(v / 100.0); vm.ApplyActiveBrushToEngine(); }, compact ? 72 : 90);
                }
                break;
            }

            case InkTool.Willow:
            {
                var fillBtn = AddLabeledToggle("\uE790", "铺色", "ToggleWillowFill", "柳叶铺色模式",
                    () => vm.WillowMode == InkWillowMode.Fill && !vm.IsTransparentForeground,
                    _ =>
                    {
                        vm.SetWillowMode(InkWillowMode.Fill);
                        Refresh();
                        vm.RequestFocusCanvas();
                    });
                RegisterDynamicTooltip(fillBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "柳叶铺色模式", ShortcutAction.ToolWillowMode));

                var eraseBtn = AddLabeledToggle("\uE75C", "擦除", "ToggleWillowErase", "柳叶擦除模式",
                    () => vm.WillowMode == InkWillowMode.Erase || vm.IsTransparentForeground,
                    _ =>
                    {
                        vm.SetWillowMode(InkWillowMode.Erase);
                        Refresh();
                        vm.RequestFocusCanvas();
                    });
                RegisterDynamicTooltip(eraseBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "柳叶擦除模式", ShortcutAction.ToolWillowMode));

                AddDivider();
                AddMetricSlider("不透明度", 1, 100, "%", false, 0, () => vm.WillowOpacity * 100.0, v => vm.SetActiveToolOpacity((float)(v / 100.0)), 104);
                AddDivider();

                var willowPigment = AddLabeledToggle("\uE790", "颜料混色", "ToggleWillowPigment", "颜料混色铺色",
                    () => vm.PigmentMixing && vm.WillowMode == InkWillowMode.Fill && !vm.IsTransparentForeground,
                    v => { vm.PigmentMixing = v; vm.ApplyActiveBrushToEngine(); });
                _valueSyncActions.Add(() =>
                {
                    bool enabled = vm.WillowMode == InkWillowMode.Fill && !vm.IsTransparentForeground;
                    willowPigment.IsEnabled = enabled;
                });
                RegisterDynamicTooltip(willowPigment, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "颜料混色铺色", ShortcutAction.BrushTogglePigment));
                break;
            }

            case InkTool.Bucket:
            {
                AddMetricSlider("容差", 0, 255, "", false, 0, () => vm.BucketTolerance, v => vm.BucketTolerance = (int)Math.Round(v), 96);
                AddDivider();
                AddLabeledToggle("\uE8B0", "连续", "ToggleBucketContiguous", "仅填充连通区域", () => vm.BucketContiguous, v => vm.BucketContiguous = v);
                AddLabeledToggle("\uE81E", "所有图层", "ToggleBucketAllLayers", "参考所有可见图层边界", () => vm.BucketSampleAllLayers, v => vm.BucketSampleAllLayers = v);
                AddDivider();
                AddMetricSlider("扩展", 0, 8, "px", false, 0, () => vm.BucketExpand, v => vm.BucketExpand = (int)Math.Round(v), 84);
                break;
            }

            case InkTool.Gradient:
            {
                AddLabeledToggle("\uE754", "线性", "ToggleGradLinear", "线性渐变", () => vm.GradientShape == InkGradientOp.Linear,
                    _ => { vm.GradientShape = InkGradientOp.Linear; Refresh(); });
                AddLabeledToggle("\uEA3A", "径向", "ToggleGradRadial", "径向渐变", () => vm.GradientShape == InkGradientOp.Radial,
                    _ => { vm.GradientShape = InkGradientOp.Radial; Refresh(); });
                AddDivider();
                AddMetricSlider("不透明度", 1, 100, "%", false, 0, () => vm.GradientOpacity * 100.0, v => vm.GradientOpacity = (float)(v / 100.0), 100);
                AddLabeledToggle("\uE8AB", "反向", "ToggleGradReverse", "反转渐变顺序", () => vm.GradientReversed, v => vm.GradientReversed = v);
                AddActionButton("\uE70F", "编辑渐变", "BtnEditGradient", "打开渐变编辑器", () => vm.RequestShowGradientPanel());
                break;
            }

            case InkTool.Wand:
            {
                if (vm.HasSelection)
                {
                    var invBtn = AddActionButton("\uE895", "反选", "BtnWandInvert", "反选", () => vm.InvertSelection());
                    RegisterDynamicTooltip(invBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "反选", ShortcutAction.SelectionInvert));
                    AddDivider();
                }
                AddMetricSlider("容差", 0, 255, "", false, 0, () => vm.WandTolerance, v => vm.WandTolerance = (int)Math.Round(v), 92);
                AddLabeledToggle("\uE8B0", "连续", "ToggleWandContiguous", "连续选取", () => vm.WandContiguous, v => vm.WandContiguous = v);
                AddLabeledToggle("\uE81E", "所有图层", "ToggleWandAllLayers", "取样所有图层", () => vm.WandSampleAllLayers, v => vm.WandSampleAllLayers = v);
                AddLabeledToggle("\uE734", "平滑边缘", "ToggleWandAA", "抗锯齿平滑边缘", () => vm.WandAntiAlias, v => vm.WandAntiAlias = v);
                AddDivider();
                AddMetricSlider("羽化", 0, 32, "px", false, 0, () => vm.WandFeather, v => vm.WandFeather = (float)v, 80);
                AddMetricSlider("扩展", -16, 16, "px", false, 0, () => vm.WandExpand, v => vm.WandExpand = (int)Math.Round(v), 80);
                break;
            }

            case InkTool.Lasso:
            {
                OptionsPanel.Children.Add(new TextBlock
                {
                    Text = "Shift 添加 · Alt 减去 · Shift+Alt 相交",
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    Foreground = ThemeResourceHelper.GetBrush(this, "InspectorSecondaryTextBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                if (vm.HasSelection)
                {
                    AddDivider();
                    var invBtn = AddActionButton("\uE895", "反选", "BtnLassoInvert", "反选", () => vm.InvertSelection());
                    RegisterDynamicTooltip(invBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "反选", ShortcutAction.SelectionInvert));
                    var deselBtn = AddActionButton("\uE711", "取消选择", "BtnLassoDeselect", "取消选择", () => vm.ClearSelection());
                    RegisterDynamicTooltip(deselBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "取消选择", ShortcutAction.SelectionDeselect));
                }
                break;
            }

            case InkTool.Move:
            case InkTool.Transform:
            {
                var fh = AddActionButton("\uE748", "水平翻转", "BtnXfFlipH", "水平翻转选区或图层", () => vm.TransformFlipHorizontal());
                RegisterDynamicTooltip(fh, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "水平翻转选区或图层", ShortcutAction.TransformFlipH));
                var fv = AddActionButton("\uE74A", "垂直翻转", "BtnXfFlipV", "垂直翻转选区或图层", () => vm.TransformFlipVertical());
                RegisterDynamicTooltip(fv, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "垂直翻转选区或图层", ShortcutAction.TransformFlipV));
                var r90 = AddActionButton("\uE7AD", "旋转 90°", "BtnXfRot90", "顺时针旋转 90°", () => vm.TransformRotate90CW());
                RegisterDynamicTooltip(r90, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "顺时针旋转 90°", ShortcutAction.TransformRotate90));
                AddDivider();
                AddActionButton("\uE73E", "应用", "BtnXfApply", "应用变换 (Enter)", () => vm.ApplyTransform());
                AddActionButton("\uE711", "取消", "BtnXfCancel", "取消变换 (Esc)", () => vm.CancelTransform());
                break;
            }

            case InkTool.Picker:
            {
                AddEyedropperOptions(vm);
                break;
            }

            default:
            {
                var fitBtn = AddActionButton("\uE740", "适合窗口", "BtnBottomFit", "适合窗口", () => vm.FitToWindow());
                RegisterDynamicTooltip(fitBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "适合窗口", ShortcutAction.ViewFit));
                var actualBtn = AddActionButton("\uE71E", "100%", "BtnBottomActual", "实际像素", () => vm.ActualPixels());
                RegisterDynamicTooltip(actualBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "实际像素", ShortcutAction.ViewActualPixels));
                break;
            }
        }
    }

    private void AddEyedropperOptions(StudioViewModel vm)
    {
        var label = new TextBlock
        {
            Text = "取样范围",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = ThemeResourceHelper.GetBrush(this, "InspectorSecondaryTextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        OptionsPanel.Children.Add(label);

        var segContainer = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(2),
            Background = ThemeResourceHelper.GetBrush(this, "ControlFillColorSecondaryBrush"),
            BorderBrush = ThemeResourceHelper.GetBrush(this, "ControlStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var segStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
        };

        var allBtn = new ToggleButton
        {
            Height = 26,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0),
            Content = new TextBlock { Text = "所有图层", FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
        };
        AutomationProperties.SetAutomationId(allBtn, "ToggleEyedropperAllLayers");
        AutomationProperties.SetName(allBtn, "取样所有图层");
        RegisterDynamicTooltip(allBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "取样所有可见图层（切换范围）", ShortcutAction.EyedropperToggleSampleSource));
        allBtn.Click += (_, _) =>
        {
            if (_updatingValues) return;
            vm.SetEyedropperSampleSource(InkEyedropperSampleSource.AllLayers);
            SyncValuesOnly();
            vm.RequestFocusCanvas();
        };

        var currentBtn = new ToggleButton
        {
            Height = 26,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0),
            Content = new TextBlock { Text = "当前图层", FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
        };
        AutomationProperties.SetAutomationId(currentBtn, "ToggleEyedropperCurrentLayer");
        AutomationProperties.SetName(currentBtn, "取样当前图层");
        RegisterDynamicTooltip(currentBtn, () => ColorSwatch.FormatDynamicTooltipWithParens(vm, "仅取样当前活动图层（切换范围）", ShortcutAction.EyedropperToggleSampleSource));
        currentBtn.Click += (_, _) =>
        {
            if (_updatingValues) return;
            vm.SetEyedropperSampleSource(InkEyedropperSampleSource.CurrentLayer);
            SyncValuesOnly();
            vm.RequestFocusCanvas();
        };

        segStack.Children.Add(allBtn);
        segStack.Children.Add(currentBtn);
        segContainer.Child = segStack;
        OptionsPanel.Children.Add(segContainer);

        var hintText = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = ThemeResourceHelper.GetBrush(this, "InspectorSecondaryTextBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
        };
        OptionsPanel.Children.Add(hintText);

        _valueSyncActions.Add(() =>
        {
            allBtn.IsChecked = vm.EyedropperSampleSource == InkEyedropperSampleSource.AllLayers;
            currentBtn.IsChecked = vm.EyedropperSampleSource == InkEyedropperSampleSource.CurrentLayer;
            hintText.Text = vm.IsEditingMask
                ? "蒙版编辑中 · 取样蒙版灰度"
                : "拖动实时对比取色";
        });
    }

    private Button CreatePresetEntryButton(string glyph, string automationId, string automationName, bool compact, out TextBlock presetText)
    {
        var presetBtn = new Button
        {
            Height = 28,
            Padding = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(4),
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
        };
        presetText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = compact ? 80 : 116,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 12,
        };
        presetBtn.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new FontIcon { Glyph = glyph, FontSize = 13 }, presetText },
        };
        AutomationProperties.SetAutomationId(presetBtn, automationId);
        AutomationProperties.SetName(presetBtn, automationName);
        return presetBtn;
    }

    private void AddDivider()
    {
        OptionsPanel.Children.Add(new Rectangle
        {
            Width = 1,
            Height = 18,
            VerticalAlignment = VerticalAlignment.Center,
            Fill = ThemeResourceHelper.GetBrush(this, "DividerStrokeColorDefaultBrush"),
        });
    }

    private void AddLiquifyOptions(StudioViewModel vm, bool compact)
    {
        string[] titles = ["推移", "膨胀", "收缩", "顺时针旋转", "逆时针旋转"];
        var flyout = new MenuFlyout();
        var modes = new RadioMenuFlyoutItem[titles.Length];
        for (int i = 0; i < titles.Length; i++)
        {
            var value = (InkLiquifyMode)i;
            var item = new RadioMenuFlyoutItem { Text = titles[i], GroupName = "LiquifyModes" };
            item.Click += (_, _) => vm.SetLiquifyMode(value);
            modes[i] = item;
            flyout.Items.Add(item);
        }
        var mode = new DropDownButton
        {
            Flyout = flyout,
            MinWidth = 110,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(mode, "液化模式");
        AutomationProperties.SetAutomationId(mode, "LiquifyMode");
        OptionsPanel.Children.Add(mode);

        const double min = StudioViewModel.MinLiquifyDiameter;
        const double max = StudioViewModel.MaxLiquifyDiameter;
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            StepFrequency = 0.002,
            Width = compact ? 80 : 112,
            IsThumbToolTipEnabled = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(slider, "液化直径");
        AutomationProperties.SetAutomationId(slider, "LiquifyDiameterSlider");
        slider.ValueChanged += (_, args) =>
        {
            if (!_updatingValues) vm.SetLiquifyDiameter(min * Math.Pow(max / min, args.NewValue));
        };
        OptionsPanel.Children.Add(slider);

        var diameter = new NumberBox
        {
            Minimum = min,
            Maximum = max,
            Width = 76,
            SmallChange = 1,
            LargeChange = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(diameter, "液化直径（像素）");
        AutomationProperties.SetAutomationId(diameter, "LiquifyDiameter");
        diameter.ValueChanged += (_, args) =>
        {
            if (_updatingValues) return;
            vm.SetLiquifyDiameter(args.NewValue);
            diameter.Value = vm.LiquifyDiameter;
        };
        OptionsPanel.Children.Add(diameter);
        OptionsPanel.Children.Add(new TextBlock { Text = "px", VerticalAlignment = VerticalAlignment.Center });

        _valueSyncActions.Add(() =>
        {
            int selected = (int)vm.LiquifyMode;
            mode.Content = titles[selected];
            AutomationProperties.SetItemStatus(mode, titles[selected]);
            modes[selected].IsChecked = true;
            slider.Value = Math.Log(vm.LiquifyDiameter / min) / Math.Log(max / min);
            diameter.Value = vm.LiquifyDiameter;
        });
    }

    private void AddMetricSlider(string label, double min, double max, string suffix, bool logScale, int decimals, Func<double> getter, Action<double> setter, double width)
    {
        var grid = new Grid { Width = width, VerticalAlignment = VerticalAlignment.Center };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid();
        var nameTb = new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = ThemeResourceHelper.GetBrush(this, "InspectorSecondaryTextBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var valTb = new TextBlock
        {
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        header.Children.Add(nameTb);
        header.Children.Add(valTb);
        Grid.SetRow(header, 0);

        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 1,
            StepFrequency = 0.002,
            IsThumbToolTipEnabled = false,
        };
        AutomationProperties.SetName(slider, label);
        Grid.SetRow(slider, 1);

        double ToNorm(double v)
        {
            double c = Math.Clamp(v, min, max);
            return logScale ? Math.Log(Math.Max(1e-6, c) / min) / Math.Log(max / min) : (c - min) / Math.Max(1e-6, max - min);
        }

        double FromNorm(double n) => logScale ? min * Math.Pow(max / min, n) : min + (max - min) * n;

        string FormatVal(double v) => decimals == 0 ? $"{(int)Math.Round(v)}{suffix}" : $"{v:F1}{suffix}";

        slider.ValueChanged += (_, args) =>
        {
            if (_updatingValues) return;
            double v = FromNorm(args.NewValue);
            valTb.Text = FormatVal(v);
            setter(v);
        };

        _valueSyncActions.Add(() =>
        {
            double v = getter();
            slider.Value = ToNorm(v);
            valTb.Text = FormatVal(v);
        });

        grid.Children.Add(header);
        grid.Children.Add(slider);
        OptionsPanel.Children.Add(grid);
    }

    private ToggleButton AddIconToggle(string glyph, string tip, string automationId, Func<bool> getter, Action<bool> setter)
    {
        var btn = new ToggleButton
        {
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0),
            Content = new FontIcon { Glyph = glyph, FontSize = 13 },
        };
        AutomationProperties.SetAutomationId(btn, automationId);
        AutomationProperties.SetName(btn, tip);
        ToolTipService.SetToolTip(btn, tip);
        btn.Click += (_, _) =>
        {
            if (!_updatingValues) setter(btn.IsChecked == true);
        };
        _valueSyncActions.Add(() => btn.IsChecked = getter());
        OptionsPanel.Children.Add(btn);
        return btn;
    }

    private ToggleButton AddLabeledToggle(string glyph, string text, string automationId, string tip, Func<bool> getter, Action<bool> setter)
    {
        var btn = new ToggleButton
        {
            Height = 28,
            Padding = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = glyph, FontSize = 12 },
                    new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        AutomationProperties.SetAutomationId(btn, automationId);
        AutomationProperties.SetName(btn, text);
        ToolTipService.SetToolTip(btn, tip);
        btn.Click += (_, _) =>
        {
            if (!_updatingValues) setter(btn.IsChecked == true);
        };
        _valueSyncActions.Add(() => btn.IsChecked = getter());
        OptionsPanel.Children.Add(btn);
        return btn;
    }

    private Button AddActionButton(string glyph, string text, string automationId, string tip, Action action)
    {
        var btn = new Button
        {
            Height = 28,
            Padding = new Thickness(8, 0, 8, 0),
            CornerRadius = new CornerRadius(4),
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                Children =
                {
                    new FontIcon { Glyph = glyph, FontSize = 12 },
                    new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        AutomationProperties.SetAutomationId(btn, automationId);
        AutomationProperties.SetName(btn, text);
        ToolTipService.SetToolTip(btn, tip);
        btn.Click += (_, _) => action();
        OptionsPanel.Children.Add(btn);
        return btn;
    }
}
