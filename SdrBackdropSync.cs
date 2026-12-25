using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace HdrJxrWallpaper;

internal static class SdrBackdropSync
{
    private const string ToneMapShaderSource = @"
cbuffer Params : register(b0) {
    float exposure;
    float transferMode;   // 0=LinearScRgb, 1=sRGB, 2=PQ, 3=HLG, 4=UltraHDR
    float primariesMode;  // 0=BT.709, 1=BT.2020, 2=DisplayP3
    float ultraHdrBaseScRgb;
    float gmMin;
    float gmMax;
    float gmGamma;
    float gmOffsetSdr;
    float gmOffsetHdr;
    float gmWeight;
    float2 pad;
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

float3 HlgToScRgb(float3 hlg, float pMode) {
    const float a = 0.17883277;
    const float b = 0.28466892;
    const float c = 0.55991073;
    float3 lo = (hlg * hlg) / 3.0;
    float3 hi = (exp((hlg - c) / a) + b) / 12.0;
    float3 scene = lerp(hi, lo, step(hlg, 0.5));
    float3 lumaCoeff = (pMode > 0.5 && pMode < 1.5)
        ? float3(0.2627, 0.6780, 0.0593)
        : float3(0.2126, 0.7152, 0.0722);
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

// ITU-R BT.2390 EETF on maxRGB for natural, unclipped SDR taskbar backdrop
float BT2390(float nits) {
    const float srcMax = 1200.0;
    const float dstMax = 180.0;
    float pqSrcMax = LinearToPQScalar(srcMax);
    float E1 = LinearToPQScalar(nits) / pqSrcMax;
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
    float3 raw = srcTex.Sample(linSamp, i.uv).rgb;
    float3 c;

    if (transferMode < 0.5) {
        c = raw;
    } else if (transferMode < 1.5) {
        // Already SDR sRGB -> pass directly with exposure
        return float4(LinearToSrgb(SrgbToLinear(saturate(raw)) * exposure), 1.0);
    } else if (transferMode < 2.5) {
        c = PqToScRgb(saturate(raw));
    } else if (transferMode < 3.5) {
        c = HlgToScRgb(saturate(raw), primariesMode);
    } else {
        float3 sdrLin = SrgbToLinear(saturate(raw));
        float3 gVal = saturate(gainTex.Sample(linSamp, i.uv).rgb);
        float3 logBoost = lerp(gmMin, gmMax, pow(max(gVal, 0.0), 1.0 / max(gmGamma, 0.01)));
        float3 hdrLin = (sdrLin + gmOffsetSdr) * exp2(logBoost * gmWeight) - gmOffsetHdr;
        c = max(hdrLin, 0.0) * ultraHdrBaseScRgb;
    }

    if (primariesMode > 0.5 && primariesMode < 1.5) {
        c = mul(BT2020_TO_BT709, c);
    } else if (primariesMode >= 1.5) {
        c = mul(P3_TO_BT709, c);
    }

    c *= exposure;

    float Y = 0.2126 * c.r + 0.7152 * c.g + 0.0722 * c.b;
    if (Y <= 1e-6) {
        return float4(0, 0, 0, 1);
    }

    // Luminance-preserving gamut map for negative wide-gamut excursions
    float minC = min(c.r, min(c.g, c.b));
    if (minC < 0.0) {
        float t = Y / (Y - minC);
        c = Y + t * (c - Y);
    }

    float M = max(c.r, max(c.g, c.b));
    float mOut = BT2390(M * 80.0);
    c *= (mOut / max(1e-6, M));

    return float4(LinearToSrgb(c), 1.0);
}
";

    [StructLayout(LayoutKind.Sequential)]
    private struct ToneMapParams
    {
        public float Exposure;
        public float TransferMode;
        public float PrimariesMode;
        public float UltraHdrBaseScRgb;
        public float GmMin, GmMax, GmGamma, GmOffsetSdr, GmOffsetHdr, GmWeight;
        public float Pad0, Pad1;
    }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string GetMonitorDevicePathAt(uint monitorIndex);
        uint GetMonitorDevicePathCount();
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID, out RECT displayRect);
    }

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass { }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    public static void SyncForMonitors(
        ID3D11Device device,
        ID3D11DeviceContext ctx,
        ID3D11SamplerState sampler,
        LoadedHdrImage img,
        float exposure,
        List<MonitorTarget> targetMonitors,
        string outputPngPath)
    {
        if (targetMonitors.Count == 0) return;

        // Render clean BT.2390 tone-mapped SDR backdrop on GPU (max 1920px wide for instant speed + crisp taskbar blur)
        int outW = Math.Min(img.Width, 1920);
        int outH = Math.Max(1, (int)Math.Round(outW * (double)img.Height / img.Width));

        Compiler.Compile(ToneMapShaderSource, "VSMain", "tonemap.hlsl", "vs_5_0", out var vsBlob, out var err).CheckError();
        err?.Dispose();
        Compiler.Compile(ToneMapShaderSource, "PSMain", "tonemap.hlsl", "ps_5_0", out var psBlob, out err).CheckError();
        err?.Dispose();

        using var vs = device.CreateVertexShader(vsBlob.AsSpan());
        using var ps = device.CreatePixelShader(psBlob.AsSpan());
        vsBlob.Dispose();
        psBlob.Dispose();

        using var rtTex = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)outW,
            Height = (uint)outH,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget
        });
        using var rtv = device.CreateRenderTargetView(rtTex);

        using var staging = device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)outW,
            Height = (uint)outH,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            CPUAccessFlags = CpuAccessFlags.Read
        });

        float gmMin = 0f, gmMax = 1f, gmGamma = 1f, gmOffSdr = 1f / 64f, gmOffHdr = 1f / 64f, gmWeight = 1f;
        if (img.Transfer == TransferFunction.UltraHdrGainMap && img.GainMapParams != null)
        {
            gmMin = img.GainMapParams.GainMapMin;
            gmMax = img.GainMapParams.GainMapMax;
            gmGamma = img.GainMapParams.Gamma;
            gmOffSdr = img.GainMapParams.OffsetSdr;
            gmOffHdr = img.GainMapParams.OffsetHdr;
        }

        var tp = new ToneMapParams
        {
            Exposure = exposure,
            TransferMode = (float)(int)img.Transfer,
            PrimariesMode = (float)(int)img.Primaries,
            UltraHdrBaseScRgb = 203.0f / 80.0f,
            GmMin = gmMin,
            GmMax = gmMax,
            GmGamma = gmGamma,
            GmOffsetSdr = gmOffSdr,
            GmOffsetHdr = gmOffHdr,
            GmWeight = gmWeight
        };

        using var cb = device.CreateBuffer(new BufferDescription(
            (uint)Marshal.SizeOf<ToneMapParams>(),
            BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic,
            CpuAccessFlags.Write));
        var mappedCb = ctx.Map(cb, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        Marshal.StructureToPtr(tp, mappedCb.DataPointer, false);
        ctx.Unmap(cb, 0);

        ctx.OMSetRenderTargets(rtv);
        ctx.RSSetViewport(new Viewport(0, 0, outW, outH, 0f, 1f));
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.IASetInputLayout(null);
        ctx.VSSetShader(vs);
        ctx.PSSetShader(ps);
        ctx.PSSetConstantBuffer(0, cb);
        ctx.PSSetShaderResource(0, img.MainSrv);
        ctx.PSSetShaderResource(1, img.GainMapSrv ?? img.MainSrv);
        ctx.PSSetSampler(0, sampler);
        ctx.Draw(3, 0);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!);

        ctx.CopyResource(staging, rtTex);

        // Save PNG to AppData (alternate filename so Windows IDesktopWallpaper never ignores same-path update!)
        var mapped = ctx.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            using var bmp = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
            var bd = bmp.LockBits(new Rectangle(0, 0, outW, outH), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = outW * 4;
                byte[] rowBuf = new byte[rowBytes];
                for (int y = 0; y < outH; y++)
                {
                    IntPtr srcRow = IntPtr.Add(mapped.DataPointer, y * (int)mapped.RowPitch);
                    IntPtr dstRow = IntPtr.Add(bd.Scan0, y * bd.Stride);
                    Marshal.Copy(srcRow, rowBuf, 0, rowBytes);
                    Marshal.Copy(rowBuf, 0, dstRow, rowBytes);
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }
            bmp.Save(outputPngPath, ImageFormat.Png);
        }
        finally
        {
            ctx.Unmap(staging, 0);
        }

        // Apply per-monitor via IDesktopWallpaper ONLY to the active HDR target monitor(s)
        var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
        uint count = dw.GetMonitorDevicePathCount();
        int applied = 0;
        for (uint i = 0; i < count; i++)
        {
            string id = dw.GetMonitorDevicePathAt(i);
            try
            {
                dw.GetMonitorRECT(id, out var r);
                var monRect = new Rectangle(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                foreach (var target in targetMonitors)
                {
                    if (target.Bounds == monRect)
                    {
                        dw.SetWallpaper(id, outputPngPath);
                        applied++;
                        break;
                    }
                }
            }
            catch { }
        }
        Program.Log($"SDR Mica/Acrylic backdrop synced ({outW}x{outH}) to {applied} monitor(s)");
    }
}
