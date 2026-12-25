cbuffer Params : register(b0) {
    float2 uvScale;
    float2 uvOffset;
    float exposure;
    float transferMode;   // 0=LinearScRgb, 1=sRGB, 2=PQ, 3=HLG, 4=UltraHDR
    float primariesMode;  // 0=BT.709, 1=BT.2020, 2=DisplayP3
    float sdrWhiteScRgb;  // e.g. 6.0 for 480 nits (1.0 = 80 nits)
    float gammaComp;      // 0=Off, 2.2=Gloam Gamma22 inverse, 2.4=Gloam Gamma24 inverse
    float gmWeight;
    float gmBaseIsHdr;
    float ultraHdrBaseScRgb;
    float peakNitsCap;    // 0=Off, >0 soft roll-off cap in nits for OLED protection
    float3 pad0;
    float4 gmMin;
    float4 gmMax;
    float4 gmGamma;
    float4 gmOffsetSdr;
    float4 gmOffsetHdr;
};

struct VSOut {
    float4 pos : SV_Position;
    float2 uv  : TEXCOORD0;
};

VSOut VSMain(uint vid : SV_VertexID) {
    VSOut o;
    float2 p = float2((vid << 1) & 2, vid & 2);
    o.pos = float4(p * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    o.uv = p * uvScale + uvOffset;
    return o;
}

Texture2D<float4> srcTex  : register(t0);
Texture2D<float4> gainTex : register(t1);
SamplerState linSamp      : register(s0);

float3 SrgbToLinear(float3 s) {
    float3 lo = s / 12.92;
    float3 hi = pow(max((s + 0.055) / 1.055, 0.0), 2.4);
    return lerp(hi, lo, step(s, 0.04045));
}

float SrgbToLinearScalar(float s) {
    return (s <= 0.04045) ? (s / 12.92) : pow(max((s + 0.055) / 1.055, 0.0), 2.4);
}

// ST.2084 PQ EOTF -> linear scRGB (1.0 = 80 nits, 125.0 = 10000 nits)
float3 PqToScRgb(float3 pq) {
    const float m1 = 0.1593017578125;
    const float m2 = 78.84375;
    const float c1 = 0.8359375;
    const float c2 = 18.8515625;
    const float c3 = 18.6875;
    float3 p = pow(max(pq, 0.0), 1.0 / m2);
    float3 num = max(p - c1, 0.0);
    float3 den = max(c2 - c3 * p, 1e-6);
    float3 linear01 = pow(num / den, 1.0 / m1);
    return linear01 * 125.0; // 10000 / 80
}

// ITU-R BT.2100 HLG inverse OETF + OOTF (1000-nit reference, gamma=1.2) -> linear scRGB
float3 HlgToScRgb(float3 hlg, float pMode) {
    const float a = 0.17883277;
    const float b = 0.28466892;
    const float c = 0.55991073;
    float3 lo = (hlg * hlg) / 3.0;
    float3 hi = (exp((hlg - c) / a) + b) / 12.0;
    float3 scene = lerp(hi, lo, step(hlg, 0.5));

    float3 lumaCoeff = (pMode > 0.5 && pMode < 1.5)
        ? float3(0.2627, 0.6780, 0.0593)   // BT.2020
        : float3(0.2126, 0.7152, 0.0722);  // BT.709 / P3
    float Ys = max(dot(scene, lumaCoeff), 1e-6);
    float ootf = pow(Ys, 0.2); // gamma - 1 = 1.2 - 1.0
    return scene * ootf * 12.5; // 1000 / 80
}

static const float3x3 BT2020_TO_BT709 = float3x3(
     1.6604910, -0.5876411, -0.0728499,
    -0.1245505,  1.1328999, -0.0083494,
    -0.0181508, -0.1005789,  1.1187297
);

static const float3x3 P3_TO_BT709 = float3x3(
     1.2249401, -0.2249401,  0.0000000,
    -0.0420569,  1.0420569,  0.0000000,
    -0.0196376, -0.0786361,  1.0982737
);

static const float3x3 BT709_TO_BT2020 = float3x3(
     0.6274039,  0.3292830,  0.0433131,
     0.0690973,  0.9195404,  0.0113623,
     0.0163914,  0.0880133,  0.8955953
);

float InverseGloamChannel(float v, float sdrW, float g) {
    if (v <= 0.0 || v >= sdrW) return v;
    float y = v / sdrW;
    float x = SrgbToLinearScalar(pow(y, 1.0 / g));
    return x * sdrW;
}

float4 PSMain(VSOut i) : SV_Target {
    // Pure OLED black for letterbox / pillarbox borders in Fit mode
    if (i.uv.x < 0.0 || i.uv.x > 1.0 || i.uv.y < 0.0 || i.uv.y > 1.0) {
        return float4(0.0, 0.0, 0.0, 1.0);
    }

    float3 raw = srcTex.Sample(linSamp, i.uv).rgb;
    float3 c;

    if (transferMode < 0.5) {
        // 0: Linear scRGB (JXR / HDR / Float TIFF)
        c = raw;
    } else if (transferMode < 1.5) {
        // 1: sRGB SDR -> scale by monitor SDR white level so it matches Windows desktop
        c = SrgbToLinear(saturate(raw)) * sdrWhiteScRgb;
    } else if (transferMode < 2.5) {
        // 2: PQ ST.2084
        c = PqToScRgb(saturate(raw));
    } else if (transferMode < 3.5) {
        // 3: HLG
        c = HlgToScRgb(saturate(raw), primariesMode);
    } else {
        // 4: Ultra HDR Gain Map (ISO 21496-1 / Google hdrgm)
        float3 sdrLin = SrgbToLinear(saturate(raw));
        float3 gVal = saturate(gainTex.Sample(linSamp, i.uv).rgb);
        float3 logBoost = lerp(gmMin.rgb, gmMax.rgb, pow(max(gVal, 0.0), 1.0 / max(gmGamma.rgb, 0.01)));
        float w = (gmBaseIsHdr > 0.5) ? (gmWeight - 1.0) : gmWeight;
        float3 hdrLin = (sdrLin + gmOffsetSdr.rgb) * exp2(logBoost * w) - gmOffsetHdr.rgb;
        c = max(hdrLin, 0.0) * ultraHdrBaseScRgb;
    }

    // Convert source primaries -> linear scRGB (BT.709 primaries)
    if (primariesMode > 0.5 && primariesMode < 1.5) {
        c = mul(BT2020_TO_BT709, c);
    } else if (primariesMode >= 1.5) {
        c = mul(P3_TO_BT709, c);
    }

    c *= exposure;

    // Optional OLED Peak Nits Cap: leaves shadows and midtones untouched up to 75% of cap, smoothly rolls off highlights
    if (peakNitsCap > 1.0) {
        float mPre = max(c.r, max(c.g, c.b));
        float capScRgb = peakNitsCap / 80.0;
        float knee = capScRgb * 0.75;
        if (mPre > knee) {
            float range = max(1e-4, capScRgb - knee);
            float over = mPre - knee;
            float compressed = knee + range * (over / (over + range));
            c *= (compressed / max(1e-6, mPre));
        }
    }

    // Exact inverse compensation for Gloam / MHC2 sRGB->Gamma2.2/2.4 hardware LUT in BT.2020 space
    if (gammaComp > 1.0 && sdrWhiteScRgb > 0.01) {
        float3 c2020 = mul(BT709_TO_BT2020, c);
        c2020.r = InverseGloamChannel(c2020.r, sdrWhiteScRgb, gammaComp);
        c2020.g = InverseGloamChannel(c2020.g, sdrWhiteScRgb, gammaComp);
        c2020.b = InverseGloamChannel(c2020.b, sdrWhiteScRgb, gammaComp);
        c = mul(BT2020_TO_BT709, c2020);
    }

    return float4(c, 1.0);
}
