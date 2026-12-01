using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using InkStone.App.Models;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.System;

namespace InkStone.App.Controls;

public sealed partial class ColorWheelControl : UserControl
{
    private enum DragMode
    {
        None,
        Hue,
        Sv,
    }

    private DragMode _dragMode = DragMode.None;
    private uint _pointerId;
    private Point? _pendingPoint;
    private ManipulationModes? _previousManipulationMode;
    private float _hue = 0.55f;
    private float _saturation = 0.37f;
    private float _brightness = 0.34f;
    private bool _isDimmedForTransparent;

    private int _cachedRingPx;
    private WriteableBitmap? _ringBitmap;

    private Point _center;
    private double _outerRadius;
    private double _innerRadius;
    private Rect _svRect;

    public ColorWheelControl()
    {
        InitializeComponent();
        UpdateSvHue();
        UpdateAutomationValue();
        Unloaded += (_, _) => FinishDrag();
    }

    public event Action<RgbColor, bool>? ColorChanged;
    public event Action? ColorCommitted;

    public float Hue => _hue;
    public float Saturation => _saturation;
    public float Brightness => _brightness;

    /// <summary>
    /// Dims the Hue/SV thumbs while foreground transparent ink is active,
    /// keeping the wheel interactive so any click/drag immediately restores solid color.
    /// </summary>
    public bool IsDimmedForTransparent
    {
        get => _isDimmedForTransparent;
        set
        {
            if (_isDimmedForTransparent == value) return;
            _isDimmedForTransparent = value;
            double opacity = value ? 0.38 : 1.0;
            HueThumb.Opacity = opacity;
            SvThumb.Opacity = opacity;
        }
    }

    public void SetHsv(float hue, float saturation, float brightness)
    {
        float h = Math.Clamp(hue, 0f, 1f);
        float s = Math.Clamp(saturation, 0f, 1f);
        float v = Math.Clamp(brightness, 0f, 1f);
        if (_hue == h && _saturation == s && _brightness == v) return;
        bool hueChanged = _hue != h;
        _hue = h;
        _saturation = s;
        _brightness = v;

        if (hueChanged)
        {
            UpdateSvHue();
        }
        PositionThumbs();
        UpdateAutomationValue();
    }

    private void UpdateAutomationValue()
    {
        var color = ColorMathHelper.HsvToRgb(_hue, _saturation, _brightness);
        AutomationProperties.SetItemStatus(this, color.Hex);
    }

    private void OnControlSizeChanged(object sender, SizeChangedEventArgs e)
    {
        LayoutWheelGeometry();
    }

    private void LayoutWheelGeometry()
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 24 || h < 24)
        {
            return;
        }

        double side = Math.Max(24, Math.Min(w, h) - 8);
        _center = new Point(w * 0.5, h * 0.5);
        _outerRadius = side * 0.5;
        double ringThickness = Math.Clamp(side * 0.13, 13, 21);
        _innerRadius = _outerRadius - ringThickness;
        double svHalf = Math.Floor((_innerRadius - 6) / Math.Sqrt(2.0));
        _svRect = new Rect(_center.X - svHalf, _center.Y - svHalf, svHalf * 2, svHalf * 2);

        double ringLeft = _center.X - _outerRadius;
        double ringTop = _center.Y - _outerRadius;
        double ringDiam = _outerRadius * 2;

        Canvas.SetLeft(HueRingImage, ringLeft);
        Canvas.SetTop(HueRingImage, ringTop);
        HueRingImage.Width = ringDiam;
        HueRingImage.Height = ringDiam;

        Canvas.SetLeft(OuterRingBorder, ringLeft);
        Canvas.SetTop(OuterRingBorder, ringTop);
        OuterRingBorder.Width = ringDiam;
        OuterRingBorder.Height = ringDiam;

        double innerDiam = _innerRadius * 2;
        Canvas.SetLeft(InnerRingBorder, _center.X - _innerRadius);
        Canvas.SetTop(InnerRingBorder, _center.Y - _innerRadius);
        InnerRingBorder.Width = innerDiam;
        InnerRingBorder.Height = innerDiam;

        Canvas.SetLeft(SvFrame, _svRect.X);
        Canvas.SetTop(SvFrame, _svRect.Y);
        SvFrame.Width = Math.Max(8, _svRect.Width);
        SvFrame.Height = Math.Max(8, _svRect.Height);

        EnsureRingBitmap(ringDiam);
        HueThumb.Width = HueThumb.Height = Math.Clamp(ringThickness * 0.68, 9, 13);
        PositionThumbs();
    }

    private void EnsureRingBitmap(double logicalDiameter)
    {
        double scale = XamlRoot?.RasterizationScale ?? 1.5;
        int px = Math.Clamp((int)Math.Round(logicalDiameter * scale), 64, 512);
        if (_ringBitmap != null && Math.Abs(_cachedRingPx - px) < 4)
        {
            return;
        }

        _cachedRingPx = px;
        var bmp = new WriteableBitmap(px, px);
        byte[] pixels = new byte[px * px * 4];
        float cx = px * 0.5f;
        float cy = px * 0.5f;
        float outerPx = px * 0.5f - 1f;
        float ratio = _outerRadius > 0 ? (float)(_innerRadius / _outerRadius) : 0.78f;
        float innerPx = outerPx * ratio;
        float twoPi = MathF.PI * 2f;

        for (int py = 0; py < px; py++)
        {
            float dy = py + 0.5f - cy;
            for (int x = 0; x < px; x++)
            {
                float dx = x + 0.5f - cx;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                if (dist < innerPx - 1.5f || dist > outerPx + 1.5f)
                {
                    continue;
                }

                float outerAlpha = Math.Clamp(outerPx + 0.5f - dist, 0f, 1f);
                float innerAlpha = Math.Clamp(dist - (innerPx - 0.5f), 0f, 1f);
                float alpha = MathF.Min(outerAlpha, innerAlpha);
                if (alpha <= 0.001f)
                {
                    continue;
                }

                float angle = MathF.Atan2(dy, dx) / twoPi;
                if (angle < 0f) angle += 1f;
                var rgb = ColorMathHelper.HsvToRgb(angle, 1f, 1f);
                int idx = (py * px + x) * 4;
                pixels[idx + 0] = (byte)Math.Clamp((int)MathF.Round(rgb.B * alpha * 255f), 0, 255);
                pixels[idx + 1] = (byte)Math.Clamp((int)MathF.Round(rgb.G * alpha * 255f), 0, 255);
                pixels[idx + 2] = (byte)Math.Clamp((int)MathF.Round(rgb.R * alpha * 255f), 0, 255);
                pixels[idx + 3] = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
            }
        }

        using (Stream s = bmp.PixelBuffer.AsStream())
        {
            s.Write(pixels, 0, pixels.Length);
        }
        bmp.Invalidate();
        _ringBitmap = bmp;
        HueRingImage.Source = bmp;
    }

    private void UpdateSvHue()
    {
        SvHueStop.Color = ColorMathHelper.HsvToRgb(_hue, 1f, 1f).ToWinUIColor();
    }

    private void PositionThumbs()
    {
        if (_outerRadius <= 0 || _svRect.Width <= 0)
        {
            return;
        }

        double midR = (_outerRadius + _innerRadius) * 0.5;
        double theta = _hue * Math.PI * 2.0;
        double hx = _center.X + midR * Math.Cos(theta);
        double hy = _center.Y + midR * Math.Sin(theta);
        HuePosition.X = hx - HueThumb.Width * 0.5;
        HuePosition.Y = hy - HueThumb.Height * 0.5;

        double sx = _svRect.X + _saturation * _svRect.Width;
        double sy = _svRect.Y + (1.0 - _brightness) * _svRect.Height;
        SvPosition.X = sx - SvThumb.Width * 0.5;
        SvPosition.Y = sy - SvThumb.Height * 0.5;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_dragMode != DragMode.None) return;
        var pointerPoint = e.GetCurrentPoint(WheelCanvas);
        Point p = pointerPoint.Position;
        var mode = HitWheel(p);
        if (mode == DragMode.None || !CapturePointer(e.Pointer)) return;
        _dragMode = mode;
        _pointerId = e.Pointer.PointerId;
        e.Handled = true;

        if (pointerPoint.PointerDeviceType == PointerDeviceType.Pen)
        {
            // A ScrollViewer can take over a pen drag through Direct Manipulation even after pointer capture.
            _previousManipulationMode = RootGrid.ManipulationMode;
            RootGrid.ManipulationMode &= ~ManipulationModes.System;
            RootGrid.CancelDirectManipulations();
        }

        Focus(FocusState.Pointer);
        UpdateColorAtPoint(p, _dragMode);
    }

    private DragMode HitWheel(Point p)
    {
        var expandedSv = new Rect(_svRect.X - 4, _svRect.Y - 4, _svRect.Width + 8, _svRect.Height + 8);
        double dist = Math.Sqrt((p.X - _center.X) * (p.X - _center.X) + (p.Y - _center.Y) * (p.Y - _center.Y));
        if (expandedSv.Contains(p)) return DragMode.Sv;
        return dist >= _innerRadius - 6 && dist <= _outerRadius + 6 ? DragMode.Hue : DragMode.None;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragMode == DragMode.None || e.Pointer.PointerId != _pointerId) return;
        QueueDragPoint(e.GetCurrentPoint(WheelCanvas).Position);
        e.Handled = true;
    }

    private void QueueDragPoint(Point point)
    {
        if (!_pendingPoint.HasValue) CompositionTarget.Rendering += OnDragFrame;
        _pendingPoint = point;
    }

    private void OnDragFrame(object? sender, object args)
    {
        if (TakePendingPoint() is { } point) UpdateColorAtPoint(point, _dragMode);
    }

    private Point? TakePendingPoint()
    {
        var point = _pendingPoint;
        if (point.HasValue) CompositionTarget.Rendering -= OnDragFrame;
        _pendingPoint = null;
        return point;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragMode == DragMode.None || e.Pointer.PointerId != _pointerId) return;
        FinishDrag(e.GetCurrentPoint(WheelCanvas).Position);
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnPointerDragInterrupted(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId == _pointerId) FinishDrag();
    }

    private void FinishDrag(Point? releasePoint = null)
    {
        var dragMode = _dragMode;
        if (dragMode == DragMode.None) return;
        var pendingPoint = TakePendingPoint();
        _dragMode = DragMode.None;
        _pointerId = 0;

        if (_previousManipulationMode is { } mode)
        {
            _previousManipulationMode = null;
            RootGrid.ManipulationMode = mode;
        }

        if ((releasePoint ?? pendingPoint) is { } point) UpdateColorAtPoint(point, dragMode);
        ColorCommitted?.Invoke();
    }

    private void UpdateColorAtPoint(Point point, DragMode mode)
    {
        switch (mode)
        {
            case DragMode.Hue:
                float angle = (float)(Math.Atan2(point.Y - _center.Y, point.X - _center.X) / (Math.PI * 2.0));
                if (angle < 0f) angle += 1f;
                _hue = Math.Clamp(angle, 0f, 0.99999f);
                UpdateSvHue();
                break;

            case DragMode.Sv:
                _saturation = (float)Math.Clamp((point.X - _svRect.X) / Math.Max(1.0, _svRect.Width), 0.0, 1.0);
                _brightness = (float)Math.Clamp(1.0 - (point.Y - _svRect.Y) / Math.Max(1.0, _svRect.Height), 0.0, 1.0);
                break;

            default:
                return;
        }

        EmitCurrentColor(commit: false);
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        float step = 0.02f;
        switch (e.Key)
        {
            case VirtualKey.Left:
                if (shift) { _hue = (_hue - step + 1f) % 1f; UpdateSvHue(); }
                else { _saturation = Math.Clamp(_saturation - step, 0f, 1f); }
                EmitCurrentColor(commit: true);
                e.Handled = true;
                break;
            case VirtualKey.Right:
                if (shift) { _hue = (_hue + step) % 1f; UpdateSvHue(); }
                else { _saturation = Math.Clamp(_saturation + step, 0f, 1f); }
                EmitCurrentColor(commit: true);
                e.Handled = true;
                break;
            case VirtualKey.Up:
                _brightness = Math.Clamp(_brightness + step, 0f, 1f);
                EmitCurrentColor(commit: true);
                e.Handled = true;
                break;
            case VirtualKey.Down:
                _brightness = Math.Clamp(_brightness - step, 0f, 1f);
                EmitCurrentColor(commit: true);
                e.Handled = true;
                break;
        }
    }

    private void EmitCurrentColor(bool commit)
    {
        PositionThumbs();
        UpdateAutomationValue();
        var color = ColorMathHelper.HsvToRgb(_hue, _saturation, _brightness);
        ColorChanged?.Invoke(color, commit);
        if (commit)
        {
            ColorCommitted?.Invoke();
        }
    }
}
