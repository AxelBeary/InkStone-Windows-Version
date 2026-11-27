//  MIT License
//
//  Copyright (c) 2025 Ronald van Wijnen
//
//  Permission is hereby granted, free of charge, to any person obtaining a
//  copy of this software and associated documentation files (the "Software"),
//  to deal in the Software without restriction, including without limitation
//  the rights to use, copy, modify, merge, publish, distribute, sublicense,
//  and/or sell copies of the Software, and to permit persons to whom the
//  Software is furnished to do so, subject to the following conditions:
//
//  The above copyright notice and this permission notice shall be included in
//  all copies or substantial portions of the Software.
//
//  THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
//  IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
//  FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
//  AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
//  LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
//  FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
//  DEALINGS IN THE SOFTWARE.

#ifndef INKSTONE_SPECTRAL_HLSLI
#define INKSTONE_SPECTRAL_HLSLI

// Reflectance and D65 integration data adapted from spectral.js v3.0.0.
struct Band {
    float4 neutralCMY;
    float4 rgb;
    float4 xyz;
};

static const Band bands[38] = {
    {float4(1.001160727f, 0.9705850013f, 0.9906735573f, 0.02105233718f), float4(0.03156057378f, 0.009556074755f, 0.9794047525f, 0.0f), float4(6.469199896e-05f, 1.844289444e-06f, 0.0003050171476f, 0.0f)},
    {float4(1.001160652f, 0.9705924981f, 0.990671525f, 0.02105646275f), float4(0.03155207183f, 0.009558158012f, 0.9794007068f, 0.0f), float4(0.0002194098998f, 6.205323586e-06f, 0.001036806666f, 0.0f)},
    {float4(1.001160319f, 0.9706253487f, 0.9906625824f, 0.02107461787f), float4(0.03151482155f, 0.009567324544f, 0.9793829035f, 0.0f), float4(0.001120574351f, 3.100960468e-05f, 0.005313136332f, 0.0f)},
    {float4(1.001158673f, 0.9707868061f, 0.9906181076f, 0.02116490584f), float4(0.0313318045f, 0.00961291263f, 0.9792943649f, 0.0f), float4(0.003766613412f, 0.0001047483849f, 0.01795439259f, 0.0f)},
    {float4(1.001152598f, 0.9713686732f, 0.9904514809f, 0.02150279573f), float4(0.03067298577f, 0.00978370904f, 0.9789630146f, 0.0f), float4(0.0118805536f, 0.00035364053f, 0.05707758153f, 0.0f)},
    {float4(1.001132525f, 0.9731632306f, 0.9898710814f, 0.0226738799f), float4(0.0286480477f, 0.01037862271f, 0.9778144667f, 0.0f), float4(0.02328644242f, 0.0009514714056f, 0.1136516189f, 0.0f)},
    {float4(1.001085007f, 0.9767402232f, 0.9882866088f, 0.02582356497f), float4(0.0246450407f, 0.01200264524f, 0.9747243211f, 0.0f), float4(0.0345594182f, 0.002282263175f, 0.1733587262f, 0.0f)},
    {float4(1.000996879f, 0.9815876055f, 0.9842906928f, 0.03348793856f), float4(0.01929607537f, 0.01609777215f, 0.9671984823f, 0.0f), float4(0.03722379012f, 0.004207329043f, 0.1962065756f, 0.0f)},
    {float4(1.000865252f, 0.9862802657f, 0.9739349056f, 0.05190696637f), float4(0.01420666122f, 0.02670619022f, 0.9490796575f, 0.0f), float4(0.03241837611f, 0.006688798372f, 0.1860823707f, 0.0f)},
    {float4(1.00069629f, 0.9899491477f, 0.9418178385f, 0.1007490148f), float4(0.01029426089f, 0.05955554402f, 0.9008501289f, 0.0f), float4(0.02123320561f, 0.009888396019f, 0.1399504754f, 0.0f)},
    {float4(1.000504961f, 0.9924927015f, 0.8173903262f, 0.2391298997f), float4(0.007619146052f, 0.1860398265f, 0.7631504455f, 0.0f), float4(0.01049099077f, 0.01524945145f, 0.08917452943f, 0.0f)},
    {float4(1.000308082f, 0.9941456804f, 0.4324728051f, 0.5348043123f), float4(0.005898041084f, 0.5705798201f, 0.4659221716f, 0.0f), float4(0.00329583758f, 0.02141831094f, 0.04789621135f, 0.0f)},
    {float4(1.000119666f, 0.995183975f, 0.1384539783f, 0.7978075786f), float4(0.004823324778f, 0.8614677684f, 0.2012632805f, 0.0f), float4(0.0005070351634f, 0.03342293016f, 0.0281456254f, 0.0f)},
    {float4(0.999952766f, 0.9957567501f, 0.05373472169f, 0.9114498941f), float4(0.004229874835f, 0.9458790898f, 0.08775244134f, 0.0f), float4(0.0009486742057f, 0.05131001349f, 0.0161376623f, 0.0f)},
    {float4(0.9998218369f, 0.9959128183f, 0.02921749967f, 0.953797963f), float4(0.00405991713f, 0.9704654865f, 0.04571767933f, 0.0f), float4(0.0062737181f, 0.07040208394f, 0.007759101922f, 0.0f)},
    {float4(0.9997386096f, 0.9956061578f, 0.02131365175f, 0.9712416155f), float4(0.004353369559f, 0.9784136303f, 0.02847060505f, 0.0f), float4(0.01686462419f, 0.08783870726f, 0.004296148374f, 0.0f)},
    {float4(0.9997095516f, 0.994597601f, 0.02013495302f, 0.9793031238f), float4(0.005343442597f, 0.9795890314f, 0.02052717676f, 0.0f), float4(0.02868964903f, 0.09424905362f, 0.002005509212f, 0.0f)},
    {float4(0.9997319302f, 0.9922157155f, 0.02413230963f, 0.9833801195f), float4(0.007691720101f, 0.9755335369f, 0.01653027923f, 0.0f), float4(0.04267481247f, 0.09795667027f, 0.0008614711099f, 0.0f)},
    {float4(0.9997994363f, 0.9862364528f, 0.03722361452f, 0.9854612466f), float4(0.01359697957f, 0.9622887554f, 0.01451351072f, 0.0f), float4(0.05625474813f, 0.09415218569f, 0.0003690387178f, 0.0f)},
    {float4(0.9999003303f, 0.9679433373f, 0.07605065527f, 0.986435047f), float4(0.03169754427f, 0.9231215745f, 0.01360035086f, 0.0f), float4(0.06947039727f, 0.08678102375f, 0.0001914287289f, 0.0f)},
    {float4(1.000020407f, 0.8912850042f, 0.2053754719f, 0.9867382507f), float4(0.1078611964f, 0.7934340189f, 0.01336042588f, 0.0f), float4(0.0830531517f, 0.07885653386f, 0.0001495555859f, 0.0f)},
    {float4(1.000144788f, 0.5362024779f, 0.5412689035f, 0.9866178824f), float4(0.4638126032f, 0.4592701359f, 0.01354889431f, 0.0f), float4(0.0861260963f, 0.06352670262f, 9.231092851e-05f, 0.0f)},
    {float4(1.000259979f, 0.154108119f, 0.8158416851f, 0.9862777768f), float4(0.8470554053f, 0.1855741037f, 0.01395943564f, 0.0f), float4(0.09046613768f, 0.05374141676f, 6.813491823e-05f, 0.0f)},
    {float4(1.000355797f, 0.05745750932f, 0.9128177041f, 0.9858605924f), float4(0.9431854094f, 0.088177496f, 0.01444342558f, 0.0f), float4(0.08500386506f, 0.04264606436f, 2.882636557e-05f, 0.0f)},
    {float4(1.000427538f, 0.03153498731f, 0.9463398302f, 0.9854749277f), float4(0.9688621507f, 0.05436302288f, 0.01488544406f, 0.0f), float4(0.07090666911f, 0.03161734928f, 1.576718206e-05f, 0.0f)},
    {float4(1.000476233f, 0.02226339201f, 0.9599276963f, 0.9851769348f), float4(0.9780306675f, 0.04062884471f, 0.0152254297f, 0.0f), float4(0.05062889164f, 0.02088520592f, 3.940604103e-06f, 0.0f)},
    {float4(1.00050721f, 0.01820228415f, 0.9662605952f, 0.984971574f), float4(0.9820436439f, 0.03422152043f, 0.01545928482f, 0.0f), float4(0.03547396189f, 0.01386011014f, 1.584012587e-06f, 0.0f)},
    {float4(1.000525192f, 0.01629905597f, 0.9693259701f, 0.9848463034f), float4(0.9839236237f, 0.0311185791f, 0.01560180265f, 0.0f), float4(0.02146821026f, 0.008102640204f, 0.0f, 0.0f)},
    {float4(1.000535096f, 0.01536562393f, 0.9708545367f, 0.9847753518f), float4(0.9848454842f, 0.02957088983f, 0.01568248713f, 0.0f), float4(0.01251645676f, 0.004630102259f, 0.0f, 0.0f)},
    {float4(1.000540221f, 0.01491115687f, 0.9716050665f, 0.9847380666f), float4(0.9852942758f, 0.02881087393f, 0.01572487644f, 0.0f), float4(0.006804581639f, 0.002491380005f, 0.0f, 0.0f)},
    {float4(1.000542728f, 0.01469543399f, 0.9719627698f, 0.9847196483f), float4(0.9855072952f, 0.02844862713f, 0.01574581088f, 0.0f), float4(0.003464565795f, 0.001259303368f, 0.0f, 0.0f)},
    {float4(1.000543896f, 0.01459641467f, 0.9721272723f, 0.9847110234f), float4(0.9856050715f, 0.02828203017f, 0.01575561234f, 0.0f), float4(0.001497609751f, 0.0005416465222f, 0.0f, 0.0f)},
    {float4(1.000544482f, 0.01454701567f, 0.9722094177f, 0.9847066833f), float4(0.9856538499f, 0.02819883765f, 0.0157605444f, 0.0f), float4(0.0007697004809f, 0.000277952892f, 0.0f, 0.0f)},
    {float4(1.00054477f, 0.01452287719f, 0.9722495777f, 0.9847045544f), float4(0.985677685f, 0.02815816553f, 0.01576296375f, 0.0f), float4(0.0004073680581f, 0.0001471080674f, 0.0f, 0.0f)},
    {float4(1.000544899f, 0.01451203411f, 0.972267622f, 0.9847035963f), float4(0.9856883918f, 0.02813989102f, 0.01576405256f, 0.0f), float4(0.0001690104032f, 6.103274729e-05f, 0.0f, 0.0f)},
    {float4(1.000544963f, 0.01450669409f, 0.9722765095f, 0.9847031241f), float4(0.9856936647f, 0.02813089017f, 0.01576458923f, 0.0f), float4(9.522451504e-05f, 3.438732295e-05f, 0.0f, 0.0f)},
    {float4(1.000544989f, 0.01450445073f, 0.9722802433f, 0.9847029256f), float4(0.9856958798f, 0.02812710868f, 0.01576481478f, 0.0f), float4(4.90309873e-05f, 1.770598601e-05f, 0.0f, 0.0f)},
    {float4(1.000544997f, 0.01450380095f, 0.9722813248f, 0.9847028681f), float4(0.9856965215f, 0.02812601336f, 0.01576488011f, 0.0f), float4(1.999614922e-05f, 7.220974913e-06f, 0.0f, 0.0f)},
};

struct Weights {
    float4 neutralCMY;
    float4 rgb;
    float luma;
};

Weights weights(float3 srgb) {
    float3 c = toLinear(srgb);
    float l = dot(c, float3(0.21264f, 0.71517f, 0.07219f));
    float w = min(c.x, min(c.y, c.z));
    c -= w;
    float3 edges = min(c.gbr, c.brg);
    float3 rgb = max(0.0f, c - max(c.gbr, c.brg));
    Weights res;
    res.neutralCMY = float4(w, edges);
    res.rgb = float4(rgb, 0.0f);
    res.luma = max(l, 0.001f);
    return res;
}

float scatter(float r) {
    float d = 1.0f - r;
    return d * d / (2.0f * max(0.00001f, r));
}

float pigmentScatter(Weights w, Band band) {
    return scatter(dot(w.neutralCMY, band.neutralCMY) + dot(w.rgb, band.rgb));
}

float3 pigmentRGB(float3 xyz, float maxWhite, float violet) {
    float3 lin = max(float3(
        dot(xyz, float3(3.24097f, -1.53738f, -0.49861f)),
        dot(xyz, float3(-0.96924f, 1.87597f, 0.041555f)),
        dot(xyz, float3(0.05563f, -0.20398f, 1.05697f))
    ), 0.0f);
    // A mix may not hold more achromatic white than its pigments carried.
    float excess = min(lin.r, min(lin.g, lin.b)) - maxWhite;
    if (excess > 0.0f) {
        lin = max(lin - excess, 0.0f);
    }
    float3 c = toSRGB(lin);
    c.b = lerp(c.b, max(c.b, c.r * 1.12f), violet);
    return c;
}

float3 pigment(float3 a, float3 b, float t) {
    if (t < 0.0001f || all(abs(a - b) < 0.001f)) return a;
    if (t > 0.9999f) return b;
    Weights wa = weights(a);
    Weights wb = weights(b);
    float ca = (1.0f - t) * (1.0f - t) * wa.luma;
    float cb = t * t * wb.luma;
    float f = cb / (ca + cb);
    float3 xyz = (float3)0.0f;
    for (uint i = 0; i < 38; i++) {
        Band band = bands[i];
        float ks = lerp(pigmentScatter(wa, band), pigmentScatter(wb, band), f);
        xyz += band.xyz.xyz / (1.0f + ks + sqrt(ks * (ks + 2.0f)));
    }
    // A violet-biased red/ultramarine pair emulates the brighter studio pigments.
    float ar = saturate(a.r - max(a.g, a.b));
    float ab = saturate(a.b - max(a.r, a.g));
    float br = saturate(b.r - max(b.g, b.b));
    float bb = saturate(b.b - max(b.r, b.g));
    float violet = (ar * bb + ab * br) * 4.0f * t * (1.0f - t);
    return pigmentRGB(xyz, lerp(wa.neutralCMY.x, wb.neutralCMY.x, t), violet);
}

// Smudging combines the destination and four local, alpha-weighted pigment pools.
float3 smudgePigments(float4 samples[5], float4 total) {
    float3 average = total.rgb / total.a;
    float3 colors[5];
    float shares[5];
    float variance = 0.0f;
    [unroll]
    for (uint i = 0; i < 5; i++) {
        float4 tapSample = samples[i];
        colors[i] = tapSample.rgb / max(0.000001f, tapSample.a);
        shares[i] = tapSample.a / total.a;
        float3 delta = colors[i] - average;
        variance += shares[i] * dot(delta, delta);
    }
    // Preserve flat color and fade the spectral reconstruction in past RGBA8 edge noise.
    float optical = smoothstep(0.00008f, 0.004f, variance);
    if (optical == 0.0f) return average;

    Weights pigments[5];
    float masses[5];
    float mass = 0.0f;
    float white = 0.0f;
    float red = 0.0f;
    float violetRed = 0.0f;
    float warmRed = 0.0f;
    float blue = 0.0f;
    float green = 0.0f;
    [unroll]
    for (uint j = 0; j < 5; j++) {
        float3 c = colors[j];
        float share = shares[j];
        Weights w = weights(c);
        pigments[j] = w;
        masses[j] = share * w.luma;
        mass += masses[j];
        white += share * w.neutralCMY.x;
        float redChroma = max(0.0f, c.r - max(c.g, c.b));
        float redContribution = share * redChroma;
        red += redContribution;
        // Warm yellows and oranges already reflect enough green to follow the spectral blend directly.
        violetRed += redContribution * (1.0f - smoothstep(0.19f, 0.42f, c.g / max(0.000001f, c.r)));
        warmRed += redContribution * smoothstep(0.15f, 0.40f, redChroma);
        blue += share * max(0.0f, c.b - max(c.r, c.g));
        float greenChroma = max(0.0f, c.g - max(c.r, c.b));
        green += share * greenChroma * smoothstep(0.15f, 0.40f, greenChroma);
    }
    float3 xyz = (float3)0.0f;
    float inverseMass = 1.0f / mass;
    [unroll]
    for (uint k = 0; k < 5; k++) masses[k] *= inverseMass;
    for (uint bIdx = 0; bIdx < 38; bIdx++) {
        Band band = bands[bIdx];
        float ks = 0.0f;
        [unroll]
        for (uint pIdx = 0; pIdx < 5; pIdx++) {
            ks += masses[pIdx] * pigmentScatter(pigments[pIdx], band);
        }
        xyz += band.xyz.xyz / (1.0f + ks + sqrt(ks * (ks + 2.0f)));
    }
    float3 color = pigmentRGB(xyz, white, saturate(4.0f * red * blue));
    // The virtual red and blue spectra have very little overlap. Retain both contributions
    // in proportion to the donor colors, with a smooth fade through pale and one-color mixes.
    float violet = smoothstep(0.03f, 0.15f, 4.0f * violetRed * blue);
    float3 violetFloor = float3(0.92f * average.r, 0.0f, min(1.0f, 1.10f * average.b));
    color = lerp(color, max(color, violetFloor), violet);

    // Highly saturated green and red should neutralize toward earth tones. A restrained
    // blue component keeps the overlap in a muted warm range.
    float complement = warmRed + green;
    float balance = 4.0f * warmRed * green / max(0.000001f, complement * complement);
    float neutralization = balance * smoothstep(0.10f, 0.31f, complement);
    float3 earth = float3(0.93f * average.r, 0.57f * average.g, max(color.b, 0.36f * min(average.r, average.g)));
    color = lerp(color, earth, neutralization * 0.92f);
    return lerp(average, color, optical);
}

#endif // INKSTONE_SPECTRAL_HLSLI
