using System;
using System.Collections.Generic;
using InkStone.App.Native;

namespace InkStone.App.Shortcuts;

public enum CanvasKeyDispatchKind
{
    None = 0,
    SuppressedRepeat = 1,
    Escape = 2,
    ConfirmTransform = 3,
    CapturedGestureKey = 4,
    CapturedSpringZoomKey = 5,
    Action = 6,
    DigitOpacity = 7,
    ArrowNudge = 8,
}

public readonly record struct CanvasKeyDispatchResult(
    CanvasKeyDispatchKind Kind,
    ShortcutAction? Action = null,
    float? OpacityValue = null,
    WinScanKey? ArrowKey = null,
    bool ShiftHeld = false);

/// <summary>
/// Pure WinUI-free canvas keyboard &amp; gesture key state coordinator.
/// Encapsulates:
///   - Held gesture keys &amp; spring-loaded Zoom tap vs hold-drag
///   - Strict canvas dispatch priority (Esc -> Enter -> SpringZoom -> ShouldCaptureGestureKey
///     -> Explicit ShortcutStore action (beats digit opacity!) -> Digit opacity -> Arrow nudge)
///   - 12-action auto-repeat whitelist enforcement
///   - Complete 83/83 non-gesture command registration check
/// </summary>
public sealed class CanvasKeyboardDispatcher
{
    private readonly ShortcutStore _store;
    private readonly HashSet<WinScanKey> _heldGestureKeys = [];
    private WinScanKey? _springZoomHeldKey;
    private bool _springZoomUsedAsGesture;

    public IReadOnlySet<WinScanKey> HeldGestureKeys => _heldGestureKeys;
    public bool IsSpringZoomHeld => _springZoomHeldKey.HasValue;

    public CanvasKeyboardDispatcher(ShortcutStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public CanvasKeyDispatchResult HandleKeyDown(
        WinScanKey key,
        WinModifiers modifiers,
        bool isRepeat,
        InkTool activeTool,
        bool hasFloatingTransform,
        bool canvasOnly = false)
    {
        var stdMods = modifiers.StandardOnly();

        // 1. Esc (no Ctrl) -> cancel chain
        if (key == WinScanCodeMap.Escape && !stdMods.HasFlag(WinModifiers.Control))
        {
            if (isRepeat) return new CanvasKeyDispatchResult(CanvasKeyDispatchKind.SuppressedRepeat);
            return new CanvasKeyDispatchResult(CanvasKeyDispatchKind.Escape);
        }

        // 2. Enter / NumEnter (no Ctrl) -> commit active free transform
        if ((key == WinScanCodeMap.Enter || key == WinScanCodeMap.NumEnter) &&
            !stdMods.HasFlag(WinModifiers.Control) && hasFloatingTransform)
        {
            if (isRepeat) return new CanvasKeyDispatchResult(CanvasKeyDispatchKind.SuppressedRepeat);
            return new CanvasKeyDispatchResult(CanvasKeyDispatchKind.ConfirmTransform);
        }

        // 3. Spring-loaded Zoom single key (tap switches to Zoom; hold+drag zooms temporarily and springs back)
        if (stdMods == WinModifiers.None &&
            _store.GetSpringZoomKey() is { } zoomKey &&
            key == zoomKey &&
            activeTool != InkTool.Zoom)
        {
            if (isRepeat || _springZoomHeldKey == zoomKey)
                return new CanvasKeyDispatchResult(CanvasKeyDispatchKind.CapturedSpringZoomKey);

            _springZoomHeldKey = zoomKey;
            _springZoomUsedAsGesture = false;
            _heldGestureKeys.Add(zoomKey);
            return new CanvasKeyDispatchResult(CanvasKeyDispatchKind.CapturedSpringZoomKey);
        }

        // 4. Gesture trigger key capture (respecting Audit #33-3: explicit key bindings win first!)
        if (_store.ShouldCaptureGestureKey(key, stdMods))
        {
            _heldGestureKeys.Add(key);
            return new CanvasKeyDispatchResult(CanvasKeyDispatchKind.CapturedGestureKey);
        }

        // 5. Explicit ShortcutStore binding (beats implicit digit opacity!)
        if (_store.FindActionForKeyDown(key, stdMods, canvasOnly) is { } action)
        {
            if (isRepeat && !action.IsRepeatable())
                return new CanvasKeyDispatchResult(CanvasKeyDispatchKind.SuppressedRepeat, Action: action);
            return new CanvasKeyDispatchResult(CanvasKeyDispatchKind.Action, Action: action);
        }

        // 6. Unmodified digit keys 0-9 -> active tool opacity
        if (stdMods == WinModifiers.None && _store.DigitKeysSetOpacity && WinScanCodeMap.TryGetDigit(key, out int digit))
        {
            if (isRepeat) return new CanvasKeyDispatchResult(CanvasKeyDispatchKind.SuppressedRepeat);
            float opacity = digit == 0 ? 1.0f : digit / 10.0f;
            return new CanvasKeyDispatchResult(CanvasKeyDispatchKind.DigitOpacity, OpacityValue: opacity);
        }

        // 7. Arrow nudge in Move / Transform tools (unmodified = 1 px, Shift = 10 px)
        if (activeTool is InkTool.Move or InkTool.Transform &&
            (stdMods & ~WinModifiers.Shift) == WinModifiers.None &&
            WinScanCodeMap.IsArrowKey(key))
        {
            return new CanvasKeyDispatchResult(
                CanvasKeyDispatchKind.ArrowNudge,
                ArrowKey: key,
                ShiftHeld: stdMods.HasFlag(WinModifiers.Shift));
        }

        return new CanvasKeyDispatchResult(CanvasKeyDispatchKind.None);
    }

    public void MarkSpringZoomUsedAsGesture()
    {
        if (_springZoomHeldKey.HasValue)
            _springZoomUsedAsGesture = true;
    }

    /// <summary>
    /// Handles key release. Returns switchToZoomTool = true when a spring-loaded Zoom key
    /// was tapped and released without performing a zoom drag/click.
    /// </summary>
    public (bool KeyReleased, bool SwitchToZoomTool) HandleKeyUp(WinScanKey key)
    {
        bool released = _heldGestureKeys.Remove(key);
        if (_springZoomHeldKey == key)
        {
            bool tap = !_springZoomUsedAsGesture;
            _springZoomHeldKey = null;
            _springZoomUsedAsGesture = false;
            return (true, tap);
        }
        return (released, false);
    }

    public void ClearHeldKeys()
    {
        _heldGestureKeys.Clear();
        _springZoomHeldKey = null;
        _springZoomUsedAsGesture = false;
    }

    public ShortcutAction? ResolvePointerGesture(
        WinModifiers modifiers,
        GestureMouseButton mouseButton,
        InkTool activeTool)
    {
        bool supportsResize = activeTool is InkTool.Brush or InkTool.Eraser or InkTool.Smudge or InkTool.Liquify;
        bool supportsEyedropper = activeTool is InkTool.Brush or InkTool.Eraser or InkTool.Smudge or InkTool.Willow;

        var resolved = _store.ResolveCanvasGesture(
            _heldGestureKeys,
            modifiers,
            mouseButton,
            supportsResize,
            supportsEyedropper);

        // Spring-loaded Zoom single key (specificity 100 on left drag): beats lower-specificity
        // modifier-only gestures while yielding to higher-specificity key+modifier gestures.
        if (_springZoomHeldKey.HasValue && mouseButton == GestureMouseButton.Left)
        {
            int resolvedSpec = resolved is { } r && _store.GetGestureTrigger(r) is { } rt ? rt.Specificity : -1;
            if (resolvedSpec < 100)
                return ShortcutAction.ToolZoom;
        }

        if (resolved is null && mouseButton == GestureMouseButton.Middle)
            return ShortcutAction.GesturePan;

        return resolved;
    }

    /// <summary>
    /// Returns all 83 non-gesture actions that must be wired into MainWindow's command router.
    /// Used by automated tests to guarantee 83/83 routing coverage (Audit #33-2).
    /// </summary>
    public static ShortcutAction[] GetAllNonGestureActions()
    {
        var list = new List<ShortcutAction>(83);
        foreach (var action in ShortcutActionMetadata.AllActions)
        {
            if (action.Kind() != ShortcutKind.CanvasGesture)
                list.Add(action);
        }
        return list.ToArray();
    }
}
