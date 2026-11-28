using Microsoft.UI.Dispatching;

namespace InkStone.App.Models;

public sealed partial class StudioViewModel
{
    private DispatcherQueueTimer? _recoveryTimer;
    private Task? _checkpointTask;
    private long _nextCheckpoint;
    private bool _retryPanelAttachment;
    internal event Func<bool>? DeviceRestored;

    private void StartRecoveryTimer(DispatcherQueue? queue)
    {
        if (queue == null || !Session.IsNativeLoaded) return;
        _nextCheckpoint = Environment.TickCount64 + 30_000;
        _recoveryTimer = queue.CreateTimer();
        _recoveryTimer.Interval = TimeSpan.FromSeconds(2);
        _recoveryTimer.Tick += (_, _) =>
        {
            if (GalleryOperationPending || _checkpointTask?.IsCompleted == false) return;
            Session.PollBackgroundUndo();
            if (Session.RecoverDevice())
            {
                Session.SetTool(ActiveTool);
                Session.SetForegroundColor(ForegroundColor);
                Session.SetBackgroundColor(BackgroundColor);
                ApplyActiveBrushToEngine();
                _retryPanelAttachment = DeviceRestored?.Invoke() == false;
                SyncFromEngine();
                NotifyCanvasRedraw();
                RaiseNotification(Session.RecoveryMessage);
            }
            else if (_retryPanelAttachment && Session.IsNativeLoaded)
            {
                _retryPanelAttachment = DeviceRestored?.Invoke() == false;
            }

            if (Session.IsNativeLoaded && !IsGalleryVisible && Environment.TickCount64 >= _nextCheckpoint)
            {
                _nextCheckpoint = Environment.TickCount64 + 30_000;
                _checkpointTask = Task.Run(Session.CaptureCheckpoint);
            }
        };
        _recoveryTimer.Start();
    }
}
