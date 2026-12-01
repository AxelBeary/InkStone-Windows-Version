using System;
using System.Threading;
using System.Threading.Tasks;

namespace InkStone.App.WhatsNew;

/// <summary>
/// Coordinates startup ordering so the main window first frame and any active crash-recovery
/// workflow or modal ContentDialog complete before the non-modal What's New window is presented
/// after the standard ~180 ms settle delay.
/// </summary>
public sealed class WhatsNewStartupGate
{
    public const int DefaultDelayMs = 180;
    public const int DefaultPollIntervalMs = 25;

    private readonly Func<int, CancellationToken, Task> _delayAsync;

    public WhatsNewStartupGate(Func<int, CancellationToken, Task>? delayAsync = null)
    {
        _delayAsync = delayAsync ?? Task.Delay;
    }

    /// <summary>
    /// Waits until <paramref name="pendingRecoveryTask"/> finishes, <paramref name="isBlocked"/>
    /// returns <see langword="false"/>, and an uninterrupted <paramref name="delayMs"/> settle window
    /// elapses without becoming blocked again.
    /// </summary>
    public async Task<bool> WaitUntilReadyAsync(
        Func<bool> isBlocked,
        Func<Task>? pendingRecoveryTask = null,
        int delayMs = DefaultDelayMs,
        int pollIntervalMs = DefaultPollIntervalMs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(isBlocked);

        int safeDelayMs = Math.Max(0, delayMs);
        int safePollMs = Math.Max(5, pollIntervalMs);

        try
        {
            if (pendingRecoveryTask != null)
            {
                Task recovery = pendingRecoveryTask();
                if (recovery != null)
                {
                    await recovery.WaitAsync(cancellationToken);
                }
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                while (isBlocked())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await _delayAsync(safePollMs, cancellationToken);
                }

                if (safeDelayMs > 0)
                {
                    await _delayAsync(safeDelayMs, cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();

                // If GPU recovery, gallery vault, or a modal dialog started during the 180 ms
                // settle window, wait for it to finish and re-settle before presenting.
                if (!isBlocked())
                {
                    return true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
