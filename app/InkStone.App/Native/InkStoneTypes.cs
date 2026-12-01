using System;
using System.Runtime.InteropServices;
using System.Text;

namespace InkStone.App.Native;

public enum InkStatus : int
{
    Ok = 0,
    ErrNullPointer = 1,
    ErrInvalidArg = 2,
    ErrInvalidState = 3,
    ErrNotFound = 4,
    ErrGpu = 5,
    ErrIo = 6,
    ErrFormat = 7,
    ErrOutOfMemory = 8,
    ErrLocked = 9,
    ErrPanic = 10,
    ErrUnsupported = 11,
}

public enum InkColorSpace : int
{
    SRgb = 0,
    DisplayP3 = 1,
    AdobeRgb = 2,
}

public enum InkBlendMode : int
{
    Normal = 0,
    Multiply = 1,
    Screen = 2,
    Overlay = 3,
    SoftLight = 4,
    HardLight = 5,
    Darken = 6,
    Lighten = 7,
    ColorDodge = 8,
    ColorBurn = 9,
    Difference = 10,
    Exclusion = 11,
    Add = 12,
}

public enum InkLayerKind : int
{
    Paint = 0,
    Group = 1,
    Paper = 2,
}

public enum InkTool : int
{
    Brush = 0,
    Smudge = 1,
    Eraser = 2,
    Willow = 3,
    Bucket = 4,
    Gradient = 5,
    Picker = 6,
    Lasso = 7,
    Wand = 8,
    Move = 9,
    Transform = 10,
    Hand = 11,
    Zoom = 12,
    Liquify = 13,
}

public enum InkLiquifyMode : uint
{
    Push = 0,
    Expand = 1,
    Pinch = 2,
    Clockwise = 3,
    Counterclockwise = 4,
}

public enum InkBrushFamily : int
{
    Hard = 0,
    Air = 1,
    Nineteen = 2,
    Bristle = 3,
    Pencil = 4,
}

public enum InkBrushTipShape : int
{
    Round = 0,
    Flat = 1,
    Bristle = 2,
    Grain = 3,
    ObtuseTriangle = 4,
}

public enum InkBrushPresetGroup : int
{
    Painting = 0,
    Sketching = 1,
    Texture = 2,
    Custom = 3,
}

public enum InkWillowMode : int
{
    Fill = 0,
    Erase = 1,
}

public enum InkEyedropperSampleSource : int
{
    AllLayers = 0,
    CurrentLayer = 1,
}

public enum InkGradientOp : int
{
    Linear = 0,
    Radial = 1,
    Map = 2,
}

public enum InkMaskOp : int
{
    Replace = 0,
    Add = 1,
    Subtract = 2,
    Intersect = 3,
}

public enum InkLayerMaskSource : int
{
    White = 0,
    Black = 1,
    RevealSelection = 2,
    HideSelection = 3,
}

public enum InkExportFormat : int
{
    Png = 0,
    Jpeg = 1,
    Inkstone = 2,
    Tiff = 3,
    Bmp = 4,
    WebP = 5,
}

public enum InkLibrarySort : int
{
    ModifiedDesc = 0,
    CreatedDesc = 1,
    NameAsc = 2,
    SizeDesc = 3,
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct InkUuid : IEquatable<InkUuid>
{
    public fixed byte Bytes[16];

    public static InkUuid Zero => default;

    public static InkUuid FromGuid(Guid guid)
    {
        InkUuid id = default;
        if (guid == Guid.Empty)
        {
            return id;
        }
        Span<byte> span = new Span<byte>(id.Bytes, 16);
        guid.TryWriteBytes(span, bigEndian: true, out _);
        return id;
    }

    public readonly Guid ToGuid()
    {
        fixed (byte* ptr = Bytes)
        {
            ReadOnlySpan<byte> span = new ReadOnlySpan<byte>(ptr, 16);
            return new Guid(span, bigEndian: true);
        }
    }

    public readonly bool IsZero => ToGuid() == Guid.Empty;

    public readonly bool Equals(InkUuid other) => ToGuid() == other.ToGuid();
    public readonly override bool Equals(object? obj) => obj is InkUuid u && Equals(u);
    public readonly override int GetHashCode() => ToGuid().GetHashCode();
    public readonly override string ToString() => ToGuid().ToString();
    public static bool operator ==(InkUuid left, InkUuid right) => left.Equals(right);
    public static bool operator !=(InkUuid left, InkUuid right) => !left.Equals(right);
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct InkByteBuffer
{
    public byte* Data;
    public nuint Len;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct InkImageBuffer
{
    public byte* Pixels;
    public nuint Len;
    public uint Width;
    public uint Height;
    public uint Stride;
}

[StructLayout(LayoutKind.Sequential)]
public struct InkPoint
{
    public float X;
    public float Y;

    public InkPoint(float x, float y)
    {
        X = x;
        Y = y;
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct InkRect
{
    public float X;
    public float Y;
    public float Width;
    public float Height;

    public readonly bool IsEmpty => Width <= 0f || Height <= 0f;
}

[StructLayout(LayoutKind.Sequential)]
public struct InkAffineTransform
{
    public float A;
    public float B;
    public float C;
    public float D;
    public float Tx;
    public float Ty;

    public static InkAffineTransform Identity => new() { A = 1f, B = 0f, C = 0f, D = 1f, Tx = 0f, Ty = 0f };

    public static InkAffineTransform Translation(float tx, float ty) => new() { A = 1f, B = 0f, C = 0f, D = 1f, Tx = tx, Ty = ty };

    public static InkAffineTransform Scale(float sx, float sy) => new() { A = sx, B = 0f, C = 0f, D = sy, Tx = 0f, Ty = 0f };

    public static InkAffineTransform Rotation(float radians)
    {
        float cos = MathF.Cos(radians);
        float sin = MathF.Sin(radians);
        return new() { A = cos, B = sin, C = -sin, D = cos, Tx = 0f, Ty = 0f };
    }

    public readonly InkPoint TransformPoint(InkPoint p) => new(A * p.X + C * p.Y + Tx, B * p.X + D * p.Y + Ty);

    /// <summary>Matches CGAffineTransform.concatenating(other): applies self first, then other.</summary>
    public readonly InkAffineTransform Concat(InkAffineTransform other) => new()
    {
        A = A * other.A + B * other.C,
        B = A * other.B + B * other.D,
        C = C * other.A + D * other.C,
        D = C * other.B + D * other.D,
        Tx = Tx * other.A + Ty * other.C + other.Tx,
        Ty = Tx * other.B + Ty * other.D + other.Ty,
    };

    public readonly InkAffineTransform Invert()
    {
        float det = A * D - B * C;
        if (MathF.Abs(det) < 1e-8f)
        {
            return Identity;
        }
        float inv = 1f / det;
        return new InkAffineTransform
        {
            A = D * inv,
            B = -B * inv,
            C = -C * inv,
            D = A * inv,
            Tx = (C * Ty - D * Tx) * inv,
            Ty = (B * Tx - A * Ty) * inv,
        };
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct InkColor : IEquatable<InkColor>
{
    public float R;
    public float G;
    public float B;
    public float A;

    public InkColor(float r, float g, float b, float a = 1f)
    {
        R = Math.Clamp(r, 0f, 1f);
        G = Math.Clamp(g, 0f, 1f);
        B = Math.Clamp(b, 0f, 1f);
        A = Math.Clamp(a, 0f, 1f);
    }

    public static InkColor FromHex(int hex, float a = 1f) =>
        new(((hex >> 16) & 0xFF) / 255f, ((hex >> 8) & 0xFF) / 255f, (hex & 0xFF) / 255f, a);

    public readonly bool Equals(InkColor other) =>
        MathF.Abs(R - other.R) < 1e-5f &&
        MathF.Abs(G - other.G) < 1e-5f &&
        MathF.Abs(B - other.B) < 1e-5f &&
        MathF.Abs(A - other.A) < 1e-5f;

    public readonly override bool Equals(object? obj) => obj is InkColor c && Equals(c);
    public readonly override int GetHashCode() => HashCode.Combine(R, G, B, A);
    public static bool operator ==(InkColor l, InkColor r) => l.Equals(r);
    public static bool operator !=(InkColor l, InkColor r) => !l.Equals(r);
}

[StructLayout(LayoutKind.Sequential)]
public struct InkHsvColor
{
    public float H;
    public float S;
    public float V;
}

[StructLayout(LayoutKind.Sequential)]
public struct InkHslColor
{
    public float H;
    public float S;
    public float L;
}

[StructLayout(LayoutKind.Sequential)]
public struct InkLabColor
{
    public float L;
    public float A;
    public float B;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct InkPenSample
{
    public float X;
    public float Y;
    public float Pressure;
    public float TiltX;
    public float TiltY;
    public float Roll;
    public double Timestamp;
    public byte IsEraser;
    private fixed byte _pad[7];
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct InkBrushProfile
{
    public InkBrushTipShape TipShape;
    public float Hardness;
    public float Roundness;
    public float Angle;
    public float Spacing;
    public float Flow;
    public float SizePressureMin;
    public float SizePressureCurve;
    public float FlowPressureMin;
    public float FlowPressureCurve;
    public float Smoothing;
    public float GrainIntensity;
    public float GrainSize;
    public byte FollowDirection;
    public byte PressureSizeEnabled;
    public byte PressureFlowEnabled;
    public byte PressureOpacityEnabled;
    public byte TiltEnabled;
    public byte PredictionMs;
    private fixed byte _pad[2];

    public bool IsFollowDirection { readonly get => FollowDirection != 0; set => FollowDirection = value ? (byte)1 : (byte)0; }
    public bool IsPressureSizeEnabled { readonly get => PressureSizeEnabled != 0; set => PressureSizeEnabled = value ? (byte)1 : (byte)0; }
    public bool IsPressureFlowEnabled { readonly get => PressureFlowEnabled != 0; set => PressureFlowEnabled = value ? (byte)1 : (byte)0; }
    public bool IsPressureOpacityEnabled { readonly get => PressureOpacityEnabled != 0; set => PressureOpacityEnabled = value ? (byte)1 : (byte)0; }
    public bool IsTiltEnabled { readonly get => TiltEnabled != 0; set => TiltEnabled = value ? (byte)1 : (byte)0; }
}

[StructLayout(LayoutKind.Sequential)]
public struct InkBrushSettings
{
    public InkBrushFamily Brush;
    public float Size;
    public float Opacity;
    public float SmudgeStrength;
    public float SmudgeDrag;
    public InkColor Color;
    public InkBrushProfile Profile;
    public byte Pigment;
    public byte SmudgeAxisLock;
    public byte SmudgeDither;
    private byte _pad0;

    public bool IsPigment { readonly get => Pigment != 0; set => Pigment = value ? (byte)1 : (byte)0; }
    public bool IsSmudgeAxisLock { readonly get => SmudgeAxisLock != 0; set => SmudgeAxisLock = value ? (byte)1 : (byte)0; }
    public bool IsSmudgeDither { readonly get => SmudgeDither != 0; set => SmudgeDither = value ? (byte)1 : (byte)0; }
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct InkEraserSettings
{
    public float Size;
    public float Opacity;
    public float Hardness;
    public byte PressureSizeEnabled;
    public byte PressureOpacityEnabled;
    private fixed byte _pad[2];
}

[StructLayout(LayoutKind.Sequential)]
public struct InkWandOptions
{
    public int Tolerance;
    public float Feather;
    public int Expand;
    public byte Contiguous;
    public byte SampleAllLayers;
    public byte AntiAlias;
    private byte _pad0;
}

[StructLayout(LayoutKind.Sequential)]
public struct InkGradientStop
{
    public float Position;
    public InkColor Color;
}

[StructLayout(LayoutKind.Sequential)]
public struct InkViewport
{
    public float OffsetX;
    public float OffsetY;
    public float Zoom;
    public float Rotation;
    public float DpiScaleX;
    public float DpiScaleY;
    public InkColor MatteColor;
    public float AntsPhase;
    public byte FlippedH;
    public byte FlippedV;
    public byte DarkMode;
    private byte _pad0;
}

[StructLayout(LayoutKind.Sequential)]
public struct InkDocumentInfo
{
    public uint Width;
    public uint Height;
    public uint Dpi;
    public InkColorSpace ColorSpace;
    public InkUuid ActiveLayerId;
    public uint LayerCount;
    public ulong Revision;
    public byte EditingMask;
    public byte SoloMask;
    public byte HasSelection;
    public byte HasFloatingTransform;
    public byte HasActiveWillow;
    public byte IsDirty;
    public byte CanUndo;
    public byte CanRedo;
}

[StructLayout(LayoutKind.Sequential)]
public unsafe struct InkLayerDesc
{
    public InkUuid Id;
    public InkUuid ParentId;
    public InkUuid ContentVersion;
    public InkLayerKind Kind;
    public InkBlendMode Blend;
    public float Opacity;
    public uint ChildCount;
    public uint Depth;
    public byte Visible;
    public byte AlphaLock;
    public byte Clipped;
    public byte HasMask;
    public byte MaskEnabled;
    public byte MaskBackground;
    private fixed byte _pad[2];
    public fixed byte Name[128];

    public readonly string GetName()
    {
        fixed (byte* ptr = Name)
        {
            int len = 0;
            while (len < 128 && ptr[len] != 0)
            {
                len++;
            }
            return Encoding.UTF8.GetString(ptr, len);
        }
    }
}
