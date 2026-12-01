using System;
using InkStone.App.Controls.Input;
using InkStone.App.Native;
using InkStone.App.Shortcuts;
using InkStone.App.Shortcuts.Win32;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.System;

namespace InkStone.App.Controls;

/// <summary>
/// Specificity-driven canvas shortcut gesture bridge connecting MainWindow's hardware scan-code /
/// AltGr-filtered keyboard dispatcher with CanvasControl's pointer and dual-path pen pipeline.
/// </summary>
public sealed partial class CanvasControl
{
    private CanvasKeyboardDispatcher? _keyboardDispatcher;
    private AltGrFilter? _altGrFilter;

    internal bool HasActiveCanvasGesture => _gesture != GestureState.Idle || _wand is not null;

    internal void AttachKeyboardCoordinator(CanvasKeyboardDispatcher dispatcher, AltGrFilter altGrFilter)
    {
        _keyboardDispatcher = dispatcher;
        _altGrFilter = altGrFilter;
    }

    /// <summary>
    /// Refreshes hover cursor visibility whenever held gesture keys or AltGr-filtered modifiers change.
    /// Deliberately NEVER interrupts an active ResizeBrush gesture (early key-release anti-paint guard).
    /// </summary>
    internal void OnShortcutKeyboardStateChanged()
    {
        if (_gesture == GestureState.Idle)
            RefreshCursorOverlay();
    }

    private void OnCanvasLostFocus(object sender, RoutedEventArgs e)
    {
        if (_gesture is GestureState.ResizeBrush or GestureState.ResizeReleased)
            CancelActiveGesture();
    }

    private void ResetShortcutGestureKeys()
    {
        _spaceHeld = false;
        _rotateKeyHeld = false;
        _altHeld = false;
        _keyboardDispatcher?.ClearHeldKeys();
        _altGrFilter?.Reset();
    }

    private static GestureMouseButton GetPointerGestureButton(CanvasPoint pt)
    {
        if (pt.IsMiddleButtonPressed) return GestureMouseButton.Middle;
        if (pt.IsRightButtonPressed || pt.IsBarrelButtonPressed) return GestureMouseButton.Right;
        return GestureMouseButton.Left;
    }

    private WinModifiers GetEffectivePointerModifiers(CanvasPointerEvent e)
    {
        if (_altGrFilter is not null)
        {
            var tracked = _altGrFilter.EffectiveModifiers.StandardOnly();
            if (tracked != WinModifiers.None || _altGrFilter.IsAltGrActive)
                return tracked;
        }

        // Fallback physical snapshot filtered through AltGrFilter (handles synthetic SendInput or
        // pre-held modifiers before focus without leaking European ISO AltGr as Ctrl+Alt).
        var snap = Win32KeyboardLayout.ReadPhysicalModifierSnapshot();
        var probe = new AltGrFilter();
        var filtered = probe.SyncModifierSnapshot(
            snap.LeftCtrl, snap.RightCtrl,
            snap.LeftAlt, snap.RightAlt,
            snap.LeftShift, snap.RightShift,
            snap.LeftWin, snap.RightWin,
            Win32KeyboardLayout.CurrentLayoutHasAltGr()).StandardOnly();

        if (filtered != WinModifiers.None)
            return filtered;

        // Final fallback from packet modifiers ONLY if AltGr is not active on the current layout.
        if (_altGrFilter?.IsAltGrActive == true)
            return WinModifiers.None;

        var fromPacket = WinModifiers.None;
        if (e.Modifiers.HasFlag(VirtualKeyModifiers.Control)) fromPacket |= WinModifiers.Control;
        if (e.Modifiers.HasFlag(VirtualKeyModifiers.Menu)) fromPacket |= WinModifiers.Alt;
        if (e.Modifiers.HasFlag(VirtualKeyModifiers.Shift)) fromPacket |= WinModifiers.Shift;
        if (fromPacket == (WinModifiers.Control | WinModifiers.Alt) && Win32KeyboardLayout.CurrentLayoutHasAltGr() &&
            snap.LeftCtrl && snap.RightAlt && !snap.RightCtrl && !snap.LeftAlt)
        {
            return WinModifiers.None;
        }
        return fromPacket;
    }

    /// <summary>
    /// Resolves the highest-specificity canvas gesture for the incoming pointer press.
    /// Returns true if a shortcut gesture claimed the pointer press.
    /// </summary>
    private bool TryBeginShortcutGesture(CanvasPointerEvent e, CanvasPoint pt, Point doc, Point view, out WinModifiers effectiveMods)
    {
        effectiveMods = GetEffectivePointerModifiers(e);
        if (_viewModel is null) return false;

        GestureMouseButton button = GetPointerGestureButton(pt);
        InkTool tool = _viewModel.ActiveTool;

        ShortcutAction? resolved = _keyboardDispatcher is not null
            ? _keyboardDispatcher.ResolvePointerGesture(effectiveMods, button, tool)
            : ResolveFallbackPointerGesture(effectiveMods, button, tool);

        if (resolved is null)
            return false;

        switch (resolved.Value)
        {
            case ShortcutAction.GestureResizeBrush:
                return BeginBrushResizeGesture(e, pt);

            case ShortcutAction.GestureRotate:
            case ShortcutAction.GestureRotateAlt:
                _gesture = GestureState.Rotate;
                _activePointerId = pt.PointerId;
                e.Capture();
                _rotateStartScreen = ScreenRotation;
                _rotateStartPointerAngle = RotationAngleAt(view);
                RefreshCursorOverlay();
                ShowTransientHud($"{(int)Math.Round(ScreenRotation * 180.0 / Math.PI)}°", view);
                e.MarkHandled();
                return true;

            case ShortcutAction.GesturePan:
                StartPan(e, pt.PointerId);
                return true;

            case ShortcutAction.ToolZoom:
                _keyboardDispatcher?.MarkSpringZoomUsedAsGesture();
                StartZoomGesture(e, pt, view, effectiveMods.HasFlag(WinModifiers.Alt));
                return true;

            case ShortcutAction.GestureEyedropper:
                if (!IsDocPointInBounds(doc)) return false;
                StartPickGesture(e, pt.PointerId, doc, view);
                return true;

            default:
                return false;
        }
    }

    private ShortcutAction? ResolveFallbackPointerGesture(WinModifiers mods, GestureMouseButton button, InkTool tool)
    {
        var fallbackHeld = new System.Collections.Generic.HashSet<WinScanKey>();
        if (_spaceHeld) fallbackHeld.Add(WinScanCodeMap.Space);
        if (_rotateKeyHeld) fallbackHeld.Add(WinScanCodeMap.R);

        bool supportsResize = tool is InkTool.Brush or InkTool.Eraser or InkTool.Smudge or InkTool.Liquify;
        bool supportsEyedropper = tool is InkTool.Brush or InkTool.Eraser or InkTool.Smudge or InkTool.Willow;

        var resolved = ShortcutStore.Shared.ResolveCanvasGesture(
            fallbackHeld,
            mods,
            button,
            supportsResize,
            supportsEyedropper);

        if (resolved is null && button == GestureMouseButton.Middle)
            return ShortcutAction.GesturePan;
        return resolved;
    }

    private void StartZoomGesture(CanvasPointerEvent e, CanvasPoint pt, Point view, bool zoomOut)
    {
        if (pt.PointerDeviceType == PointerDeviceType.Touch)
        {
            SetZoom(_zoom * (zoomOut ? 0.8 : 1.25), view);
        }
        else
        {
            _gesture = GestureState.Zoom;
            _activePointerId = pt.PointerId;
            _zoomDragLastY = view.Y;
            _zoomDragged = false;
            _zoomClickOut = zoomOut;
            e.Capture();
        }
        e.MarkHandled();
    }

    private bool IsShortcutGestureSuppressingHoverCursor(InkTool activeTool, bool painting, bool liquifying)
    {
        if (!painting && !liquifying && _gesture != GestureState.Idle)
            return true;

        if (_gesture != GestureState.Idle)
            return false;

        if (_keyboardDispatcher is not null)
        {
            if (_keyboardDispatcher.HeldGestureKeys.Count > 0 || _keyboardDispatcher.IsSpringZoomHeld)
                return true;

            var mods = _altGrFilter?.EffectiveModifiers.StandardOnly() ?? WinModifiers.None;
            if (mods != WinModifiers.None &&
                _keyboardDispatcher.ResolvePointerGesture(mods, GestureMouseButton.Left, activeTool) is not null)
            {
                return true;
            }
            return false;
        }

        return _spaceHeld || _rotateKeyHeld || _altHeld;
    }
}
