using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using Xunit;

namespace HdrJxrWallpaper.Tests;

public class ColorMetadataParserTests
{
    private static byte[] BuildPngWithCicp(byte cp, byte tc, byte mc, byte fullRange)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A });
        // cICP chunk: len=4, type='cICP', payload(4), dummy CRC(4)
        Span<byte> lenBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lenBuf, 4);
        ms.Write(lenBuf);
        ms.Write("cICP"u8);
        ms.Write(new[] { cp, tc, mc, fullRange });
        ms.Write(new byte[4]); // CRC
        // IEND chunk
        ms.Write(new byte[] { 0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0, 0, 0, 0 });
        return ms.ToArray();
    }

    private static byte[] WrapIsoBox(string fourCc, byte[] payload)
    {
        byte[] box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box.AsSpan(0, 4), (uint)box.Length);
        Encoding.ASCII.GetBytes(fourCc, box.AsSpan(4, 4));
        Buffer.BlockCopy(payload, 0, box, 8, payload.Length);
        return box;
    }

    private static byte[] Concat(params byte[][] arrays)
    {
        int total = 0;
        foreach (var a in arrays) total += a.Length;
        byte[] res = new byte[total];
        int pos = 0;
        foreach (var a in arrays)
        {
            Buffer.BlockCopy(a, 0, res, pos, a.Length);
            pos += a.Length;
        }
        return res;
    }

    [Fact]
    public void PngCicp_ParsesPqBt2020_FullAndLimitedRange()
    {
        string fullPath = Path.Combine(Path.GetTempPath(), $"cicp_full_{Guid.NewGuid():N}.png");
        string limPath = Path.Combine(Path.GetTempPath(), $"cicp_lim_{Guid.NewGuid():N}.png");
        try
        {
            File.WriteAllBytes(fullPath, BuildPngWithCicp(cp: 9, tc: 16, mc: 0, fullRange: 1));
            File.WriteAllBytes(limPath, BuildPngWithCicp(cp: 9, tc: 16, mc: 0, fullRange: 0));

            var full = ColorMetadataParser.DetectFromContainer(fullPath);
            Assert.NotNull(full);
            Assert.Equal(ColorPrimaries.Bt2020, full!.Primaries);
            Assert.Equal(TransferFunction.PqSt2084, full.Transfer);
            Assert.False(full.IsLimitedRange);

            var lim = ColorMetadataParser.DetectFromContainer(limPath);
            Assert.NotNull(lim);
            Assert.Equal(ColorPrimaries.Bt2020, lim!.Primaries);
            Assert.Equal(TransferFunction.PqSt2084, lim.Transfer);
            Assert.True(lim.IsLimitedRange);
        }
        finally
        {
            if (File.Exists(fullPath)) File.Delete(fullPath);
            if (File.Exists(limPath)) File.Delete(limPath);
        }
    }

    [Fact]
    public void IsoBmffNclx_SelectsPrimaryItem_AndParsesLimitedRangeFlag()
    {
        // Property 1: thumbnail colr (BT.709 sRGB full range)
        byte[] colrThumb = WrapIsoBox("colr", new byte[]
        {
            (byte)'n', (byte)'c', (byte)'l', (byte)'x',
            0, 1,   // cp = BT.709
            0, 13,  // tc = sRGB
            0, 1,   // mc = BT.709
            0x80    // full_range_flag = 1
        });
        // Property 2: primary image colr (BT.2020 PQ limited range -> bit 7 = 0)
        byte[] colrPrimary = WrapIsoBox("colr", new byte[]
        {
            (byte)'n', (byte)'c', (byte)'l', (byte)'x',
            0, 9,   // cp = BT.2020
            0, 16,  // tc = PQ ST.2084
            0, 9,   // mc = BT.2020
            0x00    // full_range_flag = 0 (Limited Range 64-940)
        });
        byte[] ipco = WrapIsoBox("ipco", Concat(colrThumb, colrPrimary));

        // ipma FullBox (v0, flags=0): 2 items -> item 1 uses prop 1 (thumb), item 2 uses prop 2 (primary)
        byte[] ipmaPayload =
        {
            0, 0, 0, 0,             // version=0, flags=0
            0, 0, 0, 2,             // entry_count = 2
            0, 1, 1, 0x81,          // item 1 -> 1 assoc: prop index 1 (essential bit set)
            0, 2, 1, 0x82           // item 2 -> 1 assoc: prop index 2 (essential bit set)
        };
        byte[] ipma = WrapIsoBox("ipma", ipmaPayload);
        byte[] iprp = WrapIsoBox("iprp", Concat(ipco, ipma));

        // pitm FullBox (v0): primary_item_ID = 2
        byte[] pitm = WrapIsoBox("pitm", new byte[] { 0, 0, 0, 0, 0, 2 });

        // meta FullBox: 4 zero bytes + pitm + iprp
        byte[] meta = WrapIsoBox("meta", Concat(new byte[4], pitm, iprp));
        byte[] ftyp = WrapIsoBox("ftyp", Encoding.ASCII.GetBytes("avif\0\0\0\0mif1"));
        byte[] avif = Concat(ftyp, meta);

        string path = Path.Combine(Path.GetTempPath(), $"nclx_{Guid.NewGuid():N}.avif");
        try
        {
            File.WriteAllBytes(path, avif);
            var info = ColorMetadataParser.DetectFromContainer(path);
            Assert.NotNull(info);
            Assert.Equal(ColorPrimaries.Bt2020, info!.Primaries);
            Assert.Equal(TransferFunction.PqSt2084, info.Transfer);
            Assert.True(info.IsLimitedRange);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void IccProfile_ParsesCicpTag_DescTag_AndDisplayP3RedXyz()
    {
        // 1. ICC v4.4 with 'cicp' tag (Display P3, HLG, Limited Range)
        byte[] iccCicp = BuildSingleTagIcc(0x63696370, new byte[]
        {
            (byte)'c', (byte)'i', (byte)'c', (byte)'p',
            0, 0, 0, 0,
            12, // Display P3
            18, // HLG
            0,  // mc
            0   // fullRange = 0 (Limited)
        });
        var c1 = ColorMetadataParser.ParseIccProfile(iccCicp);
        Assert.NotNull(c1);
        Assert.Equal(ColorPrimaries.DisplayP3, c1!.Primaries);
        Assert.Equal(TransferFunction.Hlg, c1.Transfer);
        Assert.True(c1.IsLimitedRange);

        // 2. ICC with 'desc' tag naming "Rec.2020 PQ"
        byte[] ascii = Encoding.ASCII.GetBytes("Rec.2020 PQ HDR\0");
        byte[] descData = new byte[12 + ascii.Length];
        BinaryPrimitives.WriteUInt32BigEndian(descData.AsSpan(0, 4), 0x64657363); // 'desc'
        BinaryPrimitives.WriteUInt32BigEndian(descData.AsSpan(8, 4), (uint)ascii.Length);
        Buffer.BlockCopy(ascii, 0, descData, 12, ascii.Length);
        byte[] iccDesc = BuildSingleTagIcc(0x64657363, descData);

        var c2 = ColorMetadataParser.ParseIccProfile(iccDesc);
        Assert.NotNull(c2);
        Assert.Equal(ColorPrimaries.Bt2020, c2!.Primaries);
        Assert.Equal(TransferFunction.PqSt2084, c2.Transfer);

        // 3. ICC with Display P3 D50 'rXYZ' primary (X ~ 0.5151, Y ~ 0.2412)
        byte[] rxyz = new byte[20];
        BinaryPrimitives.WriteUInt32BigEndian(rxyz.AsSpan(0, 4), 0x58595A20); // 'XYZ '
        BinaryPrimitives.WriteInt32BigEndian(rxyz.AsSpan(8, 4), (int)Math.Round(0.5151 * 65536.0));
        BinaryPrimitives.WriteInt32BigEndian(rxyz.AsSpan(12, 4), (int)Math.Round(0.2412 * 65536.0));
        byte[] iccXyz = BuildSingleTagIcc(0x7258595A, rxyz);

        var c3 = ColorMetadataParser.ParseIccProfile(iccXyz);
        Assert.NotNull(c3);
        Assert.Equal(ColorPrimaries.DisplayP3, c3!.Primaries);
        Assert.Equal(TransferFunction.Srgb, c3.Transfer);
    }

    private static byte[] BuildSingleTagIcc(uint tagSig, byte[] tagData)
    {
        int dataOff = 128 + 4 + 12;
        byte[] icc = new byte[dataOff + tagData.Length];
        BinaryPrimitives.WriteUInt32BigEndian(icc.AsSpan(0, 4), (uint)icc.Length);
        BinaryPrimitives.WriteUInt32BigEndian(icc.AsSpan(128, 4), 1); // 1 tag
        BinaryPrimitives.WriteUInt32BigEndian(icc.AsSpan(132, 4), tagSig);
        BinaryPrimitives.WriteUInt32BigEndian(icc.AsSpan(136, 4), (uint)dataOff);
        BinaryPrimitives.WriteUInt32BigEndian(icc.AsSpan(140, 4), (uint)tagData.Length);
        Buffer.BlockCopy(tagData, 0, icc, dataOff, tagData.Length);
        return icc;
    }
}
