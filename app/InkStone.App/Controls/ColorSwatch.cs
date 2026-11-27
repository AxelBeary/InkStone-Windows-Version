using InkStone.App.Models;
using Microsoft.UI;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace InkStone.App.Controls;

internal static class ColorSwatch
{
    internal static void SetColor(Border swatch, Button button, RgbColor color)
    {
        var fill = color.ToWinUIColor();
        if (swatch.Background is SolidColorBrush current)
        {
            if (current.Color.Equals(fill)) return;
            current.Color = fill;
        }
        else
        {
            swatch.Background = new SolidColorBrush(fill);
        }

        // The outline should remain visible even when both swatches contain the same color.
        bool light = ColorMathHelper.RgbToLab(color).L >= 50f;
        var outline = light ? Colors.Black : Colors.White;
        if (swatch.BorderBrush is SolidColorBrush stroke) stroke.Color = outline;
        else swatch.BorderBrush = new SolidColorBrush(outline);
        AutomationProperties.SetItemStatus(button, color.Hex);
    }
}
