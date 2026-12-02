using System;
using System.Globalization;
using System.Linq;
using InkStone.App.Controls;
using InkStone.App.Models;
using InkStone.App.Shortcuts;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI;

namespace InkStone.App.Views;

public sealed partial class ColorStudioPanel : UserControl
{
    private StudioViewModel? _viewModel;
    private readonly WindowThemeChangeListener _themeListener = new();
    private bool _syncing;
    private (float H, float S, float V) _hsvState = (0.55f, 0.37f, 0.34f);
    private (float H, float S, float L) _hslState = (198f, 23f, 27f);
    private (float L, float A, float B) _labState = (31f, -6f, -9f);
    private bool _inGamut = true;
    private RgbColor? _lastSyncedColor;

    public ColorStudioPanel()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => SyncFromViewModel();
        ColorWheel.ColorChanged += OnWheelColorChanged;
        ColorWheel.ColorCommitted += OnWheelColorCommitted;

        var colorMenu = ColorSwatch.CreateColorContextFlyout(() => _viewModel);
        FgSwatchButton.ContextFlyout = colorMenu;
        BgSwatchButton.ContextFlyout = colorMenu;
        TransparentInkButton.ContextFlyout = colorMenu;
    }

    public StudioViewModel? ViewModel
    {
        get => _viewModel;
        set
        {
            if (ReferenceEquals(_viewModel, value)) return;
            if (_viewModel != null)
            {
                _viewModel.StateSynced -= OnViewModelStateSynced;
                _viewModel.ShortcutsDisplayChanged -= OnShortcutsDisplayChanged;
            }
            _viewModel = value;
            if (_viewModel != null)
            {
                _viewModel.StateSynced += OnViewModelStateSynced;
                _viewModel.ShortcutsDisplayChanged += OnShortcutsDisplayChanged;
                PopulatePaletteCombo();
                UpdateShortcutTooltips();
                SyncFromViewModel();
            }
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.StateSynced -= OnViewModelStateSynced;
            _viewModel.StateSynced += OnViewModelStateSynced;
            _viewModel.ShortcutsDisplayChanged -= OnShortcutsDisplayChanged;
            _viewModel.ShortcutsDisplayChanged += OnShortcutsDisplayChanged;
        }
        _themeListener.Attach(this, () => DispatcherQueue.TryEnqueue(SyncFromViewModel));
        PopulatePaletteCombo();
        UpdateShortcutTooltips();
        SyncFromViewModel();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.StateSynced -= OnViewModelStateSynced;
            _viewModel.ShortcutsDisplayChanged -= OnShortcutsDisplayChanged;
        }
        _themeListener.Detach();
    }

    private void OnViewModelStateSynced()
    {
        DispatcherQueue.TryEnqueue(SyncFromViewModel);
    }

    private void OnShortcutsDisplayChanged()
    {
        DispatcherQueue.TryEnqueue(UpdateShortcutTooltips);
    }

    private void UpdateShortcutTooltips()
    {
        ToolTipService.SetToolTip(
            SwapButton,
            ColorSwatch.FormatDynamicTooltipWithParens(_viewModel, "交换前景与背景色", ShortcutAction.ColorSwap));
        ToolTipService.SetToolTip(
            ResetButton,
            ColorSwatch.FormatDynamicTooltipWithParens(_viewModel, "恢复默认黑白", ShortcutAction.ColorResetDefault));
        ToolTipService.SetToolTip(
            TransparentInkButton,
            ColorSwatch.FormatDynamicTooltip(_viewModel, "透明色（画笔橡皮模式）", ShortcutAction.ColorToggleTransparent, "Alt+点击切换背景透明"));
        ToolTipService.SetToolTip(
            BgSwatchButton,
            ColorSwatch.FormatDynamicTooltip(_viewModel, "背景色", ShortcutAction.ColorSwap, "点击交换，右键可设透明"));
        ToolTipService.SetToolTip(
            FgSwatchButton,
            ColorSwatch.FormatDynamicTooltip(_viewModel, "前景色", ShortcutAction.ColorToggleTransparent, "点击编辑十六进制，右键更多操作"));
    }

    private void PopulatePaletteCombo()
    {
        if (_viewModel == null) return;
        _syncing = true;
        PaletteCombo.Items.Clear();
        foreach (var pal in _viewModel.ColorPalettes)
        {
            PaletteCombo.Items.Add(pal.Title);
        }
        PaletteCombo.SelectedIndex = Math.Clamp(_viewModel.SelectedPaletteIndex, 0, Math.Max(0, _viewModel.ColorPalettes.Count - 1));
        _syncing = false;
    }

    private void SyncFromViewModel()
    {
        if (_viewModel == null) return;
        _syncing = true;

        var mode = _viewModel.PickerMode;
        var targetModeItem = mode switch
        {
            ColorPickerMode.Hsb => ModeHsbItem,
            ColorPickerMode.Rgb => ModeRgbItem,
            ColorPickerMode.Hsl => ModeHslItem,
            ColorPickerMode.Lab => ModeLabItem,
            _ => ModeWheelItem,
        };
        if (!ReferenceEquals(ModeSelectorBar.SelectedItem, targetModeItem))
        {
            ModeSelectorBar.SelectedItem = targetModeItem;
        }

        UpdateWheelLayout(mode == ColorPickerMode.Wheel);
        HsbModePanel.Visibility = mode == ColorPickerMode.Hsb ? Visibility.Visible : Visibility.Collapsed;
        RgbModePanel.Visibility = mode == ColorPickerMode.Rgb ? Visibility.Visible : Visibility.Collapsed;
        HslModePanel.Visibility = mode == ColorPickerMode.Hsl ? Visibility.Visible : Visibility.Collapsed;
        LabModePanel.Visibility = mode == ColorPickerMode.Lab ? Visibility.Visible : Visibility.Collapsed;

        var fg = _viewModel.ForegroundColor;
        var bg = _viewModel.BackgroundColor;
        bool fgTransparent = _viewModel.IsTransparentForeground;
        bool bgTransparent = _viewModel.IsTransparentBackground;

        if (_lastSyncedColor == null || _lastSyncedColor.Value != fg)
        {
            _hsvState = PreserveHsv(fg);
            _hslState = PreserveHsl(fg);
            _labState = PreserveLab(fg);
            _inGamut = true;
            _lastSyncedColor = fg;
        }

        ColorSwatch.SetColor(ForegroundSwatch, FgSwatchButton, fg, isTransparent: fgTransparent, isForegroundSlot: true);
        ColorSwatch.SetColor(BackgroundSwatch, BgSwatchButton, bg, isTransparent: bgTransparent, isForegroundSlot: false);
        TransparentInkButton.IsChecked = fgTransparent;
        TransparentInkPreview.Background = CheckerboardBrushFactory.CreateBrush(TransparentInkPreview, 16, 16, cellDip: 4.0);
        TransparentInkPreview.BorderBrush = ThemeResourceHelper.GetBrush(
            this,
            fgTransparent ? "ControlOnImageFillColorDefaultBrush" : "ControlStrokeColorDefaultBrush");
        ColorWheel.IsDimmedForTransparent = fgTransparent;

        if (HexBox.FocusState == FocusState.Unfocused)
        {
            HexBox.Text = fgTransparent ? "透明" : fg.Hex;
        }

        AddSwatchButton.IsEnabled = !fgTransparent;
        ToolTipService.SetToolTip(
            AddSwatchButton,
            fgTransparent ? "透明色无需保存到色板" : "保存当前前景色到自定色板");

        ColorWheel.SetHsv(_hsvState.H, _hsvState.S, _hsvState.V);
        HsbHSlider.Value = _hsvState.H * 360.0;
        HsbSSlider.Value = _hsvState.S * 100.0;
        HsbBSlider.Value = _hsvState.V * 100.0;
        HsbHBox.Text = ((int)MathF.Round(_hsvState.H * 360f)).ToString(CultureInfo.InvariantCulture);
        HsbSBox.Text = ((int)MathF.Round(_hsvState.S * 100f)).ToString(CultureInfo.InvariantCulture);
        HsbBBox.Text = ((int)MathF.Round(_hsvState.V * 100f)).ToString(CultureInfo.InvariantCulture);

        RSlider.Value = fg.R * 255.0;
        GSlider.Value = fg.G * 255.0;
        BSlider.Value = fg.B * 255.0;
        RBox.Text = fg.R8.ToString(CultureInfo.InvariantCulture);
        GBox.Text = fg.G8.ToString(CultureInfo.InvariantCulture);
        BBox.Text = fg.B8.ToString(CultureInfo.InvariantCulture);

        HslHSlider.Value = _hslState.H;
        HslSSlider.Value = _hslState.S;
        HslLSlider.Value = _hslState.L;
        HslHBox.Text = ((int)MathF.Round(_hslState.H)).ToString(CultureInfo.InvariantCulture);
        HslSBox.Text = ((int)MathF.Round(_hslState.S)).ToString(CultureInfo.InvariantCulture);
        HslLBox.Text = ((int)MathF.Round(_hslState.L)).ToString(CultureInfo.InvariantCulture);

        LabLSlider.Value = _labState.L;
        LabASlider.Value = _labState.A;
        LabBSlider.Value = _labState.B;
        LabLBox.Text = ((int)MathF.Round(_labState.L)).ToString(CultureInfo.InvariantCulture);
        LabABox.Text = ((int)MathF.Round(_labState.A)).ToString(CultureInfo.InvariantCulture);
        LabBBox.Text = ((int)MathF.Round(_labState.B)).ToString(CultureInfo.InvariantCulture);
        GamutWarningBar.IsOpen = mode == ColorPickerMode.Lab && !_inGamut;

        bool expanded = _viewModel.IsPaletteExpanded;
        PaletteChevron.Glyph = expanded ? "\uE70D" : "\uE76C";
        PaletteCombo.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        AddSwatchButton.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        PaletteSwatchesHost.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        if (PaletteCombo.SelectedIndex != _viewModel.SelectedPaletteIndex && _viewModel.SelectedPaletteIndex < PaletteCombo.Items.Count)
        {
            PaletteCombo.SelectedIndex = _viewModel.SelectedPaletteIndex;
        }

        _syncing = false;

        RebuildRecentColors();
        RebuildPaletteSwatches();
    }

    private (float H, float S, float V) PreserveHsv(RgbColor color)
    {
        var next = ColorMathHelper.RgbToHsv(color);
        if (next.S <= 0.0005f || next.V <= 0.0005f) next.H = _hsvState.H;
        if (next.V <= 0.0005f) next.S = _hsvState.S;
        return next;
    }

    private (float H, float S, float L) PreserveHsl(RgbColor color)
    {
        var next = ColorMathHelper.RgbToHsl(color);
        if (next.S <= 0.05f || next.L <= 0.05f || next.L >= 99.95f) next.H = _hslState.H;
        if (next.L <= 0.05f || next.L >= 99.95f) next.S = _hslState.S;
        return next;
    }

    private (float L, float A, float B) PreserveLab(RgbColor color)
    {
        var next = ColorMathHelper.RgbToLab(color);
        if (next.L <= 0.05f || next.L >= 99.95f) return (next.L, _labState.A, _labState.B);
        return next;
    }

    private void RebuildRecentColors()
    {
        if (_viewModel == null) return;
        RecentColorsGrid.Children.Clear();
        RecentColorsGrid.ColumnDefinitions.Clear();

        for (int i = 0; i < 10; i++)
        {
            RecentColorsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (i < _viewModel.RecentColors.Count)
            {
                var c = _viewModel.RecentColors[i];
                var btn = CreateSwatchButton(c, $"历史颜色 {c.Hex}", isSelected: !_viewModel.IsTransparentForeground && c.Hex == _viewModel.ForegroundColor.Hex);
                Grid.SetColumn(btn, i);
                RecentColorsGrid.Children.Add(btn);
            }
            else
            {
                var slot = new Border
                {
                    Height = 22,
                    CornerRadius = new CornerRadius(4),
                    Background = PanelThemeHelper.GetBrush(this, "ControlFillColorDefaultBrush"),
                    BorderBrush = PanelThemeHelper.GetBrush(this, "ControlStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1),
                    Opacity = 0.45,
                };
                Grid.SetColumn(slot, i);
                RecentColorsGrid.Children.Add(slot);
            }
        }
    }

    private void RebuildPaletteSwatches()
    {
        if (_viewModel == null) return;
        PaletteSwatchesHost.Children.Clear();
        PaletteSwatchesHost.RowDefinitions.Clear();
        PaletteSwatchesHost.ColumnDefinitions.Clear();

        int idx = Math.Clamp(_viewModel.SelectedPaletteIndex, 0, Math.Max(0, _viewModel.ColorPalettes.Count - 1));
        if (_viewModel.ColorPalettes.Count == 0) return;
        var palette = _viewModel.ColorPalettes[idx];

        CustomPaletteEmptyText.Visibility = _viewModel.IsPaletteExpanded && palette.IsCustom && palette.Swatches.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!_viewModel.IsPaletteExpanded || palette.Swatches.Count == 0)
        {
            return;
        }

        const int cols = 8;
        int rows = (palette.Swatches.Count + cols - 1) / cols;
        for (int c = 0; c < cols; c++)
        {
            PaletteSwatchesHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (int r = 0; r < rows; r++)
        {
            PaletteSwatchesHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
        }
        PaletteSwatchesHost.ColumnSpacing = 4;
        PaletteSwatchesHost.RowSpacing = 4;

        for (int i = 0; i < palette.Swatches.Count; i++)
        {
            var sw = palette.Swatches[i];
            var btn = CreateSwatchButton(sw.Color, $"{sw.Name} {sw.Color.Hex}", isSelected: !_viewModel.IsTransparentForeground && sw.Color.Hex == _viewModel.ForegroundColor.Hex);
            if (palette.IsCustom)
            {
                int removeIdx = i;
                var menu = new MenuFlyout();
                var delItem = new MenuFlyoutItem { Text = "删除色块" };
                delItem.Click += (_, _) =>
                {
                    if (removeIdx >= 0 && removeIdx < palette.Swatches.Count)
                    {
                        palette.Swatches.RemoveAt(removeIdx);
                        RebuildPaletteSwatches();
                    }
                };
                menu.Items.Add(delItem);
                btn.ContextFlyout = menu;
            }
            Grid.SetRow(btn, i / cols);
            Grid.SetColumn(btn, i % cols);
            PaletteSwatchesHost.Children.Add(btn);
        }
    }

    private Button CreateSwatchButton(RgbColor color, string label, bool isSelected)
    {
        var btn = new Button
        {
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(color.ToWinUIColor()),
            BorderBrush = isSelected
                ? PanelThemeHelper.GetBrush(this, "ControlStrongStrokeColorDefaultBrush")
                : PanelThemeHelper.GetBrush(this, "ControlStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(isSelected ? 2 : 1),
        };
        ToolTipService.SetToolTip(btn, label);
        AutomationProperties.SetName(btn, label);
        btn.Click += (_, _) =>
        {
            _inGamut = true;
            _viewModel?.SetForegroundColor(color, remember: true);
            _viewModel?.RequestFocusCanvas();
        };
        return btn;
    }

    private void OnModeSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_syncing || _viewModel == null) return;
        if (sender.SelectedItem is SelectorBarItem item && int.TryParse(item.Tag?.ToString(), out int idx))
        {
            _viewModel.PickerMode = (ColorPickerMode)idx;
            SyncFromViewModel();
            ColorBodyScroll.ChangeView(null, 0, null, disableAnimation: true);
        }
    }

    private void OnModeSelectorSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || sender is not SelectorBar selector || selector.Items.Count == 0) return;

        double scale = selector.XamlRoot?.RasterizationScale ?? 1;
        double width = Math.Floor(e.NewSize.Width * scale / selector.Items.Count) / scale;
        foreach (var item in selector.Items)
        {
            var label = new TextBlock
            {
                Text = item.Text,
                FontFamily = item.FontFamily,
                FontSize = item.FontSize,
                FontWeight = item.FontWeight,
            };
            label.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            double inset = Math.Max(0, (width - label.DesiredSize.Width) * 0.5);
            Thickness padding = item.Padding;
            item.Padding = new Thickness(inset, padding.Top, inset, padding.Bottom);
            item.Width = width;
        }
    }

    private void UpdateWheelLayout(bool showWheel)
    {
        Visibility visibility = showWheel ? Visibility.Visible : Visibility.Collapsed;
        if (ColorWheel.Visibility == visibility) return;

        ColorWheel.Visibility = visibility;
        ColorControlSurface.HorizontalAlignment = showWheel ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        ColorControlSurface.ColumnSpacing = showWheel ? 0 : 6;
        ColorSurfaceSpacer.Width = showWheel ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        Grid.SetColumn(SwatchesGrid, showWheel ? 4 : 1);
        Grid.SetColumn(BottomLeftActions, showWheel ? 0 : 2);
        Grid.SetColumn(ResetButton, showWheel ? 4 : 3);
        HexBox.VerticalAlignment = SwatchesGrid.VerticalAlignment = showWheel ? VerticalAlignment.Top : VerticalAlignment.Center;
        BottomLeftActions.VerticalAlignment = ResetButton.VerticalAlignment = showWheel ? VerticalAlignment.Bottom : VerticalAlignment.Center;
    }

    private void OnColorBodySizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;

        Thickness padding = ColorBodyScroll.Padding;
        double contentWidth = e.NewSize.Width - padding.Left - padding.Right;
        double height = e.NewSize.Height - padding.Top - padding.Bottom;
        double available = Math.Min(height, Math.Max(188, height - 48));
        double side = Math.Clamp(Math.Min(contentWidth, available), 76, 256);
        side = Math.Floor(side / 4) * 4;

        // In a narrow inspector a few DIPs above the ring clear the hex field,
        // leaving the full width available for the wheel and its square.
        double CornerInset(double controlWidth, double controlHeight)
        {
            double dx = Math.Max(0, contentWidth * 0.5 - controlWidth);
            double hitRadius = side * 0.5 + 2; // ring inset 4, hit slop 6
            if (dx >= hitRadius) return 0;
            double dy = Math.Sqrt(hitRadius * hitRadius - dx * dx);
            return Math.Ceiling(Math.Max(0, controlHeight + dy - side * 0.5));
        }
        double top = Math.Max(CornerInset(HexBox.Width, HexBox.Height), CornerInset(SwatchesGrid.Width, SwatchesGrid.Height));
        double bottom = Math.Max(CornerInset(60.0, 28.0), CornerInset(ResetButton.Width, ResetButton.Height));
        ColorWheel.Margin = new Thickness(0, top, 0, bottom);
        if (ColorWheel.Width != side)
        {
            ColorWheel.Width = side;
            ColorWheel.Height = side;
        }
    }

    private void OnWheelColorChanged(RgbColor color, bool commit)
    {
        if (_syncing || _viewModel == null) return;
        _hsvState = (ColorWheel.Hue, ColorWheel.Saturation, ColorWheel.Brightness);
        _viewModel.PreviewForegroundColor(color);
        var foreground = _viewModel.ForegroundColor;
        bool fgTransparent = _viewModel.IsTransparentForeground;
        ColorSwatch.SetColor(ForegroundSwatch, FgSwatchButton, foreground, isTransparent: fgTransparent, isForegroundSlot: true);
        ColorWheel.IsDimmedForTransparent = fgTransparent;
        TransparentInkButton.IsChecked = fgTransparent;
        HexBox.Text = fgTransparent ? "透明" : foreground.Hex;
    }

    private void OnWheelColorCommitted()
    {
        if (_viewModel == null) return;
        var color = _viewModel.ForegroundColor;
        _hslState = PreserveHsl(color);
        _labState = PreserveLab(color);
        _inGamut = true;
        // Preserve the hue chosen on the wheel even when the result is black or gray.
        if (_viewModel.IsEditingMask) _hsvState = PreserveHsv(color);
        _lastSyncedColor = color;
        _viewModel.CommitForegroundColor();
    }

    private void OnHexKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            CommitHex();
            e.Handled = true;
        }
    }

    private void OnHexLostFocus(object sender, RoutedEventArgs e) => CommitHex();

    private void CommitHex()
    {
        if (_viewModel == null) return;
        string trimmed = HexBox.Text.Trim();
        if (trimmed == "透明" && _viewModel.IsTransparentForeground)
        {
            return;
        }
        if (RgbColor.TryParseHex(trimmed, out var parsed))
        {
            _inGamut = true;
            _viewModel.SetForegroundColor(parsed, remember: true);
        }
        else
        {
            HexBox.Text = _viewModel.IsTransparentForeground ? "透明" : _viewModel.ForegroundColor.Hex;
        }
    }

    private void OnHsbKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) { CommitHsb(); e.Handled = true; }
    }

    private void OnHsbLostFocus(object sender, RoutedEventArgs e) => CommitHsb();

    private static bool TryParseFinite(string text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    private void OnHsbSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _viewModel == null) return;
        ApplyHsb((float)(HsbHSlider.Value / 360.0), (float)(HsbSSlider.Value / 100.0), (float)(HsbBSlider.Value / 100.0), remember: false);
    }

    private void CommitHsb()
    {
        if (_syncing || _viewModel == null) return;
        float h = TryParseFinite(HsbHBox.Text, out float ph) ? Math.Clamp(ph, 0f, 360f) / 360f : _hsvState.H;
        float s = TryParseFinite(HsbSBox.Text, out float ps) ? Math.Clamp(ps, 0f, 100f) / 100f : _hsvState.S;
        float v = TryParseFinite(HsbBBox.Text, out float pv) ? Math.Clamp(pv, 0f, 100f) / 100f : _hsvState.V;
        ApplyHsb(h, s, v, remember: true);
    }

    private void ApplyHsb(float hue, float saturation, float brightness, bool remember)
    {
        _hsvState = (hue, saturation, brightness);
        var color = ColorMathHelper.HsvToRgb(hue, saturation, brightness);
        _hslState = PreserveHsl(color);
        _labState = ColorMathHelper.RgbToLab(color);
        _inGamut = true;
        _lastSyncedColor = color;
        _viewModel?.SetForegroundColor(color, remember);
    }

    private void OnRgbSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _viewModel == null) return;
        var color = new RgbColor((float)(RSlider.Value / 255.0), (float)(GSlider.Value / 255.0), (float)(BSlider.Value / 255.0));
        _hsvState = PreserveHsv(color);
        _hslState = PreserveHsl(color);
        _labState = ColorMathHelper.RgbToLab(color);
        _inGamut = true;
        _lastSyncedColor = color;
        _viewModel.SetForegroundColor(color, remember: false);
    }

    private void OnRgbBoxKeyDown(object sender, KeyRoutedEventArgs e) { if (e.Key == VirtualKey.Enter) { CommitRgbBoxes(); e.Handled = true; } }
    private void OnRgbBoxLostFocus(object sender, RoutedEventArgs e) => CommitRgbBoxes();

    private void CommitRgbBoxes()
    {
        if (_syncing || _viewModel == null) return;
        float r = TryParseFinite(RBox.Text, out float pr) ? Math.Clamp(pr, 0f, 255f) / 255f : _viewModel.ForegroundColor.R;
        float g = TryParseFinite(GBox.Text, out float pg) ? Math.Clamp(pg, 0f, 255f) / 255f : _viewModel.ForegroundColor.G;
        float b = TryParseFinite(BBox.Text, out float pb) ? Math.Clamp(pb, 0f, 255f) / 255f : _viewModel.ForegroundColor.B;
        _viewModel.SetForegroundColor(new RgbColor(r, g, b), remember: true);
    }

    private void OnHslSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _viewModel == null) return;
        _hslState = ((float)HslHSlider.Value, (float)HslSSlider.Value, (float)HslLSlider.Value);
        var color = ColorMathHelper.HslToRgb(_hslState.H, _hslState.S, _hslState.L);
        _hsvState = PreserveHsv(color);
        _labState = ColorMathHelper.RgbToLab(color);
        _inGamut = true;
        _lastSyncedColor = color;
        _viewModel.SetForegroundColor(color, remember: false);
    }

    private void OnHslBoxKeyDown(object sender, KeyRoutedEventArgs e) { if (e.Key == VirtualKey.Enter) { CommitHslBoxes(); e.Handled = true; } }
    private void OnHslBoxLostFocus(object sender, RoutedEventArgs e) => CommitHslBoxes();

    private void CommitHslBoxes()
    {
        if (_syncing || _viewModel == null) return;
        float h = TryParseFinite(HslHBox.Text, out float ph) ? Math.Clamp(ph, 0f, 360f) : _hslState.H;
        float s = TryParseFinite(HslSBox.Text, out float ps) ? Math.Clamp(ps, 0f, 100f) : _hslState.S;
        float l = TryParseFinite(HslLBox.Text, out float pl) ? Math.Clamp(pl, 0f, 100f) : _hslState.L;
        _hslState = (h, s, l);
        var color = ColorMathHelper.HslToRgb(h, s, l);
        _lastSyncedColor = color;
        _viewModel.SetForegroundColor(color, remember: true);
    }

    private void OnLabSliderChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncing || _viewModel == null) return;
        _labState = ((float)LabLSlider.Value, (float)LabASlider.Value, (float)LabBSlider.Value);
        var (color, inGamut) = ColorMathHelper.LabToRgb(_labState.L, _labState.A, _labState.B);
        _inGamut = inGamut;
        _hsvState = PreserveHsv(color);
        _hslState = PreserveHsl(color);
        _lastSyncedColor = color;
        _viewModel.SetForegroundColor(color, remember: false);
    }

    private void OnLabBoxKeyDown(object sender, KeyRoutedEventArgs e) { if (e.Key == VirtualKey.Enter) { CommitLabBoxes(); e.Handled = true; } }
    private void OnLabBoxLostFocus(object sender, RoutedEventArgs e) => CommitLabBoxes();

    private void CommitLabBoxes()
    {
        if (_syncing || _viewModel == null) return;
        float l = TryParseFinite(LabLBox.Text, out float pl) ? Math.Clamp(pl, 0f, 100f) : _labState.L;
        float a = TryParseFinite(LabABox.Text, out float pa) ? Math.Clamp(pa, -128f, 127f) : _labState.A;
        float b = TryParseFinite(LabBBox.Text, out float pb) ? Math.Clamp(pb, -128f, 127f) : _labState.B;
        _labState = (l, a, b);
        var (color, inGamut) = ColorMathHelper.LabToRgb(l, a, b);
        _inGamut = inGamut;
        _lastSyncedColor = color;
        _viewModel.SetForegroundColor(color, remember: true);
    }

    private void OnSliderCommit(object sender, PointerRoutedEventArgs e) => CommitSliderColor();

    private void CommitSliderColor()
    {
        _viewModel?.RememberCurrentColor();
        RebuildRecentColors();
    }

    private void OnEditForegroundColorClick(object sender, RoutedEventArgs e)
    {
        if (HexBox.Focus(FocusState.Programmatic)) HexBox.SelectAll();
    }

    private void OnSwapColorsClick(object sender, RoutedEventArgs e)
    {
        _viewModel?.SwapColors();
        _viewModel?.RequestFocusCanvas();
    }

    private void OnResetColorsClick(object sender, RoutedEventArgs e)
    {
        _viewModel?.ResetColors();
        _viewModel?.RequestFocusCanvas();
    }

    private void OnTransparentInkClick(object sender, RoutedEventArgs e)
    {
        if (_syncing || _viewModel == null) return;
        bool altDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (altDown)
        {
            _viewModel.ToggleBackgroundTransparent();
            // Keep toggle visual synchronized with foreground transparency state.
            TransparentInkButton.IsChecked = _viewModel.IsTransparentForeground;
        }
        else
        {
            _viewModel.ToggleTransparentForeground();
        }
        _viewModel.RequestFocusCanvas();
    }

    private void OnTogglePaletteClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        _viewModel.IsPaletteExpanded = !_viewModel.IsPaletteExpanded;
        SyncFromViewModel();
    }

    private void OnPaletteSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _viewModel == null || PaletteCombo.SelectedIndex < 0) return;
        _viewModel.SelectedPaletteIndex = PaletteCombo.SelectedIndex;
        RebuildPaletteSwatches();
    }

    private void OnAddCustomSwatchClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel == null || _viewModel.IsTransparentForeground) return;
        _viewModel.AddCustomSwatch(_viewModel.ForegroundColor);
        int customIdx = _viewModel.ColorPalettes.ToList().FindIndex(p => p.IsCustom);
        if (customIdx >= 0)
        {
            _viewModel.SelectedPaletteIndex = customIdx;
        }
        _viewModel.IsPaletteExpanded = true;
        SyncFromViewModel();
    }
}
