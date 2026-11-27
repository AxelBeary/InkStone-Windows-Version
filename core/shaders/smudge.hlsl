#include "common.hlsli"
#include "spectral.hlsli"

// --- reduceSmudgeColor ---
#ifdef ENTRY_REDUCE_SMUDGE
cbuffer ReduceConstants : register(b0) {
    uint4 area;
};
Texture2D<float4> reduceSource : register(t0);
RWTexture2D<float4> reduceOut : register(u0);

[numthreads(16, 8, 1)]
void reduceSmudgeColor(uint3 tid : SV_DispatchThreadID) {
    uint w, h;
    reduceOut.GetDimensions(w, h);
    uint2 reducedSize = (area.xy + area.z - 1u) / area.z;
    if (any(tid.xy >= min(uint2(w, h), reducedSize))) return;
    float2 extent = float2(area.xy);
    float2 start = float2(tid.xy * area.z);
    float4 total = (float4)0.0f;
    // Integer-grid, box-averaged blocks. Each bilinear read in the block covers four pixels.
    for (uint y = 1; y < area.z; y += 2) {
        for (uint x = 1; x < area.z; x += 2) {
            total += smudgeSample(reduceSource, start + float2(x, y), extent);
        }
    }
    float side = float(area.z);
    reduceOut[tid.xy] = total * (4.0f / (side * side));
}
#endif

// --- filterSmudgeColor ---
#ifdef ENTRY_FILTER_SMUDGE
cbuffer FilterConstants : register(b0) {
    uint4 area;
};
Texture2D<float4> filterSource : register(t0);
StructuredBuffer<float2> filterWeights : register(t7);
RWTexture2D<float4> filterOut : register(u0);

[numthreads(16, 8, 1)]
void filterSmudgeColor(uint3 tid : SV_DispatchThreadID) {
    uint w, h;
    filterOut.GetDimensions(w, h);
    if (any(tid.xy >= min(uint2(w, h), area.xy))) return;
    float2 extent = float2(area.xy);
    float2 center = float2(tid.xy) + 0.5f;
    float2 axis = area.w != 0u ? float2(0.0f, 1.0f) : float2(1.0f, 0.0f);
    float4 total = smudgeSample(filterSource, center, extent) * filterWeights[0].y;
    for (uint i = 1; i < area.z; i++) {
        float2 offset = axis * filterWeights[i].x;
        total += (smudgeSample(filterSource, center - offset, extent) +
                  smudgeSample(filterSource, center + offset, extent)) * filterWeights[i].y;
    }
    filterOut[tid.xy] = total;
}
#endif

// --- smudge ---
#ifdef ENTRY_SMUDGE
cbuffer SmudgeConstants : register(b0) {
    Region region;
    PaintParams s;
    int4 maskMapping;
};
RWTexture2D<float4> smudgeDst : register(u0);
Texture2D<float4> smudgeSnapshot : register(t0);
Texture2D<float> smudgeSelection : register(t1);
Texture2D<float4> smudgeFiltered : register(t2);
StructuredBuffer<Dab> smudgeDabs : register(t7);
#ifdef INKSTONE_PINGPONG
Texture2D<float4> smudgeDstSrc : register(t3);
#endif

float4 smudgePickup(float2 pos) {
    if (s.controls.w <= 0.0f) return smudgeSample(smudgeSnapshot, pos, s.color.xy);
    // Filter premultiplied color and coverage together. Point-sampled alpha
    // would still stamp a thin line at each ring offset, even for black ink.
    float4 smooth = smudgeSample(smudgeFiltered, pos / s.controls.z, s.color.zw);
    if (s.controls.w >= 1.0f) return smooth;
    return lerp(smudgeSample(smudgeSnapshot, pos, s.color.xy), smooth, s.controls.w);
}

void smudgeRGBTap(float4 q, float w, float3 home, bool hasHome, float oldAlpha,
                  inout float weight, inout float alpha, inout float coverageGain,
                  inout float colorAlpha, inout float3 color) {
    weight += w;
    alpha += w * q.a;
    coverageGain += w * max(q.a - oldAlpha, 0.0f);
    if (q.a < 0.001f) return;
    float3 c = q.rgb / q.a;
    float transfer = w * q.a * (hasHome ? smoothstep(0.002f, 0.035f, length(c - home)) : 1.0f);
    color += transfer * c;
    colorAlpha += transfer;
}

float smudgeAlpha(float oldAlpha, float mixedAlpha, float coverageGain, float contact, bool blendsInPlace) {
    // Only stronger coverage feeds a stationary feather. Transparent samples can't cancel that transfer or thin the painted side.
    return saturate(blendsInPlace ? oldAlpha + contact * coverageGain : mixedAlpha);
}

[numthreads(16, 8, 1)]
void smudge(uint3 tid3 : SV_DispatchThreadID) {
    uint2 tid = tid3.xy;
    if (any(tid >= region.area.zw)) return;
    uint2 p = tid + region.area.xy;
    int2 docPixel = int2(p) + region.origin.xy;
    float2 doc = float2(docPixel) + 0.5f;
    bool locked = (s.flags.w & 1u) != 0u;
#ifdef INKSTONE_PINGPONG
    float4 old = smudgeDstSrc.Load(int3(p, 0));
    #define WRITE_OLD() smudgeDst[p] = old
#else
    float4 old = smudgeDst[p];
    #define WRITE_OLD()
#endif
    if (locked && old.a < 0.001f) { WRITE_OLD(); return; }
    float mask = s.flags.z != 0u ? selectedCoverage(smudgeSelection, maskMapping, docPixel) : 1.0f;
    // Smudge feeds each dab back into the next snapshot, so this kernel always receives one dab.
    Dab dab = smudgeDabs[0];
    float rad = dab.shape.z;
    float2 relative = (doc - dab.shape.xy) / rad;
    float distanceSquared = dot(relative, relative);
    if (distanceSquared >= 1.0f) { WRITE_OLD(); return; }
    float contact = (1.0f - smoothstep(0.26f, 1.0f, sqrt(distanceSquared))) * dab.dynamics.z;
    float k = contact * mask * s.controls.x;
    if (k < 0.0005f) { WRITE_OLD(); return; }
    // color.xy carries the valid (canvas-clamped) scratch extent: samples clamp to it, so canvas borders never erode.
    float2 center = doc - float2(region.origin.zw);
    bool blendsInPlace = s.controls.y <= 0.0f;
    bool drag = !blendsInPlace && contact > 0.001f;
    float2 shift = drag ? float2(cos(dab.dynamics.x), sin(dab.dynamics.x)) * rad * s.controls.y : (float2)0.0f;
    // Dual-axis lock: symmetric 17-tap kernel (center + two rings). Drag: upstream pickup that pulls a wet tail.
    float2 b0 = center, b1 = center, b2 = center;
    float r1 = max(1.0f, rad * 0.34f);
    float r2 = max(1.5f, rad * 0.72f);
    float w0 = 0.16f;
    float w1 = 0.42f / 8.0f;
    float w2 = 0.42f / 8.0f;
    if (drag) {
        b0 = center - shift;
        b1 = center - shift * 0.65f;
        b2 = b0;
        r1 = max(1.0f, rad * 0.20f);
        r2 = max(1.5f, rad * 0.42f);
        w0 = 0.27f;
        w1 = 0.40f / 8.0f;
        w2 = 0.33f / 8.0f;
    }
    static const float2 dirs[8] = {
        float2(1.0f, 0.0f), float2(-1.0f, 0.0f), float2(0.0f, 1.0f), float2(0.0f, -1.0f),
        float2(0.7071f, 0.7071f), float2(-0.7071f, -0.7071f), float2(0.7071f, -0.7071f), float2(-0.7071f, 0.7071f)
    };
    float4 middle = smudgePickup(b0);
    if ((s.flags.w & 4u) != 0u) {
        // Keep directional pigment pools separate until the spectral mix. Diagonal and center samples overlap pools.
        float4 sharedTap = middle * (w0 * 0.25f);
        float4 pools[5] = { old, sharedTap, sharedTap, sharedTap, sharedTap };
        float coverageGain = w0 * max(middle.a - old.a, 0.0f);
        static const uint2 diagonals[4] = { uint2(1u, 3u), uint2(2u, 3u), uint2(1u, 4u), uint2(2u, 4u) };
        [unroll]
        for (uint i = 0; i < 8; i++) {
            float4 nearTap = smudgePickup(b1 + dirs[i] * r1);
            float4 farTap = smudgePickup(b2 + dirs[i] * r2);
            coverageGain += w1 * max(nearTap.a - old.a, 0.0f) + w2 * max(farTap.a - old.a, 0.0f);
            float4 tap = nearTap * w1 + farTap * w2;
            if (i < 4u) {
                pools[i + 1u] += tap;
            } else {
                uint2 adjacent = diagonals[i - 4u];
                pools[adjacent.x] += tap * 0.5f;
                pools[adjacent.y] += tap * 0.5f;
            }
        }
        float4 pickup = pools[1] + pools[2] + pools[3] + pools[4];
        // Transfer premultiplied paint continuously through soft edges and into bare pixels.
        pools[0] = (locked ? old * (pickup.a / old.a) : old) * (1.0f - k);
        [unroll]
        for (uint j = 1; j < 5; j++) pools[j] *= k;
        float4 total = pools[0] + pickup * k;
        if (total.a < 0.0005f) {
            if (!locked && old.a > 0.0f) smudgeDst[p] = (float4)0.0f;
            else { WRITE_OLD(); }
            return;
        }
        float outA = locked ? old.a : smudgeAlpha(old.a, total.a, coverageGain, k, blendsInPlace);
        smudgeDst[p] = float4(smudgePigments(pools, total) * outA, outA);
        return;
    }
    bool hasHome = old.a >= 0.001f;
    float3 home = hasHome ? old.rgb / old.a : (float3)0.0f;
    float weight = 0.0f, alpha = 0.0f, coverageGain = 0.0f, colorAlpha = 0.0f;
    float3 color = (float3)0.0f;
    smudgeRGBTap(middle, w0, home, hasHome, old.a, weight, alpha, coverageGain, colorAlpha, color);
    for (uint i = 0; i < 8; i++) {
        smudgeRGBTap(smudgePickup(b1 + dirs[i] * r1), w1, home, hasHome, old.a, weight, alpha, coverageGain, colorAlpha, color);
        smudgeRGBTap(smudgePickup(b2 + dirs[i] * r2), w2, home, hasHome, old.a, weight, alpha, coverageGain, colorAlpha, color);
    }
    alpha /= weight;
    float transferableAlpha = colorAlpha / weight;
    if (locked) {
        if (transferableAlpha < 0.0001f) { WRITE_OLD(); return; }
        float3 c = lerp(home, color / colorAlpha, saturate(k * transferableAlpha / max(0.0001f, alpha)));
        smudgeDst[p] = float4(c * old.a, old.a);
        return;
    }
    float mixedA = lerp(old.a, alpha, k);
    if (mixedA < 0.0005f || (!hasHome && transferableAlpha < 0.00001f)) {
        if (old.a > 0.0f) smudgeDst[p] = (float4)0.0f;
        else { WRITE_OLD(); }
        return;
    }
    float3 c = home;
    if (!hasHome) c = color / colorAlpha;
    else if (transferableAlpha >= 0.0001f) {
        c = lerp(home, color / colorAlpha, saturate(k * transferableAlpha / max(0.0001f, mixedA)));
    }
    float outA = smudgeAlpha(old.a, mixedA, coverageGain, k, blendsInPlace);
    smudgeDst[p] = float4(c * outA, outA);
}
#endif

// --- loadSmudgeTile ---
#ifdef ENTRY_LOAD_SMUDGE
Texture2D<float4> loadOriginal : register(t0);
RWTexture2D<float4> loadWorking : register(u0);

[numthreads(16, 8, 1)]
void loadSmudgeTile(uint3 tid : SV_DispatchThreadID) {
    uint w, h;
    loadWorking.GetDimensions(w, h);
    if (tid.x < w && tid.y < h) {
        loadWorking[tid.xy] = loadOriginal.Load(int3(tid.xy, 0));
    }
}
#endif

// --- resolveSmudgeTile ---
#ifdef ENTRY_RESOLVE_SMUDGE
cbuffer ResolveConstants : register(b0) {
    Region region;
    uint4 settings;
    int4 maskMapping;
};
Texture2D<float4> resolveWorking : register(t0);
Texture2D<float4> resolveOriginal : register(t1);
Texture2D<float> resolveSelection : register(t2);
RWTexture2D<float4> resolveDst : register(u0);

[numthreads(16, 8, 1)]
void resolveSmudgeTile(uint3 tid3 : SV_DispatchThreadID) {
    uint2 tid = tid3.xy;
    if (any(tid >= region.area.zw)) return;
    uint2 p = tid + region.area.xy;
    int2 doc = int2(p) + region.origin.xy;
    float4 wet = resolveWorking.Load(int3(p, 0));
    float4 before = resolveOriginal.Load(int3(p, 0));
    bool lockAlpha = settings.w == 2u;
    bool keepCoverage = settings.w == 1u;
    float alpha = lockAlpha ? before.a : (keepCoverage ? max(before.a, wet.a) : wet.a);
    float3 rgb = wet.rgb;
    if (settings.y != 0u) {
        // Apply noise only at the 8-bit output. Later dabs sample the unquantized working tiles.
        static const float halfPrecisionError = 0.00026f;
        float4 change = abs(wet - before);
        if (any(change > halfPrecisionError)) {
            float mask = settings.z != 0u ? selectedCoverage(resolveSelection, maskMapping, doc) : 1.0f;
            uint seed = settings.x;
            uint bits = hash2(uint2(doc) ^ uint2(seed, seed >> 16)) & 4095u;
            float offset = ((float(bits) + 0.5f) / 4096.0f - 0.5f) * mask / 255.0f;
            if (!lockAlpha && change.a > halfPrecisionError) {
                // Quantize alpha first and keep the same straight color in the translucent fringe.
                alpha = floor(saturate(alpha + offset) * 255.0f + 0.5f) / 255.0f;
                if (keepCoverage) alpha = max(before.a, alpha);
                rgb = wet.a > 0.0f ? wet.rgb * (alpha / wet.a) : (float3)0.0f;
            }
            float colorOffset = offset * min(1.0f, alpha * 3.0f);
            rgb += select(change.rgb > halfPrecisionError, float3(colorOffset, colorOffset, colorOffset), (float3)0.0f);
        }
    }
    resolveDst[p] = float4(clamp(rgb, 0.0f, alpha), alpha);
}
#endif
