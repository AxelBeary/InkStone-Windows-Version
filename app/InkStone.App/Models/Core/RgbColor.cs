using System;
using System.Globalization;
using InkStone.App.Native;

namespace InkStone.App.Models;

/// <summary>
/// Platform-neutral sRGB color (straight alpha in [0, 1]).
/// WinUI conversion helpers live in the partial declaration in StudioTypes.cs.
/// </summary>
public readonly partial record struct RgbColor(float R, float G, float B, float A = 1f)
{
    public byte R8 => (byte)Math.Clamp((int)MathF.Round(R * 255f), 0, 255);
    public byte G8 => (byte)Math.Clamp((int)MathF.Round(G * 255f), 0, 255);
    public byte B8 => (byte)Math.Clamp((int)MathF.Round(B * 255f), 0, 255);
    public byte A8 => (byte)Math.Clamp((int)MathF.Round(A * 255f), 0, 255);

    public string Hex => $"#{R8:X2}{G8:X2}{B8:X2}";

    /// <summary>Rec.709 luminance grayscale conversion matching macOS InkColor.grayscale.</summary>
    public RgbColor Grayscale
    {
        get
        {
            float tone = Math.Clamp(0.2126f * R + 0.7152f * G + 0.0722f * B, 0f, 1f);
            return new RgbColor(tone, tone, tone, A);
        }
    }

    public InkColor ToNative() => new(R, G, B, A);
    public static RgbColor FromNative(InkColor c) => new(c.R, c.G, c.B, c.A);
    public static RgbColor FromHex(int hex, float a = 1f) =>
        new(((hex >> 16) & 0xFF) / 255f, ((hex >> 8) & 0xFF) / 255f, (hex & 0xFF) / 255f, a);

    public static bool TryParseHex(string? text, out RgbColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        string trimmed = text.Trim().TrimStart('#');
        if (trimmed.Length == 6 && int.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v6))
        {
            color = FromHex(v6);
            return true;
        }
        if (trimmed.Length == 3 && int.TryParse(trimmed, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v3))
        {
            int r = (v3 >> 8) & 0xF;
            int g = (v3 >> 4) & 0xF;
            int b = v3 & 0xF;
            color = FromHex((r << 20) | (r << 16) | (g << 12) | (g << 8) | (b << 4) | b);
            return true;
        }
        return false;
    }

    public static RgbColor ParseHexOrDefault(string? text, RgbColor fallback) =>
        TryParseHex(text, out var parsed) ? parsed : fallback;
}
