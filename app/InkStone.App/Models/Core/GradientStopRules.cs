using System;
using System.Collections.Generic;
using System.Linq;
using InkStone.App.Native;

namespace InkStone.App.Models;

public sealed class GradientStopModel
{
    public float Position { get; set; }
    public RgbColor Color { get; set; }
    public float Opacity { get; set; } = 1f;

    public InkGradientStop ToNative() => new()
    {
        Position = Math.Clamp(Position, 0f, 1f),
        Color = new InkColor(Color.R, Color.G, Color.B, Math.Clamp(Opacity, 0f, 1f)),
    };
}

/// <summary>
/// Halo-free gradient stop construction and premultiplied-alpha-weighted interpolation (Trap #6).
/// </summary>
public static class GradientStopRules
{
    public static List<GradientStopModel> BuildForegroundToBackgroundStops(
        RgbColor foreground,
        RgbColor background,
        bool foregroundTransparent,
        bool backgroundTransparent)
    {
        if (foregroundTransparent && backgroundTransparent)
        {
            return
            [
                new GradientStopModel { Position = 0f, Color = foreground, Opacity = 0f },
                new GradientStopModel { Position = 1f, Color = background, Opacity = 0f },
            ];
        }

        if (foregroundTransparent)
        {
            return
            [
                new GradientStopModel { Position = 0f, Color = background, Opacity = 0f },
                new GradientStopModel { Position = 1f, Color = background, Opacity = 1f },
            ];
        }

        if (backgroundTransparent)
        {
            return
            [
                new GradientStopModel { Position = 0f, Color = foreground, Opacity = 1f },
                new GradientStopModel { Position = 1f, Color = foreground, Opacity = 0f },
            ];
        }

        return
        [
            new GradientStopModel { Position = 0f, Color = foreground, Opacity = 1f },
            new GradientStopModel { Position = 1f, Color = background, Opacity = 1f },
        ];
    }

    public static bool CanApplyGradient(IReadOnlyList<GradientStopModel> stops, float opacity = 1f) =>
        opacity > 0f && stops.Count >= 2 && stops.Any(s => s.Opacity > 0f);

    /// <summary>
    /// Exact parity with Gradient.swift ColorGradient.color(at:): premultiplied-alpha-weighted RGB blend
    /// when adjacent stop opacities differ and mixed alpha > 0.
    /// </summary>
    public static RgbColor SampleColor(IReadOnlyList<GradientStopModel> stops, bool reversed, float position, RgbColor fallback)
    {
        if (stops.Count == 0) return fallback;
        float t = reversed ? 1f - position : position;
        if (t <= stops[0].Position) return stops[0].Color with { A = stops[0].Opacity };
        var last = stops[^1];
        if (t >= last.Position) return last.Color with { A = last.Opacity };

        for (int i = 1; i < stops.Count; i++)
        {
            if (stops[i].Position >= t)
            {
                var lo = stops[i - 1];
                var hi = stops[i];
                float f = Math.Clamp((t - lo.Position) / MathF.Max(1e-5f, hi.Position - lo.Position), 0f, 1f);
                float a0 = Math.Clamp(lo.Opacity, 0f, 1f);
                float a1 = Math.Clamp(hi.Opacity, 0f, 1f);
                float mixedA = a0 * (1f - f) + a1 * f;
                if (MathF.Abs(a0 - a1) > 1e-6f && mixedA > 1e-6f)
                {
                    float w0 = a0 * (1f - f);
                    float w1 = a1 * f;
                    return new RgbColor(
                        Math.Clamp((lo.Color.R * w0 + hi.Color.R * w1) / mixedA, 0f, 1f),
                        Math.Clamp((lo.Color.G * w0 + hi.Color.G * w1) / mixedA, 0f, 1f),
                        Math.Clamp((lo.Color.B * w0 + hi.Color.B * w1) / mixedA, 0f, 1f),
                        mixedA);
                }

                return new RgbColor(
                    lo.Color.R * (1f - f) + hi.Color.R * f,
                    lo.Color.G * (1f - f) + hi.Color.G * f,
                    lo.Color.B * (1f - f) + hi.Color.B * f,
                    mixedA);
            }
        }

        return last.Color with { A = last.Opacity };
    }
}
