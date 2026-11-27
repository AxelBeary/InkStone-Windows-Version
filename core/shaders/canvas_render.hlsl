#include "common.hlsli"

struct VertexOutput {
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

#ifdef ENTRY_CANVAS_QUAD
cbuffer ViewConstants : register(b0) {
    Viewport u;
};

VertexOutput canvasQuad(uint id : SV_VertexID) {
    float2 corner = float2(id & 1u, id >> 1u);
    float2 doc = u.box.xy + corner * u.box.zw;
    float3 d3 = float3(doc, 1.0f);
    float2 p = float2(dot(d3, u.rowX.xyz), dot(d3, u.rowY.xyz)) / u.view.xy;
    VertexOutput o;
    o.position = float4(p.x * 2.0f - 1.0f, 1.0f - p.y * 2.0f, 0.0f, 1.0f);
    o.uv = u.uv.xy + corner * u.uv.zw;
    return o;
}
#endif

#ifdef ENTRY_DISPLAY_TILE
cbuffer DisplayTileConstants : register(b1) {
    float4 options;
};
Texture2D<float4> displaySrc : register(t0);

// D65 linear Display P3 and Adobe RGB (1998) primaries expressed in sRGB.
float3 toDisplaySRGB(float3 rgb, float sourceSpace) {
    if (sourceSpace == 1.0f) {
        float3 c = toLinear(rgb);
        return toSRGB(float3(
            dot(c, float3(1.224940f, -0.224940f, 0.0f)),
            dot(c, float3(-0.042057f, 1.042057f, 0.0f)),
            dot(c, float3(-0.019638f, -0.078636f, 1.098274f))));
    }
    float3 c = pow(rgb, 563.0f / 256.0f);
    return toSRGB(float3(
        dot(c, float3(1.398356f, -0.398356f, 0.0f)), c.g,
        dot(c, float3(0.0f, -0.042929f, 1.042929f))));
}

float4 displayTile(VertexOutput v) : SV_Target {
    float4 c = displaySrc.Sample(samLinearClamp, v.uv);
    if (options.z != 0.0f && c.a > 0.0f) {
        c.rgb = toDisplaySRGB(saturate(c.rgb / c.a), options.z) * c.a;
    }
    if (options.x == 0.0f) return c;
    float checker = fmod(floor(v.position.x / options.y) + floor(v.position.y / options.y), 2.0f);
    return float4(c.rgb + (1.0f - c.a) * lerp(0.66f, 0.80f, checker), 1.0f);
}
#endif

#ifdef ENTRY_SELECTION_EDGE
cbuffer SelectionEdgeConstants : register(b1) {
    float4 opt;
    int4 mapping;
    int2 canvas;
    int2 _edgePad;
};
Texture2D<float> edgeMask : register(t0);

float edgeCoverage(int2 canvasSize, float2 pt) {
    int2 pixel = int2(floor(pt));
    if (any(pixel < 0) || any(pixel >= canvasSize)) return 0.0f;
    return selectedCoverage(edgeMask, mapping, pixel);
}

float4 selectionEdge(VertexOutput v) : SV_Target {
    float2 dx = float2(opt.x, 0.0f);
    float2 dy = float2(0.0f, opt.y);
    float c = edgeCoverage(canvas, v.uv);
    if (c < 0.01f) discard;
    if (min(min(edgeCoverage(canvas, v.uv + dx), edgeCoverage(canvas, v.uv - dx)),
            min(edgeCoverage(canvas, v.uv + dy), edgeCoverage(canvas, v.uv - dy))) >= c - 0.01f) {
        discard;
    }
    float dash = step(0.5f, frac((v.position.x + v.position.y) / opt.z + opt.w));
    return float4(dash, dash, dash, 1.0f);
}
#endif
