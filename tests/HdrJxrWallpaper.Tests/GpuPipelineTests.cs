using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Xunit;
using Xunit.Abstractions;

namespace HdrJxrWallpaper.Tests;

// Real D3D11 GPU verification of v1.4.0 shaders: 10-bit PQ HDR Test Pattern, Limited Range 0.0 black, and per-monitor Peak Nits Cap.
// Runs on real hardware GPU when available (with WARP fallback for headless CI runners).
public class GpuPipelineTests
{
    private readonly ITestOutputHelper _output;

    public GpuPipelineTests(ITestOutputHelper output) => _output = output;

    [StructLayout(LayoutKind.Sequential)]
    private struct ShaderParams
    {
        public float UvScaleX, UvScaleY;
        public float UvOffsetX, UvOffsetY;
        public float Exposure;
        public float TransferMode;
        public float PrimariesMode;
        public float SdrWhiteScRgb;
        public float GammaComp;
        public float GmWeight;
        public float GmBaseIsHdr;
        public float UltraHdrBaseScRgb;
        public float PeakNitsCap;
        public float OutputMode;
        public float DisplayMaxNits;
        public float SrcMaxNits;
        public Vector4 GmMin;
        public Vector4 GmMax;
        public Vector4 GmGamma;
        public Vector4 GmOffsetSdr;
        public Vector4 GmOffsetHdr;
        public Vector4 ExtraParams;
    }

    private static (ID3D11Device dev, ID3D11DeviceContext ctx, string adapterName) CreateDevice()
    {
        try
        {
            ID3D11Device? dev = null;
            ID3D11DeviceContext? ctx = null;
            if (D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 }, out dev, out ctx).Success && dev != null && ctx != null)
            {
                using var dxgiDev = dev.QueryInterface<IDXGIDevice>();
                using var adapter = dxgiDev.GetAdapter();
                return (dev, ctx, adapter.Description.Description);
            }
        }
        catch { }

        ID3D11Device? wDev = null;
        ID3D11DeviceContext? wCtx = null;
        D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport,
            new[] { FeatureLevel.Level_11_0 }, out wDev, out wCtx).CheckError();
        return (wDev!, wCtx!, "WARP");
    }

    private static float PqToNits(float pq)
    {
        float p = Math.Clamp(pq, 0f, 1f);
        const float m1 = 0.1593017578125f;
        const float m2 = 78.84375f;
        const float c1 = 0.8359375f;
        const float c2 = 18.8515625f;
        const float c3 = 18.6875f;
        float pm2 = MathF.Pow(p, 1.0f / m2);
        float num = MathF.Max(0f, pm2 - c1);
        float den = MathF.Max(1e-6f, c2 - c3 * pm2);
        return 10000.0f * MathF.Pow(num / den, 1.0f / m1);
    }

    private static (uint r10, uint g10, uint b10) UnpackR10G10B10A2(uint packed)
    {
        return (packed & 0x3FFu, (packed >> 10) & 0x3FFu, (packed >> 20) & 0x3FFu);
    }

    private static unsafe uint[] RenderPq10(
        ID3D11Device dev, ID3D11DeviceContext ctx,
        int width, int height,
        ShaderParams p,
        ID3D11ShaderResourceView? srv = null)
    {
        using var vs = dev.CreateVertexShader(CompiledShaders.WallpaperVS);
        using var ps = dev.CreatePixelShader(CompiledShaders.WallpaperPS);
        using var cb = dev.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<ShaderParams>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));
        using var samp = dev.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp
        });

        using var rtTex = dev.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R10G10B10A2_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget
        });
        using var rtv = dev.CreateRenderTargetView(rtTex);

        using var staging = dev.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R10G10B10A2_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            CPUAccessFlags = CpuAccessFlags.Read
        });

        var mappedCb = ctx.Map(cb, 0, MapMode.WriteDiscard, Vortice.Direct3D11.MapFlags.None);
        Marshal.StructureToPtr(p, mappedCb.DataPointer, false);
        ctx.Unmap(cb, 0);

        ctx.OMSetRenderTargets(rtv);
        ctx.RSSetViewport(new Viewport(0, 0, width, height, 0f, 1f));
        ctx.ClearRenderTargetView(rtv, new Color4(0, 0, 0, 1));
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.IASetInputLayout(null);
        ctx.VSSetShader(vs);
        ctx.VSSetConstantBuffer(0, cb);
        ctx.PSSetShader(ps);
        ctx.PSSetConstantBuffer(0, cb);
        ctx.PSSetShaderResource(0, srv!);
        ctx.PSSetShaderResource(1, srv!);
        ctx.PSSetSampler(0, samp);
        ctx.Draw(3, 0);
        ctx.OMSetRenderTargets((ID3D11RenderTargetView)null!);

        ctx.CopyResource(staging, rtTex);

        uint[] pixels = new uint[width * height];
        var mapped = ctx.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte* basePtr = (byte*)mapped.DataPointer;
            int pitch = (int)mapped.RowPitch;
            for (int y = 0; y < height; y++)
            {
                uint* row = (uint*)(basePtr + (long)y * pitch);
                for (int x = 0; x < width; x++)
                    pixels[y * width + x] = row[x];
            }
        }
        finally
        {
            ctx.Unmap(staging, 0);
        }
        return pixels;
    }

    private static float SampleAvgNits(uint[] pixels, int w, int h, float normX, float normY)
    {
        int cx = Math.Clamp((int)(normX * w), 2, w - 3);
        int cy = Math.Clamp((int)(normY * h), 2, h - 3);
        double sum = 0;
        int n = 0;
        for (int dy = -2; dy <= 2; dy++)
        {
            for (int dx = -2; dx <= 2; dx++)
            {
                var (r10, g10, b10) = UnpackR10G10B10A2(pixels[(cy + dy) * w + (cx + dx)]);
                float pq = ((r10 + g10 + b10) / 3.0f) / 1023.0f;
                sum += PqToNits(pq);
                n++;
            }
        }
        return (float)(sum / n);
    }

    [Fact]
    public void GpuVerify_HdrTestPattern_AndPerMonitorPeakCap_AndLimitedRangeBlack()
    {
        var (dev, ctx, adapter) = CreateDevice();
        _output.WriteLine($"GPU Test Adapter: {adapter}");
        using (dev)
        using (ctx)
        {
            const int W = 400, H = 200;

            // 1. Procedural 10-bit HDR Test Pattern (native unlimited Peak Cap)
            var testParams = new ShaderParams
            {
                UvScaleX = 1f, UvScaleY = 1f,
                Exposure = 1f,
                SdrWhiteScRgb = 2.5f,
                OutputMode = 1f, // PQ10 BT.2020
                DisplayMaxNits = 1000f,
                SrcMaxNits = 1000f,
                ExtraParams = new Vector4(0f, 1f, 0f, 0f)
            };
            var pxNative = RenderPq10(dev, ctx, W, H, testParams);

            // Pure OLED 0.0 black center of Band 1 (x=0.5, y=0.10): MUST be strictly 0 (zero dither lift)
            var (bR, bG, bB) = UnpackR10G10B10A2(pxNative[(int)(0.10 * H) * W + (int)(0.50 * W)]);
            Assert.Equal(0u, bR);
            Assert.Equal(0u, bG);
            Assert.Equal(0u, bB);

            // Band 2: 0..10 nits ramp at x=0.50 (5 nits) and x=0.90 (~9.3 nits)
            float nitsMidRamp = SampleAvgNits(pxNative, W, H, 0.50f, 0.26f);
            Assert.InRange(nitsMidRamp, 4.3f, 5.7f);

            // Band 3: 100 / 203 / 400 / 1000 nit calibrated patches (centers of 4 slots across [0.04, 0.96])
            float p100 = SampleAvgNits(pxNative, W, H, 0.04f + 0.125f * 0.92f, 0.58f);
            float p203 = SampleAvgNits(pxNative, W, H, 0.04f + 0.375f * 0.92f, 0.58f);
            float p400 = SampleAvgNits(pxNative, W, H, 0.04f + 0.625f * 0.92f, 0.58f);
            float p1000 = SampleAvgNits(pxNative, W, H, 0.04f + 0.875f * 0.92f, 0.58f);
            _output.WriteLine($"HDR Test Patches (native): 100={p100:F1}, 203={p203:F1}, 400={p400:F1}, 1000={p1000:F1} nits");

            Assert.InRange(p100, 96f, 104f);
            Assert.InRange(p203, 196f, 210f);
            Assert.InRange(p400, 388f, 412f);
            Assert.InRange(p1000, 970f, 1030f);

            // 2. Per-monitor Peak Nits Cap = 250 nits (simulating OLED desktop monitor vs 1000-nit HDR TV)
            var cappedParams = testParams;
            cappedParams.PeakNitsCap = 250f;
            var pxCapped = RenderPq10(dev, ctx, W, H, cappedParams);
            float p100Capped = SampleAvgNits(pxCapped, W, H, 0.04f + 0.125f * 0.92f, 0.58f);
            float p1000Capped = SampleAvgNits(pxCapped, W, H, 0.04f + 0.875f * 0.92f, 0.58f);
            _output.WriteLine($"HDR Test Patches (PeakCap=250): 100={p100Capped:F1}, 1000={p1000Capped:F1} nits");
            Assert.InRange(p100Capped, 96f, 104f);    // Below knee (187.5 nits): untouched
            Assert.InRange(p1000Capped, 210f, 252f);  // Smoothly rolled off <= 250 nits

            // 3. VideoFullRangeFlag = Limited Range (input 64/1023 -> strict 0.0 OLED black!)
            ushort limBlack16 = (ushort)Math.Round((64.0 / 1023.0) * 65535.0);
            ushort[] texPixels = new ushort[4 * 4 * 4];
            for (int i = 0; i < 16; i++)
            {
                texPixels[i * 4] = limBlack16;
                texPixels[i * 4 + 1] = limBlack16;
                texPixels[i * 4 + 2] = limBlack16;
                texPixels[i * 4 + 3] = 65535;
            }
            unsafe
            {
                fixed (ushort* pTex = texPixels)
                {
                    using var srcTex = dev.CreateTexture2D(new Texture2DDescription
                    {
                        Width = 4, Height = 4, MipLevels = 1, ArraySize = 1,
                        Format = Format.R16G16B16A16_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Immutable,
                        BindFlags = BindFlags.ShaderResource
                    }, new[] { new SubresourceData((IntPtr)pTex, 4 * 8, 0) });
                    using var srv = dev.CreateShaderResourceView(srcTex);

                    // Without Limited Range expansion: 64/1023 in PQ produces raised gray (> 0)
                    var fullRangeParams = new ShaderParams
                    {
                        UvScaleX = 1f, UvScaleY = 1f,
                        Exposure = 1f,
                        TransferMode = 2f, // PQ
                        PrimariesMode = 1f, // BT.2020
                        SdrWhiteScRgb = 2.5f,
                        OutputMode = 1f,
                        DisplayMaxNits = 1000f,
                        ExtraParams = new Vector4(0f, 0f, 0f, 0f)
                    };
                    var pxRaised = RenderPq10(dev, ctx, 16, 16, fullRangeParams, srv);
                    var (rRaised, _, _) = UnpackR10G10B10A2(pxRaised[8 * 16 + 8]);
                    Assert.True(rRaised >= 50u, $"Expected raised PQ code without limited-range flag, got {rRaised}");

                    // With Limited Range flag (extraParams.x = 1): 64/1023 expands cleanly to strict 0.0 OLED black
                    fullRangeParams.ExtraParams = new Vector4(1f, 0f, 0f, 0f);
                    var pxTrueBlack = RenderPq10(dev, ctx, 16, 16, fullRangeParams, srv);
                    var (rLim, gLim, bLim) = UnpackR10G10B10A2(pxTrueBlack[8 * 16 + 8]);
                    _output.WriteLine($"Limited Range 64/1023 PQ -> FullRangeCode={rRaised}, ExpandedCode=({rLim},{gLim},{bLim})");
                    Assert.Equal(0u, rLim);
                    Assert.Equal(0u, gLim);
                    Assert.Equal(0u, bLim);
                }
            }
        }
    }
}
