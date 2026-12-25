cbuffer Params : register(b0) {
    float2 uvScale;
    float2 uvOffset;
    float exposure;
    float transferMode;   // 0=LinearScRgb, 1=sRGB, 2=PQ, 3=HLG, 4=UltraHDR
    float primariesMode;  // 0=BT.709, 1=BT.2020, 2=DisplayP3, 3=ACEScg (AP1)
    float sdrWhiteScRgb;  // e.g. 6.0 for 480 nits (1.0 = 80 nits)
    float gammaComp;      // 0=Off, 2.2=Gloam Gamma22 inverse, 2.4=Gloam Gamma24 inverse
    float gmWeight;
    float gmBaseIsHdr;
    float ultraHdrBaseScRgb;
    float peakNitsCap;    // 0=Off, >0 soft roll-off cap in nits for OLED protection
    float outputMode;     // 0=FP16 scRGB (G10_P709), 1=10-bit PQ BT.2020 (G2084_P2020), 2=8-bit sRGB (G22_P709)
    float displayMaxNits; // Monitor peak luminance in nits (for HLG OOTF adaptation)
    float srcMaxNits;     // Dynamic source peak nits for SDR BT.2390 fallback (defaults to 1200 if <= 250)
    float4 gmMin;
    float4 gmMax;
    float4 gmGamma;
    float4 gmOffsetSdr;
    float4 gmOffsetHdr;
    float4 extraParams;   // x=isLimitedRange (0/1), y=testPatternMode (0/1), z=isPreLinearized (0/1), w=reserved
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

// Expand Video Limited Range (16-235 / 64-940) to Full Range [0..1] prior to EOTF so OLED black stays 0.0
float3 ExpandLimitedRange(float3 raw, float tMode) {
    const float lo = 16.0 / 255.0;
    float hi = (tMode >= 1.5 && tMode < 3.5) ? (940.0 / 1023.0) : (235.0 / 255.0);
    return saturate((raw - lo) / (hi - lo));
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
float3 HlgToScRgb(float3 hlgOrScene, float pMode, float dispPeakNits, bool preLinearized) {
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

    float lw = clamp(dispPeakNits > 80.0 ? dispPeakNits : 1000.0, 400.0, 2000.0);
    float sysGamma = clamp(1.2 + 0.42 * log10(lw / 1000.0), 1.0, 1.35);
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

// ACEScg (AP1 D60) -> Linear BT.709 / scRGB (D65) with Bradford chromatic adaptation
static const float3x3 ACESCG_TO_BT709 = float3x3(
     1.7050510, -0.6217921, -0.0832589,
    -0.1302564,  1.1408047, -0.0105483,
    -0.0240034, -0.1289690,  1.1529723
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

float BT2390(float nits, float peakSrc) {
    float srcMax = clamp(peakSrc > 250.0 ? peakSrc : 1200.0, 250.0, 10000.0);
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

// Achromatic Triangular PDF dither in [-1.0, +1.0] LSB to eliminate 10-bit PQ quantization banding without lifting OLED black
float InterleavedGradientNoise(float2 p) {
    return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
}

float3 TpdfDither10Bit(float2 screenPos) {
    float n1 = InterleavedGradientNoise(screenPos);
    float n2 = InterleavedGradientNoise(screenPos + float2(17.0, 31.0));
    float tri = (n1 + n2 - 1.0) * (1.0 / 1023.0);
    return float3(tri, tri, tri);
}

// Minimal 3x5 bitmap glyphs for procedural 10-bit HDR test pattern labels (0..9, '.', '-')
static const uint GLYPH_3X5[12] = {
    0x7B6Fu, // 0
    0x2492u, // 1
    0x73E7u, // 2
    0x739Fu, // 3
    0x5BC9u, // 4
    0x79CFu, // 5
    0x79EFu, // 6
    0x7249u, // 7
    0x7BEFu, // 8
    0x7BCFu, // 9
    0x0002u, // 10: '.'
    0x01C0u  // 11: '-'
};

float SampleDigit3x5(int glyphIdx, float2 cellUv) {
    if (glyphIdx < 0 || glyphIdx > 11) return 0.0;
    if (cellUv.x < 0.0 || cellUv.x >= 3.0 || cellUv.y < 0.0 || cellUv.y >= 5.0) return 0.0;
    int gx = (int)floor(cellUv.x);
    int gy = (int)floor(cellUv.y);
    uint bit = 14u - (uint)(gy * 3 + gx);
    return ((GLYPH_3X5[glyphIdx] >> bit) & 1u) != 0u ? 1.0 : 0.0;
}

float DrawNumber4(int d0, int d1, int d2, int d3, float2 p, float2 origin, float2 cellSize) {
    float2 q = (p - origin) / cellSize;
    if (q.y < 0.0 || q.y >= 5.0 || q.x < 0.0 || q.x >= 16.0) return 0.0;
    float m = 0.0;
    m = max(m, SampleDigit3x5(d0, q - float2(0.0, 0.0)));
    m = max(m, SampleDigit3x5(d1, q - float2(4.0, 0.0)));
    m = max(m, SampleDigit3x5(d2, q - float2(8.0, 0.0)));
    m = max(m, SampleDigit3x5(d3, q - float2(12.0, 0.0)));
    return m;
}

// Procedural 10-bit HDR Calibration & OLED Verification Pattern (returns linear BT.709/scRGB, 1.0 = 80 nits)
// - Band 1: Pure 0.0 OLED black reference field
// - Band 2: Smooth 0..10 nit near-black ramp + 10 discrete near-black steps (0.0..10 nits) for OLED & Gloam/MHC2 check
// - Band 3: Calibrated 100 / 203 / 400 / 1000 nit reference patches
// - Band 4: Smooth 0..1000 nit BT.2020 R / G / B / White perceptual ramps
float3 RenderHdrTestPattern(float2 p) {
    // Margin border: pure 0.0 OLED black everywhere outside active bands
    if (p.x < 0.04 || p.x > 0.96 || p.y < 0.03 || p.y > 0.97)
        return float3(0.0, 0.0, 0.0);

    float2 cell = float2(0.0042, 0.0074);

    // Band 1: Pure 0.0 OLED Black field (y: 0.04 .. 0.16)
    if (p.y >= 0.04 && p.y <= 0.16) {
        bool border = (p.x < 0.0415 || p.x > 0.9585 || p.y < 0.0425 || p.y > 0.1575);
        if (border) return float3(12.0, 12.0, 12.0) / 80.0;
        // "0.0" label in top-left corner at 80 nits, leaving rest of field strict 0.0 OLED black
        float lbl = DrawNumber4(0, 10, 0, -1, p, float2(0.055, 0.075), cell);
        if (lbl > 0.5) return float3(90.0, 90.0, 90.0) / 80.0;
        return float3(0.0, 0.0, 0.0);
    }

    // Band 2: Near-Black 0..10 nits ramp + discrete shadow steps (y: 0.19 .. 0.43)
    if (p.y >= 0.19 && p.y <= 0.43) {
        float t = saturate((p.x - 0.04) / 0.92);

        // Upper sub-band: smooth 0.0 .. 10.0 nits gradient
        if (p.y <= 0.345) {
            float nits = t * 10.0;
            // Subtle 1-nit ruler ticks along bottom edge of gradient
            if (p.y > 0.332) {
                float tickDist = abs(frac(t * 10.0 + 0.5) - 0.5);
                if (tickDist < 0.018 && t > 0.01 && t < 0.99)
                    nits = 35.0;
            }
            // "0-10" label at top-left
            float lbl = DrawNumber4(0, 11, 1, 0, p, float2(0.055, 0.205), cell);
            if (lbl > 0.5) nits = 110.0;
            return float3(nits, nits, nits) / 80.0;
        }

        // Thin black separator
        if (p.y < 0.355) return float3(0.0, 0.0, 0.0);

        // Lower sub-band: 10 discrete near-black steps for shadow crush / Gloam / RGB range check
        int stepIdx = clamp((int)floor(t * 10.0), 0, 9);
        static const float STEP_NITS[10] = { 0.0, 0.25, 0.5, 1.0, 2.0, 3.0, 4.0, 6.0, 8.0, 10.0 };
        float sn = STEP_NITS[stepIdx];
        return float3(sn, sn, sn) / 80.0;
    }

    // Band 3: Reference Luminance Patches: 100 / 203 / 400 / 1000 nits (y: 0.46 .. 0.74)
    if (p.y >= 0.46 && p.y <= 0.74) {
        float u = (p.x - 0.04) / 0.92;
        float slot = u * 4.0;
        int idx = clamp((int)floor(slot), 0, 3);
        float localX = frac(slot);
        // Pure OLED black gap between patches
        if (localX < 0.03 || localX > 0.97)
            return float3(0.0, 0.0, 0.0);

        float patchNits = (idx == 0) ? 100.0 : ((idx == 1) ? 203.0 : ((idx == 2) ? 400.0 : 1000.0));
        float2 boxOrigin = float2(0.04 + (idx + 0.07) * (0.92 / 4.0), 0.675);
        float lbl = 0.0;
        if (idx == 0)      lbl = DrawNumber4(1, 0, 0, -1, p, boxOrigin, cell);
        else if (idx == 1) lbl = DrawNumber4(2, 0, 3, -1, p, boxOrigin, cell);
        else if (idx == 2) lbl = DrawNumber4(4, 0, 0, -1, p, boxOrigin, cell);
        else               lbl = DrawNumber4(1, 0, 0, 0, p, boxOrigin, cell);

        if (lbl > 0.5) return float3(10.0, 10.0, 10.0) / 80.0;
        return float3(patchNits, patchNits, patchNits) / 80.0;
    }

    // Band 4: Smooth 0..1000 nit perceptual PQ ramps in BT.2020 R / G / B / White (y: 0.77 .. 0.96)
    if (p.y >= 0.77 && p.y <= 0.96) {
        float t = saturate((p.x - 0.04) / 0.92);
        float pq1000 = LinearNitsToPqScalar(1000.0);
        float nits = (t <= 0.002) ? 0.0 : PqToLinearNitsScalar(t * pq1000);
        float v = (p.y - 0.77) / 0.19;
        float rowF = v * 4.0;
        int row = clamp((int)floor(rowF), 0, 3);
        if (frac(rowF) > 0.88) return float3(0.0, 0.0, 0.0);

        float3 c2020;
        if (row == 0)      c2020 = float3(nits, 0.0, 0.0) / 80.0;
        else if (row == 1) c2020 = float3(0.0, nits, 0.0) / 80.0;
        else if (row == 2) c2020 = float3(0.0, 0.0, nits) / 80.0;
        else               c2020 = float3(nits, nits, nits) / 80.0;

        return mul(BT2020_TO_BT709, c2020);
    }

    return float3(0.0, 0.0, 0.0);
}

float4 PSMain(VSOut i) : SV_Target {
    bool isSdrOut = (outputMode >= 1.5);
    bool isTestPattern = (extraParams.y > 0.5);
    bool isLimitedRange = (extraParams.x > 0.5);
    bool isPreLinearized = (extraParams.z > 0.5);

    float3 c;
    if (isTestPattern) {
        c = RenderHdrTestPattern(i.uv);
    } else {
        // Pure OLED black for letterbox / pillarbox borders in Fit mode
        if (i.uv.x < 0.0 || i.uv.x > 1.0 || i.uv.y < 0.0 || i.uv.y > 1.0) {
            return float4(0.0, 0.0, 0.0, 1.0);
        }

        float3 raw = srcTex.Sample(linSamp, i.uv).rgb;
        if (isLimitedRange && !isPreLinearized && transferMode >= 0.5 && transferMode < 3.5) {
            raw = ExpandLimitedRange(raw, transferMode);
        }

        if (transferMode < 0.5) {
            // 0: Linear scRGB (JXR / HDR / EXR / Float TIFF)
            c = raw;
        } else if (transferMode < 1.5) {
            // 1: sRGB SDR -> scale by monitor SDR white level on HDR outputs, keep [0..1] on SDR outputs
            float3 lin = isPreLinearized ? max(raw, 0.0) : SrgbToLinear(saturate(raw));
            c = lin * (isSdrOut ? 1.0 : sdrWhiteScRgb);
        } else if (transferMode < 2.5) {
            // 2: PQ ST.2084 (already scRGB FP16 when pre-linearized for linear mipmaps)
            c = isPreLinearized ? max(raw, 0.0) : PqToScRgb(saturate(raw));
        } else if (transferMode < 3.5) {
            // 3: HLG (scene-linear FP16 when pre-linearized, still applying display-adapted OOTF)
            c = HlgToScRgb(isPreLinearized ? raw : saturate(raw), primariesMode, isSdrOut ? 1000.0 : displayMaxNits, isPreLinearized);
        } else {
            // 4: Ultra HDR Gain Map (ISO 21496-1 / canonicalized Google hdrgm)
            // gmMin/gmMax are in base -> alternate direction; gmOffsetSdr = offsetBase, gmOffsetHdr = offsetAlt
            float3 baseLin = isPreLinearized ? max(raw, 0.0) : SrgbToLinear(saturate(raw));
            if (isSdrOut && gmBaseIsHdr < 0.5) {
                // Base rendition is already authored SDR; preserve it directly on SDR displays
                c = baseLin;
            } else {
                float w = (gmBaseIsHdr > 0.5) ? (isSdrOut ? 1.0 : (1.0 - gmWeight)) : gmWeight;
                float3 outLin;
                if (w <= 0.001) {
                    outLin = baseLin;
                } else {
                    float3 gVal = saturate(gainTex.Sample(linSamp, i.uv).rgb);
                    float3 logBoost = lerp(gmMin.rgb, gmMax.rgb, pow(max(gVal, 0.0), 1.0 / max(gmGamma.rgb, 0.01)));
                    outLin = (baseLin + gmOffsetSdr.rgb) * exp2(logBoost * w) - gmOffsetHdr.rgb;
                }
                c = max(outLin, 0.0) * (isSdrOut ? 1.0 : ultraHdrBaseScRgb);
            }
        }

        // Convert source primaries -> linear BT.709 / scRGB
        if (primariesMode > 0.5 && primariesMode < 1.5) {
            c = mul(BT2020_TO_BT709, c);
        } else if (primariesMode >= 1.5 && primariesMode < 2.5) {
            c = mul(P3_TO_BT709, c);
        } else if (primariesMode >= 2.5) {
            c = mul(ACESCG_TO_BT709, c);
        }

        c *= exposure;
    }

    // Output Mode 2: 8-bit sRGB display (BT.2390 tone-mapped for HDR inputs, direct gamut-compressed for SDR)
    if (isSdrOut) {
        bool alreadySdrRange = !isTestPattern
                            && ((transferMode >= 0.5 && transferMode < 1.5) || (transferMode >= 3.5));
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
            float mOut = BT2390(M * 80.0, isTestPattern ? 1000.0 : srcMaxNits);
            c *= (mOut / max(1e-6, M));
        }

        return float4(LinearToSrgb(c), 1.0);
    }

    // Evaluate OLED Peak Nits Cap and Gloam inverse in BT.2020 domain so pure BT.2020/P3 primaries are not prematurely compressed
    float3 c2020 = mul(BT709_TO_BT2020, c);
    if (peakNitsCap > 1.0) {
        float mPre = max(c2020.r, max(c2020.g, c2020.b));
        float capScRgb = peakNitsCap / 80.0;
        float knee = capScRgb * 0.75;
        if (mPre > knee) {
            float range = max(1e-4, capScRgb - knee);
            float over = mPre - knee;
            float compressed = knee + range * (over / (over + range));
            c2020 *= (compressed / max(1e-6, mPre));
        }
    }

    bool appliedGloam = (gammaComp > 1.0 && sdrWhiteScRgb > 0.01);
    if (appliedGloam) {
        c2020.r = InverseGloamChannel(c2020.r, sdrWhiteScRgb, gammaComp);
        c2020.g = InverseGloamChannel(c2020.g, sdrWhiteScRgb, gammaComp);
        c2020.b = InverseGloamChannel(c2020.b, sdrWhiteScRgb, gammaComp);
    }

    // Output Mode 1: 10-bit PQ BT.2020 (R10G10B10A2_UNorm, half VRAM of FP16, exact HDMI/DP HDR10 wire format)
    if (outputMode > 0.5) {
        float3 nits = max(c2020, 0.0) * 80.0;
        float3 pq = LinearNitsToPq(nits);
        // Only dither non-zero channels so true OLED black (0.0) stays strictly 0
        float3 dither = TpdfDither10Bit(i.pos.xy) * step(1e-6, nits);
        return float4(saturate(pq + dither), 1.0);
    }

    // Output Mode 0: FP16 linear scRGB fallback (R16G16B16A16_Float, G10_NONE_P709)
    if (peakNitsCap > 1.0 || appliedGloam) {
        c = mul(BT2020_TO_BT709, c2020);
    }

    return float4(c, 1.0);
}
