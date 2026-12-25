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
    float outputMode;     // 0=FP16 scRGB (G10_P709), 1=10-bit PQ BT.2020 (G2084_P2020), 2=8-bit sRGB (G22_P709)
    float displayMaxNits; // Monitor peak luminance in nits (for HLG OOTF adaptation)
    float pad0;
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

float3 LinearToSrgb(float3 c) {
    c = saturate(c);
    float3 lo = c * 12.92;
    float3 hi = 1.055 * pow(max(c, 0.0), 1.0 / 2.4) - 0.055;
    return lerp(hi, lo, step(c, 0.0031308));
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

// Linear nits (0..10000) -> ST.2084 PQ (0..1)
float3 LinearNitsToPq(float3 nits) {
    float3 y = clamp(nits / 10000.0, 0.0, 1.0);
    const float m1 = 0.1593017578125;
    const float m2 = 78.84375;
    const float c1 = 0.8359375;
    const float c2 = 18.8515625;
    const float c3 = 18.6875;
    float3 ym1 = pow(y, m1);
    return pow((c1 + c2 * ym1) / (1.0 + c3 * ym1), m2);
}

float LinearNitsToPqScalar(float nits) {
    float y = clamp(nits / 10000.0, 0.0, 1.0);
    const float m1 = 0.1593017578125;
    const float m2 = 78.84375;
    const float c1 = 0.8359375;
    const float c2 = 18.8515625;
    const float c3 = 18.6875;
    float ym1 = pow(y, m1);
    return pow((c1 + c2 * ym1) / (1.0 + c3 * ym1), m2);
}

float PqToLinearNitsScalar(float pq) {
    float p = clamp(pq, 0.0, 1.0);
    const float m1 = 0.1593017578125;
    const float m2 = 78.84375;
    const float c1 = 0.8359375;
    const float c2 = 18.8515625;
    const float c3 = 18.6875;
    float pm2 = pow(p, 1.0 / m2);
    float num = max(0.0, pm2 - c1);
    float den = max(1e-6, c2 - c3 * pm2);
    return 10000.0 * pow(num / den, 1.0 / m1);
}

// ITU-R BT.2100 HLG inverse OETF + display-adapted OOTF -> linear scRGB
float3 HlgToScRgb(float3 hlg, float pMode, float dispPeakNits) {
    const float a = 0.17883277;
    const float b = 0.28466892;
    const float c = 0.55991073;
    float3 lo = (hlg * hlg) / 3.0;
    float3 hi = (exp((hlg - c) / a) + b) / 12.0;
    float3 scene = lerp(hi, lo, step(hlg, 0.5));

    float3 lumaCoeff;
    if (pMode > 0.5 && pMode < 1.5)
        lumaCoeff = float3(0.2627, 0.6780, 0.0593);       // BT.2020
    else if (pMode >= 1.5)
        lumaCoeff = float3(0.2289746, 0.6917385, 0.0792869); // Display P3 D65
    else
        lumaCoeff = float3(0.2126, 0.7152, 0.0722);       // BT.709

    float lw = clamp(dispPeakNits > 80.0 ? dispPeakNits : 1000.0, 400.0, 1000.0);
    float sysGamma = clamp(1.2 + 0.42 * log10(lw / 1000.0), 1.0, 1.3);
    float Ys = max(dot(scene, lumaCoeff), 1e-6);
    float ootf = pow(Ys, sysGamma - 1.0);
    return scene * ootf * (lw / 80.0);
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
    float y = max(v / sdrW, 0.0);
    float x = SrgbToLinearScalar(pow(y, 1.0 / g));
    return x * sdrW;
}

float BT2390(float nits) {
    const float srcMax = 1200.0;
    const float dstMax = 180.0;
    float pqSrcMax = LinearNitsToPqScalar(srcMax);
    float E1 = min(LinearNitsToPqScalar(nits) / pqSrcMax, 1.0);
    float maxLum = LinearNitsToPqScalar(dstMax) / pqSrcMax;
    float KS = max(0.0, 1.5 * maxLum - 0.5);
    float E2 = E1;
    if (E1 >= KS) {
        float t = (E1 - KS) / max(1e-6, 1.0 - KS);
        float t2 = t * t;
        float t3 = t2 * t;
        E2 = (2.0 * t3 - 3.0 * t2 + 1.0) * KS
           + (t3 - 2.0 * t2 + t) * (1.0 - KS)
           + (-2.0 * t3 + 3.0 * t2) * maxLum;
    }
    return saturate(PqToLinearNitsScalar(E2 * pqSrcMax) / dstMax);
}

// Triangular PDF dither in [-0.5, +0.5] LSB to eliminate 10-bit PQ quantization banding without lifting OLED black
float InterleavedGradientNoise(float2 p) {
    return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
}

float3 TpdfDither10Bit(float2 screenPos) {
    float n1 = InterleavedGradientNoise(screenPos);
    float n2 = InterleavedGradientNoise(screenPos + float2(17.0, 31.0));
    float tri = (n1 + n2 - 1.0) * (0.5 / 1023.0);
    return float3(tri, -tri, tri);
}

float4 PSMain(VSOut i) : SV_Target {
    // Pure OLED black for letterbox / pillarbox borders in Fit mode
    if (i.uv.x < 0.0 || i.uv.x > 1.0 || i.uv.y < 0.0 || i.uv.y > 1.0) {
        return float4(0.0, 0.0, 0.0, 1.0);
    }

    float3 raw = srcTex.Sample(linSamp, i.uv).rgb;
    float3 c;
    bool isSdrOut = (outputMode >= 1.5);

    if (transferMode < 0.5) {
        // 0: Linear scRGB (JXR / HDR / Float TIFF)
        c = raw;
    } else if (transferMode < 1.5) {
        // 1: sRGB SDR -> scale by monitor SDR white level on HDR outputs, keep [0..1] on SDR outputs
        c = SrgbToLinear(saturate(raw)) * (isSdrOut ? 1.0 : sdrWhiteScRgb);
    } else if (transferMode < 2.5) {
        // 2: PQ ST.2084
        c = PqToScRgb(saturate(raw));
    } else if (transferMode < 3.5) {
        // 3: HLG
        c = HlgToScRgb(saturate(raw), primariesMode, isSdrOut ? 1000.0 : displayMaxNits);
    } else {
        // 4: Ultra HDR Gain Map (ISO 21496-1 / Google hdrgm)
        float3 baseLin = SrgbToLinear(saturate(raw));
        if (isSdrOut && gmBaseIsHdr < 0.5) {
            // Base rendition is already authored SDR; preserve it directly on SDR displays
            c = baseLin;
        } else {
            float3 gVal = saturate(gainTex.Sample(linSamp, i.uv).rgb);
            float3 logBoost = lerp(gmMin.rgb, gmMax.rgb, pow(max(gVal, 0.0), 1.0 / max(gmGamma.rgb, 0.01)));
            float w = (gmBaseIsHdr > 0.5) ? (gmWeight - 1.0) : gmWeight;
            float3 hdrLin = (baseLin + gmOffsetSdr.rgb) * exp2(logBoost * w) - gmOffsetHdr.rgb;
            c = max(hdrLin, 0.0) * ultraHdrBaseScRgb;
        }
    }

    // Convert source primaries -> linear BT.709 / scRGB
    if (primariesMode > 0.5 && primariesMode < 1.5) {
        c = mul(BT2020_TO_BT709, c);
    } else if (primariesMode >= 1.5) {
        c = mul(P3_TO_BT709, c);
    }

    c *= exposure;

    // Output Mode 2: 8-bit sRGB display (BT.2390 tone-mapped for HDR inputs, direct gamut-compressed for SDR)
    if (isSdrOut) {
        bool alreadySdrRange = (transferMode >= 0.5 && transferMode < 1.5)
                            || (transferMode >= 3.5 && gmBaseIsHdr < 0.5);
        float Y = 0.2126 * c.r + 0.7152 * c.g + 0.0722 * c.b;
        if (Y <= 1e-6)
            return float4(0.0, 0.0, 0.0, 1.0);

        float minC = min(c.r, min(c.g, c.b));
        if (minC < 0.0) {
            float t = Y / (Y - minC);
            c = Y + t * (c - Y);
        }

        if (!alreadySdrRange) {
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
            float M = max(c.r, max(c.g, c.b));
            float mOut = BT2390(M * 80.0);
            c *= (mOut / max(1e-6, M));
        }

        return float4(LinearToSrgb(c), 1.0);
    }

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

    // Output Mode 1: 10-bit PQ BT.2020 (R10G10B10A2_UNorm, half VRAM of FP16, exact HDMI/DP HDR10 wire format)
    if (outputMode > 0.5) {
        float3 c2020 = mul(BT709_TO_BT2020, c);
        if (gammaComp > 1.0 && sdrWhiteScRgb > 0.01) {
            c2020.r = InverseGloamChannel(c2020.r, sdrWhiteScRgb, gammaComp);
            c2020.g = InverseGloamChannel(c2020.g, sdrWhiteScRgb, gammaComp);
            c2020.b = InverseGloamChannel(c2020.b, sdrWhiteScRgb, gammaComp);
        }
        float3 nits = max(c2020, 0.0) * 80.0;
        float3 pq = LinearNitsToPq(nits);
        // Only dither non-zero channels so true OLED black (0.0) stays strictly 0
        float3 dither = TpdfDither10Bit(i.pos.xy) * step(1e-6, nits);
        return float4(saturate(pq + dither), 1.0);
    }

    // Output Mode 0: FP16 linear scRGB fallback (R16G16B16A16_Float, G10_NONE_P709)
    if (gammaComp > 1.0 && sdrWhiteScRgb > 0.01) {
        float3 c2020 = mul(BT709_TO_BT2020, c);
        c2020.r = InverseGloamChannel(c2020.r, sdrWhiteScRgb, gammaComp);
        c2020.g = InverseGloamChannel(c2020.g, sdrWhiteScRgb, gammaComp);
        c2020.b = InverseGloamChannel(c2020.b, sdrWhiteScRgb, gammaComp);
        c = mul(BT2020_TO_BT709, c2020);
    }

    return float4(c, 1.0);
}
