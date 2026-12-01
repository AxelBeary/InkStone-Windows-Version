using System;

namespace InkStone.App.Models;

/// <summary>
/// High-level action evaluated synchronously during window close / File > Exit.
/// </summary>
public enum CloseFlowAction
{
    AllowImmediateClose = 0,
    AwaitSaveAndReevaluate = 1,
    PromptRecoveringClose = 2,
    SaveThenCloseOrPrompt = 3,
}

/// <summary>
/// Pure WinUI-free close-flow coordinator policy for Issues #10 & #11.
/// Guarantees that both Menu File > Exit and AppWindow.Closing evaluate identical rules
/// without synchronous blocking or zombie-window deadlocks.
/// </summary>
public static class CloseFlowPolicy
{
    public static CloseFlowAction EvaluateClose(
        bool isDirtyOrTransforming,
        bool isRecovering,
        bool isSaveInProgress,
        bool forceClose)
    {
        if (forceClose)
            return CloseFlowAction.AllowImmediateClose;
        if (isSaveInProgress)
            return CloseFlowAction.AwaitSaveAndReevaluate;
        if (isRecovering)
            return CloseFlowAction.PromptRecoveringClose;
        if (isDirtyOrTransforming)
            return CloseFlowAction.SaveThenCloseOrPrompt;
        return CloseFlowAction.AllowImmediateClose;
    }

    /// <summary>
    /// Determines whether InkStoneSession.Dispose() may delete the on-disk recovery checkpoint.
    /// Preserves checkpoints during unguarded/crash exit while dirty or recovering,
    /// and cleans up when the document is saved clean or the user explicitly chose Discard &amp; Quit.
    /// </summary>
    public static bool ShouldDeleteCheckpointOnDispose(
        bool isRecovering,
        bool isDirtyOrTransforming,
        bool explicitlyDiscarded) =>
        explicitlyDiscarded || (!isRecovering && !isDirtyOrTransforming);
}

/// <summary>
/// Pure idle-gated recovery checkpoint scheduler for Issue #19.
/// Defers 30-second checkpoints until the user has been idle for at least 3 seconds.
/// </summary>
public sealed class IdleCheckpointGate
{
    public const long DefaultIntervalMs = 30_000;
    public const long DefaultIdleThresholdMs = 3_000;

    private readonly long _intervalMs;
    private readonly long _idleThresholdMs;
    private long _lastActivityMs;
    private long _nextCheckpointMs;

    public IdleCheckpointGate(
        long initialNowMs = 0,
        long intervalMs = DefaultIntervalMs,
        long idleThresholdMs = DefaultIdleThresholdMs)
    {
        _intervalMs = Math.Max(1_000, intervalMs);
        _idleThresholdMs = Math.Max(0, idleThresholdMs);
        _lastActivityMs = initialNowMs;
        _nextCheckpointMs = initialNowMs + _intervalMs;
    }

    public long LastActivityMs => _lastActivityMs;
    public long NextCheckpointMs => _nextCheckpointMs;

    public void MarkActivity(long nowMs)
    {
        if (nowMs > _lastActivityMs)
            _lastActivityMs = nowMs;
    }

    public bool ShouldStartCheckpoint(long nowMs, bool isNativeLoaded, bool isGalleryVisible, bool isBusy)
    {
        if (!isNativeLoaded || isGalleryVisible || isBusy)
            return false;
        if (nowMs < _nextCheckpointMs)
            return false;
        if (nowMs - _lastActivityMs < _idleThresholdMs)
            return false;

        _nextCheckpointMs = nowMs + _intervalMs;
        return true;
    }
}

/// <summary>
/// Caps silent GPU device-removal recovery retries for Issue #11 so failed recovery
/// transitions cleanly into an actionable failed state instead of looping silently forever.
/// </summary>
public sealed class RecoveryRetryPolicy
{
    public const int DefaultMaxSilentRetries = 8;

    private readonly int _maxSilentRetries;
    private int _failedAttempts;

    public RecoveryRetryPolicy(int maxSilentRetries = DefaultMaxSilentRetries)
    {
        _maxSilentRetries = Math.Max(1, maxSilentRetries);
    }

    public int FailedAttempts => _failedAttempts;
    public bool HasExceededRetries => _failedAttempts >= _maxSilentRetries;

    /// <summary>
    /// Records a failed automatic recovery attempt while IsRecovering is true.
    /// Returns true on the exact transition into the exceeded/failed state.
    /// </summary>
    public bool RecordFailedAttempt()
    {
        bool wasExceeded = HasExceededRetries;
        _failedAttempts++;
        return !wasExceeded && HasExceededRetries;
    }

    public void RecordSucceeded() => _failedAttempts = 0;

    public void ResetForManualRetry() => _failedAttempts = 0;
}

/// <summary>
/// Bounded exponential-style backoff scheduler for Issue #20 render-error recovery.
/// Avoids spinning CompositionTarget.Rendering continuously (preserving G-Sync/VRR idle safety)
/// while automatically recovering from transient D3D12 present / wait timeouts.
/// </summary>
public sealed class RenderErrorBackoffPolicy
{
    private static readonly int[] DefaultDelaysMs = [100, 250, 500];

    private readonly int[] _delaysMs;
    private int _consecutiveErrors;
    private bool _escalationNotified;

    public RenderErrorBackoffPolicy(int[]? delaysMs = null)
    {
        _delaysMs = delaysMs is { Length: > 0 } ? delaysMs : DefaultDelaysMs;
    }

    public int ConsecutiveErrors => _consecutiveErrors;
    public bool IsExhausted => _consecutiveErrors > _delaysMs.Length;

    /// <summary>
    /// Records a non-Ok RenderIfDirty status.
    /// Returns whether to schedule a delayed retry (and its delay), and whether retries just exhausted.
    /// </summary>
    public (bool ShouldRetry, int DelayMs, bool ShouldEscalate) RecordError()
    {
        int idx = _consecutiveErrors;
        _consecutiveErrors++;
        if (idx < _delaysMs.Length)
        {
            return (true, _delaysMs[idx], false);
        }

        bool escalate = !_escalationNotified;
        _escalationNotified = true;
        return (false, 0, escalate);
    }

    public void RecordSuccess()
    {
        _consecutiveErrors = 0;
        _escalationNotified = false;
    }

    public void Reset() => RecordSuccess();
}
