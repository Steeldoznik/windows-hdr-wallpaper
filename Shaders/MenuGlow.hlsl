cbuffer GlowParams : register(b0) {
    float hdrScRgbBoost; // e.g. sdrWhiteScRgb * 1.42 (brighter than SDR white in linear scRGB)
    float isGloamTheme;  // 0 = RGB HDR rainbow, 1 = Gloam crimson-amber
    float sdrWhiteScRgb;
    float gammaComp;     // 0=Off, 2.2=Gloam Gamma22 inverse, 2.4=Gloam Gamma24 inverse
};

struct VSOut {
    float4 pos : SV_Position;
    float2 uv  : TEXCOORD0;
};

VSOut VSMain(uint vid : SV_VertexID) {
    VSOut o;
    float2 p = float2((vid << 1) & 2, vid & 2);
    o.pos = float4(p * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    o.uv = p;
    return o;
}

float3 SrgbToLinear(float3 s) {
    float3 lo = s / 12.92;
    float3 hi = pow(max((s + 0.055) / 1.055, 0.0), 2.4);
    return lerp(hi, lo, step(s, 0.04045));
}

float SrgbToLinearScalar(float s) {
    return (s <= 0.04045) ? (s / 12.92) : pow(max((s + 0.055) / 1.055, 0.0), 2.4);
}

static const float3x3 BT709_TO_BT2020 = float3x3(
     0.6274039,  0.3292830,  0.0433131,
     0.0690973,  0.9195404,  0.0113623,
     0.0163914,  0.0880133,  0.8955953
);

static const float3x3 BT2020_TO_BT709 = float3x3(
     1.6604910, -0.5876411, -0.0728499,
    -0.1245505,  1.1328999, -0.0083494,
    -0.0181508, -0.1005789,  1.1187297
);

float InverseGloamChannel(float v, float sdrW, float g) {
    if (v <= 0.0 || v >= sdrW) return v;
    float y = max(v / sdrW, 0.0);
    float x = SrgbToLinearScalar(pow(y, 1.0 / g));
    return x * sdrW;
}

float3 SampleRainbow(float x) {
    // 6-stop saturated HDR rainbow spectrum
    const float3 c0 = float3(1.00, 0.14, 0.30); // Crimson Red
    const float3 c1 = float3(1.00, 0.54, 0.02); // Vivid Orange
    const float3 c2 = float3(1.00, 0.90, 0.05); // Luminous Gold
    const float3 c3 = float3(0.05, 0.96, 0.48); // Emerald Cyan-Green
    const float3 c4 = float3(0.02, 0.82, 1.00); // Electric Cyan
    const float3 c5 = float3(0.32, 0.44, 1.00); // Vivid Cobalt Blue

    float t = saturate(x) * 5.0;
    if (t < 1.0) return lerp(c0, c1, t);
    if (t < 2.0) return lerp(c1, c2, t - 1.0);
    if (t < 3.0) return lerp(c2, c3, t - 2.0);
    if (t < 4.0) return lerp(c3, c4, t - 3.0);
    return lerp(c4, c5, t - 4.0);
}

float3 SampleGloam(float x) {
    const float3 c0 = float3(0.76, 0.06, 0.18);
    const float3 c1 = float3(1.00, 0.16, 0.26);
    const float3 c2 = float3(1.00, 0.48, 0.14);
    const float3 c3 = float3(1.00, 0.68, 0.22);

    float d = abs(saturate(x) - 0.5) * 2.0; // symmetric bright core
    if (d < 0.33) return lerp(c3, c2, d / 0.33);
    if (d < 0.68) return lerp(c2, c1, (d - 0.33) / 0.35);
    return lerp(c1, c0, (d - 0.68) / 0.32);
}

float4 PSMain(VSOut i) : SV_Target {
    float3 srgb = (isGloamTheme > 0.5) ? SampleGloam(i.uv.x) : SampleRainbow(i.uv.x);
    // Subtle vertical bright core across the 3-4px strip
    float vProfile = lerp(0.88, 1.08, 1.0 - abs(i.uv.y * 2.0 - 1.0));
    float3 lin = SrgbToLinear(srgb) * hdrScRgbBoost * vProfile;

    if (gammaComp > 1.0 && sdrWhiteScRgb > 0.01) {
        float3 c2020 = mul(BT709_TO_BT2020, lin);
        c2020.r = InverseGloamChannel(c2020.r, sdrWhiteScRgb, gammaComp);
        c2020.g = InverseGloamChannel(c2020.g, sdrWhiteScRgb, gammaComp);
        c2020.b = InverseGloamChannel(c2020.b, sdrWhiteScRgb, gammaComp);
        lin = mul(BT2020_TO_BT709, c2020);
    }

    return float4(lin, 1.0);
}
