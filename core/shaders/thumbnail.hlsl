#include "common.hlsli"

// Accumulate box-filtered tile contributions relative to the uniform document background.
// Output pixels that straddle tiles receive the area-weighted contribution from both sides.

#ifdef ENTRY_THUMB_GROUND
RWTexture2D<float4> thumbOut : register(u0);
Texture2D<float4> thumbGround : register(t0);

[numthreads(16, 8, 1)]
void thumbnailGround(uint3 tid : SV_DispatchThreadID) {
    uint w, h;
    thumbOut.GetDimensions(w, h);
    if (tid.x < w && tid.y < h) {
        thumbOut[tid.xy] = thumbGround.Load(int3(0, 0, 0));
    }
}
#endif

#ifdef ENTRY_THUMB_TILE
cbuffer ThumbTileConstants : register(b0) {
    uint4 region;
    float2 scale;
    float2 _pad;
};
RWTexture2D<float4> thumbSumOut : register(u0);
Texture2D<float4> thumbTile : register(t0);
Texture2D<float4> thumbGround : register(t1);
#ifdef INKSTONE_PINGPONG
Texture2D<float4> thumbSumSrc : register(t2);
#endif

[numthreads(16, 8, 1)]
void thumbnailTile(uint3 tid : SV_DispatchThreadID) {
    uint outW, outH, tileW, tileH;
    thumbSumOut.GetDimensions(outW, outH);
    thumbTile.GetDimensions(tileW, tileH);
    uint2 p = region.zw + tid.xy;
    if (p.x >= outW || p.y >= outH) return;
    float2 lo = max((float2)0.0f, float2(p) * scale - float2(region.xy));
    float2 hi = min(float2(tileW, tileH), float2(p + 1u) * scale - float2(region.xy));
    if (any(hi <= lo)) {
#ifdef INKSTONE_PINGPONG
        thumbSumOut[p] = thumbSumSrc.Load(int3(p, 0));
#endif
        return;
    }
    float4 sum = (float4)0.0f;
    uint yEnd = uint(ceil(hi.y));
    uint xEnd = uint(ceil(hi.x));
    for (uint y = uint(lo.y); y < yEnd; ++y) {
        float dy = min(hi.y, float(y + 1u)) - max(lo.y, float(y));
        for (uint x = uint(lo.x); x < xEnd; ++x) {
            float dx = min(hi.x, float(x + 1u)) - max(lo.x, float(x));
            sum += thumbTile.Load(int3(x, y, 0)) * (dx * dy);
        }
    }
    float2 extent = hi - lo;
    float4 delta = sum - thumbGround.Load(int3(0, 0, 0)) * (extent.x * extent.y);
#ifdef INKSTONE_PINGPONG
    float4 prev = thumbSumSrc.Load(int3(p, 0));
#else
    float4 prev = thumbSumOut[p];
#endif
    thumbSumOut[p] = prev + delta / (scale.x * scale.y);
}
#endif

#ifdef ENTRY_THUMB_RESOLVE
RWTexture2D<float4> thumbFinal : register(u0);
Texture2D<float4> thumbSums : register(t0);

[numthreads(16, 8, 1)]
void thumbnailResolve(uint3 tid : SV_DispatchThreadID) {
    uint w, h;
    thumbFinal.GetDimensions(w, h);
    if (tid.x < w && tid.y < h) {
        thumbFinal[tid.xy] = thumbSums.Load(int3(tid.xy, 0));
    }
}
#endif
