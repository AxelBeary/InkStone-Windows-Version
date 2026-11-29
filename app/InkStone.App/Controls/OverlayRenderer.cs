using System;
using System.Collections.Generic;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using Windows.Foundation;
using Windows.UI;
using InkStone.App.Models;
using InkStone.App.Native;

namespace InkStone.App.Controls;

/// <summary>
/// Crisp vector overlay renderer for CanvasControl:
/// - Brush cursor (round, flat, bristle, charcoal grain, exact obtuse triangle for 19 号笔刷)
/// - Dual-color Eyedropper loupe ring
/// - Live Willow polygon preview
/// - Live Lasso dashed polygon preview
/// - Live Gradient vector line + radial circle + color stops
/// - Free Transform bounding quad + 8 scale/skew handles + 1 rotation handle
/// </summary>
public sealed class OverlayRenderer
{
    private readonly Canvas _canvas;
    private readonly MatrixTransform _outerCursorTransform = new();
    private readonly MatrixTransform _innerCursorTransform = new();
    private (InkBrushTipShape Shape, double RadiusX, double RadiusY)? _cursorSize;

    // Brush cursor dual-stroke paths (outer dark + inner light for universal contrast)
    private readonly Path _cursorOuter = new()
    {
        Stroke = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
        StrokeThickness = 2.0,
        Fill = null,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    private readonly Path _cursorInner = new()
    {
        Stroke = new SolidColorBrush(Color.FromArgb(238, 255, 255, 255)),
        StrokeThickness = 0.9,
        Fill = null,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    // Eyedropper dual-color loupe
    private readonly Path _loupeLeft = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Path _loupeRight = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Ellipse _loupeRingOuter = new()
    {
        Width = 38,
        Height = 38,
        Stroke = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)),
        StrokeThickness = 2.5,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    private readonly Ellipse _loupeRingInner = new()
    {
        Width = 36,
        Height = 36,
        Stroke = new SolidColorBrush(Colors.White),
        StrokeThickness = 2.0,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    // Willow live polygon outline
    private readonly Path _willowOuter = new()
    {
        Stroke = new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)),
        StrokeThickness = 2.0,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    private readonly Path _willowInner = new()
    {
        Stroke = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)),
        StrokeThickness = 1.0,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    // Lasso polygon outline
    private readonly Path _lassoOuter = new()
    {
        Stroke = new SolidColorBrush(Color.FromArgb(204, 0, 0, 0)),
        StrokeThickness = 1.6,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    private readonly Path _lassoInner = new()
    {
        Stroke = new SolidColorBrush(Colors.White),
        StrokeThickness = 1.0,
        StrokeDashArray = [4.0, 4.0],
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    // Gradient drag guide
    private readonly Path _gradientOuter = new()
    {
        Stroke = new SolidColorBrush(Color.FromArgb(196, 0, 0, 0)),
        StrokeThickness = 3.0,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    private readonly Path _gradientInner = new()
    {
        Stroke = new SolidColorBrush(Colors.White),
        StrokeThickness = 1.1,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    private readonly Ellipse _gradientStartHandle = new()
    {
        Width = 9,
        Height = 9,
        Stroke = new SolidColorBrush(Colors.White),
        StrokeThickness = 1.5,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    private readonly Ellipse _gradientEndHandle = new()
    {
        Width = 9,
        Height = 9,
        Stroke = new SolidColorBrush(Colors.White),
        StrokeThickness = 1.5,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    // Free Transform quad + 9 handles (0..7 square, 8 circular rotation handle)
    private readonly Path _transformBox = new()
    {
        Stroke = new SolidColorBrush(Color.FromArgb(255, 0, 120, 212)),
        StrokeThickness = 1.5,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };
    private readonly Shape[] _transformHandles = new Shape[9];

    public OverlayRenderer(Canvas canvas)
    {
        _canvas = canvas;

        _canvas.Children.Add(_gradientOuter);
        _canvas.Children.Add(_gradientInner);
        _canvas.Children.Add(_gradientStartHandle);
        _canvas.Children.Add(_gradientEndHandle);

        _canvas.Children.Add(_willowOuter);
        _canvas.Children.Add(_willowInner);

        _canvas.Children.Add(_lassoOuter);
        _canvas.Children.Add(_lassoInner);

        _canvas.Children.Add(_transformBox);
        for (int i = 0; i < 9; i++)
        {
            Shape shape = i == 8
                ? new Ellipse { Width = 8, Height = 8 }
                : new Rectangle { Width = 8, Height = 8, RadiusX = 1.5, RadiusY = 1.5 };
            shape.Fill = new SolidColorBrush(Colors.White);
            shape.Stroke = new SolidColorBrush(Color.FromArgb(255, 24, 24, 28));
            shape.StrokeThickness = 1.2;
            shape.IsHitTestVisible = false;
            shape.Visibility = Visibility.Collapsed;
            _transformHandles[i] = shape;
            _canvas.Children.Add(shape);
        }

        _canvas.Children.Add(_loupeLeft);
        _canvas.Children.Add(_loupeRight);
        _canvas.Children.Add(_loupeRingOuter);
        _canvas.Children.Add(_loupeRingInner);

        _canvas.Children.Add(_cursorOuter);
        _canvas.Children.Add(_cursorInner);
    }

    public void HideCursor()
    {
        _cursorOuter.Visibility = Visibility.Collapsed;
        _cursorInner.Visibility = Visibility.Collapsed;
    }

    public void UpdateBrushCursor(
        Point viewPos,
        double radiusPx,
        InkTool tool,
        InkBrushFamily family,
        InkBrushProfile profile,
        float pressure,
        float tiltX,
        float tiltY,
        float lastAngle,
        double viewRotationRadians,
        bool flippedH,
        bool flippedV)
    {
        InkBrushTipShape shape = InkBrushTipShape.Round;
        double rx = tool == InkTool.Liquify ? radiusPx : Math.Max(2.0, radiusPx);
        double ry = rx;
        Matrix matrix = Matrix.Identity;
        matrix.OffsetX = viewPos.X;
        matrix.OffsetY = viewPos.Y;
        if (tool is InkTool.Brush or InkTool.Eraser)
        {
            var effectiveBrush = tool == InkTool.Eraser ? InkBrushFamily.Hard : family;
            var (widthScale, aspect) = ComputeTipScale(profile, effectiveBrush, pressure, tiltX, tiltY);
            rx = Math.Max(2.0, radiusPx * widthScale);
            ry = Math.Max(1.5, rx * aspect);
            shape = profile.TipShape;

            float? tiltDir = ComputeTiltDirection(profile, effectiveBrush, tiltX, tiltY);
            double direction = tiltDir ?? (profile.IsFollowDirection ? lastAngle : 0f);
            double totalAngle = direction + profile.Angle * Math.PI / 180.0;

            // Compose tip rotation -> canvas orientation (flip + rotation) -> translate to cursor
            double cTip = Math.Cos(totalAngle), sTip = Math.Sin(totalAngle);
            double sx = flippedH ? -1.0 : 1.0;
            double sy = flippedV ? -1.0 : 1.0;
            double cView = Math.Cos(viewRotationRadians), sView = Math.Sin(viewRotationRadians);

            // Unit doc-to-view linear matrix: [ sx*cView, sy*sView; -sx*sView, sy*cView ]
            double u11 = sx * cView, u12 = sy * sView;
            double u21 = -sx * sView, u22 = sy * cView;

            // Multiply Rotation(totalAngle) * UnitDocToView
            matrix = new Matrix(
                cTip * u11 + sTip * u21,
                cTip * u12 + sTip * u22,
                -sTip * u11 + cTip * u21,
                -sTip * u12 + cTip * u22,
                viewPos.X,
                viewPos.Y);

        }
        if (_cursorSize != (shape, rx, ry))
        {
            Geometry BuildOutline() => shape switch
            {
                InkBrushTipShape.ObtuseTriangle => CreateObtuseTriangleGeometry(rx, ry / rx),
                InkBrushTipShape.Flat => CreateRoundedRectGeometry(rx, ry, Math.Min(rx, ry) * 0.28),
                InkBrushTipShape.Bristle => CreateRoundedRectGeometry(rx, ry, Math.Min(rx, ry) * 0.53),
                _ => new EllipseGeometry { RadiusX = rx, RadiusY = ry },
            };
            _cursorOuter.Data = BuildOutline();
            _cursorOuter.Data.Transform = _outerCursorTransform;
            _cursorInner.Data = BuildOutline();
            _cursorInner.Data.Transform = _innerCursorTransform;
            _cursorSize = (shape, rx, ry);
        }
        _outerCursorTransform.Matrix = matrix;
        _innerCursorTransform.Matrix = matrix;
        _cursorOuter.Visibility = Visibility.Visible;
        _cursorInner.Visibility = Visibility.Visible;
    }

    public void HideEyedropper()
    {
        _loupeLeft.Visibility = Visibility.Collapsed;
        _loupeRight.Visibility = Visibility.Collapsed;
        _loupeRingOuter.Visibility = Visibility.Collapsed;
        _loupeRingInner.Visibility = Visibility.Collapsed;
    }

    public void UpdateEyedropper(Point viewPos, RgbColor previousColor, RgbColor currentColor)
    {
        double cx = viewPos.X;
        double cy = viewPos.Y - 34.0;
        const double r = 18.0;

        // Left semicircle = previousColor, right semicircle = currentColor
        var leftFig = new PathFigure { StartPoint = new Point(cx, cy - r), IsClosed = true, IsFilled = true };
        leftFig.Segments.Add(new ArcSegment
        {
            Point = new Point(cx, cy + r),
            Size = new Size(r, r),
            SweepDirection = SweepDirection.Counterclockwise,
            IsLargeArc = false,
        });
        _loupeLeft.Data = new PathGeometry { Figures = [leftFig] };
        _loupeLeft.Fill = new SolidColorBrush(previousColor.ToWinUIColor());

        var rightFig = new PathFigure { StartPoint = new Point(cx, cy - r), IsClosed = true, IsFilled = true };
        rightFig.Segments.Add(new ArcSegment
        {
            Point = new Point(cx, cy + r),
            Size = new Size(r, r),
            SweepDirection = SweepDirection.Clockwise,
            IsLargeArc = false,
        });
        _loupeRight.Data = new PathGeometry { Figures = [rightFig] };
        _loupeRight.Fill = new SolidColorBrush(currentColor.ToWinUIColor());

        Canvas.SetLeft(_loupeRingOuter, cx - 19.0);
        Canvas.SetTop(_loupeRingOuter, cy - 19.0);
        Canvas.SetLeft(_loupeRingInner, cx - 18.0);
        Canvas.SetTop(_loupeRingInner, cy - 18.0);

        _loupeLeft.Visibility = Visibility.Visible;
        _loupeRight.Visibility = Visibility.Visible;
        _loupeRingOuter.Visibility = Visibility.Visible;
        _loupeRingInner.Visibility = Visibility.Visible;
    }

    public void UpdateWillowPolygon(IReadOnlyList<Point>? viewPoints)
    {
        if (viewPoints == null || viewPoints.Count < 2)
        {
            _willowOuter.Visibility = Visibility.Collapsed;
            _willowInner.Visibility = Visibility.Collapsed;
            return;
        }
        var geo = BuildPolygonGeometry(viewPoints, closed: true);
        _willowOuter.Data = geo;
        _willowInner.Data = BuildPolygonGeometry(viewPoints, closed: true);
        _willowOuter.Visibility = Visibility.Visible;
        _willowInner.Visibility = Visibility.Visible;
    }

    public void UpdateLassoPolygon(IReadOnlyList<Point>? viewPoints)
    {
        if (viewPoints == null || viewPoints.Count < 2)
        {
            _lassoOuter.Visibility = Visibility.Collapsed;
            _lassoInner.Visibility = Visibility.Collapsed;
            return;
        }
        _lassoOuter.Data = BuildPolygonGeometry(viewPoints, closed: true);
        _lassoInner.Data = BuildPolygonGeometry(viewPoints, closed: true);
        _lassoOuter.Visibility = Visibility.Visible;
        _lassoInner.Visibility = Visibility.Visible;
    }

    public void UpdateGradientGuide(Point? startView, Point? endView, InkGradientOp shape, RgbColor startColor, RgbColor endColor)
    {
        if (startView is not { } s || endView is not { } e)
        {
            _gradientOuter.Visibility = Visibility.Collapsed;
            _gradientInner.Visibility = Visibility.Collapsed;
            _gradientStartHandle.Visibility = Visibility.Collapsed;
            _gradientEndHandle.Visibility = Visibility.Collapsed;
            return;
        }

        Geometry BuildGuide()
        {
            var group = new GeometryGroup();
            group.Children.Add(new LineGeometry { StartPoint = s, EndPoint = e });
            if (shape == InkGradientOp.Radial)
            {
                double rad = double.Hypot(e.X - s.X, e.Y - s.Y);
                if (rad > 1.0)
                {
                    group.Children.Add(new EllipseGeometry { Center = s, RadiusX = rad, RadiusY = rad });
                }
            }
            return group;
        }

        _gradientOuter.Data = BuildGuide();
        _gradientInner.Data = BuildGuide();
        _gradientStartHandle.Fill = new SolidColorBrush(startColor.ToWinUIColor());
        _gradientEndHandle.Fill = new SolidColorBrush(endColor.ToWinUIColor());
        Canvas.SetLeft(_gradientStartHandle, s.X - 4.5);
        Canvas.SetTop(_gradientStartHandle, s.Y - 4.5);
        Canvas.SetLeft(_gradientEndHandle, e.X - 4.5);
        Canvas.SetTop(_gradientEndHandle, e.Y - 4.5);

        _gradientOuter.Visibility = Visibility.Visible;
        _gradientInner.Visibility = Visibility.Visible;
        _gradientStartHandle.Visibility = Visibility.Visible;
        _gradientEndHandle.Visibility = Visibility.Visible;
    }

    public void UpdateTransformHandles(Point[]? handles9)
    {
        if (handles9 == null || handles9.Length < 9)
        {
            _transformBox.Visibility = Visibility.Collapsed;
            for (int i = 0; i < 9; i++) _transformHandles[i].Visibility = Visibility.Collapsed;
            return;
        }

        var quad = new PathFigure { StartPoint = handles9[0], IsClosed = true, IsFilled = false };
        quad.Segments.Add(new LineSegment { Point = handles9[2] });
        quad.Segments.Add(new LineSegment { Point = handles9[4] });
        quad.Segments.Add(new LineSegment { Point = handles9[6] });

        var stem = new PathFigure { StartPoint = handles9[1], IsClosed = false, IsFilled = false };
        stem.Segments.Add(new LineSegment { Point = handles9[8] });

        _transformBox.Data = new PathGeometry { Figures = [quad, stem] };
        _transformBox.Visibility = Visibility.Visible;

        for (int i = 0; i < 9; i++)
        {
            Canvas.SetLeft(_transformHandles[i], handles9[i].X - 4.0);
            Canvas.SetTop(_transformHandles[i], handles9[i].Y - 4.0);
            _transformHandles[i].Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// Exact obtuse triangle outline matching InkStone macOS BrushTipShape.obtuseTriangleCGPath
    /// and the HLSL 19 号笔刷 tip mask: vertices (-0.83, 0.55), (0.84, 0.39), (0.25, -0.71), cornerRadius 0.11.
    /// </summary>
    public static PathGeometry CreateObtuseTriangleGeometry(double radius, double aspect)
    {
        ReadOnlySpan<(double X, double Y)> vertices = [(-0.83, 0.55), (0.84, 0.39), (0.25, -0.71)];
        const double cornerRadius = 0.11;

        static double OutwardAngle((double X, double Y) start, (double X, double Y) end) =>
            Math.Atan2(end.X - start.X, start.Y - end.Y);

        var figure = new PathFigure { IsClosed = true, IsFilled = true };
        double scaleX = radius;
        double scaleY = radius * aspect;

        for (int i = 0; i < 3; i++)
        {
            var v = vertices[i];
            var prev = vertices[(i + 2) % 3];
            var next = vertices[(i + 1) % 3];
            double startAngle = OutwardAngle(prev, v);
            double endAngle = OutwardAngle(v, next);

            double sx = (v.X + cornerRadius * Math.Cos(startAngle)) * scaleX;
            double sy = (v.Y + cornerRadius * Math.Sin(startAngle)) * scaleY;
            double ex = (v.X + cornerRadius * Math.Cos(endAngle)) * scaleX;
            double ey = (v.Y + cornerRadius * Math.Sin(endAngle)) * scaleY;

            if (i == 0)
            {
                figure.StartPoint = new Point(sx, sy);
            }
            else
            {
                figure.Segments.Add(new LineSegment { Point = new Point(sx, sy) });
            }

            figure.Segments.Add(new ArcSegment
            {
                Point = new Point(ex, ey),
                Size = new Size(cornerRadius * scaleX, cornerRadius * scaleY),
                SweepDirection = SweepDirection.Counterclockwise,
                IsLargeArc = false,
            });
        }

        return new PathGeometry { Figures = [figure] };
    }

    internal static PathGeometry CreateRoundedRectGeometry(double rx, double ry, double cr)
    {
        cr = Math.Clamp(cr, 0.5, Math.Min(rx, ry));
        var fig = new PathFigure { StartPoint = new Point(-rx + cr, -ry), IsClosed = true, IsFilled = true };
        fig.Segments.Add(new LineSegment { Point = new Point(rx - cr, -ry) });
        fig.Segments.Add(new ArcSegment { Point = new Point(rx, -ry + cr), Size = new Size(cr, cr), SweepDirection = SweepDirection.Clockwise });
        fig.Segments.Add(new LineSegment { Point = new Point(rx, ry - cr) });
        fig.Segments.Add(new ArcSegment { Point = new Point(rx - cr, ry), Size = new Size(cr, cr), SweepDirection = SweepDirection.Clockwise });
        fig.Segments.Add(new LineSegment { Point = new Point(-rx + cr, ry) });
        fig.Segments.Add(new ArcSegment { Point = new Point(-rx, ry - cr), Size = new Size(cr, cr), SweepDirection = SweepDirection.Clockwise });
        fig.Segments.Add(new LineSegment { Point = new Point(-rx, -ry + cr) });
        fig.Segments.Add(new ArcSegment { Point = new Point(-rx + cr, -ry), Size = new Size(cr, cr), SweepDirection = SweepDirection.Clockwise });
        return new PathGeometry { Figures = [fig] };
    }

    private static PathGeometry BuildPolygonGeometry(IReadOnlyList<Point> points, bool closed)
    {
        var fig = new PathFigure { StartPoint = points[0], IsClosed = closed, IsFilled = false };
        for (int i = 1; i < points.Count; i++)
        {
            fig.Segments.Add(new LineSegment { Point = points[i] });
        }
        return new PathGeometry { Figures = [fig] };
    }

    private static (float Width, float Aspect) ComputeTipScale(InkBrushProfile profile, InkBrushFamily brush, float pressure, float tiltX, float tiltY)
    {
        float p = Math.Clamp(pressure, 0.001f, 1f);
        float width = profile.IsPressureSizeEnabled
            ? profile.SizePressureMin + (1f - profile.SizePressureMin) * MathF.Pow(p, profile.SizePressureCurve)
            : 1f;
        float aspect = profile.Roundness;
        if (profile.TipShape == InkBrushTipShape.Bristle && profile.IsPressureSizeEnabled)
        {
            aspect *= 0.76f + 0.24f * MathF.Sqrt(p);
        }
        if (profile.IsTiltEnabled && (brush == InkBrushFamily.Pencil || profile.TipShape == InkBrushTipShape.Grain))
        {
            float amount = MathF.Min(1f, float.Hypot(tiltX, tiltY));
            width *= 1f + 1.45f * amount;
            aspect *= 1f - 0.65f * amount;
        }
        return (width, Math.Clamp(aspect, 0.10f, 1.0f));
    }

    internal static float? ComputeTiltDirection(InkBrushProfile profile, InkBrushFamily brush, float tiltX, float tiltY)
    {
        if (!profile.IsFollowDirection && !profile.IsTiltEnabled) return null;
        float min = (brush == InkBrushFamily.Pencil || profile.TipShape == InkBrushTipShape.Grain) ? 0.08f : 0.18f;
        return float.Hypot(tiltX, tiltY) > min ? MathF.Atan2(tiltY, tiltX) : null;
    }
}
