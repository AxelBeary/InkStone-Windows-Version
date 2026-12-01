using System;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;

namespace InkStone.App.Models;

public sealed partial class StudioViewModel
{
    private DispatcherQueueTimer? _recoveryTimer;
    private Task? _checkpointTask;
    private readonly IdleCheckpointGate _checkpointGate = new(Environment.TickCount64);
    private readonly RecoveryRetryPolicy _recoveryRetryPolicy = new();
    private bool _retryPanelAttachment;
    internal event Func<bool>? DeviceRestored;

    public bool IsRecovering => Session.IsRecovering;
    public bool HasRecoveryFailed => _recoveryRetryPolicy.HasExceededRetries;

    /// <summary>
    /// Marks recent user drawing/editing activity so background recovery checkpoints
    /// defer until the user has been idle for >= 3 seconds (Issue #19).
    /// </summary>
    public void MarkUserActivity() => _checkpointGate.MarkActivity(Environment.TickCount64);

    public bool RetryDeviceRecovery()
    {
        _recoveryRetryPolicy.ResetForManualRetry();
        if (AttemptDeviceRecovery())
        {
            return true;
        }
        if (Session.IsRecovering)
        {
            RaiseNotification("显卡仍未就绪，请稍后再试或选择放弃并退出。");
        }
        return false;
    }

    /// <summary>
    /// Escalation hook called by CanvasControl when bounded render-error retries exhaust (Issue #20).
    /// Returns true if a device removal was detected or recovered.
    /// </summary>
    internal bool EscalateRenderErrorToDeviceCheck()
    {
        if (AttemptDeviceRecovery()) return true;
        return Session.IsRecovering;
    }

    private bool AttemptDeviceRecovery()
    {
        if (Session.RecoverDevice())
        {
            _recoveryRetryPolicy.RecordSucceeded();
            Session.SetTool(ActiveTool);
            Session.SetForegroundColor(ForegroundColor);
            Session.SetBackgroundColor(BackgroundColor);
            ApplyActiveBrushToEngine();
            _retryPanelAttachment = DeviceRestored?.Invoke() == false;
            SyncFromEngine();
            NotifyCanvasRedraw();
            RaiseNotification(Session.RecoveryMessage);
            return true;
        }
        return false;
    }

    private void StartRecoveryTimer(DispatcherQueue? queue)
    {
        if (queue == null || !Session.IsNativeLoaded) return;
        _checkpointGate.MarkActivity(Environment.TickCount64);
        _recoveryTimer = queue.CreateTimer();
        _recoveryTimer.Interval = TimeSpan.FromSeconds(2);
        _recoveryTimer.Tick += (_, _) =>
        {
            if (GalleryOperationPending || IsSavingDocument || _checkpointTask?.IsCompleted == false) return;
            Session.PollBackgroundUndo();

            if (!Session.IsRecovering || !_recoveryRetryPolicy.HasExceededRetries)
            {
                if (AttemptDeviceRecovery())
                {
                    // Restored cleanly
                }
                else if (Session.IsRecovering)
                {
                    if (_recoveryRetryPolicy.RecordFailedAttempt())
                    {
                        RaiseNotification("显卡连接多次恢复失败。您可以重试恢复，或在关闭窗口时选择放弃并退出。");
                    }
                }
                else if (_retryPanelAttachment && Session.IsNativeLoaded)
                {
                    _retryPanelAttachment = DeviceRestored?.Invoke() == false;
                }
            }

            if (_checkpointGate.ShouldStartCheckpoint(
                Environment.TickCount64,
                Session.IsNativeLoaded,
                IsGalleryVisible,
                isBusy: GalleryOperationPending || IsSavingDocument || _checkpointTask?.IsCompleted == false))
            {
                _checkpointTask = Task.Run(Session.CaptureCheckpoint);
            }
        };
        _recoveryTimer.Start();
    }
}
