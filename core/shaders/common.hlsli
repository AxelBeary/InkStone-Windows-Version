#ifndef INKSTONE_COMMON_HLSLI
#define INKSTONE_COMMON_HLSLI

SamplerState samLinearClamp : register(s0);
SamplerState samBorderZero : register(s1);

float3 toLinear(float3 x) {
    return select(x <= 0.04045f, x / 12.92f, pow(max(x + 0.055f, 0.0f) / 1.055f, 2.4f));
}

float3 toSRGB(float3 x) {
    x = max(x, 0.0f);
    return saturate(select(x <= 0.0031308f, 12.92f * x, 1.055f * pow(x, 1.0f / 2.4f) - 0.055f));
}

struct Dab {
    float4 shape;            // center.xy, radius, pressure
    float4 dynamics;         // angle, tipAspect, flow, hardness
    uint grainPhase;
    float bristleTravel;
    float bristleDirection;
    uint _pad;
};

struct Region {
    uint4 area;              // minX, minY, width, height
    int4 origin;             // tileX, tileY, scratchX, scratchY
};

struct PaintParams {
    float4 color;            // ink.rgba or smudge scratchExtent
    float4 controls;         // opacity, drag/axisLock, hardness/filterScale, filterStrength
    uint4 flags;             // tipShape, dabCount, hasSelection, paintFlags
    float4 grain;            // intensity, invGrainSize, 0, 0
};

struct WarpParams {
    float4 invX;
    float4 invY;
    int4 source;
    int4 core;
    int4 sampleOriginAndPass;
};

struct Viewport {
    float4 box;
    float4 view;
    float4 uv;
    float4 rowX;
    float4 rowY;
};

float selectedCoverage(Texture2D<float> maskTex, int4 mapping, int2 pixel) {
    int2 local = pixel - mapping.xy;
    uint mw, mh;
    maskTex.GetDimensions(mw, mh);
    if (mapping.w == 0 || any(local < 0) || any(local >= int2(mw, mh))) {
        return float(mapping.z) / 255.0f;
    }
    return maskTex.Load(int3(local, 0));
}

uint hash2(uint2 p) {
    uint h = p.x * 1597334677u ^ p.y * 3812015801u;
    h ^= h >> 16;
    h *= 0x7feb352du;
    h ^= h >> 15;
    return h;
}

float noise(uint2 p) {
    return float(hash2(p) & 65535u) / 65535.0f;
}

float4 smudgeSample(Texture2D<float4> snapshot, float2 pos, float2 extent) {
    uint texW, texH;
    snapshot.GetDimensions(texW, texH);
    float2 clamped = clamp(pos, (float2)0.5f, extent - 0.5f);
    float2 uv = clamped / float2(texW, texH);
    return snapshot.SampleLevel(samLinearClamp, uv, 0.0f);
}

#endif // INKSTONE_COMMON_HLSLI
