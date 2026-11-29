#include "common.hlsli"

#ifdef ENTRY_LIQUIFY
cbuffer LiquifyConstants : register(b0) {
    Region region;
    int2 canvas;
    uint mode;
    uint flags;
    float4 dab;
    int4 maskMapping;
    float inverseRadiusSq;
    float3 padding;
};

Texture2D<float2> previousField : register(t0);
Texture2D<float> selection : register(t1);
Texture2D<float4> sourceAtlas : register(t2);
Texture2D<float4> sourcePages : register(t3);
RWTexture2D<float4> destination : register(u0);
RWTexture2D<float2> field : register(u1);

float4 originalTexel(int2 p) {
    p = clamp(p, 0, canvas - 1);
    int2 page = int2(sourcePages.Load(int3(p / 256, 0)).xy);
    return sourceAtlas.Load(int3(page + p % 256, 0));
}

float4 cubicWeights(float t) {
    float t2 = t * t;
    float t3 = t2 * t;
    return float4(-0.5 * t + t2 - 0.5 * t3,
                  1.0 - 2.5 * t2 + 1.5 * t3,
                  0.5 * t + 2.0 * t2 - 1.5 * t3,
                  -0.5 * t2 + 0.5 * t3);
}

float4 sampleOriginal(float2 q) {
    int2 base = int2(floor(q));
    float4 wx = cubicWeights(frac(q.x));
    float4 wy = cubicWeights(frac(q.y));
    float4 result = 0.0, low = 1.0, high = 0.0;
    [unroll] for (int y = 0; y < 4; ++y) {
        float4 row = 0.0;
        [unroll] for (int x = 0; x < 4; ++x) {
            float4 c = originalTexel(base + int2(x - 1, y - 1));
            row += wx[x] * c;
            if ((x == 1 || x == 2) && (y == 1 || y == 2)) {
                low = min(low, c);
                high = max(high, c);
            }
        }
        result += wy[y] * row;
    }
    result = clamp(result, low, high);
    result.rgb = clamp(result.rgb, 0.0, result.a);
    return result;
}

[numthreads(16, 8, 1)]
void liquify(uint3 tid : SV_DispatchThreadID) {
    if (any(tid.xy >= region.area.zw)) return;
    uint2 local = tid.xy + region.area.xy;
    int2 pixel = int2(local) + region.origin.xy;
    float2 center = float2(pixel) + 0.5;
    float2 q = center;
    float2 v = center - dab.xy;
    float u = dot(v, v) * inverseRadiusSq;
    if (u < 1.0) {
        float weight = (1.0 - u) * (1.0 - u) * (1.0 + 2.0 * u);
        if (mode == 0) {
            q -= dab.zw * weight;
        } else if (mode <= 2) {
            q = dab.xy + v * exp((mode == 1 ? -1.0 : 1.0) * dab.z * weight);
        } else {
            float s, c;
            sincos((mode == 3 ? -1.5 : 1.5) * dab.z * weight, s, c);
            q = dab.xy + float2(c * v.x - s * v.y, s * v.x + c * v.y);
        }
    }
    bool displaced = any(q != center);
    if (!displaced && !(flags & 2u)) return;
    q = clamp(q - 0.5, 0.0, float2(canvas - 1));

    if (flags & 4u) {
        float2 pos = q - float2(region.origin.zw);
        int2 base = int2(floor(pos));
        uint width, height;
        previousField.GetDimensions(width, height);
        int2 high = int2(width, height) - 1;
        int2 lo = clamp(base, 0, high);
        int2 hi = clamp(base + 1, 0, high);
        float2 a = lerp(previousField.Load(int3(lo, 0)).xy,
                        previousField.Load(int3(hi.x, lo.y, 0)).xy, frac(pos.x));
        float2 b = lerp(previousField.Load(int3(lo.x, hi.y, 0)).xy,
                        previousField.Load(int3(hi, 0)).xy, frac(pos.x));
        q += lerp(a, b, frac(pos.y));
    }
    if (displaced && (flags & 1u)) field[local] = q - float2(pixel);
    if (!(flags & 8u)) return;
    float coverage = selectedCoverage(selection, maskMapping, pixel);
    if (coverage == 0.0) return;
    float4 baseColor = originalTexel(pixel);
    float4 color = sampleOriginal(q);
    if (flags & 16u) {
        color = color.a > 0.0 ? float4(color.rgb * (baseColor.a / color.a), baseColor.a) : baseColor;
    }
    destination[local] = lerp(baseColor, color, coverage);
}
#endif

#ifdef ENTRY_COMPARE_LIQUIFY_TILE
cbuffer CompareLiquifyConstants : register(b0) {
    uint tileIndex;
};
Texture2D<float4> before : register(t0);
Texture2D<float4> after : register(t1);
RWTexture2D<float4> differences : register(u0);
groupshared uint changed;

[numthreads(16, 16, 1)]
void compareLiquifyTile(uint3 id : SV_GroupThreadID, uint lane : SV_GroupIndex) {
    if (lane == 0) changed = 0;
    GroupMemoryBarrierWithGroupSync();
    bool different = false;
    for (uint y = id.y; y < 256; y += 16) {
        for (uint x = id.x; x < 256; x += 16) {
            int3 at = int3(x, y, 0);
            different = different || any(before.Load(at) != after.Load(at));
        }
    }
    if (WaveActiveAnyTrue(different) && WaveIsFirstLane()) InterlockedOr(changed, 1u);
    GroupMemoryBarrierWithGroupSync();
    if (lane == 0) differences[uint2(tileIndex, 0)] = float4((float)changed, 0, 0, 0);
}
#endif
