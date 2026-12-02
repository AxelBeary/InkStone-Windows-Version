using System;
using InkStone.App.Controls.Input;
using InkStone.App.Native;
using InkStone.App.Shortcuts;
using Microsoft.UI.Input;
using Windows.Foundation;

namespace InkStone.App.Controls;

/// <summary>
/// Direct-manipulation Hold + Drag Brush Size &amp; Hardness Resize engine for CanvasControl
/// (Spec 02 §1.6, ACCEPTANCE B4.5):
///   - 6 DIP deadzone before axis lock (Horizontal = diameter, Vertical = hardness)
///   - Exact math: startSize + (dx * 2) / max(zoom, 0.05); 120 DIP = 100% hardness
///   - Zero disk I/O / thumbnail rebuilds during drag (SuppressWorkspaceSave = true)
///   - Early key/modifier release anti-paint lock until PointerReleased
///   - Full rollback on Esc (-> ResizeReleased anti-paint state) and hard cancel (-> Idle)
/// </summary>
public sealed partial class CanvasControl
{
    private static readonly Lazy<InputCursor> ResizeCursorHorizontal =
        new(() => InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast));

    private static readonly Lazy<InputCursor> ResizeCursorVertical =
        new(() => InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth));

    private readonly BrushResizeController _resizeController = new();
    private BrushResizeAxisLock _lastResizeCursorAxis = BrushResizeAxisLock.Unlocked;

    private bool BeginBrushResizeGesture(CanvasPointerEvent e, CanvasPoint pt)
    {
        if (_viewModel is null) return false;
        InkTool tool = _viewModel.ActiveTool;
        if (tool is not (InkTool.Brush or InkTool.Eraser or InkTool.Smudge or InkTool.Liquify))
            return false;

        float startSize = _viewModel.ActiveTipSize;
        float? startHardness = _viewModel.ActiveTipHardness;
        bool isLiquify = tool == InkTool.Liquify;
        bool adjustsHardness = ShortcutStore.Shared.ResizeGestureAdjustsHardness;

        var initial = _resizeController.Begin(
            pt.Position.X,
            pt.Position.Y,
            startSize,
            startHardness,
            isLiquify,
            adjustsHardness);

        _gesture = GestureState.ResizeBrush;
        _activePointerId = pt.PointerId;
        e.Capture();

        _viewModel.SuppressWorkspaceSave = true;
        HideBrushCursor();
        ApplyResizeCursor(BrushResizeAxisLock.Horizontal);
        RenderResizePreview(initial.Size, initial.Hardness);

        e.MarkHandled();
        return true;
    }

    private void UpdateBrushResizeGesture(Point view)
    {
        if (_viewModel is null || _gesture != GestureState.ResizeBrush) return;

        var update = _resizeController.Move(view.X, view.Y, _zoom);
        if (!update.Changed) return;

        ApplyResizeCursor(update.AxisLock == BrushResizeAxisLock.Vertical
            ? BrushResizeAxisLock.Vertical
            : BrushResizeAxisLock.Horizontal);

        float? appliedHardness = update.AxisLock == BrushResizeAxisLock.Vertical ? update.Hardness : null;
        _viewModel.ApplyInteractiveTipResize(update.Size, appliedHardness);

        // Preserve live radial hardness preview & HUD across Horizontal drags and when vertical hardness adjust is toggled off.
        RenderResizePreview(update.Size, _resizeController.CurrentHardness);
    }

    private void FinishBrushResizeGesture()
    {
        _resizeController.EndOnPointerUp();
        _overlay.HideResizePreview();
        ClearResizeCursor();
        _viewModel?.CommitInteractiveTipResize();
    }

    private void FinishResizeReleasedGesture()
    {
        _resizeController.EndOnPointerUp();
        _overlay.HideResizePreview();
        ClearResizeCursor();
    }

    /// <summary>
    /// Highest-priority Esc cancel handler (Spec 02 §1.5):
    /// rolls back initial size &amp; hardness, commits restored state, hides preview HUD,
    /// and transitions into GestureState.ResizeReleased so further movement before pointer-up
    /// cannot accidentally paint a stroke.
    /// </summary>
    private bool CancelBrushResizeByEscape()
    {
        if (_gesture == GestureState.ResizeReleased)
            return true;

        if (_gesture != GestureState.ResizeBrush)
            return false;

        var rollback = _resizeController.CancelByEscape();
        if (rollback.WasActive && _viewModel is not null)
        {
            _viewModel.ApplyInteractiveTipResize(rollback.StartSize, rollback.StartHardness);
            _viewModel.CommitInteractiveTipResize();
        }

        _overlay.HideResizePreview();
        ClearResizeCursor();
        _gesture = GestureState.ResizeReleased;
        return true;
    }

    /// <summary>
    /// Hard cancellation on LostFocus / PointerCaptureLost / Window Deactivated / CancelActiveGesture:
    /// rolls back initial size &amp; hardness and returns to Idle cleanly.
    /// </summary>
    private void CancelBrushResizeHard()
    {
        if (_gesture is not (GestureState.ResizeBrush or GestureState.ResizeReleased) && !_resizeController.IsActive)
            return;

        var rollback = _resizeController.CancelHard();
        if (rollback.WasActive && _viewModel is not null)
        {
            _viewModel.ApplyInteractiveTipResize(rollback.StartSize, rollback.StartHardness);
            _viewModel.CommitInteractiveTipResize();
        }

        _overlay.HideResizePreview();
        ClearResizeCursor();
    }

    private void RenderResizePreview(float diameterPx, float? hardness)
    {
        if (_viewModel is null) return;

        InkTool tool = _viewModel.ActiveTool;
        var family = _viewModel.GetEffectiveBrushFamily(tool);
        var profile = _viewModel.GetEffectiveBrushProfile(tool);
        bool isErasingStyle = tool == InkTool.Eraser || (tool == InkTool.Brush && _viewModel.IsTransparentForeground);

        _overlay.UpdateResizePreview(
            new Point(_resizeController.AnchorX, _resizeController.AnchorY),
            diameterPx * _zoom * 0.5,
            tool,
            family,
            profile,
            hardness,
            isErasingStyle,
            _rotation,
            _flippedH,
            _flippedV,
            diameterPx,
            CurrentDpiScale);
    }

    private void ApplyResizeCursor(BrushResizeAxisLock axis)
    {
        if (_lastResizeCursorAxis == axis && ProtectedCursor is not null) return;
        SetPenCursorSuppressed(false);
        _lastResizeCursorAxis = axis;
        ProtectedCursor = axis == BrushResizeAxisLock.Vertical
            ? ResizeCursorVertical.Value
            : ResizeCursorHorizontal.Value;
    }

    private void ClearResizeCursor()
    {
        _lastResizeCursorAxis = BrushResizeAxisLock.Unlocked;
        if (!_isPenCursorSuppressed)
            ProtectedCursor = null;
    }
}
