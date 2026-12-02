using System;
using System.Collections.Generic;
using InkStone.App.Native;

namespace InkStone.App.Models;

public static class BrushToolExtensions
{
    public static bool IsBrushStroke(this InkTool tool) => tool is InkTool.Brush or InkTool.Eraser;

    public static bool SupportsInteractiveTipResize(this InkTool tool) =>
        tool is InkTool.Brush or InkTool.Eraser or InkTool.Smudge or InkTool.Liquify;

    public static bool SupportsTempEyedropper(this InkTool tool) =>
        tool is InkTool.Brush or InkTool.Eraser or InkTool.Smudge or InkTool.Willow;
}

/// <summary>
/// Value-equatable brush recipe shared between Brush and Brush-Library Eraser slots.
/// Compares InkBrushProfile fields by value (immune to struct padding bytes).
/// </summary>
public readonly struct BrushRecipeModel : IEquatable<BrushRecipeModel>
{
    public InkBrushFamily Family { get; init; }
    public float Size { get; init; }
    public float Opacity { get; init; }
    public bool Pigment { get; init; }
    public InkBrushProfile Profile { get; init; }

    public InkBrushSettings ToNativeSettings(
        RgbColor color,
        float smudgeStrength = 0.62f,
        float smudgeDrag = 0.14f,
        bool smudgeAxisLock = true,
        bool smudgeDither = false) => new()
    {
        Brush = Family,
        Size = Size,
        Opacity = Opacity,
        SmudgeStrength = smudgeStrength,
        SmudgeDrag = smudgeDrag,
        Color = color.ToNative(),
        Profile = Profile,
        Pigment = Pigment ? (byte)1 : (byte)0,
        SmudgeAxisLock = smudgeAxisLock ? (byte)1 : (byte)0,
        SmudgeDither = smudgeDither ? (byte)1 : (byte)0,
    };

    public static BrushRecipeModel FromNativeSettings(in InkBrushSettings s) => new()
    {
        Family = s.Brush,
        Size = s.Size,
        Opacity = s.Opacity,
        Pigment = s.Pigment != 0,
        Profile = s.Profile,
    };

    private static bool Close(float a, float b) => MathF.Abs(a - b) < 1e-4f;

    public bool Equals(BrushRecipeModel other) =>
        Family == other.Family &&
        Close(Size, other.Size) &&
        Close(Opacity, other.Opacity) &&
        Pigment == other.Pigment &&
        ProfileEquals(Profile, other.Profile);

    public static bool ProfileEquals(in InkBrushProfile a, in InkBrushProfile b) =>
        a.TipShape == b.TipShape &&
        Close(a.Hardness, b.Hardness) &&
        Close(a.Roundness, b.Roundness) &&
        Close(a.Angle, b.Angle) &&
        Close(a.Spacing, b.Spacing) &&
        Close(a.Flow, b.Flow) &&
        Close(a.SizePressureMin, b.SizePressureMin) &&
        Close(a.SizePressureCurve, b.SizePressureCurve) &&
        Close(a.FlowPressureMin, b.FlowPressureMin) &&
        Close(a.FlowPressureCurve, b.FlowPressureCurve) &&
        Close(a.Smoothing, b.Smoothing) &&
        Close(a.GrainIntensity, b.GrainIntensity) &&
        Close(a.GrainSize, b.GrainSize) &&
        a.IsFollowDirection == b.IsFollowDirection &&
        a.IsPressureSizeEnabled == b.IsPressureSizeEnabled &&
        a.IsPressureFlowEnabled == b.IsPressureFlowEnabled &&
        a.IsPressureOpacityEnabled == b.IsPressureOpacityEnabled &&
        a.IsTiltEnabled == b.IsTiltEnabled &&
        a.PredictionMs == b.PredictionMs;

    public override bool Equals(object? obj) => obj is BrushRecipeModel other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(
        Family,
        MathF.Round(Size, 3),
        MathF.Round(Opacity, 3),
        Pigment,
        Profile.TipShape,
        MathF.Round(Profile.Hardness, 3),
        MathF.Round(Profile.Flow, 3),
        Profile.PredictionMs);

    public static bool operator ==(BrushRecipeModel left, BrushRecipeModel right) => left.Equals(right);
    public static bool operator !=(BrushRecipeModel left, BrushRecipeModel right) => !left.Equals(right);
}

/// <summary>
/// Legacy v1.1.x EraserSettings structure retained for lossless one-time migration into Brush-Library Eraser.
/// </summary>
public sealed class LegacyEraserSettings
{
    public float Size { get; set; } = 52f;
    public float Opacity { get; set; } = 1f;
    public float Hardness { get; set; } = 1f;
    public bool PressureSizeEnabled { get; set; } = true;
    public bool PressureOpacityEnabled { get; set; }

    public BrushRecipeModel ToRecipe()
    {
        var profile = BrushDefaults.DefaultProfileFor(InkBrushFamily.Hard);
        profile.Hardness = Math.Clamp(Hardness, 0f, 1f);
        profile.IsPressureSizeEnabled = PressureSizeEnabled;
        profile.IsPressureOpacityEnabled = PressureOpacityEnabled;
        profile.Smoothing = 0f;
        profile.PredictionMs = 0;

        return new BrushRecipeModel
        {
            Family = InkBrushFamily.Hard,
            Size = Math.Clamp(Size, 1f, 512f),
            Opacity = Math.Clamp(Opacity, 0.01f, 1f),
            Pigment = true,
            Profile = profile,
        };
    }
}

public static class BrushDefaults
{
    public const string DefaultBrushPresetId = "nineteen";
    public const string DefaultEraserPresetId = "hard-round";

    /// <summary>
    /// Exact factory defaults matching Types.swift / StudioViewModel.cs.
    /// Note Hard family flow == 0.94f (mandatory for legacy EraserSettings migration parity).
    /// </summary>
    public static InkBrushProfile DefaultProfileFor(InkBrushFamily family) => family switch
    {
        InkBrushFamily.Hard => new InkBrushProfile
        {
            TipShape = InkBrushTipShape.Round,
            Hardness = 1f,
            Roundness = 1f,
            Angle = 0f,
            Spacing = 0.10f,
            Flow = 0.94f,
            SizePressureMin = 0.16f,
            SizePressureCurve = 0.68f,
            FlowPressureMin = 1f,
            FlowPressureCurve = 1f,
            Smoothing = 0f,
            GrainIntensity = 0.94f,
            GrainSize = 1f,
            PressureSizeEnabled = 1,
            PressureFlowEnabled = 0,
            PressureOpacityEnabled = 0,
            TiltEnabled = 0,
            FollowDirection = 0,
            PredictionMs = 0,
        },
        InkBrushFamily.Air => new InkBrushProfile
        {
            TipShape = InkBrushTipShape.Round,
            Hardness = 0f,
            Roundness = 1f,
            Angle = 0f,
            Spacing = 0.08f,
            Flow = 0.50f,
            SizePressureMin = 0.80f,
            SizePressureCurve = 1f,
            FlowPressureMin = 0.02f,
            FlowPressureCurve = 1.25f,
            Smoothing = 0f,
            GrainIntensity = 0.94f,
            GrainSize = 1f,
            PressureSizeEnabled = 1,
            PressureFlowEnabled = 1,
        },
        InkBrushFamily.Nineteen => new InkBrushProfile
        {
            TipShape = InkBrushTipShape.ObtuseTriangle,
            Hardness = 0.92f,
            Roundness = 0.48f,
            Angle = -18f,
            Spacing = 0.10f,
            Flow = 0.94f,
            SizePressureMin = 0.38f,
            SizePressureCurve = 0.73f,
            FlowPressureMin = 0.10f,
            FlowPressureCurve = 0.95f,
            Smoothing = 0f,
            GrainIntensity = 0.94f,
            GrainSize = 1f,
            PressureSizeEnabled = 1,
            PressureFlowEnabled = 1,
        },
        InkBrushFamily.Bristle => new InkBrushProfile
        {
            TipShape = InkBrushTipShape.Bristle,
            Hardness = 0.88f,
            Roundness = 0.60f,
            Angle = 0f,
            Spacing = 0.10f,
            Flow = 0.52f,
            SizePressureMin = 0.48f,
            SizePressureCurve = 1f,
            FlowPressureMin = 0.33f,
            FlowPressureCurve = 1f,
            Smoothing = 0f,
            GrainIntensity = 0.94f,
            GrainSize = 1f,
            FollowDirection = 1,
            PressureSizeEnabled = 1,
            PressureFlowEnabled = 1,
            TiltEnabled = 1,
        },
        InkBrushFamily.Pencil => new InkBrushProfile
        {
            TipShape = InkBrushTipShape.Grain,
            Hardness = 0.78f,
            Roundness = 0.85f,
            Angle = 0f,
            Spacing = 0.105f,
            Flow = 0.45f,
            SizePressureMin = 0.32f,
            SizePressureCurve = 0.74f,
            FlowPressureMin = 0.24f,
            FlowPressureCurve = 1f,
            Smoothing = 0f,
            GrainIntensity = 0.94f,
            GrainSize = 1f,
            FollowDirection = 1,
            PressureSizeEnabled = 1,
            PressureFlowEnabled = 1,
            TiltEnabled = 1,
        },
        _ => DefaultProfileFor(InkBrushFamily.Hard),
    };

    public static BrushRecipeModel DefaultHardRoundEraserRecipe => new LegacyEraserSettings().ToRecipe();

    public static BrushRecipeModel DefaultEraserRecipeFor(string presetId, BrushRecipeModel presetRecipe) =>
        string.Equals(presetId, DefaultEraserPresetId, StringComparison.Ordinal)
            ? DefaultHardRoundEraserRecipe
            : presetRecipe;
}
