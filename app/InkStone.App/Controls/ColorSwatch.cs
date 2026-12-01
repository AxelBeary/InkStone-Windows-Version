using System;
using InkStone.App.Models;
using InkStone.App.Shortcuts;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace InkStone.App.Controls;

internal static class ColorSwatch
{
    internal static void SetColor(Border swatch, Button button, RgbColor color) =>
        SetColor(swatch, button, color, isTransparent: false, isForegroundSlot: false);

    internal static void SetColor(Border swatch, Button button, RgbColor color, bool isTransparent, bool isForegroundSlot = false)
    {
        if (isTransparent)
        {
            double w = swatch.Width > 0 ? swatch.Width : 22.0;
            double h = swatch.Height > 0 ? swatch.Height : 22.0;
            swatch.Background = CheckerboardBrushFactory.CreateBrush(swatch, w, h, cellDip: 4.5);
            swatch.BorderBrush = ThemeResourceHelper.GetBrush(
                swatch,
                isForegroundSlot ? "AccentFillColorDefaultBrush" : "ControlStrongStrokeColorDefaultBrush");
            swatch.BorderThickness = new Thickness(isForegroundSlot ? 1.5 : 1.0);
            AutomationProperties.SetItemStatus(button, "透明");
            return;
        }

        // Never mutate an existing SolidColorBrush in place: XAML ThemeResources and transparent mode
        // (AccentFillColorDefaultBrush / ControlStrongStrokeColorDefaultBrush) share global brush
        // instances across the process, so mutating .Color would corrupt app-wide WinUI controls.
        var fill = color.ToWinUIColor();
        if (swatch.Background is not SolidColorBrush currentBg || !currentBg.Color.Equals(fill))
        {
            swatch.Background = new SolidColorBrush(fill);
        }

        // The outline should remain visible even when both swatches contain the same color.
        bool light = ColorMathHelper.RgbToLab(color).L >= 50f;
        var outline = light ? Colors.Black : Colors.White;
        if (swatch.BorderBrush is not SolidColorBrush currentStroke || !currentStroke.Color.Equals(outline))
        {
            swatch.BorderBrush = new SolidColorBrush(outline);
        }
        swatch.BorderThickness = new Thickness(1.0);
        AutomationProperties.SetItemStatus(button, color.Hex);
    }

    /// <summary>
    /// Creates a shared dynamic Fluent ContextFlyout for FG/BG swatches and the Transparent Ink tile.
    /// Recomputes right-aligned shortcut hints dynamically on every Opening event (zero hardcoded keys).
    /// </summary>
    internal static MenuFlyout CreateColorContextFlyout(Func<StudioViewModel?> getViewModel)
    {
        var flyout = new MenuFlyout();

        var toggleFgTransparent = new ToggleMenuFlyoutItem
        {
            Text = "透明色（画笔橡皮模式）",
        };
        toggleFgTransparent.Click += (_, _) =>
        {
            var vm = getViewModel();
            if (vm == null) return;
            vm.ToggleTransparentForeground();
            vm.RequestFocusCanvas();
        };

        var toggleBgTransparent = new ToggleMenuFlyoutItem
        {
            Text = "将背景色设为透明",
        };
        toggleBgTransparent.Click += (_, _) =>
        {
            var vm = getViewModel();
            if (vm == null) return;
            vm.ToggleBackgroundTransparent();
            vm.RequestFocusCanvas();
        };

        var swapItem = new MenuFlyoutItem
        {
            Text = "交换前景与背景色",
            Icon = new FontIcon { Glyph = "\uE8AB" },
        };
        swapItem.Click += (_, _) =>
        {
            var vm = getViewModel();
            if (vm == null) return;
            vm.SwapColors();
            vm.RequestFocusCanvas();
        };

        var resetItem = new MenuFlyoutItem
        {
            Text = "恢复默认黑白色",
            Icon = new FontIcon { Glyph = "\uE777" },
        };
        resetItem.Click += (_, _) =>
        {
            var vm = getViewModel();
            if (vm == null) return;
            vm.ResetColors();
            vm.RequestFocusCanvas();
        };

        flyout.Items.Add(toggleFgTransparent);
        flyout.Items.Add(toggleBgTransparent);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(swapItem);
        flyout.Items.Add(resetItem);

        flyout.Opening += (_, _) =>
        {
            var vm = getViewModel();
            if (vm == null) return;
            toggleFgTransparent.IsChecked = vm.IsTransparentForeground;
            toggleBgTransparent.IsChecked = vm.IsTransparentBackground;

            var shortcuts = vm.ShortcutDisplayProvider;
            toggleFgTransparent.KeyboardAcceleratorTextOverride = shortcuts?.FormatShortcut(ShortcutAction.ColorToggleTransparent) ?? string.Empty;
            toggleBgTransparent.KeyboardAcceleratorTextOverride = shortcuts?.FormatShortcut(ShortcutAction.ColorToggleBackgroundTransparent) ?? string.Empty;
            swapItem.KeyboardAcceleratorTextOverride = shortcuts?.FormatShortcut(ShortcutAction.ColorSwap) ?? string.Empty;
            resetItem.KeyboardAcceleratorTextOverride = shortcuts?.FormatShortcut(ShortcutAction.ColorResetDefault) ?? string.Empty;
        };

        return flyout;
    }

    internal static string FormatDynamicTooltip(StudioViewModel? vm, string baseText, ShortcutAction action, string? extra = null)
    {
        if (vm?.ShortcutDisplayProvider is { } provider)
        {
            return provider.FormatTooltip(baseText, action, extra);
        }
        return string.IsNullOrEmpty(extra) ? baseText : $"{baseText} · {extra}";
    }

    internal static string FormatDynamicTooltipWithParens(StudioViewModel? vm, string baseText, ShortcutAction action)
    {
        if (vm?.ShortcutDisplayProvider is { } provider)
        {
            return provider.FormatTooltipWithParens(baseText, action);
        }
        return baseText;
    }
}
