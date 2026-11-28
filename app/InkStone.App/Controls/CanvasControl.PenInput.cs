using System.ComponentModel;
using System.Diagnostics;
using InkStone.App.Controls.Input;
using InkStone.App.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Input;
using Windows.Foundation;

namespace InkStone.App.Controls;

public sealed partial class CanvasControl
{
    private enum PenRoute { WinUI, Switching, Native, Closed }

    private PenRoute _penRoute;
    private WinUiPenInput? _penInput;
    private NativePenSurface? _nativePen;
    private InputTarget? _nativeTarget;
    private bool _penStartRequested;
    private Task _penShutdown = Task.CompletedTask;
    private int _penLifetime;

    internal bool PenCompatibilityEnabled => _penRoute == PenRoute.Native;
    internal event Action<string>? NativePenFailed;
    private bool CanReceivePen => IsLoaded && _isPanelAttached && _isWindowActive && _viewModel is { IsGalleryVisible: false };

    // The native adapter can deliver canvas actions but cannot access the other
    // receiver, the document/session, or the mode switch.
    internal sealed class InputTarget(CanvasControl canvas)
    {
        private bool IsCurrent => canvas.PenCompatibilityEnabled && canvas._nativeTarget == this;
        internal FrameworkElement Surface => canvas.SurfacePanel;
        internal bool CanReceive => IsCurrent && canvas.CanReceivePen;
        internal uint? ActivePointerId => IsCurrent ? canvas._activePointerId : null;
        internal bool SuppressSystemCursor => IsCurrent && canvas._isPenCursorSuppressed;
        internal void CancelGesture() { if (IsCurrent) canvas.CancelActiveGesture(); }
        internal void Deliver(PenEvent kind, CanvasPointerEvent packet)
        {
            if (CanReceive) canvas.DispatchPen(kind, packet);
        }
        internal bool ApplyWheel(Point position, int delta, bool horizontal) =>
            CanReceive && canvas.ApplyWheel(position, delta, horizontal);
        internal void ApplyCameraGesture(Point before, Point after, double scale, double rotation)
        {
            if (CanReceive) canvas.ApplyCameraGesture(before, after, scale, rotation);
        }
    }

    internal async Task SetPenCompatibilityAsync(bool enabled, Window owner, FrameworkElement toolbar)
    {
        if (_penRoute == PenRoute.Closed || enabled == PenCompatibilityEnabled) return;
        CancelActiveGesture();
        ClearPointerHover();
        if (!enabled)
        {
            StopNativePenInput();
            ResumeDefaultPenInput();
            return;
        }

        // Block routed pen and first-present startup before draining the old dispatcher.
        // Construct the HWND only after that dispatcher has released the WinUI source.
        _penRoute = PenRoute.Switching;
        try
        {
            StopIndependentPenInput();
            await _penShutdown;
            if (_penRoute == PenRoute.Closed) return;
            _nativeTarget = new InputTarget(this);
            _nativePen = new NativePenSurface(_nativeTarget, owner, toolbar, OnNativePenFailure);
            _penRoute = PenRoute.Native;
            _nativePen.UpdateBounds();
        }
        catch
        {
            StopNativePenInput();
            if (_penRoute != PenRoute.Closed) ResumeDefaultPenInput();
            throw;
        }
    }

    private void OnNativePenFailure(NativePenSurface surface, string message)
    {
        if (surface == _nativePen && PenCompatibilityEnabled) NativePenFailed?.Invoke(message);
    }

    private void ResumeDefaultPenInput()
    {
        _penRoute = PenRoute.WinUI;
        if (IsLoaded && _isPanelAttached) OnPenFramePresented();
    }

    private void OnPenFramePresented()
    {
        if (_penRoute == PenRoute.WinUI && !_penStartRequested) StartIndependentPenInput();
    }

    internal void ClosePenInput()
    {
        _penRoute = PenRoute.Closed;
        StopIndependentPenInput();
        StopNativePenInput();
    }

    private void StopNativePenInput()
    {
        _nativeTarget = null;
        _nativePen?.Dispose();
        _nativePen = null;
    }

    private void SuspendPenInput()
    {
        StopIndependentPenInput();
        _nativePen?.Hide();
    }

    private void UpdatePenBounds() => _nativePen?.UpdateBounds();
    private bool IsPenInputWindow(nint window) => _nativePen?.OwnsWindow(window) == true;
    private bool UseRoutedPointer(PointerRoutedEventArgs e) =>
        _penRoute == PenRoute.WinUI || e.Pointer.PointerDeviceType != PointerDeviceType.Pen;
    private void InvalidatePenEvents() => _penInput?.Invalidate();
    private void UpdatePenSourceCursor(bool suppressed) => _penInput?.SetCursorSuppressed(suppressed);

    private void OnPenContextChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StudioViewModel.IsGalleryVisible) or nameof(StudioViewModel.ActiveProjectId))
        {
            InvalidatePenEvents();
            UpdatePenBounds();
            ClearPointerHover();
            if (_gesture != GestureState.Idle) CancelActiveGesture();
        }
    }

    private async void StartIndependentPenInput()
    {
        _penStartRequested = true;
        int lifetime = _penLifetime;
        try
        {
            // A quick unload/reload must finish disassociating the old source first.
            await _penShutdown;
            if (lifetime != _penLifetime || _penRoute != PenRoute.WinUI) return;
            _penInput = new WinUiPenInput(SurfacePanel, DispatcherQueue, OnIndependentPen, OnWinUiConnectionFailed);
            _penInput.SetCursorSuppressed(_isPenCursorSuppressed);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[InkStone] Independent pen input unavailable: {ex}");
        }
    }

    private void StopIndependentPenInput()
    {
        _penLifetime++;
        InvalidatePenEvents();
        _penStartRequested = false;
        if (_penInput == null) return;
        _penShutdown = _penInput.StopAsync();
        _penInput = null;
    }

    private void OnWinUiConnectionFailed(WinUiPenInput input)
    {
        if (input != _penInput) return;
        _penInput = null;
        _penShutdown = input.StopAsync();
    }

    private void OnIndependentPen(WinUiPenInput input, int epoch, PenEvent kind, CanvasPointerEvent e)
    {
        if (_penRoute != PenRoute.WinUI || input != _penInput || !input.IsCurrent(epoch) || !CanReceivePen) return;
        DispatchPen(kind, e);
    }

    private void DispatchPen(PenEvent kind, CanvasPointerEvent e)
    {
        uint id = e.Current.PointerId;
        switch (kind)
        {
            case PenEvent.Entered: HandlePointerEntered(e); break;
            case PenEvent.Pressed: HandlePointerPressed(e); break;
            case PenEvent.Moved: HandlePointerMoved(e); break;
            case PenEvent.Released: HandlePointerReleased(e); break;
            case PenEvent.Exited: HandlePointerExited(e.Current); break;
            case PenEvent.Canceled:
                if (_hoverPoint?.PointerId == id) ClearPointerHover();
                if (_activePointerId == id) CancelActiveGesture();
                break;
        }
    }
}
