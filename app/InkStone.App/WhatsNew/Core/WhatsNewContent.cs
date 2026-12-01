using System;
using System.Collections.Generic;
using InkStone.App.Shortcuts;

namespace InkStone.App.WhatsNew;

public enum WhatsNewChapterId
{
    Eraser = 0,
    Eyedropper = 1,
    Shortcuts = 2,
}

public sealed record WhatsNewKeycapSpec(
    ShortcutAction? Action,
    string FixedKeys,
    string FallbackKeys,
    string Label,
    bool StripTrailingClickDragVerb = false);

public sealed record WhatsNewResolvedKeycap(
    string Keys,
    string Label)
{
    public string AccessibilityLabel => $"{Label}，快捷键 {Keys}";
}

public sealed record WhatsNewChapter(
    WhatsNewChapterId Id,
    string IconGlyph,
    string RailTitle,
    string RailSubtitle,
    string StageHeadline,
    string StageBody,
    IReadOnlyList<WhatsNewKeycapSpec> Keycaps,
    string ScreenshotBaseName,
    string AccessibilityImageDescription,
    string? ActionTitle);

public readonly record struct ClampedWindowRect(int X, int Y, int Width, int Height);

/// <summary>
/// Editorial catalog, dynamic Windows keycap resolver (bound to <see cref="IShortcutDisplayProvider"/>),
/// and PerMonitorV2 WorkArea clamping math for v1.2.0 What's New.
/// </summary>
public static class WhatsNewContent
{
    public const string WindowTitle = "砚绘 1.2 新特性";
    public const string HeroEyebrow = "砚绘 InkStone";
    public const string HeroTitle = "1.2 新特性";
    public const string PrimaryCtaTitle = "开始创作";
    public const string FooterHint = "随时可在「帮助 → 砚绘新特性」重温";

    public const double DefaultWidthDip = 840.0;
    public const double DefaultHeightDip = 560.0;

    /// <summary>Forbidden macOS modifier glyphs that must never appear in Windows UI text.</summary>
    public static readonly char[] ForbiddenMacSymbols = ['⌘', '⌥', '⌃', '⇧'];

    public static IReadOnlyList<WhatsNewChapter> Chapters { get; } =
    [
        new WhatsNewChapter(
            Id: WhatsNewChapterId.Eraser,
            IconGlyph: "\uE75C", // Segoe Fluent Icons: EraseTool
            RailTitle: "透明色与笔刷橡皮",
            RailSubtitle: "任意笔刷瞬切擦除，橡皮直选笔刷库",
            StageHeadline: "画笔即橡皮，质感无缝衔接",
            StageBody: "支持将背景色设为透明色或一键切换透明绘制，用当前笔刷的完整纹理与压感直接擦除；使用橡皮工具时亦可直接选用笔刷库中的任意笔刷。",
            Keycaps:
            [
                new WhatsNewKeycapSpec(ShortcutAction.ColorToggleTransparent, string.Empty, "C", "透明色"),
                new WhatsNewKeycapSpec(ShortcutAction.ColorSwap, string.Empty, "X", "交换前背景"),
                new WhatsNewKeycapSpec(ShortcutAction.ToolEraser, string.Empty, "E", "笔刷橡皮"),
            ],
            ScreenshotBaseName: "whatsnew-eraser",
            AccessibilityImageDescription: "透明色色块与笔刷库橡皮擦除效果预览",
            ActionTitle: null),

        new WhatsNewChapter(
            Id: WhatsNewChapterId.Eyedropper,
            IconGlyph: "\uEF3C", // Segoe Fluent Icons: Eyedropper
            RailTitle: "吸管单层精准取色",
            RailSubtitle: "所有图层或当前图层，底栏一键切换",
            StageHeadline: "只取当前层本色，不受叠色干扰",
            StageBody: "在吸管底部工具栏自由切换「所有图层」与「当前图层」取样模式，在正片叠底、阴影或氛围层下也能精准拾取底层原色。",
            Keycaps:
            [
                new WhatsNewKeycapSpec(ShortcutAction.ToolPicker, string.Empty, "I", "吸管"),
                new WhatsNewKeycapSpec(ShortcutAction.EyedropperToggleSampleSource, string.Empty, "Shift+I", "切换取样"),
                new WhatsNewKeycapSpec(ShortcutAction.GestureEyedropper, string.Empty, "Alt", "临时取色", StripTrailingClickDragVerb: true),
            ],
            ScreenshotBaseName: "whatsnew-eyedropper",
            AccessibilityImageDescription: "吸管当前图层取样切换与放大镜取色效果预览",
            ActionTitle: null),

        new WhatsNewChapter(
            Id: WhatsNewChapterId.Shortcuts,
            IconGlyph: "\uE765", // Segoe Fluent Icons: KeyboardClassic
            RailTitle: "自定义快捷键与拖动调笔",
            RailSubtitle: "左手预设、冲突检测与按住拖动调笔尖",
            StageHeadline: "顺手键位随心定，左右手皆得心应手",
            StageBody: "全新快捷键管理器支持即时搜索、实时按键录制、冲突一键解决与内置左手预设；画布内支持按住快捷键水平拖动，实时调节笔刷大小。",
            Keycaps:
            [
                new WhatsNewKeycapSpec(null, IShortcutDisplayProvider.OpenShortcutManagerDisplay, IShortcutDisplayProvider.OpenShortcutManagerDisplay, "快捷键管理"),
                new WhatsNewKeycapSpec(ShortcutAction.GestureResizeBrush, string.Empty, "Alt+右键拖动", "调笔尖"),
            ],
            ScreenshotBaseName: "whatsnew-shortcuts",
            AccessibilityImageDescription: "自定义快捷键管理器、左手预设与拖动调节笔尖大小预览",
            ActionTitle: "打开快捷键管理…"),
    ];

    public static int ClampChapterIndex(int index) =>
        Math.Clamp(index, 0, Chapters.Count - 1);

    /// <summary>
    /// Resolves live Windows keycaps for a chapter from <paramref name="displayProvider"/>
    /// (falling back cleanly to Windows defaults when <paramref name="displayProvider"/> is null).
    /// </summary>
    public static IReadOnlyList<WhatsNewResolvedKeycap> ResolveKeycaps(
        WhatsNewChapter chapter,
        IShortcutDisplayProvider? displayProvider)
    {
        ArgumentNullException.ThrowIfNull(chapter);

        var resolved = new List<WhatsNewResolvedKeycap>(chapter.Keycaps.Count);
        foreach (var spec in chapter.Keycaps)
        {
            string? keys = ResolveKeys(spec, displayProvider);
            if (!string.IsNullOrWhiteSpace(keys))
            {
                resolved.Add(new WhatsNewResolvedKeycap(keys, spec.Label));
            }
        }
        return resolved;
    }

    private static string? ResolveKeys(WhatsNewKeycapSpec spec, IShortcutDisplayProvider? displayProvider)
    {
        if (!string.IsNullOrWhiteSpace(spec.FixedKeys))
        {
            return spec.FixedKeys;
        }

        if (spec.Action is not { } action)
        {
            return spec.FallbackKeys;
        }

        if (displayProvider == null)
        {
            return spec.FallbackKeys;
        }

        string[] tokens = displayProvider.GetDisplayTokens(action);
        if (tokens.Length == 0)
        {
            string? display = displayProvider.GetDisplayString(action);
            if (string.IsNullOrWhiteSpace(display))
            {
                // User explicitly unbound this action; omit the keycap truthfully.
                return null;
            }
            return FormatDisplayString(display, spec.StripTrailingClickDragVerb);
        }

        return FormatTokens(tokens, spec.StripTrailingClickDragVerb);
    }

    private static string FormatTokens(string[] tokens, bool stripTrailingClickDragVerb)
    {
        int count = tokens.Length;
        if (stripTrailingClickDragVerb && count > 1)
        {
            string last = tokens[count - 1];
            if (string.Equals(last, "点击/拖动", StringComparison.Ordinal) ||
                string.Equals(last, "拖动", StringComparison.Ordinal))
            {
                count--;
            }
        }

        return string.Join("+", tokens, 0, count);
    }

    private static string FormatDisplayString(string display, bool stripTrailingClickDragVerb)
    {
        string trimmed = display.Trim();
        if (!stripTrailingClickDragVerb) return trimmed;

        foreach (string suffix in new[] { "+点击/拖动", " + 点击/拖动", "+拖动", " + 拖动" })
        {
            if (trimmed.EndsWith(suffix, StringComparison.Ordinal) && trimmed.Length > suffix.Length)
            {
                return trimmed[..^suffix.Length].Trim();
            }
        }
        return trimmed;
    }

    public static bool ContainsForbiddenMacSymbol(string? text) =>
        !string.IsNullOrEmpty(text) && text.IndexOfAny(ForbiddenMacSymbols) >= 0;

    /// <summary>
    /// Computes PerMonitorV2 DPI-scaled window bounds centered on the anchor window and strictly
    /// clamped inside the target monitor's WorkArea.
    /// </summary>
    public static ClampedWindowRect ComputeClampedBounds(
        double dpiScale,
        int workAreaX,
        int workAreaY,
        int workAreaWidth,
        int workAreaHeight,
        int? anchorX = null,
        int? anchorY = null,
        int? anchorWidth = null,
        int? anchorHeight = null,
        double widthDip = DefaultWidthDip,
        double heightDip = DefaultHeightDip)
    {
        double safeScale = dpiScale > 0.25 ? dpiScale : 1.0;
        int safeWorkW = Math.Max(320, workAreaWidth);
        int safeWorkH = Math.Max(240, workAreaHeight);

        int marginX = safeWorkW >= 680 ? 24 : 8;
        int marginY = safeWorkH >= 520 ? 24 : 8;

        int maxW = Math.Max(320, safeWorkW - marginX);
        int maxH = Math.Max(240, safeWorkH - marginY);
        int targetW = Math.Min((int)Math.Round(widthDip * safeScale), maxW);
        int targetH = Math.Min((int)Math.Round(heightDip * safeScale), maxH);

        int desiredX = anchorX.HasValue && anchorWidth.HasValue
            ? anchorX.Value + (anchorWidth.Value - targetW) / 2
            : workAreaX + (safeWorkW - targetW) / 2;

        int desiredY = anchorY.HasValue && anchorHeight.HasValue
            ? anchorY.Value + (anchorHeight.Value - targetH) / 2
            : workAreaY + (safeWorkH - targetH) / 2;

        int clampedX = Math.Clamp(desiredX, workAreaX, workAreaX + Math.Max(0, safeWorkW - targetW));
        int clampedY = Math.Clamp(desiredY, workAreaY, workAreaY + Math.Max(0, safeWorkH - targetH));

        return new ClampedWindowRect(clampedX, clampedY, targetW, targetH);
    }
}

/// <summary>
/// Pure WinUI-free chapter navigation model enforcing non-wrapping boundaries, Chapter 3 CTA
/// visibility rules, replay-to-chapter-1 reset, and strictly zero auto-advance timers.
/// </summary>
public sealed class WhatsNewNavigator
{
    public int SelectedIndex { get; private set; }
    public bool HasShortcutSettingsCallback { get; set; }

    public WhatsNewChapter CurrentChapter => WhatsNewContent.Chapters[SelectedIndex];
    public bool CanMovePrevious => SelectedIndex > 0;
    public bool CanMoveNext => SelectedIndex < WhatsNewContent.Chapters.Count - 1;
    public bool IsChapterActionVisible =>
        !string.IsNullOrEmpty(CurrentChapter.ActionTitle) && HasShortcutSettingsCallback;

    public bool SelectChapter(int index)
    {
        int clamped = WhatsNewContent.ClampChapterIndex(index);
        if (clamped == SelectedIndex) return false;
        SelectedIndex = clamped;
        return true;
    }

    public bool MovePrevious() => SelectChapter(SelectedIndex - 1);
    public bool MoveNext() => SelectChapter(SelectedIndex + 1);

    public bool SelectByDigit(int digit) => digit is >= 1 and <= 3 && SelectChapter(digit - 1);

    public void ResetForReplay() => SelectedIndex = 0;
}

