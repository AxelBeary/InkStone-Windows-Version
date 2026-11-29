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

    private bool _compact;

    public BottomBar()
    {
        InitializeComponent();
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
            if (_viewModel != null)
            {
                _viewModel.StateSynced -= Refresh;
            }
            _viewModel = value;
            if (_viewModel != null)
            {
                _viewModel.StateSynced += Refresh;
            }
            _builtTool = null;
            Refresh();
        }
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

    private void RebuildToolOptions()
    {
        OptionsPanel.Children.Clear();
        _valueSyncActions.Clear();
        if (_viewModel == null) return;
        var vm = _viewModel;
        bool compact = _builtCompact;
        OptionsPanel.Spacing = compact ? 6 : 8;

        if (vm.ActiveTool != InkTool.Brush)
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
                var presetBtn = new Button
                {
                    Height = 28,
                    Padding = new Thickness(8, 0, 8, 0),
                    CornerRadius = new CornerRadius(4),
                    Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                };
                var presetText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MaxWidth = compact ? 84 : 120, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 };
                presetBtn.Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { new FontIcon { Glyph = "\uEE56", FontSize = 13 }, presetText },
                };
                AutomationProperties.SetAutomationId(presetBtn, "BtnBottomBrushPreset");
                AutomationProperties.SetName(presetBtn, "打开笔刷库");
                ToolTipService.SetToolTip(presetBtn, "打开笔刷库 (Ctrl+Shift+B)");
                presetBtn.Click += (_, _) => vm.RequestShowBrushLibrary();
                OptionsPanel.Children.Add(presetBtn);
                _valueSyncActions.Add(() => presetText.Text = vm.SelectedPresetTitle);
                AddDivider();

                AddMetricSlider("笔尖", 1, 512, "px", true, 1, () => vm.BrushSize, v => vm.SetBrushSize((float)v), compact ? 84 : 112);
                AddIconToggle("\uE76D", "压感控制大小", "TogglePressureSize", () => vm.BrushProfile.IsPressureSizeEnabled,
                    v => vm.UpdateBrushProfile(p => { p.IsPressureSizeEnabled = v; return p; }));
                AddDivider();

                AddMetricSlider("不透明度", 1, 100, "%", false, 0, () => vm.BrushOpacity * 100.0, v => vm.SetActiveToolOpacity((float)(v / 100.0)), compact ? 84 : 104);
                AddIconToggle("\uE793", "压感控制不透明度", "TogglePressureOpacity", () => vm.BrushProfile.IsPressureOpacityEnabled,
                    v => vm.UpdateBrushProfile(p => { p.IsPressureOpacityEnabled = v; return p; }));
                AddDivider();

                AddMetricSlider("流量", 1, 100, "%", false, 0, () => vm.BrushProfile.Flow * 100.0,
                    v => vm.UpdateBrushProfile(p => { p.Flow = Math.Clamp((float)(v / 100.0), 0.01f, 1f); return p; }), compact ? 76 : 96);
                AddIconToggle("\uEB42", "压感控制流量", "TogglePressureFlow", () => vm.BrushProfile.IsPressureFlowEnabled,
                    v => vm.UpdateBrushProfile(p => { p.IsPressureFlowEnabled = v; return p; }));
                AddDivider();

                AddLabeledToggle("\uE790", "颜料混色", "TogglePigment", "模拟 Kubelka-Munk 颜料混色", () => vm.PigmentMixing,
                    v => { vm.PigmentMixing = v; vm.ApplyActiveBrushToEngine(); });
                break;
            }

            case InkTool.Eraser:
            {
                AddMetricSlider("笔尖", 1, 512, "px", true, 1, () => vm.EraserSize, v => vm.SetBrushSize((float)v), compact ? 84 : 112);
                AddIconToggle("\uE76D", "压感控制大小", "ToggleEraserPressureSize", () => vm.EraserPressureSize,
                    v => { vm.EraserPressureSize = v; vm.ApplyActiveBrushToEngine(); });
                AddDivider();
                AddMetricSlider("不透明度", 1, 100, "%", false, 0, () => vm.EraserOpacity * 100.0, v => vm.SetActiveToolOpacity((float)(v / 100.0)), compact ? 84 : 104);
                AddIconToggle("\uE793", "压感控制不透明度", "ToggleEraserPressureOpacity", () => vm.EraserPressureOpacity,
                    v => { vm.EraserPressureOpacity = v; vm.ApplyActiveBrushToEngine(); });
                AddDivider();
                AddMetricSlider("硬度", 0, 100, "%", false, 0, () => vm.EraserHardness * 100.0,
                    v => { vm.EraserHardness = (float)(v / 100.0); vm.ApplyActiveBrushToEngine(); }, compact ? 76 : 96);
                break;
            }

            case InkTool.Smudge:
            {
                AddMetricSlider("笔尖", 1, 512, "px", true, 1, () => vm.BrushSize, v => vm.SetBrushSize((float)v), compact ? 76 : 100);
                AddLabeledToggle("\uE8B9", "抖动", "ToggleSmudgeDither", "减轻 8 位色阶断层", () => vm.SmudgeDither,
                    v => { vm.SmudgeDither = v; vm.ApplyActiveBrushToEngine(); });
                AddDivider();
                AddMetricSlider("不透明度", 1, 100, "%", false, 0, () => vm.BrushOpacity * 100.0, v => vm.SetActiveToolOpacity((float)(v / 100.0)), compact ? 76 : 96);
                AddLabeledToggle("\uE790", "颜料混色", "ToggleSmudgePigment", "颜料混色涂抹", () => vm.PigmentMixing,
                    v => { vm.PigmentMixing = v; vm.ApplyActiveBrushToEngine(); });
                AddDivider();
                AddMetricSlider("融合", 1, 100, "%", false, 0, () => vm.SmudgeStrength * 100.0,
                    v => { vm.SmudgeStrength = (float)(v / 100.0); vm.ApplyActiveBrushToEngine(); }, compact ? 72 : 90);
                AddLabeledToggle("\uE72E", "双轴锁定", "ToggleAxisLock", "解除后沿笔向拖带", () => vm.SmudgeAxisLock,
                    v => { vm.SmudgeAxisLock = v; vm.ApplyActiveBrushToEngine(); Refresh(); });
                if (!vm.SmudgeAxisLock)
                {
                    AddMetricSlider("拖带", 0, 100, "%", false, 0, () => vm.SmudgeDrag * 100.0,
                        v => { vm.SmudgeDrag = (float)(v / 100.0); vm.ApplyActiveBrushToEngine(); }, compact ? 72 : 90);
                }
                break;
            }

            case InkTool.Willow:
            {
                AddLabeledToggle("\uE790", "铺色", "ToggleWillowFill", "柳叶铺色模式 (Shift+K)",
                    () => vm.WillowMode == InkWillowMode.Fill, _ => { vm.WillowMode = InkWillowMode.Fill; Refresh(); });
                AddLabeledToggle("\uE75C", "擦除", "ToggleWillowErase", "柳叶擦除模式 (Shift+K)",
                    () => vm.WillowMode == InkWillowMode.Erase, _ => { vm.WillowMode = InkWillowMode.Erase; Refresh(); });
                AddDivider();
                AddMetricSlider("不透明度", 1, 100, "%", false, 0, () => vm.WillowOpacity * 100.0, v => vm.SetActiveToolOpacity((float)(v / 100.0)), 104);
                AddDivider();
                AddLabeledToggle("\uE790", "颜料混色", "ToggleWillowPigment", "颜料混色铺色", () => vm.PigmentMixing && vm.WillowMode == InkWillowMode.Fill,
                    v => { vm.PigmentMixing = v; vm.ApplyActiveBrushToEngine(); });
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
                    AddActionButton("\uE895", "反选", "BtnWandInvert", "反选 (Ctrl+Shift+I)", () => vm.InvertSelection());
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
                    AddActionButton("\uE895", "反选", "BtnLassoInvert", "反选 (Ctrl+Shift+I)", () => vm.InvertSelection());
                    AddActionButton("\uE711", "取消选择", "BtnLassoDeselect", "取消选择 (Ctrl+D)", () => vm.ClearSelection());
                }
                break;
            }

            case InkTool.Move:
            case InkTool.Transform:
            {
                AddActionButton("\uE748", "水平翻转", "BtnXfFlipH", "水平翻转选区或图层", () => vm.TransformFlipHorizontal());
                AddActionButton("\uE74A", "垂直翻转", "BtnXfFlipV", "垂直翻转选区或图层", () => vm.TransformFlipVertical());
                AddActionButton("\uE7AD", "旋转 90°", "BtnXfRot90", "顺时针旋转 90°", () => vm.TransformRotate90CW());
                AddDivider();
                AddActionButton("\uE73E", "应用", "BtnXfApply", "应用变换 (Enter)", () => vm.ApplyTransform());
                AddActionButton("\uE711", "取消", "BtnXfCancel", "取消变换 (Esc)", () => vm.CancelTransform());
                break;
            }

            case InkTool.Picker:
            {
                OptionsPanel.Children.Add(new TextBlock
                {
                    Text = "取样所有可见图层 · 拖动实时对比取色",
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    Foreground = ThemeResourceHelper.GetBrush(this, "InspectorSecondaryTextBrush"),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                break;
            }

            default:
            {
                AddActionButton("\uE740", "适合窗口", "BtnBottomFit", "适合窗口 (Ctrl+0)", () => vm.FitToWindow());
                AddActionButton("\uE71E", "100%", "BtnBottomActual", "实际像素 (Ctrl+1)", () => vm.ActualPixels());
                break;
            }
        }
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

    private void AddIconToggle(string glyph, string tip, string automationId, Func<bool> getter, Action<bool> setter)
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
    }

    private void AddLabeledToggle(string glyph, string text, string automationId, string tip, Func<bool> getter, Action<bool> setter)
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
    }

    private void AddActionButton(string glyph, string text, string automationId, string tip, Action action)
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
    }
}
