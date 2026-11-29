using System;
using InkStone.App.Controls.Input;
using InkStone.App.Native;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace InkStone.App.Controls;

public sealed partial class CanvasControl
{
    private readonly DispatcherTimer _liquifyTimer = new() { Interval = TimeSpan.FromMilliseconds(24) };
    private InkPenSample _liquifySample;
    private ulong _liquifyDeviceTimestamp;
    private long _liquifyTickTime;
    private int _liquifyDiameter;
    private bool _liquifyHoldEnabled;
    private (double Zoom, Point Offset, double Rotation, bool H, bool V) _liquifyCamera;
    private (double Zoom, Point Offset, double Rotation, bool H, bool V) LiquifyCamera =>
        (_zoom, _offset, _rotation, _flippedH, _flippedV);

    private void StartLiquify(CanvasPointerEvent e)
    {
        e.MarkHandled();
        var vm = _viewModel!;
        var point = e.Current;
        if (!IsDocPointInBounds(ViewToDoc(point.Position))) return;
        var sample = ToLiquifySample(point);
        var mode = vm.LiquifyMode;
        if (_flippedH != _flippedV)
        {
            mode = mode switch
            {
                InkLiquifyMode.Clockwise => InkLiquifyMode.Counterclockwise,
                InkLiquifyMode.Counterclockwise => InkLiquifyMode.Clockwise,
                _ => mode,
            };
        }
        var status = vm.Session.BeginLiquify(in sample, mode, vm.LiquifyDiameter);
        if (status != InkStatus.Ok)
        {
            ReportLiquifyError(status);
            return;
        }

        _gesture = GestureState.Liquify;
        _activePointerId = point.PointerId;
        _liquifySample = sample;
        _liquifyDeviceTimestamp = point.Timestamp;
        _liquifyTickTime = Environment.TickCount64;
        _liquifyDiameter = vm.LiquifyDiameter;
        _liquifyCamera = LiquifyCamera;
        e.Capture();
        _liquifyHoldEnabled = mode != InkLiquifyMode.Push;
        if (_liquifyHoldEnabled) _liquifyTimer.Start();
        RefreshCursorOverlay();
        RequestFrame();
    }

    private InkPenSample ToLiquifySample(CanvasPoint point)
    {
        Point doc = ViewToDoc(point.Position);
        return new InkPenSample
        {
            X = (float)doc.X,
            Y = (float)doc.Y,
            Pressure = point.PointerDeviceType == PointerDeviceType.Pen ? Math.Clamp(point.Pressure, 0f, 1f) : 1f,
            Timestamp = point.Timestamp / 1_000_000.0,
        };
    }

    private void PushLiquifySamples(CanvasPointerEvent e, bool released)
    {
        _liquifyTimer.Stop();
        var history = e.GetHistory();
        int capacity = history.Length + 1;
        Span<InkPenSample> samples = capacity <= 65 ? stackalloc InkPenSample[capacity] : new InkPenSample[capacity];
        int count = 0;
        foreach (var point in e.ContactHistory(history))
        {
            if (point.Timestamp < _liquifyDeviceTimestamp || point.IsCanceled) continue;
            var sample = ToLiquifySample(point);
            bool atLift = released && point == e.Current;
            if (atLift)
            {
                if (sample.X == _liquifySample.X && sample.Y == _liquifySample.Y) continue;
                sample.Pressure = _liquifySample.Pressure;
            }
            // A real packet can arrive after a stationary tick. Preserve its movement
            // without counting the elapsed interval twice.
            sample.Timestamp = Math.Max(sample.Timestamp, _liquifySample.Timestamp);
            _liquifyDeviceTimestamp = point.Timestamp;
            _liquifySample = sample;
            samples[count++] = sample;
        }
        _liquifyTickTime = Environment.TickCount64;
        if (count > 0 && !SubmitLiquifySamples(samples[..count])) return;
        if (!released && _liquifyHoldEnabled)
            _liquifyTimer.Start();
    }

    private void OnLiquifyHold(object? sender, object e)
    {
        if (_gesture != GestureState.Liquify) return;
        long now = Environment.TickCount64;
        var sample = _liquifySample;
        sample.Timestamp += Math.Clamp((now - _liquifyTickTime) / 1000.0, 0, 0.1);
        _liquifySample = sample;
        _liquifyTickTime = now;
        SubmitLiquifySamples(new ReadOnlySpan<InkPenSample>(in sample));
    }

    private bool SubmitLiquifySamples(ReadOnlySpan<InkPenSample> samples)
    {
        var status = _viewModel!.Session.MoveLiquify(samples);
        if (status != InkStatus.Ok)
        {
            string? message = InkStoneNative.GetLastError();
            FinishLiquify(commit: false);
            _viewModel.RaiseNotification(message ?? "液化失败，已还原本笔");
            return false;
        }
        RequestFrame();
        return true;
    }

    private void FinishLiquify(bool commit, bool releaseCapture = true)
    {
        if (_gesture != GestureState.Liquify) return;
        _liquifyTimer.Stop();
        _gesture = GestureState.Idle;
        _activePointerId = null;
        var vm = _viewModel!;
        ReportLiquifyError(vm.Session.EndLiquify(commit));
        if (releaseCapture) SurfacePanel.ReleasePointerCaptures();
        vm.SyncFromEngine();
        RequestFrame();
    }

    private void ReportLiquifyError(InkStatus status)
    {
        if (status is not (InkStatus.Ok or InkStatus.ErrInvalidState))
            _viewModel?.RaiseNotification(InkStoneNative.GetLastError() ?? "液化失败");
    }
}
