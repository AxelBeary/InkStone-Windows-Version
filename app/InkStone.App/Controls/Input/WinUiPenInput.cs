using System.Diagnostics;
using InkStone.App.Native;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace InkStone.App.Controls.Input;

internal sealed class WinUiPenInput
{
    private readonly Action<WinUiPenInput, int, PenEvent, CanvasPointerEvent> _deliver;
    private readonly Action<WinUiPenInput> _connectionFailed;
    private int _epoch;

    internal void Invalidate() => Interlocked.Increment(ref _epoch);
    internal bool IsCurrent(int epoch) => epoch == Volatile.Read(ref _epoch);
    private readonly SwapChainPanel _panel;
    private readonly DispatcherQueue _uiQueue;
    private readonly DispatcherQueueController _thread;
    // Only the dedicated dispatcher accesses these WinRT objects.
    private InputPointerSource? _source;
    private InputCursor? _defaultCursor;
    private InputCursor? _transparentCursor;

    internal WinUiPenInput(SwapChainPanel panel, DispatcherQueue uiQueue,
        Action<WinUiPenInput, int, PenEvent, CanvasPointerEvent> deliver, Action<WinUiPenInput> connectionFailed)
    {
        _deliver = deliver;
        _connectionFailed = connectionFailed;
        _panel = panel;
        _uiQueue = uiQueue;
        _thread = DispatcherQueueController.CreateOnDedicatedThread();
        _thread.DispatcherQueue.TryEnqueue(Connect);
    }

    private void Connect()
    {
        try
        {
            _source = _panel.CreateCoreIndependentInputSource(InputPointerSourceDeviceKinds.Pen);
            _defaultCursor = _source.Cursor;
            _source.PointerEntered += Entered;
            _source.PointerPressed += Pressed;
            _source.PointerMoved += Moved;
            _source.PointerReleased += Released;
            _source.PointerExited += Exited;
            _source.PointerCaptureLost += Canceled;
            _source.PointerRoutedAway += Canceled;
            _source.PointerRoutedReleased += Canceled;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[InkStone] Using routed pen input: {ex}");
            _uiQueue.TryEnqueue(() => _connectionFailed(this));
        }
    }

    private void Entered(InputPointerSource _, PointerEventArgs e) => Forward(PenEvent.Entered, e);
    private void Pressed(InputPointerSource _, PointerEventArgs e) => Forward(PenEvent.Pressed, e);
    private void Moved(InputPointerSource _, PointerEventArgs e) => Forward(PenEvent.Moved, e);
    private void Released(InputPointerSource _, PointerEventArgs e) => Forward(PenEvent.Released, e);
    private void Exited(InputPointerSource _, PointerEventArgs e) => Forward(PenEvent.Exited, e);
    private void Canceled(InputPointerSource _, PointerEventArgs e) => Forward(PenEvent.Canceled, e);

    private void Forward(PenEvent kind, PointerEventArgs e)
    {
        int epoch = Volatile.Read(ref _epoch);
        if (e.CurrentPoint is not { } current) return;
        var point = CanvasPoint.Read(current);
        if (point.IsCanceled) kind = PenEvent.Canceled;
        // Snapshot coalesced history while the input message is current.
        bool sample = kind is PenEvent.Pressed or PenEvent.Released ||
            (kind == PenEvent.Moved && point.IsInContact);
        var packet = new CanvasPointerEvent(point, e.KeyModifiers,
            sample ? e.GetIntermediatePoints().Select(CanvasPoint.Read).ToArray() : []);
        _uiQueue.TryEnqueue(() => _deliver(this, epoch, kind, packet));
        e.Handled = true;
    }

    public void SetCursorSuppressed(bool suppressed) => _thread.DispatcherQueue.TryEnqueue(() =>
    {
        if (_source != null)
            _source.Cursor = suppressed ? (_transparentCursor ??= TransparentCursor.TryCreate()) : _defaultCursor;
    });

    public Task StopAsync()
    {
        _thread.DispatcherQueue.TryEnqueue(() =>
        {
            if (_source == null) return;
            try
            {
                _source.PointerEntered -= Entered;
                _source.PointerPressed -= Pressed;
                _source.PointerMoved -= Moved;
                _source.PointerReleased -= Released;
                _source.PointerExited -= Exited;
                _source.PointerCaptureLost -= Canceled;
                _source.PointerRoutedAway -= Canceled;
                _source.PointerRoutedReleased -= Canceled;
            }
            catch (Exception ex) { Debug.WriteLine($"[InkStone] Pen source already disconnected: {ex}"); }
            finally
            {
                _source = null;
                try { _panel.CreateCoreIndependentInputSource(InputPointerSourceDeviceKinds.None); }
                catch (Exception ex) { Debug.WriteLine($"[InkStone] Detached pen source: {ex}"); }
            }
        });
        return _thread.ShutdownQueueAsync().AsTask();
    }
}
