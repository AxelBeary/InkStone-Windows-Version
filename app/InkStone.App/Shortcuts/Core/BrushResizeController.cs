using System;

namespace InkStone.App.Shortcuts;

public enum BrushResizePhase
{
    Idle = 0,
    Resizing = 1,
    /// <summary>
    /// Entered after Esc rollback while the pointer button is still physically held down.
    /// Consumes all subsequent moves with zero strokes until PointerUp returns to Idle.
    /// </summary>
    ReleasedAfterCancel = 2,
}

public enum BrushResizeAxisLock
{
    Unlocked = 0,
    Horizontal = 1,
    Vertical = 2,
}

public readonly record struct BrushResizeUpdate(
    bool Changed,
    BrushResizePhase Phase,
    BrushResizeAxisLock AxisLock,
    float Size,
    float? Hardness,
    string HudText);

public readonly record struct BrushResizeRollback(
    bool WasActive,
    float StartSize,
    float? StartHardness);

/// <summary>
/// Pure WinUI-free state machine & exact math for direct-manipulation hold+drag brush resize.
///
/// Parity contract (specs/02 §1.6 + Audit #13/#14):
///   - 6 DIP deadzone before axis lock.
///   - Vertical axis adjusts hardness ONLY when ResizeGestureAdjustsHardness == true AND
///     StartHardness != null (Brush &amp; Eraser only; Smudge &amp; Liquify pass null hardness!).
///   - Horizontal size formula: startSize + (dx * 2) / max(zoom, 0.05)
///       * Liquify: clamped [8, 1024], rounded integer, HUD "{N} px"
///       * Brush/Eraser/Smudge: clamped [1, 512], 1 decimal place, HUD "{N} px" or "{X.Y} px"
///   - Vertical hardness formula: clamp(startHardness - dy / 120.0, 0, 1) (120 DIP = 100%, up = harder).
///   - Early keyboard trigger/modifier release does NOT cancel or drop to Paint.
///   - Esc rolls back and enters ReleasedAfterCancel (zero stray paint until pointer up).
///   - Hard cancel (LostFocus / PointerCaptureLost / Deactivated / CancelGesture) rolls back to Idle.
/// </summary>
public sealed class BrushResizeController
{
    public const double DeadzoneDip = 6.0;
    public const double MinZoomDenominator = 0.05;
    public const double HardnessFullScaleDip = 120.0;

    public BrushResizePhase Phase { get; private set; } = BrushResizePhase.Idle;
    public BrushResizeAxisLock AxisLock { get; private set; } = BrushResizeAxisLock.Unlocked;

    public double AnchorX { get; private set; }
    public double AnchorY { get; private set; }
    public float StartSize { get; private set; }
    public float? StartHardness { get; private set; }
    public float CurrentSize { get; private set; }
    public float? CurrentHardness { get; private set; }
    public bool IsLiquify { get; private set; }
    public bool AllowsHardnessAdjust { get; private set; }

    public bool IsActive => Phase == BrushResizePhase.Resizing;
    public bool IsBlockingPointer => Phase != BrushResizePhase.Idle;

    public BrushResizeUpdate Begin(
        double anchorX,
        double anchorY,
        float startSize,
        float? startHardness,
        bool isLiquify,
        bool adjustsHardnessSetting)
    {
        AnchorX = anchorX;
        AnchorY = anchorY;
        StartSize = startSize;
        StartHardness = startHardness.HasValue ? Math.Clamp(startHardness.Value, 0f, 1f) : null;
        CurrentSize = startSize;
        CurrentHardness = StartHardness;
        IsLiquify = isLiquify;
        AllowsHardnessAdjust = adjustsHardnessSetting && StartHardness.HasValue && !isLiquify;
        AxisLock = BrushResizeAxisLock.Unlocked;
        Phase = BrushResizePhase.Resizing;

        return new BrushResizeUpdate(
            Changed: true,
            Phase: Phase,
            AxisLock: AxisLock,
            Size: CurrentSize,
            Hardness: CurrentHardness,
            HudText: FormatSizeHud(CurrentSize, IsLiquify));
    }

    public BrushResizeUpdate Move(double viewX, double viewY, double zoom)
    {
        if (Phase != BrushResizePhase.Resizing)
        {
            return new BrushResizeUpdate(false, Phase, AxisLock, CurrentSize, CurrentHardness, string.Empty);
        }

        double dx = viewX - AnchorX;
        double dy = viewY - AnchorY;

        if (AxisLock == BrushResizeAxisLock.Unlocked)
        {
            if (double.Hypot(dx, dy) < DeadzoneDip)
            {
                return new BrushResizeUpdate(
                    Changed: false,
                    Phase: Phase,
                    AxisLock: AxisLock,
                    Size: CurrentSize,
                    Hardness: CurrentHardness,
                    HudText: FormatSizeHud(CurrentSize, IsLiquify));
            }

            AxisLock = AllowsHardnessAdjust && Math.Abs(dy) > Math.Abs(dx)
                ? BrushResizeAxisLock.Vertical
                : BrushResizeAxisLock.Horizontal;
        }

        if (AxisLock == BrushResizeAxisLock.Horizontal)
        {
            double safeZoom = Math.Max(zoom, MinZoomDenominator);
            double raw = StartSize + (dx * 2.0) / safeZoom;
            float nextSize = IsLiquify
                ? (float)Math.Round(Math.Clamp(raw, 8.0, 1024.0))
                : (float)(Math.Round(Math.Clamp(raw, 1.0, 512.0) * 10.0) / 10.0);

            bool changed = MathF.Abs(nextSize - CurrentSize) > 1e-4f;
            CurrentSize = nextSize;
            return new BrushResizeUpdate(
                Changed: changed,
                Phase: Phase,
                AxisLock: AxisLock,
                Size: CurrentSize,
                Hardness: null,
                HudText: FormatSizeHud(CurrentSize, IsLiquify));
        }

        // Vertical axis: up (dy < 0) increases hardness, down (dy > 0) decreases hardness.
        float baseH = StartHardness ?? 0f;
        float nextH = Math.Clamp(baseH - (float)(dy / HardnessFullScaleDip), 0f, 1f);
        bool hChanged = !CurrentHardness.HasValue || MathF.Abs(nextH - CurrentHardness.Value) > 1e-4f;
        CurrentHardness = nextH;
        return new BrushResizeUpdate(
            Changed: hChanged,
            Phase: Phase,
            AxisLock: AxisLock,
            Size: CurrentSize,
            Hardness: CurrentHardness,
            HudText: FormatHardnessHud(nextH));
    }

    /// <summary>
    /// Early key/modifier release anti-paint guard: stays locked in Resizing until PointerUp.
    /// </summary>
    public void OnTriggerKeyOrModifierReleased()
    {
        // Deliberate no-op while Resizing: never drops to Paint on early key release.
    }

    /// <summary>
    /// Finalizes the drag on PointerUp. Returns shouldCommit = true only when completing a real resize.
    /// </summary>
    public (bool ShouldCommit, float Size, float? Hardness) EndOnPointerUp()
    {
        bool shouldCommit = Phase == BrushResizePhase.Resizing;
        float size = CurrentSize;
        float? hardness = CurrentHardness;
        Phase = BrushResizePhase.Idle;
        AxisLock = BrushResizeAxisLock.Unlocked;
        return (shouldCommit, size, hardness);
    }

    /// <summary>
    /// Esc rollback while pointer is still down: restores initial size/hardness and enters
    /// ReleasedAfterCancel so subsequent moves before PointerUp paint zero stray strokes.
    /// </summary>
    public BrushResizeRollback CancelByEscape()
    {
        if (Phase != BrushResizePhase.Resizing)
            return new BrushResizeRollback(false, CurrentSize, CurrentHardness);

        CurrentSize = StartSize;
        CurrentHardness = StartHardness;
        AxisLock = BrushResizeAxisLock.Unlocked;
        Phase = BrushResizePhase.ReleasedAfterCancel;
        return new BrushResizeRollback(true, StartSize, StartHardness);
    }

    /// <summary>
    /// Hard interruption rollback (CancelActiveGesture / LostFocus / PointerCaptureLost / Deactivated):
    /// restores initial size/hardness and resets directly to Idle.
    /// </summary>
    public BrushResizeRollback CancelHard()
    {
        if (Phase == BrushResizePhase.Idle)
            return new BrushResizeRollback(false, CurrentSize, CurrentHardness);

        bool wasResizing = Phase == BrushResizePhase.Resizing;
        CurrentSize = StartSize;
        CurrentHardness = StartHardness;
        AxisLock = BrushResizeAxisLock.Unlocked;
        Phase = BrushResizePhase.Idle;
        return new BrushResizeRollback(wasResizing, StartSize, StartHardness);
    }

    public static string FormatSizeHud(float size, bool isLiquify)
    {
        if (isLiquify || MathF.Abs(size - MathF.Round(size)) < 0.05f)
            return $"{(int)MathF.Round(size)} px";
        return $"{size:0.0} px";
    }

    public static string FormatHardnessHud(float hardness) =>
        $"硬度 {(int)MathF.Round(Math.Clamp(hardness, 0f, 1f) * 100f)}%";

    /// <summary>
    /// Exact HUD placement from specs/02 §1.6:
    ///   x = anchor.x - 16, y = max(46, anchor.y - radius + 12), clamped inside viewport.
    /// </summary>
    public static (double X, double Y) ComputeHudPosition(
        double anchorX,
        double anchorY,
        double radiusDip,
        double viewportWidth,
        double viewportHeight,
        double hudWidth = 96.0,
        double hudHeight = 28.0)
    {
        double maxX = Math.Max(12.0, viewportWidth - hudWidth - 12.0);
        double maxY = Math.Max(46.0, viewportHeight - hudHeight - 12.0);
        double x = Math.Clamp(anchorX - 16.0, 12.0, maxX);
        double y = Math.Clamp(Math.Max(46.0, anchorY - radiusDip + 12.0), 46.0, maxY);
        return (x, y);
    }
}
