#include "common.hlsli"
#include "spectral.hlsli"

// --- fillTex ---
#if defined(ENTRY_FILLTEX) || defined(ENTRY_FILL_RG32F) || defined(ENTRY_FILL_R)
cbuffer FillConstants : register(b0) {
    float4 fillColor;
};
#ifdef ENTRY_FILL_RG32F
RWTexture2D<float2> fillOut : register(u0);
#elif defined(ENTRY_FILL_R)
RWTexture2D<float> fillOut : register(u0);
#else
RWTexture2D<float4> fillOut : register(u0);
#endif

[numthreads(16, 8, 1)]
void fillTex(uint3 tid : SV_DispatchThreadID) {
    uint w, h;
    fillOut.GetDimensions(w, h);
    if (tid.x < w && tid.y < h) {
#ifdef ENTRY_FILL_RG32F
        fillOut[tid.xy] = fillColor.xy;
#elif defined(ENTRY_FILL_R)
        fillOut[tid.xy] = fillColor.x;
#else
        fillOut[tid.xy] = fillColor;
#endif
    }
}
#endif

// --- Shared Brush Tip & Paint Application ---
float paperTooth(float2 p, float grainScale) {
    // A fixed field in canvas pixels gives overlapping dabs the same irregular paper relief.
    float2 paper = float2(dot(p, float2(0.94f, 0.34f)), dot(p, float2(-0.34f, 0.94f))) * (0.55f * grainScale);
    uint2 cell = asuint(int2(floor(paper)));
    float2 uv = smoothstep(0.0f, 1.0f, frac(paper));
    float top = lerp(noise(cell), noise(cell + uint2(1u, 0u)), uv.x);
    float bottom = lerp(noise(cell + uint2(0u, 1u)), noise(cell + uint2(1u, 1u)), uv.x);
    return lerp(top, bottom, uv.y);
}

float grainDeposit(Dab d, uint2 pixel, float tooth) {
    // Loose particles move with each dab. Higher pressure reaches more of the paper and fills gaps.
    uint2 phase = uint2(d.grainPhase & 65535u, d.grainPhase >> 16);
    float pressure = saturate(d.shape.w);
    float cutoff = lerp(0.68f, 0.12f, pressure) + (0.5f - tooth) * 0.43f;
    float particles = smoothstep(cutoff, cutoff + 0.34f, noise(pixel + phase));
    float contact = lerp(0.24f + 0.42f * pressure, 1.0f, smoothstep(0.25f, 0.75f, tooth));
    float packing = 0.66f * smoothstep(0.78f, 1.0f, pressure);
    return lerp(particles * contact, 1.0f, packing);
}

float bristleNoise(float position, uint seed) {
    float base = floor(position);
    float f = position - base;
    uint cell = uint(int(base));
    return lerp(noise(uint2(cell, seed)), noise(uint2(cell + 1u, seed)), f * f * (3.0f - 2.0f * f));
}

float bristleTip(Dab d, float2 delta, float2 tipAxis, float2 uv, float n, float minorRadius, float hardness) {
    float hull = lerp(max(abs(uv.x), abs(uv.y)), n, 0.43f);
    if (hull > 1.11f + 0.6f / d.shape.z) return 0.0f;
    float pressure = saturate(d.shape.w);
    float2 travelAxis = float2(cos(d.bristleDirection), sin(d.bristleDirection));
    float2 travelNormal = float2(-travelAxis.y, travelAxis.x);
    float2 projectedRadii = float2(dot(travelNormal, tipAxis) * d.shape.z, dot(travelAxis, tipAxis) * minorRadius);
    float contactWidth = length(projectedRadii);
    float detail = smoothstep(2.0f, 8.0f, contactWidth);
    float contact = 0.32f + 0.56f * pressure;
    if (detail > 0.0f) {
        uint seed = d.grainPhase;
        // Tilt turns the head footprint; the bundles leave trails along the direction of the stroke.
        float along = d.bristleTravel + dot(delta, travelAxis) / d.shape.z;
        float transverse = dot(delta, travelNormal) / contactWidth;
        float flex = (bristleNoise(along * 0.64f, seed) - 0.5f) * (0.27f - 0.10f * pressure);
        float slip = (bristleNoise(along * 0.48f + transverse * 2.7f, seed ^ 0xa1113ba7u) - 0.5f) * (0.26f - 0.08f * pressure);
        float across = transverse + flex * (0.85f + 0.56f * transverse) + slip;
        float bundle = bristleNoise(across * 4.6f, seed ^ 0x647071d5u);
        float fibers = bristleNoise(across * 13.0f, seed ^ 0x1edc6f41u);
        float breaks = bristleNoise(along * 1.25f + across * 4.8f, seed ^ 0xa511e9b3u);
        float contactHeight = 0.45f * bundle + 0.30f * fibers + 0.25f * breaks;
        float touching = smoothstep(0.50f - 0.24f * pressure, 0.75f - 0.18f * pressure, contactHeight);
        float loaded = 0.035f + 0.19f * pressure * pressure;
        contact = lerp(contact, lerp(loaded, 1.0f, touching), detail);
        // Long bundles share a bend, but have different lengths and break independently.
        hull += detail * (0.17f * (0.52f - bundle) + 0.09f * (0.55f - breaks));
    }
    float edge = 1.0f - smoothstep(hardness * max(0.0f, 1.0f - 0.72f / d.shape.z), 1.0f + 0.48f / d.shape.z, hull);
    return d.dynamics.z * edge * contact;
}

float roundedTriangleDistance(float2 p, out float2 normal) {
    // Same blunt, off-center tip as BrushTipShape's outline.
    static const float2 vertices[3] = {
        float2(-0.83f, 0.55f),
        float2(0.84f, 0.39f),
        float2(0.25f, -0.71f)
    };
    float distanceSquared = 4.0f;
    bool inside = true;
    float2 nearestDelta = (float2)0.0f;
    float2 nearestEdgeNormal = float2(0.0f, 1.0f);
    for (uint i = 0; i < 3; i++) {
        float2 offset = p - vertices[i];
        float2 edge = vertices[(i + 1u) % 3u] - vertices[i];
        float2 delta = offset - edge * saturate(dot(offset, edge) / dot(edge, edge));
        float squared = dot(delta, delta);
        if (squared < distanceSquared) {
            distanceSquared = squared;
            nearestDelta = delta;
            nearestEdgeNormal = float2(-edge.y, edge.x);
        }
        inside = inside && (edge.x * offset.y - edge.y * offset.x <= 0.0f);
    }
    float dist = sqrt(distanceSquared);
    normal = dist > 1e-5f ? nearestDelta / dist : normalize(nearestEdgeNormal);
    return (inside ? -1.0f : 1.0f) * dist - 0.11f;
}

float tip(Dab d, float2 p, uint brush, float fallbackHardness, float grainIntensity, float tooth) {
    float r = d.shape.z;
    float2 delta = p - d.shape.xy;
    if (any(abs(delta) > r * 1.35f + 1.0f)) return 0.0f;
    float a = d.dynamics.x;
    float2 axis = float2(cos(a), sin(a));
    float2 local = float2(dot(delta, axis), dot(delta, float2(-axis.y, axis.x)));
    float minorRadius = max(0.46f, max(0.10f * r, r * d.dynamics.y));
    float2 uv = local / float2(r, minorRadius);
    float n = length(uv);
    float edge = 1.0f - smoothstep(max(0.0f, 1.0f - 0.72f / r), 1.0f + 0.48f / r, n);
    float h = saturate(d.dynamics.w > 0.0f ? d.dynamics.w : fallbackHardness);
    float f = d.dynamics.z;
    if (brush == 1u) {
        float2 q = abs(uv) - float2(0.76f, 0.76f);
        float dist = length(max(q, 0.0f)) + min(max(q.x, q.y), 0.0f) + 0.76f;
        float flatEdge = 1.0f - smoothstep(h * max(0.0f, 1.0f - 0.72f / r), 1.0f + 0.48f / r, dist);
        return flatEdge * f;
    }
    if (brush == 2u) {
        return bristleTip(d, delta, axis, uv, n, minorRadius, h);
    }
    if (brush == 3u) {
        float edgeLimit = 1.0f + 0.48f / r;
        if (n >= edgeLimit) return 0.0f;
        float hEdge = 1.0f - smoothstep(h * max(0.0f, 1.0f - 0.72f / r), edgeLimit, n);
        float deposit = f * hEdge * (1.0f - 0.30f * saturate(n * n));
        if (grainIntensity <= 0.0f) return deposit;
        return deposit * lerp(1.0f, grainDeposit(d, uint2(p), tooth), grainIntensity);
    }
    if (brush == 4u) {
        if (any(abs(uv) > float2(0.95f, 0.82f) + 0.62f / float2(r, minorRadius))) return 0.0f;
        float2 normal;
        float dist = roundedTriangleDistance(uv, normal);
        // Express the antialiasing band in screen pixels even when the tip is thin or subpixel.
        float pixel = 0.62f * length(normal / float2(r, minorRadius));
        return f * (1.0f - smoothstep(-pixel - (1.0f - h) * 0.40f, pixel, dist));
    }
    if (h >= 0.99f) return edge * f;
    float gauss = max(0.0f, (exp(-4.3f * n * n) - 0.01357f) / 0.98643f) * edge;
    float softEdge = 1.0f - smoothstep(h * max(0.0f, 1.0f - 0.72f / r), 1.0f + 0.48f / r, n);
    return lerp(gauss, softEdge, h) * f;
}

float4 applyPaint(float4 old, float3 ink, float coverage, uint flags) {
    bool locked = (flags & 1u) != 0u;
    if (coverage <= 0.0f || (locked && old.a == 0.0f)) return old;
    if ((flags & 2u) != 0u) return locked ? old : old * (1.0f - coverage);
    if (old.a == 0.0f) return float4(ink * coverage, coverage);
    // Mix unassociated colors using the incoming paint's share of the resulting alpha.
    float alpha = locked ? old.a : coverage + old.a * (1.0f - coverage);
    float fraction = locked ? coverage : coverage / alpha;
    float3 under = old.rgb / old.a;
    float3 color = (flags & 4u) != 0u ? pigment(under, ink, fraction) : lerp(under, ink, fraction);
    return float4(color * alpha, alpha);
}

float4 ditherPaint(float4 color, int2 doc, uint flags) {
    uint bits = hash2(asuint(doc));
    bool locked = (flags & 1u) != 0u;
    float alpha = color.a;
    float3 rgb = color.rgb;
    if (!locked && alpha > 0.0f && alpha < 1.0f) {
        float offset = ((float(bits & 4095u) + 0.5f) / 4096.0f - 0.5f) / 255.0f;
        float quantized = floor(saturate(alpha + offset) * 255.0f + 0.5f) / 255.0f;
        rgb *= quantized / alpha;
        alpha = quantized;
    }
    if (alpha > 0.0f) {
        float colorOffset = ((float((bits >> 12) & 4095u) + 0.5f) / 4096.0f - 0.5f) / 255.0f;
        float lo = 1e-5f;
        float hi = alpha - 1e-5f;
        if (rgb.x > lo && rgb.x < hi) rgb.x = clamp(rgb.x + colorOffset, 0.0f, alpha);
        if (rgb.y > lo && rgb.y < hi) rgb.y = clamp(rgb.y + colorOffset, 0.0f, alpha);
        if (rgb.z > lo && rgb.z < hi) rgb.z = clamp(rgb.z + colorOffset, 0.0f, alpha);
    }
    return float4(rgb, alpha);
}

// --- paintWillow ---
#ifdef ENTRY_PAINTWILLOW
cbuffer WillowConstants : register(b0) {
    float4 willowInk;
    uint willowFlags;
    uint3 _willowPad;
};
RWTexture2D<float4> willowDst : register(u0);
Texture2D<float4> willowOriginal : register(t0);
Texture2D<float> willowMask : register(t1);

[numthreads(16, 8, 1)]
void paintWillow(uint3 tid : SV_DispatchThreadID) {
    uint w, h;
    willowDst.GetDimensions(w, h);
    if (tid.x >= w || tid.y >= h) return;
    int3 coord = int3(tid.xy, 0);
    willowDst[tid.xy] = applyPaint(willowOriginal.Load(coord), willowInk.rgb, willowMask.Load(coord) * willowInk.a, willowFlags);
}
#endif

// --- paint ---
#ifdef ENTRY_PAINT
cbuffer PaintConstants : register(b0) {
    Region region;
    PaintParams s;
    int4 maskMapping;
};
RWTexture2D<float4> paintDst : register(u0);
RWTexture2D<float> coverageTex : register(u1);
Texture2D<float4> paintOriginal : register(t0);
Texture2D<float> paintSelection : register(t1);
StructuredBuffer<Dab> paintDabs : register(t7);
#ifdef INKSTONE_PINGPONG
Texture2D<float> coverageSrc : register(t2);
#endif

[numthreads(16, 8, 1)]
void paint(uint3 tid3 : SV_DispatchThreadID) {
    uint2 tid = tid3.xy;
    if (any(tid >= region.area.zw)) return;
    uint2 p = tid + region.area.xy;
    int2 doc = region.origin.xy + int2(p);
    float mask = s.flags.z != 0u ? selectedCoverage(paintSelection, maskMapping, doc) : 1.0f;
    if (mask <= 0.0f) {
#ifdef INKSTONE_PINGPONG
        coverageTex[p] = coverageSrc.Load(int3(p, 0));
#endif
        return;
    }
    float2 pixel = float2(doc) + 0.5f;
    float grainIntensity = saturate(s.grain.x);
    float tooth = (s.flags.x == 3u && grainIntensity > 0.0f) ? paperTooth(pixel, s.grain.y) : 0.0f;
#ifdef INKSTONE_PINGPONG
    float previous = coverageSrc.Load(int3(p, 0));
#else
    float previous = coverageTex[p];
#endif
    float accumulated = previous;
    if ((s.flags.w & 8u) != 0u) {
        // Flow approaches each dab's pressure ceiling. Lighter passes preserve earlier coverage.
        for (uint i = 0; i < s.flags.y; i++) {
            float deposit = tip(paintDabs[i], pixel, s.flags.x, s.controls.z, grainIntensity, tooth);
            accumulated += max(saturate(paintDabs[i].shape.w) - accumulated, 0.0f) * deposit;
        }
        if (accumulated == previous) {
#ifdef INKSTONE_PINGPONG
            coverageTex[p] = previous;
#endif
            return;
        }
    } else {
        float left = 1.0f;
        for (uint i = 0; i < s.flags.y; i++) {
            left *= 1.0f - tip(paintDabs[i], pixel, s.flags.x, s.controls.z, grainIntensity, tooth);
        }
        if (left >= 1.0f) {
#ifdef INKSTONE_PINGPONG
            coverageTex[p] = previous;
#endif
            return;
        }
        accumulated = 1.0f - (1.0f - accumulated) * left;
    }
    coverageTex[p] = accumulated;
    float a = saturate(accumulated * s.controls.x * mask);
    float4 outColor = applyPaint(paintOriginal.Load(int3(p, 0)), s.color.rgb, a, s.flags.w);
    if (s.controls.z < 0.99f && a > 0.0f && (s.flags.w & 3u) != 3u) {
        outColor = ditherPaint(outColor, doc, s.flags.w);
    }
    paintDst[p] = outColor;
}
#endif
