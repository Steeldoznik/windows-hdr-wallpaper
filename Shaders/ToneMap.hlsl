cbuffer Params : register(b0) {
    float2 uvScale;
    float2 uvOffset;
    float exposure;
    float transferMode;   // 0=LinearScRgb, 1=sRGB, 2=PQ, 3=HLG, 4=UltraHDR
    float primariesMode;  // 0=BT.709, 1=BT.2020, 2=DisplayP3, 3=ACEScg (AP1)
    float ultraHdrBaseScRgb;
    float gmWeight;
    float gmBaseIsHdr;
    float peakNitsCap;
    float srcMaxNits;     // Dynamic source peak nits for BT.2390 (defaults to 1200 if <= 200)
    float4 gmMin;
    float4 gmMax;
    float4 gmGamma;
    float4 gmOffsetSdr;
    float4 gmOffsetHdr;
    float4 extraParams;   // x=isLimitedRange (0/1), y=reserved, z=isPreLinearized (0/1), w=reserved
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

float3 LinearToSrgb(float3 c) {
    c = saturate(c);
    float3 lo = c * 12.92;
    float3 hi = 1.055 * pow(max(c, 0.0), 1.0 / 2.4) - 0.055;
    return lerp(hi, lo, step(c, 0.0031308));
}

float3 ExpandLimitedRange(float3 raw, float tMode) {
    const float lo = 16.0 / 255.0;
    float hi = (tMode >= 1.5 && tMode < 3.5) ? (940.0 / 1023.0) : (235.0 / 255.0);
    return saturate((raw - lo) / (hi - lo));
}

float LinearToPQScalar(float nits) {
    float y = clamp(nits / 10000.0, 0.0, 1.0);
    const float m1 = 0.1593017578125;
    const float m2 = 78.84375;
    const float c1 = 0.8359375;
    const float c2 = 18.8515625;
    const float c3 = 18.6875;
    float ym1 = pow(y, m1);
    return pow((c1 + c2 * ym1) / (1.0 + c3 * ym1), m2);
}

float PQToLinearNits(float pq) {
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

float3 PqToScRgb(float3 pq) {
    const float m1 = 0.1593017578125;
    const float m2 = 78.84375;
    const float c1 = 0.8359375;
    const float c2 = 18.8515625;
    const float c3 = 18.6875;
    float3 p = pow(max(pq, 0.0), 1.0 / m2);
    float3 num = max(p - c1, 0.0);
    float3 den = max(c2 - c3 * p, 1e-6);
    return pow(num / den, 1.0 / m1) * 125.0;
}

float3 HlgToScRgb(float3 hlgOrScene, float pMode, bool preLinearized) {
    float3 scene;
    if (preLinearized) {
        scene = max(hlgOrScene, 0.0);
    } else {
        const float a = 0.17883277;
        const float b = 0.28466892;
        const float c = 0.55991073;
        float3 lo = (hlgOrScene * hlgOrScene) / 3.0;
        float3 hi = (exp((hlgOrScene - c) / a) + b) / 12.0;
        scene = lerp(hi, lo, step(hlgOrScene, 0.5));
    }

    float3 lumaCoeff;
    if (pMode > 0.5 && pMode < 1.5)
        lumaCoeff = float3(0.2627, 0.6780, 0.0593);       // BT.2020
    else if (pMode >= 1.5 && pMode < 2.5)
        lumaCoeff = float3(0.2289746, 0.6917385, 0.0792869); // Display P3 D65
    else
        lumaCoeff = float3(0.2126, 0.7152, 0.0722);       // BT.709

    float Ys = max(dot(scene, lumaCoeff), 1e-6);
    return scene * pow(Ys, 0.2) * 12.5;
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

static const float3x3 ACESCG_TO_BT709 = float3x3(
     1.7050510, -0.6217921, -0.0832589,
    -0.1302564,  1.1408047, -0.0105483,
    -0.0240034, -0.1289690,  1.1529723
);

float BT2390(float nits, float peakSrc) {
    float srcMax = clamp(peakSrc > 250.0 ? peakSrc : 1200.0, 250.0, 10000.0);
    const float dstMax = 180.0;
    float pqSrcMax = LinearToPQScalar(srcMax);
    float E1 = min(LinearToPQScalar(nits) / pqSrcMax, 1.0);
    float maxLum = LinearToPQScalar(dstMax) / pqSrcMax;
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
    return saturate(PQToLinearNits(E2 * pqSrcMax) / dstMax);
}

float4 PSMain(VSOut i) : SV_Target {
    if (i.uv.x < 0.0 || i.uv.x > 1.0 || i.uv.y < 0.0 || i.uv.y > 1.0) {
        return float4(0, 0, 0, 1);
    }

    bool isLimitedRange = (extraParams.x > 0.5);
    bool isPreLinearized = (extraParams.z > 0.5);

    float3 raw = srcTex.Sample(linSamp, i.uv).rgb;
    if (isLimitedRange && !isPreLinearized && transferMode >= 0.5 && transferMode < 3.5) {
        raw = ExpandLimitedRange(raw, transferMode);
    }

    float3 c;
    bool alreadySdrRange = false;

    if (transferMode < 0.5) {
        c = raw;
    } else if (transferMode < 1.5) {
        // Wide-gamut sRGB (e.g. Display P3 / BT.2020) still needs primaries conversion below
        c = isPreLinearized ? max(raw, 0.0) : SrgbToLinear(saturate(raw));
        alreadySdrRange = true;
    } else if (transferMode < 2.5) {
        c = isPreLinearized ? max(raw, 0.0) : PqToScRgb(saturate(raw));
    } else if (transferMode < 3.5) {
        c = HlgToScRgb(isPreLinearized ? raw : saturate(raw), primariesMode, isPreLinearized);
    } else {
        // Ultra HDR Gain Map (ISO 21496-1 / canonicalized Google hdrgm)
        // gmMin/gmMax are in base -> alternate direction; gmOffsetSdr = offsetBase, gmOffsetHdr = offsetAlt
        float3 baseLin = isPreLinearized ? max(raw, 0.0) : SrgbToLinear(saturate(raw));
        float w = (gmBaseIsHdr > 0.5) ? (1.0 - gmWeight) : gmWeight;
        if (gmBaseIsHdr < 0.5 && w <= 0.001) {
            // Use the authored SDR base rendition of Ultra HDR directly
            c = baseLin;
            alreadySdrRange = true;
        } else if (gmBaseIsHdr > 0.5 && gmWeight <= 0.001) {
            // Reconstruct the authored SDR alternate rendition directly (w = 1.0)
            float3 gVal = saturate(gainTex.Sample(linSamp, i.uv).rgb);
            float3 logBoost = lerp(gmMin.rgb, gmMax.rgb, pow(max(gVal, 0.0), 1.0 / max(gmGamma.rgb, 0.01)));
            float3 sdrLin = (baseLin + gmOffsetSdr.rgb) * exp2(logBoost) - gmOffsetHdr.rgb;
            c = max(sdrLin, 0.0);
            alreadySdrRange = true;
        } else {
            float3 outLin;
            if (w <= 0.001) {
                outLin = baseLin;
            } else {
                float3 gVal = saturate(gainTex.Sample(linSamp, i.uv).rgb);
                float3 logBoost = lerp(gmMin.rgb, gmMax.rgb, pow(max(gVal, 0.0), 1.0 / max(gmGamma.rgb, 0.01)));
                outLin = (baseLin + gmOffsetSdr.rgb) * exp2(logBoost * w) - gmOffsetHdr.rgb;
            }
            c = max(outLin, 0.0) * ultraHdrBaseScRgb;
        }
    }

    if (primariesMode > 0.5 && primariesMode < 1.5) {
        c = mul(BT2020_TO_BT709, c);
    } else if (primariesMode >= 1.5 && primariesMode < 2.5) {
        c = mul(P3_TO_BT709, c);
    } else if (primariesMode >= 2.5) {
        c = mul(ACESCG_TO_BT709, c);
    }

    c *= exposure;

    float Y = 0.2126 * c.r + 0.7152 * c.g + 0.0722 * c.b;
    if (Y <= 1e-6) {
        return float4(0, 0, 0, 1);
    }

    float minC = min(c.r, min(c.g, c.b));
    if (minC < 0.0) {
        float t = Y / (Y - minC);
        c = Y + t * (c - Y);
    }

    if (alreadySdrRange) {
        return float4(LinearToSrgb(c), 1.0);
    }

    if (peakNitsCap > 1.0) {
        float mPre = max(c.r, max(c.g, c.b));
        float capScRgb = peakNitsCap / 80.0;
        if (mPre > capScRgb * 0.75) {
            float knee = capScRgb * 0.75;
            float range = max(1e-4, capScRgb - knee);
            float over = mPre - knee;
            float compressed = knee + range * (over / (over + range));
            c *= (compressed / max(1e-6, mPre));
        }
    }

    float M = max(c.r, max(c.g, c.b));
    float mOut = BT2390(M * 80.0, srcMaxNits);
    c *= (mOut / max(1e-6, M));

    return float4(LinearToSrgb(c), 1.0);
}
