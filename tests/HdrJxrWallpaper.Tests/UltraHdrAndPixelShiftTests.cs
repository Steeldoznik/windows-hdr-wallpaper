using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Text;
using Xunit;

namespace HdrJxrWallpaper.Tests;

public class UltraHdrAndPixelShiftTests
{
    private static readonly byte[] Iso21496Sig = Encoding.ASCII.GetBytes("urn:iso:std:iso:ts:21496:-1\0");

    private static byte[] WrapJpegApp2(byte[] app2Payload)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0xFF, 0xD8 }); // SOI
        ms.Write(new byte[] { 0xFF, 0xE2 }); // APP2
        int segLen = app2Payload.Length + 2;
        ms.WriteByte((byte)(segLen >> 8));
        ms.WriteByte((byte)(segLen & 0xFF));
        ms.Write(app2Payload);
        ms.Write(new byte[] { 0xFF, 0xD9 }); // EOI
        return ms.ToArray();
    }

    private static void WriteU32Be(Stream s, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, v);
        s.Write(b);
    }

    private static void WriteI32Be(Stream s, int v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(b, v);
        s.Write(b);
    }

    [Fact]
    public void Iso21496App2_CommonDenominatorFlag0x08_AndBaseRenditionIsHdr_ParsedCorrectly()
    {
        // Build ISO 21496-1 APP2 with flags = 0x48 (use_base_colour_space | use_common_denominator), single-channel,
        // base_headroom = 2.5 stops, alt_headroom = 0.0 stops -> BaseRenditionIsHdr == true!
        using var pay = new MemoryStream();
        pay.Write(Iso21496Sig);
        pay.Write(new byte[] { 0, 0, 0, 0 }); // minVer=0, writerVer=0
        pay.WriteByte(0x48);                  // flags: use_base_colour_space (0x40) | use_common_denominator (0x08)

        const uint den = 1000u;
        WriteU32Be(pay, den);       // common_denominator
        WriteU32Be(pay, 2500u);     // base_hdr_headroom = 2.5
        WriteU32Be(pay, 0u);        // alt_hdr_headroom = 0.0
        WriteI32Be(pay, -2500);     // gain_map_min = -2.5 (HDR -> SDR direction)
        WriteI32Be(pay, 0);         // gain_map_max = 0.0
        WriteU32Be(pay, 1200u);     // gamma = 1.2
        WriteI32Be(pay, 15);        // base_offset = 0.015
        WriteI32Be(pay, 20);        // alt_offset = 0.020

        byte[] jpeg = WrapJpegApp2(pay.ToArray());
        var parsed = HdrImageLoader.TryParseIso21496App2(jpeg, 0);

        Assert.NotNull(parsed);
        Assert.Equal("ISO21496-1(CD)", parsed!.MetaSource);
        Assert.True(parsed.BaseRenditionIsHdr);
        Assert.True(parsed.UseBaseColourSpace);
        Assert.Equal(0.0f, parsed.HdrCapacityMin, 3);
        Assert.Equal(2.5f, parsed.HdrCapacityMax, 3);
        Assert.Equal(-2.5f, parsed.GainMapMin.X, 3);
        Assert.Equal(0.0f, parsed.GainMapMax.X, 3);
        Assert.Equal(1.2f, parsed.Gamma.X, 3);
        Assert.Equal(0.015f, parsed.OffsetSdr.X, 4); // OffsetSdr holds offsetBase
        Assert.Equal(0.020f, parsed.OffsetHdr.X, 4); // OffsetHdr holds offsetAlt
    }

    [Fact]
    public void Iso21496App2_BackwardDirectionFlag0x04_IsRejected()
    {
        using var pay = new MemoryStream();
        pay.Write(Iso21496Sig);
        pay.Write(new byte[] { 0, 0, 0, 0 });
        pay.WriteByte(0x4C); // backward_direction (0x04) set
        pay.Write(new byte[64]);

        byte[] jpeg = WrapJpegApp2(pay.ToArray());
        Assert.Null(HdrImageLoader.TryParseIso21496App2(jpeg, 0));
    }

    [Fact]
    public void XmpHdrgm_BaseRenditionIsHdr_CanonicalizesDirectionAndSwapsOffsets()
    {
        string xmp = """
            <rdf:Description
                hdrgm:BaseRenditionIsHDR="True"
                hdrgm:GainMapMin="0.0"
                hdrgm:GainMapMax="3.0"
                hdrgm:Gamma="1.0"
                hdrgm:OffsetSDR="0.015625"
                hdrgm:OffsetHDR="0.03125"
                hdrgm:HDRCapacityMin="0.0"
                hdrgm:HDRCapacityMax="3.0" />
            """;

        var parsed = HdrImageLoader.ParseUltraHdrXmp(xmp);
        Assert.NotNull(parsed);
        Assert.True(parsed!.BaseRenditionIsHdr);
        // Canonicalized to base -> alternate direction (HDR -> SDR): negated min/max and swapped base/alt offsets
        Assert.Equal(0.0f, parsed.GainMapMin.X, 4);
        Assert.Equal(-3.0f, parsed.GainMapMax.X, 4);
        Assert.Equal(0.03125f, parsed.OffsetSdr.X, 5); // offsetBase == OffsetHDR
        Assert.Equal(0.015625f, parsed.OffsetHdr.X, 5); // offsetAlt == OffsetSDR
    }

    [Theory]
    [InlineData(3840, 2160, 3840, 2160, "Fill")]
    [InlineData(3840, 2160, 3440, 1440, "Fill")]
    [InlineData(5120, 1440, 5120, 1440, "Fill")]
    [InlineData(2560, 1440, 3440, 1440, "Stretch")]
    public void PixelShift_FillAndStretch_PreservesAspectRatioAndNeverLeaksBlackEdge(
        int imgW, int imgH, int dstW, int dstH, string scaleMode)
    {
        SdrBackdropSync.ComputeUvTransform(imgW, imgH, dstW, dstH, scaleMode,
            out float baseSx, out float baseSy, out float baseOx, out float baseOy);
        float baseAspectRatio = baseSx / baseSy;

        for (int step = 0; step < EngineMath.PixelShiftOrbit.Length; step++)
        {
            EngineMath.ApplyPixelShift(baseSx, baseSy, baseOx, baseOy, dstW, dstH, scaleMode, step,
                out float sx, out float sy, out float ox, out float oy);

            // Uniform scale preserves exact aspect ratio
            Assert.Equal(baseAspectRatio, sx / sy, 5);

            // Screen corners (0,0) and (1,1) map strictly within [0, 1] -> zero black edge leak
            float u0 = ox;
            float v0 = oy;
            float u1 = ox + sx;
            float v1 = oy + sy;
            Assert.InRange(u0, -1e-5f, 1.0f + 1e-5f);
            Assert.InRange(v0, -1e-5f, 1.0f + 1e-5f);
            Assert.InRange(u1, -1e-5f, 1.0f + 1e-5f);
            Assert.InRange(v1, -1e-5f, 1.0f + 1e-5f);
        }
    }

    [Fact]
    public void PixelShift_FitMode_UnderscansWithoutCroppingImageContent()
    {
        SdrBackdropSync.ComputeUvTransform(3840, 2160, 3840, 2160, "Fit",
            out float baseSx, out float baseSy, out float baseOx, out float baseOy);

        for (int step = 0; step < EngineMath.PixelShiftOrbit.Length; step++)
        {
            EngineMath.ApplyPixelShift(baseSx, baseSy, baseOx, baseOy, 3840, 2160, "Fit", step,
                out float sx, out float sy, out float ox, out float oy);

            // In Fit mode, full image [0,1]x[0,1] stays visible inside the screen (u0 <= 0 and u1 >= 1)
            Assert.True(ox <= 1e-5f, $"Fit mode cropped left edge at step {step}: ox={ox}");
            Assert.True(oy <= 1e-5f, $"Fit mode cropped top edge at step {step}: oy={oy}");
            Assert.True(ox + sx >= 1.0f - 1e-5f, $"Fit mode cropped right edge at step {step}: ox+sx={ox + sx}");
            Assert.True(oy + sy >= 1.0f - 1e-5f, $"Fit mode cropped bottom edge at step {step}: oy+sy={oy + sy}");
        }
    }
}
