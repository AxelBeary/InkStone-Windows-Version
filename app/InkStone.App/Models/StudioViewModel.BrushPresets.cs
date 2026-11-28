using System;
using System.Text.Json;
using InkStone.App.Native;

namespace InkStone.App.Models;

public sealed partial class StudioViewModel
{
    // The library stores recipes in the same JSON format as the macOS brush catalog.
    private sealed record SavedPreset(string Id, string Title, InkBrushPresetGroup Group,
        InkBrushFamily Brush, float Size, float Opacity, bool Pigment, SavedProfile Profile, string Folder = "");

    private sealed record SavedGrain(float Intensity, float Size);

    private sealed record SavedProfile(InkBrushTipShape TipShape, float Hardness, float Roundness,
        float Angle, bool FollowDirection, float Spacing, float Flow, bool PressureSizeEnabled,
        float SizePressureMin, float SizePressureCurve, bool PressureFlowEnabled, float FlowPressureMin,
        float FlowPressureCurve, bool TiltEnabled, float Smoothing, byte PredictionMs,
        SavedGrain? CharcoalGrain, bool? OpacityUsesPressure)
    {
        public InkBrushProfile ToNative() => new()
        {
            TipShape = TipShape, Hardness = Hardness, Roundness = Roundness, Angle = Angle,
            IsFollowDirection = FollowDirection, Spacing = Spacing, Flow = Flow,
            IsPressureSizeEnabled = PressureSizeEnabled, SizePressureMin = SizePressureMin,
            SizePressureCurve = SizePressureCurve, IsPressureFlowEnabled = PressureFlowEnabled,
            FlowPressureMin = FlowPressureMin, FlowPressureCurve = FlowPressureCurve,
            IsTiltEnabled = TiltEnabled, IsPressureOpacityEnabled = OpacityUsesPressure == true,
            Smoothing = Math.Clamp(Smoothing, 0f, 1f), PredictionMs = Math.Min(PredictionMs, (byte)24),
            GrainIntensity = CharcoalGrain?.Intensity ?? 0.94f, GrainSize = CharcoalGrain?.Size ?? 1f,
        };
    }

    private void LoadCustomBrushPresets()
    {
        if (Session.ListPresetsJson() is not { } json) return;
        var saved = JsonSerializer.Deserialize<SavedPreset[]>(json, JsonSerializerOptions.Web);
        foreach (var item in saved ?? [])
        {
            if (item.Group != InkBrushPresetGroup.Custom || _presetById.ContainsKey(item.Id)) continue;
            var preset = new BrushPresetModel
            {
                Id = item.Id, Title = item.Title, Group = item.Group, Family = item.Brush, Size = item.Size,
                Opacity = item.Opacity, Pigment = item.Pigment, Profile = item.Profile.ToNative(), IsFactory = false, Folder = item.Folder,
            };
            _presetById.Add(preset.Id, preset);
            BrushPresets.Add(preset);
        }
    }
}
