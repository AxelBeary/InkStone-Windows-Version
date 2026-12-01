using System;
using System.Collections.Generic;
using InkStone.App.Native;

namespace InkStone.App.Models;

public enum InkTransparentSlot
{
    None = 0,
    Foreground = 1,
    Background = 2,
}

public static class TransparentSlotExtensions
{
    public static string ToWireString(this InkTransparentSlot slot) => slot switch
    {
        InkTransparentSlot.Foreground => "foreground",
        InkTransparentSlot.Background => "background",
        _ => "none",
    };

    public static InkTransparentSlot ParseTransparentSlot(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "foreground" => InkTransparentSlot.Foreground,
            "background" => InkTransparentSlot.Background,
            _ => InkTransparentSlot.None,
        };

    public static string ToWireString(this InkEyedropperSampleSource source) => source switch
    {
        InkEyedropperSampleSource.CurrentLayer => "currentLayer",
        _ => "allLayers",
    };

    public static InkEyedropperSampleSource ParseEyedropperSampleSource(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            "currentlayer" => InkEyedropperSampleSource.CurrentLayer,
            _ => InkEyedropperSampleSource.AllLayers,
        };
}

/// <summary>
/// Full 4-tuple color context isolated between regular painting canvas and Layer Mask editing.
/// </summary>
public readonly record struct ColorContext4(
    RgbColor Foreground,
    RgbColor Background,
    InkTransparentSlot TransparentSlot,
    bool SwappedFromTransparentBG)
{
    public static ColorContext4 DefaultPainting =>
        new(RgbColor.FromHex(0x364D56), RgbColor.FromHex(0xFFFFFF), InkTransparentSlot.None, false);

    public static ColorContext4 DefaultMask =>
        new(RgbColor.FromHex(0x000000), RgbColor.FromHex(0xFFFFFF), InkTransparentSlot.None, false);

    /// <summary>
    /// Core invariant: SwappedFromTransparentBG is only valid when TransparentSlot == Foreground.
    /// </summary>
    public ColorContext4 Normalized() =>
        this with { SwappedFromTransparentBG = TransparentSlot == InkTransparentSlot.Foreground && SwappedFromTransparentBG };
}

public readonly record struct ColorTransitionResult(
    string? Toast = null,
    bool Changed = false,
    RgbColor? RecordedHistoryColor = null);

/// <summary>
/// Pure WinUI-free 3-state Transparent Color & Layer Mask 4-tuple state machine.
/// 100% aligned with specs/01-eraser-transparent-eyedropper.md and fixtures/transparent-state-machine.json.
/// </summary>
public sealed class TransparentColorState
{
    public const int MaxRecentColors = 10;

    public RgbColor Foreground { get; private set; } = RgbColor.FromHex(0x364D56);
    public RgbColor Background { get; private set; } = RgbColor.FromHex(0xFFFFFF);
    public InkTransparentSlot TransparentSlot { get; private set; } = InkTransparentSlot.None;
    public bool SwappedFromTransparentBG { get; private set; }
    public bool IsEditingMask { get; private set; }

    public ColorContext4? SavedPaintingColors { get; private set; }
    public ColorContext4 MaskColors { get; private set; } = ColorContext4.DefaultMask;

    private readonly List<RgbColor> _recentColors = [];
    public IReadOnlyList<RgbColor> RecentColors => _recentColors;

    public bool IsTransparentForeground => TransparentSlot == InkTransparentSlot.Foreground;
    public bool IsTransparentBackground => TransparentSlot == InkTransparentSlot.Background;
    public string HexDisplay => IsTransparentForeground ? "透明" : Foreground.Hex;
    public bool WheelDimmed => IsTransparentForeground;
    public bool AddSwatchEnabled => !IsTransparentForeground;
    public bool BrushBottomEraseChecked => IsTransparentForeground;
    public bool BrushBottomPigmentEnabled => !IsTransparentForeground;

    public ColorContext4 CurrentContext => new(Foreground, Background, TransparentSlot, SwappedFromTransparentBG);

    /// <summary>
    /// Trap #7: Always persist painting colors even when the app closes while editing a Layer Mask.
    /// </summary>
    public ColorContext4 PersistedPaintingColors => (SavedPaintingColors ?? CurrentContext).Normalized();

    public bool IsBrushCursorDashed(InkTool tool, bool penTailEraser = false) =>
        penTailEraser || tool == InkTool.Eraser || (tool == InkTool.Brush && IsTransparentForeground);

    public bool IsBrushBottomPigmentChecked(bool pigmentMixingSetting) =>
        !IsTransparentForeground && pigmentMixingSetting;

    public void LoadNormalized(
        RgbColor foreground,
        RgbColor background,
        InkTransparentSlot slot,
        bool swappedFromTransparentBG,
        bool editingMask = false,
        IEnumerable<RgbColor>? recentColors = null)
    {
        var normalized = new ColorContext4(foreground, background, slot, swappedFromTransparentBG).Normalized();
        Foreground = normalized.Foreground;
        Background = normalized.Background;
        TransparentSlot = normalized.TransparentSlot;
        SwappedFromTransparentBG = normalized.SwappedFromTransparentBG;
        IsEditingMask = editingMask;
        SavedPaintingColors = null;
        MaskColors = ColorContext4.DefaultMask;

        if (recentColors != null)
        {
            _recentColors.Clear();
            foreach (var c in recentColors)
            {
                if (_recentColors.Count >= MaxRecentColors) break;
                _recentColors.Add(c);
            }
        }
    }

    public void SetRecentColors(IEnumerable<RgbColor> colors)
    {
        _recentColors.Clear();
        foreach (var c in colors)
        {
            if (_recentColors.Count >= MaxRecentColors) break;
            _recentColors.Add(c);
        }
    }

    private RgbColor MapForPlane(RgbColor c) => IsEditingMask ? c.Grayscale : c;

    /// <summary>C / colorToggleTransparent</summary>
    public ColorTransitionResult ToggleTransparentInk()
    {
        switch (TransparentSlot)
        {
            case InkTransparentSlot.None:
                TransparentSlot = InkTransparentSlot.Foreground;
                SwappedFromTransparentBG = false;
                return new ColorTransitionResult(Toast: "透明色 · 画笔擦除模式", Changed: true);

            case InkTransparentSlot.Foreground when !SwappedFromTransparentBG:
                TransparentSlot = InkTransparentSlot.None;
                SwappedFromTransparentBG = false;
                return new ColorTransitionResult(Toast: "恢复绘制颜色", Changed: true);

            case InkTransparentSlot.Foreground: // SwappedFromTransparentBG == true -> swap back
            {
                var prevFg = Foreground;
                var prevBg = Background;
                Foreground = MapForPlane(prevBg);
                Background = MapForPlane(prevFg);
                TransparentSlot = InkTransparentSlot.Background;
                SwappedFromTransparentBG = false;
                return new ColorTransitionResult(Toast: "恢复绘制颜色", Changed: true);
            }

            case InkTransparentSlot.Background:
            {
                var prevFg = Foreground;
                var prevBg = Background;
                Foreground = MapForPlane(prevBg);
                Background = MapForPlane(prevFg);
                TransparentSlot = InkTransparentSlot.Foreground;
                SwappedFromTransparentBG = true;
                return new ColorTransitionResult(Toast: "透明色 · 画笔擦除模式", Changed: true);
            }

            default:
                return default;
        }
    }

    /// <summary>X / colorSwap</summary>
    public ColorTransitionResult SwapColors()
    {
        var prevFg = Foreground;
        var prevBg = Background;
        Foreground = MapForPlane(prevBg);
        Background = MapForPlane(prevFg);

        switch (TransparentSlot)
        {
            case InkTransparentSlot.None:
                TransparentSlot = InkTransparentSlot.None;
                SwappedFromTransparentBG = false;
                break;

            case InkTransparentSlot.Background:
                TransparentSlot = InkTransparentSlot.Foreground;
                SwappedFromTransparentBG = true;
                break;

            case InkTransparentSlot.Foreground:
                TransparentSlot = InkTransparentSlot.Background;
                SwappedFromTransparentBG = false;
                break;
        }

        return new ColorTransitionResult(Toast: null, Changed: true);
    }

    /// <summary>D / colorResetDefault</summary>
    public ColorTransitionResult ResetDefaultColors()
    {
        Foreground = RgbColor.FromHex(0x000000);
        Background = RgbColor.FromHex(0xFFFFFF);
        TransparentSlot = InkTransparentSlot.None;
        SwappedFromTransparentBG = false;
        RecordColorInternal(Foreground);
        return new ColorTransitionResult(Toast: null, Changed: true, RecordedHistoryColor: Foreground);
    }

    /// <summary>Toggle background transparent state with dynamic swap shortcut toast hint.</summary>
    public ColorTransitionResult ToggleBackgroundTransparent(string? swapKeyDisplay) =>
        SetBackgroundTransparent(!IsTransparentBackground, swapKeyDisplay);

    /// <summary>Set background transparent true/false with dynamic swap shortcut toast hint.</summary>
    public ColorTransitionResult SetBackgroundTransparent(bool enabled, string? swapKeyDisplay)
    {
        string bgEnabledToast = string.IsNullOrWhiteSpace(swapKeyDisplay)
            ? "背景色已设为透明"
            : $"背景色已设为透明（按 {swapKeyDisplay} 切换擦除）";

        if (enabled)
        {
            switch (TransparentSlot)
            {
                case InkTransparentSlot.Background:
                    return default; // No-op, no duplicate toast

                case InkTransparentSlot.None:
                    TransparentSlot = InkTransparentSlot.Background;
                    SwappedFromTransparentBG = false;
                    return new ColorTransitionResult(Toast: bgEnabledToast, Changed: true);

                case InkTransparentSlot.Foreground when SwappedFromTransparentBG:
                {
                    var prevFg = Foreground;
                    var prevBg = Background;
                    Foreground = MapForPlane(prevBg);
                    Background = MapForPlane(prevFg);
                    TransparentSlot = InkTransparentSlot.Background;
                    SwappedFromTransparentBG = false;
                    return new ColorTransitionResult(Toast: bgEnabledToast, Changed: true);
                }

                case InkTransparentSlot.Foreground:
                    TransparentSlot = InkTransparentSlot.Background;
                    SwappedFromTransparentBG = false;
                    return new ColorTransitionResult(Toast: bgEnabledToast, Changed: true);

                default:
                    return default;
            }
        }
        else
        {
            switch (TransparentSlot)
            {
                case InkTransparentSlot.Background:
                    TransparentSlot = InkTransparentSlot.None;
                    SwappedFromTransparentBG = false;
                    return new ColorTransitionResult(Toast: "背景色已恢复不透明", Changed: true);

                case InkTransparentSlot.Foreground when SwappedFromTransparentBG:
                    SwappedFromTransparentBG = false;
                    return new ColorTransitionResult(Toast: null, Changed: true);

                default:
                    return default; // No-op
            }
        }
    }

    /// <summary>Preview foreground color during wheel/slider drag (exits transparent FG preserving BG=transparent if swapped).</summary>
    public ColorTransitionResult PreviewForegroundColor(RgbColor color) =>
        ApplyForegroundColor(color, remember: false);

    /// <summary>Set foreground color with smart BG-transparent retention and optional history recording.</summary>
    public ColorTransitionResult SetForegroundColor(RgbColor color, bool remember = true) =>
        ApplyForegroundColor(color, remember);

    private ColorTransitionResult ApplyForegroundColor(RgbColor color, bool remember)
    {
        Foreground = MapForPlane(color);
        if (TransparentSlot == InkTransparentSlot.Foreground)
        {
            TransparentSlot = SwappedFromTransparentBG ? InkTransparentSlot.Background : InkTransparentSlot.None;
            SwappedFromTransparentBG = false;
        }
        else
        {
            SwappedFromTransparentBG = false;
        }

        RgbColor? recorded = null;
        if (remember && RememberCurrentColor())
        {
            recorded = Foreground;
        }
        return new ColorTransitionResult(Toast: null, Changed: true, RecordedHistoryColor: recorded);
    }

    public ColorTransitionResult SetBackgroundColor(RgbColor color)
    {
        Background = MapForPlane(color);
        return new ColorTransitionResult(Toast: null, Changed: true);
    }

    /// <summary>
    /// Guard: never record transparent foreground into recent color history.
    /// </summary>
    public bool RememberCurrentColor()
    {
        if (IsTransparentForeground) return false;
        RecordColorInternal(Foreground);
        return true;
    }

    private void RecordColorInternal(RgbColor color)
    {
        string hex = color.Hex;
        for (int i = _recentColors.Count - 1; i >= 0; i--)
        {
            if (string.Equals(_recentColors[i].Hex, hex, StringComparison.OrdinalIgnoreCase))
            {
                _recentColors.RemoveAt(i);
            }
        }
        _recentColors.Insert(0, color);
        while (_recentColors.Count > MaxRecentColors)
        {
            _recentColors.RemoveAt(_recentColors.Count - 1);
        }
    }

    /// <summary>
    /// Switching Willow to Fill auto-exits transparent foreground while preserving BG=transparent if swapped.
    /// </summary>
    public ColorTransitionResult OnSetWillowMode(InkWillowMode mode)
    {
        if (mode != InkWillowMode.Fill || TransparentSlot != InkTransparentSlot.Foreground)
        {
            return default;
        }

        TransparentSlot = SwappedFromTransparentBG ? InkTransparentSlot.Background : InkTransparentSlot.None;
        SwappedFromTransparentBG = false;
        return new ColorTransitionResult(Toast: null, Changed: true);
    }

    /// <summary>
    /// Synchronizes Layer Mask 4-tuple color context isolation on mask enter/exit/undo.
    /// Returns true if a plane transition occurred (caller MUST refresh BottomBar & canvas dashed cursor — Trap #3).
    /// </summary>
    public bool SyncEditingMask(bool editingMask)
    {
        IsEditingMask = editingMask;
        if (editingMask && SavedPaintingColors == null)
        {
            SavedPaintingColors = CurrentContext;
            var mask = MaskColors.Normalized();
            Foreground = mask.Foreground;
            Background = mask.Background;
            TransparentSlot = mask.TransparentSlot;
            SwappedFromTransparentBG = mask.SwappedFromTransparentBG;
            return true;
        }
        if (!editingMask && SavedPaintingColors is { } saved)
        {
            MaskColors = CurrentContext;
            SavedPaintingColors = null;
            var restored = saved.Normalized();
            Foreground = restored.Foreground;
            Background = restored.Background;
            TransparentSlot = restored.TransparentSlot;
            SwappedFromTransparentBG = restored.SwappedFromTransparentBG;
            return true;
        }
        return false;
    }
}
