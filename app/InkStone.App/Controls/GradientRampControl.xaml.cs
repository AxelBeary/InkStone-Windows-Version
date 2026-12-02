using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using InkStone.App.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace InkStone.App.Controls;

public sealed partial class GradientRampControl : UserControl
{
    private readonly List<GradientStopModel> _stops = [];
    private readonly WindowThemeChangeListener _themeListener = new();
    private bool _reversed;
    private int _selectedIndex;
    private int _draggingIndex = -1;
    private WriteableBitmap? _rampBitmap;

    public GradientRampControl()
    {
        InitializeComponent();
        ActualThemeChanged += OnThemeOrContrastChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _themeListener.Attach(this, () => DispatcherQueue.TryEnqueue(RenderRampBitmap));
        RenderRampBitmap();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _themeListener.Detach();
    }

    private void OnThemeOrContrastChanged(FrameworkElement sender, object args) => RenderRampBitmap();

    public event Action<int>? SelectedStopChanged;
    public event Action<int, float>? StopPositionChanged;
    public event Action<float>? StopInsertRequested;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            _selectedIndex = _stops.Count == 0 ? 0 : Math.Clamp(value, 0, _stops.Count - 1);
            RenderStopMarkers();
        }
    }

    public void UpdateRamp(IReadOnlyList<GradientStopModel> stops, bool reversed, int selectedIndex)
    {
        _stops.Clear();
        _stops.AddRange(stops);
        _reversed = reversed;
        _selectedIndex = _stops.Count == 0 ? 0 : Math.Clamp(selectedIndex, 0, _stops.Count - 1);
        RenderRampBitmap();
        RenderStopMarkers();
    }

    private void OnControlSizeChanged(object sender, SizeChangedEventArgs e)
    {
        RenderRampBitmap();
        RenderStopMarkers();
    }

    private void RenderRampBitmap()
    {
        int w = Math.Clamp((int)Math.Round(ActualWidth > 16 ? ActualWidth : 240), 64, 512);
        int h = 24;
        if (_rampBitmap == null || _rampBitmap.PixelWidth != w || _rampBitmap.PixelHeight != h)
        {
            _rampBitmap = new WriteableBitmap(w, h);
            RampImage.Source = _rampBitmap;
        }

        byte[] pixels = new byte[w * h * 4];
        const int cell = 6;
        var (lightBg, darkBg) = CheckerboardBrushFactory.GetColors(this);
        float lightR = lightBg.R / 255f, lightG = lightBg.G / 255f, lightB = lightBg.B / 255f;
        float darkR = darkBg.R / 255f, darkG = darkBg.G / 255f, darkB = darkBg.B / 255f;

        for (int x = 0; x < w; x++)
        {
            float t = w > 1 ? x / (float)(w - 1) : 0f;
            var c = SampleStopColor(t);
            for (int y = 0; y < h; y++)
            {
                bool even = ((x / cell) + (y / cell)) % 2 == 0;
                float bgR = even ? lightR : darkR;
                float bgG = even ? lightG : darkG;
                float bgB = even ? lightB : darkB;
                float a = Math.Clamp(c.A, 0f, 1f);
                float r = c.R * a + bgR * (1f - a);
                float g = c.G * a + bgG * (1f - a);
                float b = c.B * a + bgB * (1f - a);
                int idx = (y * w + x) * 4;
                pixels[idx + 0] = (byte)Math.Clamp((int)MathF.Round(b * 255f), 0, 255);
                pixels[idx + 1] = (byte)Math.Clamp((int)MathF.Round(g * 255f), 0, 255);
                pixels[idx + 2] = (byte)Math.Clamp((int)MathF.Round(r * 255f), 0, 255);
                pixels[idx + 3] = 255;
            }
        }

        using (Stream s = _rampBitmap.PixelBuffer.AsStream())
        {
            s.Write(pixels, 0, pixels.Length);
        }
        _rampBitmap.Invalidate();
    }

    private RgbColor SampleStopColor(float position) =>
        GradientStopRules.SampleColor(_stops, _reversed, position, new RgbColor(0, 0, 0, 1));

    private void RenderStopMarkers()
    {
        StopsCanvas.Children.Clear();
        double w = ActualWidth;
        if (w < 20 || _stops.Count == 0) return;

        double trackPad = 7;
        double trackW = Math.Max(8, w - trackPad * 2);

        for (int i = 0; i < _stops.Count; i++)
        {
            var stop = _stops[i];
            double cx = trackPad + Math.Clamp(stop.Position, 0f, 1f) * trackW;
            bool isSelected = i == _selectedIndex;
            double size = isSelected ? 14 : 11;

            var outer = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = new SolidColorBrush(stop.Color.ToWinUIColor()),
                Stroke = new SolidColorBrush(isSelected ? Color.FromArgb(255, 0, 120, 215) : Color.FromArgb(210, 255, 255, 255)),
                StrokeThickness = isSelected ? 2.5 : 1.5,
            };

            Canvas.SetLeft(outer, cx - size * 0.5);
            Canvas.SetTop(outer, (20 - size) * 0.5);
            StopsCanvas.Children.Add(outer);
        }
    }

    private int HitTestStop(Point pt)
    {
        double w = ActualWidth;
        if (w < 20 || _stops.Count == 0) return -1;
        double trackPad = 7;
        double trackW = Math.Max(8, w - trackPad * 2);

        int best = -1;
        double bestDist = 14.0;
        for (int i = 0; i < _stops.Count; i++)
        {
            double cx = trackPad + _stops[i].Position * trackW;
            double d = Math.Abs(pt.X - cx);
            if (d <= bestDist)
            {
                bestDist = d;
                best = i;
            }
        }
        return best;
    }

    private float PositionFromX(double x)
    {
        double w = ActualWidth;
        double trackPad = 7;
        double trackW = Math.Max(8, w - trackPad * 2);
        return (float)Math.Clamp((x - trackPad) / trackW, 0.0, 1.0);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        Focus(FocusState.Pointer);
        Point p = e.GetCurrentPoint(this).Position;
        int hit = HitTestStop(p);
        if (hit >= 0)
        {
            if (SelectStop(hit))
            {
                _draggingIndex = hit;
                CapturePointer(e.Pointer);
            }
            RenderStopMarkers();
            e.Handled = true;
        }
    }

    private bool SelectStop(int index)
    {
        _selectedIndex = index;
        SelectedStopChanged?.Invoke(index);
        return index > 0 && index < _stops.Count - 1;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_draggingIndex <= 0 || _draggingIndex >= _stops.Count - 1) return;
        Point p = e.GetCurrentPoint(this).Position;
        float pos = PositionFromX(p.X);
        StopPositionChanged?.Invoke(_draggingIndex, pos);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_draggingIndex >= 0)
        {
            _draggingIndex = -1;
            ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _draggingIndex = -1;
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (InsertStopAt(e.GetPosition(this))) e.Handled = true;
    }

    private bool InsertStopAt(Point point)
    {
        if (point.Y > 26) return false;
        StopInsertRequested?.Invoke(PositionFromX(point.X));
        return true;
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_stops.Count == 0) return;
        switch (e.Key)
        {
            case VirtualKey.Left:
                if (_selectedIndex > 0 && _selectedIndex < _stops.Count - 1)
                {
                    StopPositionChanged?.Invoke(_selectedIndex, _stops[_selectedIndex].Position - 0.02f);
                }
                e.Handled = true;
                break;
            case VirtualKey.Right:
                if (_selectedIndex > 0 && _selectedIndex < _stops.Count - 1)
                {
                    StopPositionChanged?.Invoke(_selectedIndex, _stops[_selectedIndex].Position + 0.02f);
                }
                e.Handled = true;
                break;
        }
    }
}
