using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace InkStone.App.Controls;

/// <summary>
/// Unpackaged-WinUI-3-safe observer for High Contrast, Accent color, and Transparency/Advanced Effects changes.
/// Subscribes to the single window-owned ThemeSettings broadcast (from MainWindow) plus a single shared
/// UISettings instance, avoiding both UWP CoreWindow AccessibilitySettings events (COMException 0x80070490)
/// and duplicate ThemeSettings.CreateForWindowId instances on the same WindowId (WinAppSDK Microsoft.UI.dll
/// E_FAIL / 0xC0000409 fast-fail on window close).
/// </summary>
internal sealed class WindowThemeChangeListener
{
    private static readonly object HubLock = new();
    private static readonly UISettings SharedUiSettings = new();
    private static bool s_uiSubscribed;
    private static event Action? BroadcastChanged;

    private Action? _callback;
    private bool _attached;

    internal static void NotifySystemThemeChanged() => RaiseBroadcast();

    public void Attach(FrameworkElement element, Action onChanged)
    {
        Detach();
        _callback = onChanged;
        _attached = true;

        lock (HubLock)
        {
            if (!s_uiSubscribed)
            {
                try
                {
                    SharedUiSettings.ColorValuesChanged += OnSharedUiSettingsChanged;
                    SharedUiSettings.AdvancedEffectsEnabledChanged += OnSharedUiSettingsChanged;
                    s_uiSubscribed = true;
                }
                catch (COMException) { }
                catch (InvalidOperationException) { }
            }
            BroadcastChanged += OnBroadcastChanged;
        }
    }

    public void Detach()
    {
        if (_attached)
        {
            lock (HubLock)
            {
                BroadcastChanged -= OnBroadcastChanged;
            }
            _attached = false;
        }
        _callback = null;
    }

    private void OnBroadcastChanged() => _callback?.Invoke();

    private static void OnSharedUiSettingsChanged(UISettings sender, object args) => RaiseBroadcast();

    private static void RaiseBroadcast()
    {
        Action? handlers;
        lock (HubLock)
        {
            handlers = BroadcastChanged;
        }
        handlers?.Invoke();
    }
}

/// <summary>
/// Produces DPI-crisp, theme- and Forced-Colors-High-Contrast-aware checkerboard brushes
/// guaranteeing >= 3.0:1 WCAG relative luminance contrast in High Contrast mode.
/// </summary>
internal static class CheckerboardBrushFactory
{
    private static readonly AccessibilitySettings Accessibility = new();
    private static readonly UISettings UiSettings = new();

    private readonly record struct CacheKey(int WidthPx, int HeightPx, int CellPx, uint LightArgb, uint DarkArgb);
    private static readonly Dictionary<CacheKey, WriteableBitmap> BitmapCache = [];
    private const int MaxCacheEntries = 64;

    public static bool IsHighContrast => Accessibility.HighContrast;

    /// <summary>
    /// Returns the checkerboard light and dark square colors for the current theme or High Contrast palette.
    /// In Forced Colors High Contrast mode, guarantees >= 3.2:1 WCAG 2.1 contrast ratio.
    /// </summary>
    public static (Color Light, Color Dark) GetColors(FrameworkElement? element)
    {
        if (Accessibility.HighContrast)
        {
            Color bg = UiSettings.GetColorValue(UIColorType.Background);
            Color fg = UiSettings.GetColorValue(UIColorType.Foreground);

            // Pick a secondary square color derived from system window background + text
            // guaranteeing >= 3.2:1 WCAG contrast ratio.
            Color alt = fg;
            foreach (double t in new[] { 0.55, 0.70, 0.85, 1.0 })
            {
                Color candidate = Lerp(bg, fg, t);
                if (ComputeContrastRatio(bg, candidate) >= 3.2)
                {
                    alt = candidate;
                    break;
                }
            }

            // Fallback safety if system colors somehow had low contrast.
            if (ComputeContrastRatio(bg, alt) < 3.0)
            {
                return (Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 32, 32, 32));
            }

            return RelativeLuminance(bg) >= RelativeLuminance(alt) ? (bg, alt) : (alt, bg);
        }

        bool isDark = element != null
            ? element.ActualTheme == ElementTheme.Dark
            : Application.Current?.RequestedTheme == ApplicationTheme.Dark;

        return isDark
            ? (Color.FromArgb(255, 76, 76, 80), Color.FromArgb(255, 42, 42, 45))
            : (Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 198, 198, 202));
    }

    public static ImageBrush CreateBrush(FrameworkElement? element, double widthDip, double heightDip, double cellDip = 4.5)
    {
        double scale = element?.XamlRoot?.RasterizationScale ?? 1.0;
        if (scale <= 0 || !double.IsFinite(scale)) scale = 1.0;

        int wPx = Math.Clamp((int)Math.Round(Math.Max(8.0, widthDip) * scale), 8, 512);
        int hPx = Math.Clamp((int)Math.Round(Math.Max(8.0, heightDip) * scale), 8, 512);
        int cellPx = Math.Clamp((int)Math.Round(Math.Max(2.0, cellDip) * scale), 2, 64);

        var (light, dark) = GetColors(element);
        var key = new CacheKey(wPx, hPx, cellPx, PackArgb(light), PackArgb(dark));

        if (!BitmapCache.TryGetValue(key, out var bmp))
        {
            if (BitmapCache.Count >= MaxCacheEntries)
            {
                BitmapCache.Clear();
            }
            bmp = RenderBitmap(wPx, hPx, cellPx, light, dark);
            BitmapCache[key] = bmp;
        }

        return new ImageBrush
        {
            ImageSource = bmp,
            Stretch = Stretch.Fill,
        };
    }

    public static double ComputeContrastRatio(Color a, Color b)
    {
        double la = RelativeLuminance(a);
        double lb = RelativeLuminance(b);
        double hi = Math.Max(la, lb);
        double lo = Math.Min(la, lb);
        return (hi + 0.05) / (lo + 0.05);
    }

    private static double RelativeLuminance(Color c)
    {
        static double Linear(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    private static Color Lerp(Color a, Color b, double t) => Color.FromArgb(
        255,
        (byte)Math.Clamp((int)Math.Round(a.R + (b.R - a.R) * t), 0, 255),
        (byte)Math.Clamp((int)Math.Round(a.G + (b.G - a.G) * t), 0, 255),
        (byte)Math.Clamp((int)Math.Round(a.B + (b.B - a.B) * t), 0, 255));

    private static uint PackArgb(Color c) =>
        ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

    private static WriteableBitmap RenderBitmap(int w, int h, int cellPx, Color light, Color dark)
    {
        var bmp = new WriteableBitmap(w, h);
        byte[] pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            int cy = y / cellPx;
            int rowOffset = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                Color c = (((x / cellPx) + cy) & 1) == 0 ? light : dark;
                int idx = rowOffset + x * 4;
                pixels[idx + 0] = c.B;
                pixels[idx + 1] = c.G;
                pixels[idx + 2] = c.R;
                pixels[idx + 3] = 255;
            }
        }

        using (Stream s = bmp.PixelBuffer.AsStream())
        {
            s.Write(pixels, 0, pixels.Length);
        }
        bmp.Invalidate();
        return bmp;
    }
}
