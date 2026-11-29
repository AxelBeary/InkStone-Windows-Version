using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using InkStone.App.Native;

namespace InkStone.App.Models;

public enum StudioPanelKind
{
    Color = 0,
    Parameters = 1,
    Layers = 2,
    Library = 3,
    StrokeOptimization = 4,
}

public enum ColorPickerMode
{
    Wheel = 0,
    Rgb = 1,
    Hsl = 2,
    Lab = 3,
    Hsb = 4,
}

public static class StudioLabels
{
    public static string Title(this StudioPanelKind kind) => kind switch
    {
        StudioPanelKind.Color => "颜色",
        StudioPanelKind.Parameters => "笔刷设置",
        StudioPanelKind.StrokeOptimization => "笔迹优化",
        StudioPanelKind.Layers => "图层",
        StudioPanelKind.Library => "笔刷库",
        _ => string.Empty,
    };

    public static (double Width, double Height) DefaultFloatingSize(this StudioPanelKind kind) => kind switch
    {
        StudioPanelKind.Library => (342, 440),
        StudioPanelKind.Parameters => (320, 560),
        StudioPanelKind.StrokeOptimization => (296, 300),
        StudioPanelKind.Color => (296, 440),
        StudioPanelKind.Layers => (296, 380),
        _ => (300, 400),
    };

    public static string Title(this ColorPickerMode mode) => mode switch
    {
        ColorPickerMode.Wheel => "色环",
        ColorPickerMode.Hsb => "HSB",
        ColorPickerMode.Rgb => "RGB",
        ColorPickerMode.Hsl => "HSL",
        ColorPickerMode.Lab => "LAB",
        _ => "色环",
    };

    public static string Title(this InkColorSpace cs) => cs switch
    {
        InkColorSpace.SRgb => "sRGB",
        InkColorSpace.DisplayP3 => "Display P3",
        InkColorSpace.AdobeRgb => "Adobe RGB (1998)",
        _ => "sRGB",
    };

    public static string Subtitle(this InkColorSpace cs) => cs switch
    {
        InkColorSpace.SRgb => "标准网页与通用显示",
        InkColorSpace.DisplayP3 => "广色域显示器",
        InkColorSpace.AdobeRgb => "印刷与专业摄影广色域",
        _ => string.Empty,
    };

    public static string Title(this InkBlendMode blend) => blend switch
    {
        InkBlendMode.Normal => "正常",
        InkBlendMode.Multiply => "正片叠底",
        InkBlendMode.Screen => "滤色",
        InkBlendMode.Overlay => "叠加",
        InkBlendMode.SoftLight => "柔光",
        InkBlendMode.HardLight => "强光",
        InkBlendMode.Darken => "变暗",
        InkBlendMode.Lighten => "变亮",
        InkBlendMode.ColorDodge => "颜色减淡",
        InkBlendMode.ColorBurn => "颜色加深",
        InkBlendMode.Difference => "差值",
        InkBlendMode.Exclusion => "排除",
        InkBlendMode.Add => "线性减淡",
        _ => "正常",
    };

    public static string Title(this InkTool tool) => tool switch
    {
        InkTool.Brush => "画笔",
        InkTool.Smudge => "涂抹",
        InkTool.Eraser => "橡皮擦",
        InkTool.Willow => "柳叶笔",
        InkTool.Bucket => "油漆桶",
        InkTool.Gradient => "渐变",
        InkTool.Picker => "吸管",
        InkTool.Lasso => "套索",
        InkTool.Wand => "魔棒",
        InkTool.Move => "移动",
        InkTool.Liquify => "液化",
        InkTool.Transform => "自由变换",
        InkTool.Hand => "抓手",
        InkTool.Zoom => "缩放",
        _ => "画笔",
    };

    public static string ShortcutKey(this InkTool tool) => tool switch
    {
        InkTool.Brush => "B",
        InkTool.Smudge => "S",
        InkTool.Eraser => "E",
        InkTool.Willow => "K",
        InkTool.Bucket => "G",
        InkTool.Gradient => "G",
        InkTool.Picker => "I",
        InkTool.Lasso => "L",
        InkTool.Wand => "W",
        InkTool.Move => "V",
        InkTool.Liquify => "Q",
        InkTool.Transform => "Ctrl+T",
        InkTool.Hand => "H",
        InkTool.Zoom => "Z",
        _ => string.Empty,
    };

    public static string Title(this InkBrushTipShape shape) => shape switch
    {
        InkBrushTipShape.Round => "圆形",
        InkBrushTipShape.Flat => "扁平",
        InkBrushTipShape.Bristle => "鬃毛",
        InkBrushTipShape.Grain => "炭笔颗粒",
        InkBrushTipShape.ObtuseTriangle => "钝三角",
        _ => "圆形",
    };

    public static string Title(this InkBrushPresetGroup group) => group switch
    {
        InkBrushPresetGroup.Painting => "厚涂",
        InkBrushPresetGroup.Sketching => "素描",
        InkBrushPresetGroup.Texture => "质感",
        InkBrushPresetGroup.Custom => "自定义",
        _ => "厚涂",
    };

    public static string Title(this InkLibrarySort sort) => sort switch
    {
        InkLibrarySort.ModifiedDesc => "最近修改",
        InkLibrarySort.CreatedDesc => "创建时间",
        InkLibrarySort.NameAsc => "名称 A–Z",
        InkLibrarySort.SizeDesc => "画布尺寸",
        _ => "最近修改",
    };

    public static bool IsFillTool(this InkTool tool) => tool is InkTool.Bucket or InkTool.Gradient;
    public static bool HasSelectionCommands(this InkTool tool) => tool is InkTool.Lasso or InkTool.Wand;
}

public readonly record struct RgbColor(float R, float G, float B, float A = 1f)
{
    public byte R8 => (byte)Math.Clamp((int)MathF.Round(R * 255f), 0, 255);
    public byte G8 => (byte)Math.Clamp((int)MathF.Round(G * 255f), 0, 255);
    public byte B8 => (byte)Math.Clamp((int)MathF.Round(B * 255f), 0, 255);
    public byte A8 => (byte)Math.Clamp((int)MathF.Round(A * 255f), 0, 255);

    public string Hex => $"#{R8:X2}{G8:X2}{B8:X2}";

    public RgbColor Grayscale
    {
        get
        {
            float tone = Math.Clamp(0.2126f * R + 0.7152f * G + 0.0722f * B, 0f, 1f);
            return new RgbColor(tone, tone, tone, A);
        }
    }

    public InkColor ToNative() => new(R, G, B, A);
    public static RgbColor FromNative(InkColor c) => new(c.R, c.G, c.B, c.A);
    public static RgbColor FromHex(int hex, float a = 1f) =>
        new(((hex >> 16) & 0xFF) / 255f, ((hex >> 8) & 0xFF) / 255f, (hex & 0xFF) / 255f, a);

    public static bool TryParseHex(string? text, out RgbColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        string trimmed = text.Trim().TrimStart('#');
        if (trimmed.Length == 6 && int.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v6))
        {
            color = FromHex(v6);
            return true;
        }
        if (trimmed.Length == 3 && int.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v3))
        {
            int r = (v3 >> 8) & 0xF;
            int g = (v3 >> 4) & 0xF;
            int b = v3 & 0xF;
            color = FromHex((r << 20) | (r << 16) | (g << 12) | (g << 8) | (b << 4) | b);
            return true;
        }
        return false;
    }

    public Windows.UI.Color ToWinUIColor() => Windows.UI.Color.FromArgb(A8, R8, G8, B8);
    public static RgbColor FromWinUIColor(Windows.UI.Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);
}

public static class ColorMathHelper
{
    public static (float H, float S, float V) RgbToHsv(RgbColor c)
    {
        float r = Math.Clamp(c.R, 0f, 1f);
        float g = Math.Clamp(c.G, 0f, 1f);
        float b = Math.Clamp(c.B, 0f, 1f);
        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        float delta = max - min;
        float v = max;
        float s = max > 1e-6f ? delta / max : 0f;
        float h = 0f;
        if (delta > 1e-6f)
        {
            if (max == r) h = (g - b) / delta + (g < b ? 6f : 0f);
            else if (max == g) h = (b - r) / delta + 2f;
            else h = (r - g) / delta + 4f;
            h /= 6f;
        }
        return (Math.Clamp(h, 0f, 1f), Math.Clamp(s, 0f, 1f), Math.Clamp(v, 0f, 1f));
    }

    public static RgbColor HsvToRgb(float h, float s, float v, float a = 1f)
    {
        h = h % 1f;
        if (h < 0f) h += 1f;
        s = Math.Clamp(s, 0f, 1f);
        v = Math.Clamp(v, 0f, 1f);
        if (s <= 1e-6f) return new RgbColor(v, v, v, a);
        float h6 = h * 6f;
        int sector = (int)MathF.Floor(h6) % 6;
        float f = h6 - MathF.Floor(h6);
        float p = v * (1f - s);
        float q = v * (1f - s * f);
        float t = v * (1f - s * (1f - f));
        return sector switch
        {
            0 => new RgbColor(v, t, p, a),
            1 => new RgbColor(q, v, p, a),
            2 => new RgbColor(p, v, t, a),
            3 => new RgbColor(p, q, v, a),
            4 => new RgbColor(t, p, v, a),
            _ => new RgbColor(v, p, q, a),
        };
    }

    public static (float H, float S, float L) RgbToHsl(RgbColor c)
    {
        float r = Math.Clamp(c.R, 0f, 1f);
        float g = Math.Clamp(c.G, 0f, 1f);
        float b = Math.Clamp(c.B, 0f, 1f);
        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        float delta = max - min;
        float l = (max + min) * 0.5f;
        float h = 0f, s = 0f;
        if (delta > 1e-6f)
        {
            s = l > 0.5f ? delta / MathF.Max(1e-6f, 2f - max - min) : delta / MathF.Max(1e-6f, max + min);
            if (max == r) h = (g - b) / delta + (g < b ? 6f : 0f);
            else if (max == g) h = (b - r) / delta + 2f;
            else h = (r - g) / delta + 4f;
            h *= 60f;
        }
        return (Math.Clamp(h, 0f, 360f), Math.Clamp(s * 100f, 0f, 100f), Math.Clamp(l * 100f, 0f, 100f));
    }

    public static RgbColor HslToRgb(float h, float s, float l, float a = 1f)
    {
        h = h % 360f;
        if (h < 0f) h += 360f;
        float sn = Math.Clamp(s, 0f, 100f) / 100f;
        float ln = Math.Clamp(l, 0f, 100f) / 100f;
        if (sn <= 1e-6f) return new RgbColor(ln, ln, ln, a);
        float q = ln < 0.5f ? ln * (1f + sn) : ln + sn - ln * sn;
        float p = 2f * ln - q;
        float hk = h / 360f;
        static float Chan(float p, float q, float t)
        {
            if (t < 0f) t += 1f;
            if (t > 1f) t -= 1f;
            if (t < 1f / 6f) return p + (q - p) * 6f * t;
            if (t < 0.5f) return q;
            if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
            return p;
        }
        return new RgbColor(Chan(p, q, hk + 1f / 3f), Chan(p, q, hk), Chan(p, q, hk - 1f / 3f), a);
    }

    private const float D65Xn = 0.95047f;
    private const float D65Yn = 1.0f;
    private const float D65Zn = 1.08883f;
    private const float LabEpsilon = 216f / 24389f;
    private const float LabKappa = 24389f / 27f;

    private static float SrgbToLinear(float c)
    {
        float v = Math.Clamp(c, 0f, 1f);
        return v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
    }

    private static float LinearToSrgb(float c)
    {
        float v = Math.Clamp(c, 0f, 1f);
        return v <= 0.0031308f ? 12.92f * v : 1.055f * MathF.Pow(v, 1f / 2.4f) - 0.055f;
    }

    public static (float L, float A, float B) RgbToLab(RgbColor c)
    {
        float lr = SrgbToLinear(c.R);
        float lg = SrgbToLinear(c.G);
        float lb = SrgbToLinear(c.B);
        float x = 0.4124564f * lr + 0.3575761f * lg + 0.1804375f * lb;
        float y = 0.2126729f * lr + 0.7151522f * lg + 0.0721750f * lb;
        float z = 0.0193339f * lr + 0.1191920f * lg + 0.9503041f * lb;
        static float F(float t) => t > LabEpsilon ? MathF.Cbrt(t) : (LabKappa * t + 16f) / 116f;
        float fx = F(x / D65Xn);
        float fy = F(y / D65Yn);
        float fz = F(z / D65Zn);
        return (Math.Clamp(116f * fy - 16f, 0f, 100f), 500f * (fx - fy), 200f * (fy - fz));
    }

    public static (RgbColor Color, bool InGamut) LabToRgb(float l, float a, float b)
    {
        float fy = (l + 16f) / 116f;
        float fx = a / 500f + fy;
        float fz = fy - b / 200f;
        float fx3 = fx * fx * fx;
        float fz3 = fz * fz * fz;
        float xr = fx3 > LabEpsilon ? fx3 : (116f * fx - 16f) / LabKappa;
        float yr = l > LabKappa * LabEpsilon ? fy * fy * fy : l / LabKappa;
        float zr = fz3 > LabEpsilon ? fz3 : (116f * fz - 16f) / LabKappa;
        float x = xr * D65Xn;
        float y = yr * D65Yn;
        float z = zr * D65Zn;
        float lr = 3.2404542f * x - 1.5371385f * y - 0.4985314f * z;
        float lg = -0.9692660f * x + 1.8760108f * y + 0.0415560f * z;
        float lb = 0.0556434f * x - 0.2040259f * y + 1.0572252f * z;
        bool inGamut = lr is >= -0.0005f and <= 1.0005f &&
                       lg is >= -0.0005f and <= 1.0005f &&
                       lb is >= -0.0005f and <= 1.0005f;
        return (new RgbColor(LinearToSrgb(lr), LinearToSrgb(lg), LinearToSrgb(lb)), inGamut);
    }
}

public sealed record RenderedImageData(byte[] BgraPixels, int Width, int Height);

public sealed class CanvasSpec
{
    public string Title { get; set; } = "未命名作品";
    public int Width { get; set; } = 3000;
    public int Height { get; set; } = 4000;
    public int Dpi { get; set; } = 300;
    public InkColorSpace ColorSpace { get; set; } = InkColorSpace.DisplayP3;
    public bool Paper { get; set; } = true;

    public long RawSingleLayerBytes => (long)Width * Height * 4L;
    public string RawSingleLayerSizeText
    {
        get
        {
            double mb = RawSingleLayerBytes / (1024.0 * 1024.0);
            return mb >= 1.0 ? $"{mb:F1} MB" : $"{RawSingleLayerBytes / 1024.0:F0} KB";
        }
    }
}

public sealed record CanvasPresetModel(
    string Id,
    string Title,
    string Category,
    int Width,
    int Height,
    int Dpi,
    InkColorSpace ColorSpace);

public sealed record CanvasTemplateGroupModel(
    string Id,
    string Title,
    bool ShowsDimensions,
    IReadOnlyList<CanvasPresetModel> Presets);

public sealed class BrushPresetModel
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public InkBrushPresetGroup Group { get; init; }
    public string Folder { get; set; } = string.Empty;
    public InkBrushFamily Family { get; init; }
    public float Size { get; init; }
    public float Opacity { get; init; } = 1f;
    public bool Pigment { get; init; } = true;
    public InkBrushProfile Profile { get; init; }
    public bool IsFactory { get; init; } = true;

    public InkBrushSettings ToNativeSettings(RgbColor color) => new()
    {
        Brush = Family,
        Size = Size,
        Opacity = Opacity,
        SmudgeStrength = 0.62f,
        SmudgeDrag = 0.14f,
        Color = color.ToNative(),
        Profile = Profile,
        Pigment = Pigment ? (byte)1 : (byte)0,
        SmudgeAxisLock = 1,
        SmudgeDither = 0,
    };
}

public sealed record ColorSwatchModel(string Name, RgbColor Color);

public sealed class ColorPaletteModel
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public bool IsCustom { get; init; }
    public List<ColorSwatchModel> Swatches { get; init; } = [];
}

public sealed class GradientStopModel
{
    public float Position { get; set; }
    public RgbColor Color { get; set; }
    public float Opacity { get; set; } = 1f;

    public InkGradientStop ToNative() => new()
    {
        Position = Math.Clamp(Position, 0f, 1f),
        Color = new InkColor(Color.R, Color.G, Color.B, Math.Clamp(Opacity, 0f, 1f)),
    };
}

public sealed record GradientPresetModel(
    string Id,
    string Title,
    bool UsesForegroundBackground,
    bool ForegroundToTransparent,
    int[] HexColors)
{
    public List<GradientStopModel> BuildStops(RgbColor fg, RgbColor bg)
    {
        if (UsesForegroundBackground)
        {
            return
            [
                new GradientStopModel { Position = 0f, Color = fg, Opacity = 1f },
                new GradientStopModel { Position = 1f, Color = bg, Opacity = 1f },
            ];
        }
        if (ForegroundToTransparent)
        {
            return
            [
                new GradientStopModel { Position = 0f, Color = fg, Opacity = 1f },
                new GradientStopModel { Position = 1f, Color = fg, Opacity = 0f },
            ];
        }
        var list = new List<GradientStopModel>(HexColors.Length);
        int denom = Math.Max(1, HexColors.Length - 1);
        for (int i = 0; i < HexColors.Length; i++)
        {
            list.Add(new GradientStopModel
            {
                Position = i / (float)denom,
                Color = RgbColor.FromHex(HexColors[i]),
                Opacity = 1f,
            });
        }
        return list;
    }
}

public sealed class GalleryProjectModel
{
    public Guid Id { get; init; }
    public string Title { get; set; } = "未命名作品";
    public string FileName { get; init; } = string.Empty;
    public string ThumbFileName { get; init; } = string.Empty;
    public string? ThumbnailPath { get; set; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int Dpi { get; init; }
    public InkColorSpace ColorSpace { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ModifiedAt { get; init; }
    public Guid? StackId { get; set; }
    public bool IsLocked { get; set; }
    public long FileSizeBytes { get; init; }

    public string DimensionsSummary => $"{Width} × {Height} px · {Dpi} DPI";
}

public sealed class GalleryStackModel
{
    public Guid Id { get; init; }
    public string Title { get; set; } = "叠放组";
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset ModifiedAt { get; init; }
    public List<GalleryProjectModel> Children { get; init; } = [];
}

public sealed partial class LayerItemViewModel : ObservableObject
{
    public Guid Id { get; init; }
    public Guid ParentId { get; init; }
    public Guid ContentVersion { get; set; }
    public InkLayerKind Kind { get; init; }
    public uint ChildCount { get; init; }
    public uint Depth { get; init; }

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial InkBlendMode Blend { get; set; }

    [ObservableProperty]
    public partial float Opacity { get; set; } = 1f;

    [ObservableProperty]
    public partial bool IsVisible { get; set; } = true;

    [ObservableProperty]
    public partial bool IsAlphaLocked { get; set; }

    [ObservableProperty]
    public partial bool IsClipped { get; set; }

    [ObservableProperty]
    public partial bool HasMask { get; set; }

    [ObservableProperty]
    public partial bool IsMaskEnabled { get; set; } = true;

    [ObservableProperty]
    public partial byte MaskBackground { get; set; } = 255;

    [ObservableProperty]
    public partial bool IsActive { get; set; }

    [ObservableProperty]
    public partial bool IsEditingMask { get; set; }

    [ObservableProperty]
    public partial bool IsFolded { get; set; }

    public bool IsGroup => Kind == InkLayerKind.Group;
    public bool IsPaper => Kind == InkLayerKind.Paper;
    public bool IsPaint => Kind == InkLayerKind.Paint;
    public double IndentWidth => Math.Min(Depth, 6u) * 14.0;

    public string Subtitle
    {
        get
        {
            List<string> parts = [];
            if (HasMask && !IsMaskEnabled) parts.Add("蒙版已停用");
            else if (HasMask && IsActive && IsEditingMask) parts.Add("正在编辑蒙版");
            if (Blend != InkBlendMode.Normal) parts.Add(Blend.Title());
            int pct = (int)MathF.Round(Opacity * 100f);
            if (pct < 100) parts.Add($"{pct}%");
            return string.Join(" · ", parts);
        }
    }
}

public sealed class WorkspaceStateModel
{
    public InkLiquifyMode LiquifyMode { get; set; }
    public int LiquifyDiameter { get; set; } = 180;
    [JsonPropertyName("currentBrush")]
    public string CurrentBrush { get; set; } = "nineteen";

    [JsonPropertyName("brushSmoothing")]
    public float? BrushSmoothing { get; set; }

    [JsonPropertyName("brushPredictionMs")]
    public byte? BrushPredictionMs { get; set; }

    [JsonPropertyName("foregroundHex")]
    public string ForegroundHex { get; set; } = "#364D56";

    [JsonPropertyName("backgroundHex")]
    public string BackgroundHex { get; set; } = "#FFFFFF";

    [JsonPropertyName("recentHex")]
    public List<string> RecentHex { get; set; } = [];

    [JsonPropertyName("customPaletteHex")]
    public List<string> CustomPaletteHex { get; set; } = [];

    [JsonPropertyName("sidebarVisible")]
    public bool SidebarVisible { get; set; } = true;

    [JsonPropertyName("sidebarWidth")]
    public double SidebarWidth { get; set; } = 304;

    [JsonPropertyName("inspectorSplitRatio")]
    public double InspectorSplitRatio { get; set; } = 0.52;

    [JsonPropertyName("showsLibrary")]
    public bool ShowsLibrary { get; set; }

    [JsonPropertyName("paletteExpanded")]
    public bool PaletteExpanded { get; set; } = true;

    [JsonPropertyName("paletteIndex")]
    public int PaletteIndex { get; set; }

    [JsonPropertyName("colorMode")]
    public int ColorMode { get; set; }

    [JsonPropertyName("expandedBrushGroups")]
    public List<int> ExpandedBrushGroups { get; set; } = [0, 1, 2, 3];
}
