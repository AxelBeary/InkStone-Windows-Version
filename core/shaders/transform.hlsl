#include "common.hlsli"

// --- boundsK ---
#ifdef ENTRY_BOUNDS_K
cbuffer BoundsConstants : register(b0) {
    int4 s;
    int4 maskMapping;
    float background;
    uint boxByteOffset;
    uint2 _boundsPad;
};
Texture2D<float4> boundsSrc : register(t0);
Texture2D<float> boundsMask : register(t1);
RWByteAddressBuffer box : register(u4);

void includeBounds(uint baseOffset, uint2 doc, bool covered) {
    uint x0 = WaveActiveMin(covered ? doc.x : 0xffffffffu);
    uint y0 = WaveActiveMin(covered ? doc.y : 0xffffffffu);
    uint x1 = WaveActiveMax(covered ? doc.x + 1u : 0u);
    uint y1 = WaveActiveMax(covered ? doc.y + 1u : 0u);
    if (WaveIsFirstLane() && x1 > 0u) {
        box.InterlockedMin(baseOffset + 0u, x0);
        box.InterlockedMin(baseOffset + 4u, y0);
        box.InterlockedMax(baseOffset + 8u, x1);
        box.InterlockedMax(baseOffset + 12u, y1);
    }
}

[numthreads(16, 8, 1)]
void boundsK(uint3 tid : SV_DispatchThreadID) {
    uint w, h;
    boundsSrc.GetDimensions(w, h);
    if (tid.x >= w || tid.y >= h) return;
    uint2 p = tid.xy;
    uint2 doc = uint2(s.xy) + p;
    float4 value = boundsSrc.Load(int3(p, 0));
    if (background >= 0.0f) {
        float diff = abs(value.r - background);
        value = float4(diff, diff, diff, diff);
    }
    float4 pixel = value * selectedCoverage(boundsMask, maskMapping, int2(doc));
    bool inside = all(doc < uint2(s.zw));
    includeBounds(boxByteOffset, doc, inside && pixel.a >= 0.001f);
    // The user-facing transform handles follow alpha. Include hidden RGB inside
    // those bounds when cutting or resampling to preserve all stored RGBA bytes.
    includeBounds(boxByteOffset + 16u, doc, inside && any(pixel >= 0.001f));
}
#endif

// --- lift ---
#ifdef ENTRY_LIFT
cbuffer LiftConstants : register(b0) {
    Region r;
    int4 maskMapping;
};
RWTexture2D<float4> liftDst : register(u0);
Texture2D<float4> liftSrc : register(t0);
Texture2D<float> liftMask : register(t1);

[numthreads(16, 8, 1)]
void lift(uint3 tid3 : SV_DispatchThreadID) {
    uint2 tid = tid3.xy;
    if (any(tid >= r.area.zw)) return;
    uint2 doc = tid + r.area.xy;
    float m = selectedCoverage(liftMask, maskMapping, int2(doc));
    liftDst[doc - uint2(r.origin.zw)] = liftSrc.Load(int3(doc - uint2(r.origin.xy), 0)) * m;
}
#endif

// --- warp ---
#ifdef ENTRY_WARP
cbuffer WarpConstants : register(b0) {
    int4 origin;
    WarpParams w;
    int4 maskMapping;
};
RWTexture2D<float4> warpDst : register(u0);
Texture2D<float4> warpSrc : register(t0);
Texture2D<float4> warpFloating : register(t1);
Texture2D<float> warpMask : register(t2);

[numthreads(16, 8, 1)]
void warp(uint3 tid : SV_DispatchThreadID) {
    uint dstW, dstH;
    warpDst.GetDimensions(dstW, dstH);
    if (tid.x >= dstW || tid.y >= dstH) return;
    uint2 p = tid.xy;
    int2 doc = int2(p) + origin.xy;
    int gray = w.sampleOriginAndPass.w;
    float4 exterior = gray > 0 ? float4((float3)(float(gray - 1) / 255.0f), 1.0f) : (float4)0.0f;
    if (any(doc >= origin.zw)) {
        warpDst[p] = exterior;
        return;
    }
    float4 base = warpSrc.Load(int3(p, 0));
    if (all(doc >= w.source.xy) && all(doc < w.source.zw)) {
        base = lerp(base, exterior, selectedCoverage(warpMask, maskMapping, doc));
    }
    int warpPass = w.sampleOriginAndPass.z;
    if (warpPass == 0) {
        warpDst[p] = base;
        return;
    }
    float3 pos = float3(float2(doc) + 0.5f, 1.0f);
    float2 q = float2(dot(pos, w.invX.xyz), dot(pos, w.invY.xyz)) - float2(w.source.xy);
    if (warpPass == 2 && (any(q < float2(w.core.xy - w.source.xy) - 0.5f) ||
                          any(q > float2(w.core.zw - w.source.xy) + 0.5f))) {
        return;
    }
    uint fw, fh;
    warpFloating.GetDimensions(fw, fh);
    float2 samplePos = q - float2(w.sampleOriginAndPass.xy - w.source.xy);
    float4 f = warpFloating.SampleLevel(samBorderZero, samplePos / float2(fw, fh), 0.0f);
    warpDst[p] = base * (1.0f - f.a) + f;
}
#endif

// --- editSelection ---
#ifdef ENTRY_EDIT_SELECTION
cbuffer EditSelConstants : register(b0) {
    Region r;
    float4 color;
    uint mode;
    uint3 _editPad;
    int4 maskMapping;
};
RWTexture2D<float4> editDst : register(u0);
Texture2D<float4> editSrc : register(t0);
Texture2D<float> editMask : register(t1);

[numthreads(16, 8, 1)]
void editSelection(uint3 tid3 : SV_DispatchThreadID) {
    uint2 tid = tid3.xy;
    if (any(tid >= r.area.zw)) return;
    uint2 p = tid + r.area.xy;
    int2 doc = r.origin.xy + int2(p);
    float m = selectedCoverage(editMask, maskMapping, doc);
    float4 old = editSrc.Load(int3(p, 0));
    if (mode == 0u) editDst[p] = old * (1.0f - m);
    else if (mode == 1u) editDst[p] = lerp(old, color, m);
    else editDst[p] = float4(lerp(old.rgb, color.rgb * old.a, m), old.a);
}
#endif

// --- applyGradient ---
#ifdef ENTRY_APPLY_GRADIENT
cbuffer GradientConstants : register(b0) {
    Region region;
    float4 geometry;
    float4 settings;
    int4 maskMapping;
};
RWTexture2D<float4> gradDst : register(u0);
Texture2D<float4> gradSrc : register(t0);
Texture2D<float> gradMask : register(t1);
Texture2D<float4> gradRamp : register(t2);

float gradientTone(float3 rgb, float colorSpace) {
    if (colorSpace == 2.0f) {
        return pow(dot(pow(max(rgb, 0.0f), (float3)2.19921875f), float3(0.29738f, 0.62735f, 0.07527f)),
                   1.0f / 2.19921875f);
    }
    float3 lin = select(rgb > 0.04045f, pow(max(rgb + 0.055f, 0.0f) / 1.055f, (float3)2.4f), rgb / 12.92f);
    float3 weights = colorSpace == 1.0f ? float3(0.228975f, 0.691739f, 0.079287f) : float3(0.2126f, 0.7152f, 0.0722f);
    float l = dot(lin, weights);
    return l <= 0.0031308f ? l * 12.92f : 1.055f * pow(max(l, 0.0f), 1.0f / 2.4f) - 0.055f;
}

[numthreads(16, 8, 1)]
void applyGradient(uint3 tid3 : SV_DispatchThreadID) {
    uint2 tid = tid3.xy;
    if (any(tid >= region.area.zw)) return;
    uint2 p = tid + region.area.xy;
    uint2 doc = uint2(region.origin.xy) + p;
    float4 old = gradSrc.Load(int3(p, 0));
    float coverage = selectedCoverage(gradMask, maskMapping, int2(doc));
    bool preserveAlpha = settings.z > 0.5f;
    if (coverage == 0.0f || (preserveAlpha && old.a == 0.0f)) {
        gradDst[p] = old;
        return;
    }
    float t;
    if (settings.x == 2.0f) {
        t = gradientTone(clamp(old.rgb / max(0.00001f, old.a), 0.0f, 1.0f), settings.w);
    } else {
        float2 delta = float2(doc) + 0.5f - geometry.xy;
        float lengthSquared = dot(geometry.zw, geometry.zw);
        t = settings.x == 1.0f ? sqrt(dot(delta, delta) / lengthSquared) : dot(delta, geometry.zw) / lengthSquared;
    }
    uint rw, rh;
    gradRamp.GetDimensions(rw, rh);
    float index = saturate(t) * float(rw - 1u);
    uint i = uint(index);
    float4 color = lerp(gradRamp.Load(int3(i, 0, 0)), gradRamp.Load(int3(min(i + 1u, rw - 1u), 0, 0)), frac(index));
    float amount = color.a * coverage * settings.y;
    float4 result = lerp(old, preserveAlpha ? float4(color.rgb * old.a, old.a) : float4(color.rgb, 1.0f), amount);
    if (t > 0.0f && t < 1.0f && amount > 0.0f) {
        uint noiseVal = doc.x * 1664525u + doc.y * 1013904223u;
        noiseVal ^= noiseVal >> 16;
        noiseVal *= 0x7feb352du;
        noiseVal ^= noiseVal >> 15;
        float dither = (float(noiseVal & 1023u) / 1023.0f - 0.5f) / 255.0f;
        result.rgb = clamp(result.rgb + dither, 0.0f, result.a);
    }
    gradDst[p] = result;
}
#endif
