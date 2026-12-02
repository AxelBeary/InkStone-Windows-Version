using System.Collections.Generic;

namespace InkStone.App.Shortcuts;

/// <summary>
/// Curated Windows-native shortcut presets (4 presets: InkstoneDefault, LeftHanded,
/// CspFriendly, PhotoshopFriendly).
///
/// Design invariants verified by ShortcutCoreTests:
///   - Zero internal conflicts in every preset.
///   - Every binding passes ShortcutStore.Validate().
///   - Zero Alt+Space defaults (avoids Win32 SC_KEYMENU system menu).
///   - Fullscreen mapped to Windows-standard F11 across all 4 presets.
///   - Left-Handed preset has zero Right-Ctrl dependency (modern Windows laptops / Copilot+ PCs).
/// </summary>
public static class ShortcutPresets
{
    public static Dictionary<ShortcutAction, ShortcutBinding> BuildBindings(ShortcutPresetId preset)
    {
        var map = BuildInkstoneDefault();
        switch (preset)
        {
            case ShortcutPresetId.InkstoneDefault:
                return map;

            case ShortcutPresetId.LeftHanded:
                ApplyLeftHandedOverrides(map);
                return map;

            case ShortcutPresetId.CspFriendly:
                ApplyCspOverrides(map);
                return map;

            case ShortcutPresetId.PhotoshopFriendly:
                ApplyPhotoshopOverrides(map);
                return map;

            default:
                return map;
        }
    }

    private static Dictionary<ShortcutAction, ShortcutBinding> BuildInkstoneDefault()
    {
        const WinModifiers Ctrl = WinModifiers.Control;
        const WinModifiers Alt = WinModifiers.Alt;
        const WinModifiers Shift = WinModifiers.Shift;

        return new Dictionary<ShortcutAction, ShortcutBinding>
        {
            // Tools (16 bound; ToolGradient unbound so ToolBucket recalls lastFillTool)
            [ShortcutAction.ToolBrush] = ShortcutBinding.FromKey(WinScanCodeMap.B),
            [ShortcutAction.ToolSmudge] = ShortcutBinding.FromKey(WinScanCodeMap.S),
            [ShortcutAction.ToolEraser] = ShortcutBinding.FromKey(WinScanCodeMap.E),
            [ShortcutAction.ToolWillow] = ShortcutBinding.FromKey(WinScanCodeMap.K),
            [ShortcutAction.ToolWillowMode] = ShortcutBinding.FromKey(WinScanCodeMap.K, Shift),
            [ShortcutAction.ToolBucket] = ShortcutBinding.FromKey(WinScanCodeMap.G),
            [ShortcutAction.ToolCycleFill] = ShortcutBinding.FromKey(WinScanCodeMap.G, Shift),
            [ShortcutAction.ToolPicker] = ShortcutBinding.FromKey(WinScanCodeMap.I),
            [ShortcutAction.EyedropperToggleSampleSource] = ShortcutBinding.FromKey(WinScanCodeMap.I, Shift),
            [ShortcutAction.ToolLasso] = ShortcutBinding.FromKey(WinScanCodeMap.L),
            [ShortcutAction.ToolWand] = ShortcutBinding.FromKey(WinScanCodeMap.W),
            [ShortcutAction.ToolMove] = ShortcutBinding.FromKey(WinScanCodeMap.V),
            [ShortcutAction.ToolLiquify] = ShortcutBinding.FromKey(WinScanCodeMap.Q),
            [ShortcutAction.ToolTransform] = ShortcutBinding.FromKey(WinScanCodeMap.T, Ctrl),
            [ShortcutAction.ToolHand] = ShortcutBinding.FromKey(WinScanCodeMap.H),
            [ShortcutAction.ToolZoom] = ShortcutBinding.FromKey(WinScanCodeMap.Z),

            // Brush & Color (7 bound)
            [ShortcutAction.BrushSizeDecrease] = ShortcutBinding.FromKey(WinScanCodeMap.LeftBracket),
            [ShortcutAction.BrushSizeIncrease] = ShortcutBinding.FromKey(WinScanCodeMap.RightBracket),
            [ShortcutAction.BrushHardnessDecrease] = ShortcutBinding.FromKey(WinScanCodeMap.LeftBracket, Shift),
            [ShortcutAction.BrushHardnessIncrease] = ShortcutBinding.FromKey(WinScanCodeMap.RightBracket, Shift),
            [ShortcutAction.ColorToggleTransparent] = ShortcutBinding.FromKey(WinScanCodeMap.C),
            [ShortcutAction.ColorSwap] = ShortcutBinding.FromKey(WinScanCodeMap.X),
            [ShortcutAction.ColorResetDefault] = ShortcutBinding.FromKey(WinScanCodeMap.D),

            // Canvas Gestures (5 bound — Windows native, ZERO Alt+Space!)
            [ShortcutAction.GesturePan] = ShortcutBinding.FromGesture(WinScanCodeMap.Space, WinModifiers.None, GestureMouseButton.Left),
            [ShortcutAction.GestureRotate] = ShortcutBinding.FromGesture(WinScanCodeMap.R, WinModifiers.None, GestureMouseButton.Left),
            [ShortcutAction.GestureRotateAlt] = ShortcutBinding.FromGesture(WinScanCodeMap.Space, Shift, GestureMouseButton.Left),
            [ShortcutAction.GestureResizeBrush] = ShortcutBinding.FromGesture(null, Alt, GestureMouseButton.Right),
            [ShortcutAction.GestureEyedropper] = ShortcutBinding.FromGesture(null, Alt, GestureMouseButton.Left),

            // View & Canvas (10 bound — F11 fullscreen)
            [ShortcutAction.ViewFit] = ShortcutBinding.FromKey(WinScanCodeMap.Digit0, Ctrl),
            [ShortcutAction.ViewActualPixels] = ShortcutBinding.FromKey(WinScanCodeMap.Digit1, Ctrl),
            [ShortcutAction.ViewZoomIn] = ShortcutBinding.FromKey(WinScanCodeMap.Equal, Ctrl),
            [ShortcutAction.ViewZoomOut] = ShortcutBinding.FromKey(WinScanCodeMap.Minus, Ctrl),
            [ShortcutAction.ViewFlipHorizontal] = ShortcutBinding.FromKey(WinScanCodeMap.F),
            [ShortcutAction.ViewFlipVertical] = ShortcutBinding.FromKey(WinScanCodeMap.F, Shift),
            [ShortcutAction.ViewRotateLeft] = ShortcutBinding.FromKey(WinScanCodeMap.Comma),
            [ShortcutAction.ViewRotateRight] = ShortcutBinding.FromKey(WinScanCodeMap.Period),
            [ShortcutAction.ViewResetOrientation] = ShortcutBinding.FromKey(WinScanCodeMap.Backslash),
            [ShortcutAction.ViewToggleFullScreen] = ShortcutBinding.FromKey(WinScanCodeMap.F11),

            // Layers & Masks (9 bound)
            [ShortcutAction.LayerNew] = ShortcutBinding.FromKey(WinScanCodeMap.N, Ctrl | Shift),
            [ShortcutAction.LayerGroupActive] = ShortcutBinding.FromKey(WinScanCodeMap.G, Ctrl),
            [ShortcutAction.LayerDuplicate] = ShortcutBinding.FromKey(WinScanCodeMap.J, Ctrl),
            [ShortcutAction.LayerMoveUp] = ShortcutBinding.FromKey(WinScanCodeMap.RightBracket, Ctrl),
            [ShortcutAction.LayerMoveDown] = ShortcutBinding.FromKey(WinScanCodeMap.LeftBracket, Ctrl),
            [ShortcutAction.LayerToggleClipping] = ShortcutBinding.FromKey(WinScanCodeMap.G, Ctrl | Alt),
            [ShortcutAction.LayerToggleAlphaLock] = ShortcutBinding.FromKey(WinScanCodeMap.Slash),
            [ShortcutAction.LayerMergeDown] = ShortcutBinding.FromKey(WinScanCodeMap.E, Ctrl),
            [ShortcutAction.LayerMergeVisible] = ShortcutBinding.FromKey(WinScanCodeMap.E, Ctrl | Shift),

            // Selection & Transform (4 bound)
            [ShortcutAction.SelectionDeselect] = ShortcutBinding.FromKey(WinScanCodeMap.D, Ctrl),
            [ShortcutAction.SelectionInvert] = ShortcutBinding.FromKey(WinScanCodeMap.I, Ctrl | Shift),
            [ShortcutAction.EditFillForeground] = ShortcutBinding.FromKey(WinScanCodeMap.Backspace, Alt),
            [ShortcutAction.EditClearPixels] = ShortcutBinding.FromKey(WinScanCodeMap.Delete),

            // File & Edit (9 bound)
            [ShortcutAction.EditUndo] = ShortcutBinding.FromKey(WinScanCodeMap.Z, Ctrl),
            [ShortcutAction.EditRedo] = ShortcutBinding.FromKey(WinScanCodeMap.Z, Ctrl | Shift),
            [ShortcutAction.EditSearch] = ShortcutBinding.FromKey(WinScanCodeMap.F, Ctrl),
            [ShortcutAction.FileNew] = ShortcutBinding.FromKey(WinScanCodeMap.N, Ctrl),
            [ShortcutAction.FileOpen] = ShortcutBinding.FromKey(WinScanCodeMap.O, Ctrl),
            [ShortcutAction.FileReturnGallery] = ShortcutBinding.FromKey(WinScanCodeMap.G, Ctrl | Shift),
            [ShortcutAction.FileSave] = ShortcutBinding.FromKey(WinScanCodeMap.S, Ctrl),
            [ShortcutAction.FileSaveAs] = ShortcutBinding.FromKey(WinScanCodeMap.S, Ctrl | Shift),
            [ShortcutAction.FileExport] = ShortcutBinding.FromKey(WinScanCodeMap.E, Ctrl | Alt | Shift),

            // Workspace & Panels (3 bound)
            [ShortcutAction.PanelToggleInspector] = ShortcutBinding.FromKey(WinScanCodeMap.I, Ctrl | Alt),
            [ShortcutAction.PanelBrushLibrary] = ShortcutBinding.FromKey(WinScanCodeMap.B, Ctrl | Shift),
            [ShortcutAction.PanelBrushParams] = ShortcutBinding.FromKey(WinScanCodeMap.B, Ctrl | Alt),
        };
    }

    private static void ApplyLeftHandedOverrides(Dictionary<ShortcutAction, ShortcutBinding> map)
    {
        const WinModifiers Alt = WinModifiers.Alt;
        const WinModifiers Shift = WinModifiers.Shift;

        // Right-half ergonomic tool, color & view cluster (works on 104-key AND modern laptops lacking Right Ctrl).
        map[ShortcutAction.ToolBrush] = ShortcutBinding.FromKey(WinScanCodeMap.J);
        map[ShortcutAction.ToolEraser] = ShortcutBinding.FromKey(WinScanCodeMap.K);
        map[ShortcutAction.ColorToggleTransparent] = ShortcutBinding.FromKey(WinScanCodeMap.L);
        map[ShortcutAction.ToolPicker] = ShortcutBinding.FromKey(WinScanCodeMap.Semicolon);
        map[ShortcutAction.EyedropperToggleSampleSource] = ShortcutBinding.FromKey(WinScanCodeMap.Semicolon, Shift);
        map[ShortcutAction.ToolSmudge] = ShortcutBinding.FromKey(WinScanCodeMap.U);
        map[ShortcutAction.ToolWillow] = ShortcutBinding.FromKey(WinScanCodeMap.I);
        map[ShortcutAction.ToolWillowMode] = ShortcutBinding.FromKey(WinScanCodeMap.I, Shift);
        map[ShortcutAction.ToolBucket] = ShortcutBinding.FromKey(WinScanCodeMap.O);
        map[ShortcutAction.ToolCycleFill] = ShortcutBinding.FromKey(WinScanCodeMap.O, Shift);
        map[ShortcutAction.ToolMove] = ShortcutBinding.FromKey(WinScanCodeMap.H);
        map[ShortcutAction.ToolHand] = ShortcutBinding.FromKey(WinScanCodeMap.Comma);
        map[ShortcutAction.ToolLasso] = ShortcutBinding.FromKey(WinScanCodeMap.Y);
        map[ShortcutAction.ToolWand] = ShortcutBinding.FromKey(WinScanCodeMap.N);
        map[ShortcutAction.ToolLiquify] = ShortcutBinding.FromKey(WinScanCodeMap.M);
        map[ShortcutAction.ToolZoom] = ShortcutBinding.FromKey(WinScanCodeMap.P);

        map[ShortcutAction.ColorSwap] = ShortcutBinding.FromKey(WinScanCodeMap.Quote);
        map[ShortcutAction.ColorResetDefault] = ShortcutBinding.FromKey(WinScanCodeMap.Quote, Shift);

        map[ShortcutAction.ViewFlipHorizontal] = ShortcutBinding.FromKey(WinScanCodeMap.Slash);
        map[ShortcutAction.ViewFlipVertical] = ShortcutBinding.FromKey(WinScanCodeMap.Slash, Shift);
        map[ShortcutAction.ViewRotateLeft] = ShortcutBinding.FromKey(WinScanCodeMap.Minus);
        map[ShortcutAction.ViewRotateRight] = ShortcutBinding.FromKey(WinScanCodeMap.Equal);

        // Zero Right-Ctrl dependency: Shift+\ for Alpha Lock, Backspace / Shift+Backspace for Undo / Redo.
        // Delete stays dedicated to EditClearPixels; TextBox Backspace is unaffected (IsMenuAccelerator == false).
        map[ShortcutAction.LayerToggleAlphaLock] = ShortcutBinding.FromKey(WinScanCodeMap.Backslash, Shift);
        map[ShortcutAction.EditUndo] = ShortcutBinding.FromKey(WinScanCodeMap.Backspace);
        map[ShortcutAction.EditRedo] = ShortcutBinding.FromKey(WinScanCodeMap.Backspace, Shift);

        // Right-thumb Alt + left-hand stylus barrel button (right drag) requires zero Right Ctrl!
        map[ShortcutAction.GestureResizeBrush] = ShortcutBinding.FromGesture(null, Alt, GestureMouseButton.Right);
        map[ShortcutAction.GestureRotate] = ShortcutBinding.FromGesture(WinScanCodeMap.Period, WinModifiers.None, GestureMouseButton.Left);
        map.Remove(ShortcutAction.GestureRotateAlt);
    }

    private static void ApplyCspOverrides(Dictionary<ShortcutAction, ShortcutBinding> map)
    {
        const WinModifiers Ctrl = WinModifiers.Control;
        const WinModifiers Alt = WinModifiers.Alt;
        const WinModifiers Shift = WinModifiers.Shift;

        map[ShortcutAction.ToolBrush] = ShortcutBinding.FromKey(WinScanCodeMap.P);
        map[ShortcutAction.ToolSmudge] = ShortcutBinding.FromKey(WinScanCodeMap.J);
        map[ShortcutAction.ToolLasso] = ShortcutBinding.FromKey(WinScanCodeMap.M);
        map[ShortcutAction.ToolMove] = ShortcutBinding.FromKey(WinScanCodeMap.K);
        map[ShortcutAction.ToolWillow] = ShortcutBinding.FromKey(WinScanCodeMap.V);
        map[ShortcutAction.ToolWillowMode] = ShortcutBinding.FromKey(WinScanCodeMap.V, Shift);
        map[ShortcutAction.GestureResizeBrush] = ShortcutBinding.FromGesture(null, Ctrl | Alt, GestureMouseButton.Left);
        map[ShortcutAction.GestureRotateAlt] = ShortcutBinding.FromGesture(WinScanCodeMap.Space, Shift, GestureMouseButton.Left);
    }

    private static void ApplyPhotoshopOverrides(Dictionary<ShortcutAction, ShortcutBinding> map)
    {
        const WinModifiers Ctrl = WinModifiers.Control;
        const WinModifiers Alt = WinModifiers.Alt;
        const WinModifiers Shift = WinModifiers.Shift;

        map[ShortcutAction.ToolLiquify] = ShortcutBinding.FromKey(WinScanCodeMap.X, Ctrl | Shift);
        map[ShortcutAction.GestureResizeBrush] = ShortcutBinding.FromGesture(null, Alt, GestureMouseButton.Right);
        map.Remove(ShortcutAction.GestureRotateAlt);
    }
}
