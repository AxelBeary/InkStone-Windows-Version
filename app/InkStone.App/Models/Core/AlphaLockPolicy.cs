using InkStone.App.Native;

namespace InkStone.App.Models;

public readonly record struct AlphaLockDecision(
    bool Allowed,
    string? Toast = null,
    bool AlphaLockedFlag = false,
    bool ErasingFlag = false,
    bool? PigmentFlag = null,
    bool SkipsEmptyTiles = false,
    RgbColor? EffectiveColorOverride = null,
    string? EngineMethod = null,
    int? EditSelectionMode = null,
    string? DispatchesTo = null,
    string? UndoLabel = null);

/// <summary>
/// Deterministic 14-case Alpha Lock & Layer Mask policy matrix aligned with
/// specs/01-eraser-transparent-eyedropper.md §1.4 and fixtures/transparent-state-machine.json.
/// </summary>
public static class AlphaLockPolicy
{
    public const string LockedToast = "图层已锁定透明像素";

    public static AlphaLockDecision EvaluateBrushOrEraser(
        InkTool tool,
        bool transparentForeground,
        bool alphaLock,
        bool editingMask,
        bool settingsPigment = true)
    {
        bool isErasingIntent = tool == InkTool.Eraser || (tool == InkTool.Brush && transparentForeground);
        if (editingMask)
        {
            if (isErasingIntent)
            {
                return new AlphaLockDecision(
                    Allowed: true,
                    Toast: null,
                    AlphaLockedFlag: true,
                    ErasingFlag: false,
                    PigmentFlag: false,
                    SkipsEmptyTiles: false,
                    EffectiveColorOverride: RgbColor.FromHex(0x000000),
                    UndoLabel: tool == InkTool.Eraser ? "蒙版橡皮擦" : "蒙版透明色擦除");
            }
            return new AlphaLockDecision(
                Allowed: true,
                Toast: null,
                AlphaLockedFlag: true,
                ErasingFlag: false,
                PigmentFlag: false,
                UndoLabel: "蒙版画笔");
        }

        if (isErasingIntent && alphaLock)
        {
            return new AlphaLockDecision(Allowed: false, Toast: LockedToast);
        }

        if (isErasingIntent)
        {
            return new AlphaLockDecision(
                Allowed: true,
                Toast: null,
                AlphaLockedFlag: false,
                ErasingFlag: true,
                PigmentFlag: false,
                SkipsEmptyTiles: true,
                UndoLabel: tool == InkTool.Eraser ? "橡皮擦" : "透明色擦除");
        }

        return new AlphaLockDecision(
            Allowed: true,
            Toast: null,
            AlphaLockedFlag: alphaLock,
            ErasingFlag: false,
            PigmentFlag: settingsPigment,
            SkipsEmptyTiles: alphaLock,
            UndoLabel: "画笔");
    }

    public static InkWillowMode EffectiveWillowMode(
        InkWillowMode selectedMode,
        bool transparentForeground,
        bool stylusEraserTail) =>
        (stylusEraserTail || transparentForeground) ? InkWillowMode.Erase : selectedMode;

    public static AlphaLockDecision EvaluateWillow(
        InkWillowMode effectiveMode,
        bool alphaLock,
        bool editingMask)
    {
        if (editingMask)
        {
            return new AlphaLockDecision(
                Allowed: true,
                Toast: null,
                AlphaLockedFlag: true,
                ErasingFlag: false,
                PigmentFlag: false,
                EffectiveColorOverride: effectiveMode == InkWillowMode.Erase ? RgbColor.FromHex(0x000000) : null,
                UndoLabel: effectiveMode == InkWillowMode.Erase ? "柳叶擦除" : "柳叶铺色");
        }

        if (effectiveMode == InkWillowMode.Erase && alphaLock)
        {
            return new AlphaLockDecision(Allowed: false, Toast: LockedToast);
        }

        return new AlphaLockDecision(
            Allowed: true,
            Toast: null,
            AlphaLockedFlag: alphaLock,
            ErasingFlag: effectiveMode == InkWillowMode.Erase,
            UndoLabel: effectiveMode == InkWillowMode.Erase ? "柳叶擦除" : "柳叶铺色");
    }

    public static AlphaLockDecision EvaluateBucket(
        bool transparentForeground,
        bool alphaLock,
        bool editingMask)
    {
        if (!transparentForeground)
        {
            return new AlphaLockDecision(
                Allowed: true,
                EngineMethod: "fillBucket",
                UndoLabel: editingMask ? "油漆桶填充蒙版" : "油漆桶填充");
        }

        if (editingMask)
        {
            return new AlphaLockDecision(
                Allowed: true,
                Toast: null,
                EffectiveColorOverride: RgbColor.FromHex(0x000000),
                DispatchesTo: "fillLayerMask(#000000, coverage, '油漆桶擦除')",
                UndoLabel: "油漆桶擦除蒙版");
        }

        if (alphaLock)
        {
            return new AlphaLockDecision(Allowed: false, Toast: LockedToast);
        }

        return new AlphaLockDecision(
            Allowed: true,
            Toast: null,
            EngineMethod: "clearBucket",
            EditSelectionMode: 0,
            SkipsEmptyTiles: true,
            UndoLabel: "油漆桶擦除");
    }

    public static AlphaLockDecision EvaluateEditFill(
        bool slotIsTransparent,
        bool alphaLock,
        bool editingMask)
    {
        if (!slotIsTransparent)
        {
            return new AlphaLockDecision(
                Allowed: true,
                DispatchesTo: "fillPixels",
                UndoLabel: editingMask ? "填充蒙版" : "填充");
        }

        if (editingMask)
        {
            return new AlphaLockDecision(
                Allowed: true,
                Toast: null,
                EffectiveColorOverride: RgbColor.FromHex(0x000000),
                DispatchesTo: "clearPixels",
                UndoLabel: "清除像素蒙版");
        }

        if (alphaLock)
        {
            return new AlphaLockDecision(
                Allowed: false,
                Toast: LockedToast,
                DispatchesTo: "clearPixels");
        }

        return new AlphaLockDecision(
            Allowed: true,
            Toast: null,
            DispatchesTo: "clearPixels",
            SkipsEmptyTiles: true,
            UndoLabel: "清除像素");
    }
}
