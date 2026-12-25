using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using Xunit;

namespace HdrJxrWallpaper.Tests;

public class OpenExrDecoderTests
{
    private static string WriteTempExr(byte[] bytes)
    {
        string path = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.exr");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static void WriteNullTerm(BinaryWriter bw, string s)
    {
        bw.Write(Encoding.ASCII.GetBytes(s));
        bw.Write((byte)0);
    }

    private static void WriteAttr(BinaryWriter bw, string name, string type, byte[] value)
    {
        WriteNullTerm(bw, name);
        WriteNullTerm(bw, type);
        bw.Write(value.Length);
        bw.Write(value);
    }

    private static byte[] BuildChannelsAttr(params (string name, int pixType)[] channels)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII);
        foreach (var (name, pixType) in channels)
        {
            WriteNullTerm(bw, name);
            bw.Write(pixType);
            bw.Write((byte)0); // pLinear
            bw.Write(new byte[3]); // reserved
            bw.Write(1); // xSampling
            bw.Write(1); // ySampling
        }
        bw.Write((byte)0); // chlist terminator
        return ms.ToArray();
    }

    private static byte[] BuildBox2i(int xMin, int yMin, int xMax, int yMax)
    {
        byte[] b = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0, 4), xMin);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4, 4), yMin);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(8, 4), xMax);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(12, 4), yMax);
        return b;
    }

    private static byte[] BuildChromaticities(float rx, float ry, float gx, float gy, float bx, float by, float wx, float wy)
    {
        byte[] b = new byte[32];
        float[] vals = { rx, ry, gx, gy, bx, by, wx, wy };
        for (int i = 0; i < 8; i++)
            BinaryPrimitives.WriteSingleLittleEndian(b.AsSpan(i * 4, 4), vals[i]);
        return b;
    }

    private static byte[] BuildMinimalExr(
        int width, int height, byte compression,
        (string name, int pixType)[] channels,
        List<(int y, byte[] packed)> chunks,
        byte[]? chromaticities = null,
        float? whiteLuminance = null)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII);

        bw.Write(20000630u); // EXR magic
        bw.Write(2u);        // Version 2 scanline

        WriteAttr(bw, "channels", "chlist", BuildChannelsAttr(channels));
        WriteAttr(bw, "compression", "compression", new[] { compression });
        WriteAttr(bw, "dataWindow", "box2i", BuildBox2i(0, 0, width - 1, height - 1));
        if (chromaticities != null)
            WriteAttr(bw, "chromaticities", "chromaticities", chromaticities);
        if (whiteLuminance.HasValue)
        {
            byte[] wl = new byte[4];
            BinaryPrimitives.WriteSingleLittleEndian(wl, whiteLuminance.Value);
            WriteAttr(bw, "whiteLuminance", "float", wl);
        }
        bw.Write((byte)0); // end of header

        long offsetTablePos = ms.Position;
        for (int i = 0; i < chunks.Count; i++)
            bw.Write(0UL);

        ulong[] offsets = new ulong[chunks.Count];
        for (int i = 0; i < chunks.Count; i++)
        {
            offsets[i] = (ulong)ms.Position;
            bw.Write(chunks[i].y);
            bw.Write(chunks[i].packed.Length);
            bw.Write(chunks[i].packed);
        }

        ms.Position = offsetTablePos;
        foreach (ulong off in offsets)
            bw.Write(off);

        return ms.ToArray();
    }

    // Reference OpenEXR Wenc16 matching ImfWav.cpp
    private static void Wenc16(ushort a, ushort b, out ushort l, out ushort h)
    {
        const int aOffset = 1 << 15;
        const int modMask = (1 << 16) - 1;
        int ao = (a + aOffset) & modMask;
        int m = (ao + b) >> 1;
        int d = ao - b;
        if (d < 0) m = (m + aOffset) & modMask;
        d &= modMask;
        l = (ushort)m;
        h = (ushort)d;
    }

    [Fact]
    public void Wdec16_RoundTripsValuesAbove16384_WithoutOffsetCorruption()
    {
        ushort[] pairs = { 0, 16384, 16385, 20000, 32768, 45000, 60000, 65535 };
        foreach (ushort a in pairs)
        {
            foreach (ushort b in pairs)
            {
                Wenc16(a, b, out ushort l, out ushort h);
                OpenExrDecoder.Wdec16(l, h, out ushort decA, out ushort decB);
                Assert.Equal(a, decA);
                Assert.Equal(b, decB);
            }
        }
    }

    [Fact]
    public void Piz_FullDecode_WithMaxValueAbove16384_TriggeringWdec16_RoundTripsExact()
    {
        // Construct a 2x2 single-channel Y HALF PIZ EXR whose bitmap contains > 16384 distinct entries
        // so ReverseLutFromBitmap returns maxValue >= 16384, forcing Wav2Decode to use Wdec16.
        byte[] bitmap = new byte[8192];
        // Set bits for values 1..17000 (17001 unique entries including implicit 0 -> maxValue = 17000 >= 16384)
        for (int v = 1; v <= 17000; v++)
            bitmap[v >> 3] |= (byte)(1 << (v & 7));

        // 4 pixel HALF values in [1..17000] (all valid positive halfs, e.g. 0x3C00 = 1.0, 0x4000 = 2.0, 0x4200 = 3.0, 0x3800 = 0.5)
        ushort[] orig = { 0x3800, 0x3C00, 0x4000, 0x4200 };
        // Forward LUT index == value itself since every integer 0..17000 is present in bitmap!
        ushort[] wav = (ushort[])orig.Clone();
        // Forward 2x2 Haar wavelet (horizontal first, then vertical - inverse of Wav2Decode)
        Wenc16(wav[0], wav[1], out ushort r0l, out ushort r0h);
        Wenc16(wav[2], wav[3], out ushort r1l, out ushort r1h);
        Wenc16(r0l, r1l, out wav[0], out wav[2]);
        Wenc16(r0h, r1h, out wav[1], out wav[3]);

        // Encode those 4 symbols with a minimal valid canonical Huffman stream (2-bit fixed codes for the 4 symbols)
        int im = int.MaxValue, iM = 0;
        foreach (ushort s in wav) { im = Math.Min(im, s); iM = Math.Max(iM, s); }
        iM = Math.Max(iM + 1, im + 4); // reserve iM as rlc

        byte[] hufStream = BuildSimpleHuffmanStream(im, iM, wav);

        using var chunkMs = new MemoryStream();
        using var cw = new BinaryWriter(chunkMs);
        cw.Write((ushort)0);               // minNonZero
        cw.Write((ushort)(17000 >> 3));    // maxNonZero
        cw.Write(bitmap, 0, (17000 >> 3) + 1);
        cw.Write(hufStream.Length);
        cw.Write(hufStream);

        byte[] exrBytes = BuildMinimalExr(
            width: 2, height: 2, compression: 4, // PIZ
            channels: new[] { ("Y", 1) },
            chunks: new List<(int, byte[])> { (0, chunkMs.ToArray()) });

        string path = WriteTempExr(exrBytes);
        try
        {
            var decoded = OpenExrDecoder.Decode(path);
            Assert.Equal(2, decoded.Width);
            Assert.Equal(2, decoded.Height);
            Assert.Equal("PIZ", decoded.CompressionName);
            for (int i = 0; i < 4; i++)
                Assert.Equal(orig[i], decoded.RgbaHalfPixels[i * 4]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Piz_Huffman58BitLongCode_Crossing64BitBufferBoundary_DecodesAccurately()
    {
        // Build a complete canonical Huffman table with lengths 1,2,3,...,57,58,58 (Kraft sum = 2^58).
        // Emit a 1-bit sym + 13-bit sym so lc == 1 -> next reads bring lc == 17 -> refill stops at lc == 57 for l == 58!
        const int im = 0;
        const int iM = 59; // 0..58 are real symbols, 59 = rlc (unused, length 0)
        int[] lengths = new int[iM + 1];
        for (int len = 1; len <= 57; len++)
            lengths[len - 1] = len; // sym 0 -> len 1, sym 12 -> len 13, sym 56 -> len 57
        lengths[57] = 58;
        lengths[58] = 58;
        lengths[59] = 0; // rlc

        ulong[] hcode = new ulong[(1 << 16) + 1];
        for (int s = im; s <= iM; s++) hcode[s] = (ulong)lengths[s];
        OpenExrDecoder.HufCanonicalCodeTable(hcode);

        // Sequence: sym 0 (len 1), sym 12 (len 13) -> total 14 bits; then sym 58 (len 58), then 8x sym 0 (len 1) so pos < endByte
        int[] seq = { 0, 12, 58, 0, 0, 0, 0, 0, 0, 0, 0 };
        byte[] hufPayload = PackHuffmanWithExplicitLengths(im, iM, lengths, hcode, seq);

        ushort[] outBuf = new ushort[seq.Length];
        OpenExrDecoder.HufUncompress(hufPayload, 0, hufPayload.Length, outBuf, outBuf.Length);

        for (int i = 0; i < seq.Length; i++)
            Assert.Equal((ushort)seq[i], outBuf[i]);
    }

    [Fact]
    public void Piz_KraftInequalityViolation_ThrowsInvalidDataException()
    {
        ulong[] hcode = new ulong[(1 << 16) + 1];
        hcode[0] = 1;
        hcode[1] = 1;
        hcode[2] = 1; // 3 codes of length 1 violates Kraft (3/2 > 1)
        Assert.Throws<InvalidDataException>(() => OpenExrDecoder.HufCanonicalCodeTable(hcode));
    }

    [Fact]
    public void Piz_ManyLongCodesInOneBucket_CompletesFastWithoutQuadraticDos()
    {
        // 4096 symbols all with length 26 (Kraft sum = 4096 * 2^(58-26) = 2^44 << 2^58),
        // all falling into the same 14-bit long-code bucket (prefix 0).
        const int im = 0;
        const int iM = 4096;
        int[] lengths = new int[iM + 1];
        for (int s = 0; s < 4096; s++)
            lengths[s] = 26;
        lengths[iM] = 0;

        ulong[] hcode = new ulong[(1 << 16) + 1];
        for (int s = 0; s <= iM; s++) hcode[s] = (ulong)lengths[s];
        OpenExrDecoder.HufCanonicalCodeTable(hcode);

        int[] seq = { 0, 100, 4095, 2048 };
        byte[] payload = PackHuffmanWithExplicitLengths(im, iM, lengths, hcode, seq);

        var sw = Stopwatch.StartNew();
        ushort[] outBuf = new ushort[seq.Length];
        OpenExrDecoder.HufUncompress(payload, 0, payload.Length, outBuf, outBuf.Length);
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 1500, $"Long-code bucket decode took {sw.ElapsedMilliseconds} ms (possible O(N^2) regression)");
        for (int i = 0; i < seq.Length; i++)
            Assert.Equal((ushort)seq[i], outBuf[i]);
    }

    [Fact]
    public void TruncatedZlibChunk_ThrowsInvalidDataException()
    {
        // Valid zlib header + truncated compressed payload (decodes fewer bytes than expected)
        byte[] tinyZlib;
        using (var ms = new MemoryStream())
        {
            using (var zs = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                zs.Write(new byte[] { 1, 2, 3, 4 }); // Only 4 bytes instead of 24 bytes (4x1 RGBA/RGB HALF)
            tinyZlib = ms.ToArray();
        }

        byte[] exr = BuildMinimalExr(
            width: 4, height: 1, compression: 2, // ZIPS
            channels: new[] { ("B", 1), ("G", 1), ("R", 1) },
            chunks: new List<(int, byte[])> { (0, tinyZlib) });

        string path = WriteTempExr(exr);
        try
        {
            Assert.Throws<InvalidDataException>(() => OpenExrDecoder.Decode(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TruncatedRleChunk_ThrowsInvalidDataException()
    {
        // RLE run of 2 zeros (2 bytes) instead of 24 expected bytes
        byte[] tinyRle = { 0x01, 0x00 };
        byte[] exr = BuildMinimalExr(
            width: 4, height: 1, compression: 1, // RLE
            channels: new[] { ("B", 1), ("G", 1), ("R", 1) },
            chunks: new List<(int, byte[])> { (0, tinyRle) });

        string path = WriteTempExr(exr);
        try
        {
            Assert.Throws<InvalidDataException>(() => OpenExrDecoder.Decode(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void InvalidChannelPixelType_ThrowsInvalidDataException()
    {
        byte[] exr = BuildMinimalExr(
            width: 1, height: 1, compression: 0,
            channels: new[] { ("Y", 99) },
            chunks: new List<(int, byte[])> { (0, new byte[4]) });

        string path = WriteTempExr(exr);
        try
        {
            Assert.Throws<InvalidDataException>(() => OpenExrDecoder.Decode(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ResolutionExceeding100Megapixels_ThrowsInvalidDataException()
    {
        byte[] exr = BuildMinimalExr(
            width: 12000, height: 10000, compression: 0,
            channels: new[] { ("Y", 1) },
            chunks: new List<(int, byte[])>());

        string path = WriteTempExr(exr);
        try
        {
            Assert.Throws<InvalidDataException>(() => OpenExrDecoder.Decode(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void PeakNits_Uses999Percentile_IgnoringSingleHotPixelOutlier()
    {
        const int w = 64, h = 64;
        ushort bgHalf = BitConverter.HalfToUInt16Bits((Half)2.0f);     // 160 nits
        ushort hotHalf = BitConverter.HalfToUInt16Bits((Half)500.0f);  // 40000 nits single pixel

        var chunks = new List<(int, byte[])>(h);
        for (int y = 0; y < h; y++)
        {
            byte[] line = new byte[w * 2];
            for (int x = 0; x < w; x++)
            {
                ushort v = (x == 0 && y == 0) ? hotHalf : bgHalf;
                BinaryPrimitives.WriteUInt16LittleEndian(line.AsSpan(x * 2, 2), v);
            }
            chunks.Add((y, line));
        }

        byte[] exr = BuildMinimalExr(w, h, compression: 0, channels: new[] { ("Y", 1) }, chunks: chunks);
        string path = WriteTempExr(exr);
        try
        {
            var dec = OpenExrDecoder.Decode(path);
            // 99.9th percentile of 4096 pixels (idx 4091) must stay at 160 nits, not 10000 nits
            Assert.InRange(dec.PeakNits, 150f, 170f);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void AcesCgChromaticities_AndWhiteLuminance_AreParsedAndScaled()
    {
        // 1x1 RGB HALF = (1.0, 0.5, 0.25) with ACEScg chromaticities and whiteLuminance = 203.0 nits
        byte[] line = new byte[6];
        // Alphabetical channel order in EXR: B, G, R
        BinaryPrimitives.WriteUInt16LittleEndian(line.AsSpan(0, 2), BitConverter.HalfToUInt16Bits((Half)0.25f));
        BinaryPrimitives.WriteUInt16LittleEndian(line.AsSpan(2, 2), BitConverter.HalfToUInt16Bits((Half)0.5f));
        BinaryPrimitives.WriteUInt16LittleEndian(line.AsSpan(4, 2), BitConverter.HalfToUInt16Bits((Half)1.0f));

        byte[] chroma = BuildChromaticities(0.713f, 0.293f, 0.165f, 0.830f, 0.128f, 0.044f, 0.32168f, 0.33767f);
        byte[] exr = BuildMinimalExr(
            width: 1, height: 1, compression: 0,
            channels: new[] { ("B", 1), ("G", 1), ("R", 1) },
            chunks: new List<(int, byte[])> { (0, line) },
            chromaticities: chroma,
            whiteLuminance: 203.0f);

        string path = WriteTempExr(exr);
        try
        {
            var dec = OpenExrDecoder.Decode(path);
            Assert.Equal(ColorPrimaries.AcesCg, dec.Primaries);
            float r = (float)BitConverter.UInt16BitsToHalf(dec.RgbaHalfPixels[0]);
            float g = (float)BitConverter.UInt16BitsToHalf(dec.RgbaHalfPixels[1]);
            float b = (float)BitConverter.UInt16BitsToHalf(dec.RgbaHalfPixels[2]);
            float expectedScale = 203.0f / 80.0f;
            Assert.InRange(r, expectedScale - 0.02f, expectedScale + 0.02f);
            Assert.InRange(g, expectedScale * 0.5f - 0.02f, expectedScale * 0.5f + 0.02f);
            Assert.InRange(b, expectedScale * 0.25f - 0.02f, expectedScale * 0.25f + 0.02f);
        }
        finally { File.Delete(path); }
    }

    // --- Test Huffman encoder helpers ---

    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = new();
        private ulong _acc;
        private int _bits;
        public int TotalBits { get; private set; }

        public void WriteBits(ulong val, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                _acc = (_acc << 1) | ((val >> i) & 1UL);
                _bits++;
                TotalBits++;
                if (_bits == 8)
                {
                    _bytes.Add((byte)_acc);
                    _acc = 0;
                    _bits = 0;
                }
            }
        }

        public byte[] ToArray()
        {
            var res = new List<byte>(_bytes);
            if (_bits > 0)
                res.Add((byte)(_acc << (8 - _bits)));
            return res.ToArray();
        }
    }

    private static byte[] BuildSimpleHuffmanStream(int im, int iM, ushort[] symbols)
    {
        var distinct = new HashSet<int>();
        foreach (ushort s in symbols) distinct.Add(s);
        int codeLen = Math.Max(1, (int)Math.Ceiling(Math.Log2(Math.Max(2, distinct.Count))));

        int[] lengths = new int[iM + 1];
        foreach (int s in distinct) lengths[s] = codeLen;

        ulong[] hcode = new ulong[(1 << 16) + 1];
        for (int s = im; s <= iM; s++) hcode[s] = (ulong)lengths[s];
        OpenExrDecoder.HufCanonicalCodeTable(hcode);

        int[] seq = new int[symbols.Length];
        for (int i = 0; i < symbols.Length; i++) seq[i] = symbols[i];
        return PackHuffmanWithExplicitLengths(im, iM, lengths, hcode, seq);
    }

    private static byte[] PackHuffmanWithExplicitLengths(int im, int iM, int[] lengths, ulong[] hcode, int[] seq)
    {
        // Pack table using OpenEXR 6-bit length encoding + zero runs
        var tbl = new BitWriter();
        for (int i = im; i <= iM; i++)
        {
            if (lengths[i] == 0)
            {
                int z = 0;
                while (i + z <= iM && lengths[i + z] == 0 && z < 260) z++;
                if (z >= 6)
                {
                    tbl.WriteBits(63, 6); // LongZeroCodeRun
                    tbl.WriteBits((ulong)(z - 6), 8);
                    i += z - 1;
                }
                else if (z >= 2)
                {
                    tbl.WriteBits((ulong)(59 + z - 2), 6); // ShortZeroCodeRun
                    i += z - 1;
                }
                else
                {
                    tbl.WriteBits(0, 6);
                }
            }
            else
            {
                tbl.WriteBits((ulong)lengths[i], 6);
            }
        }
        byte[] tblBytes = tbl.ToArray();

        // Pack encoded symbol bitstream
        var data = new BitWriter();
        foreach (int s in seq)
        {
            int l = (int)(hcode[s] & 63);
            ulong code = hcode[s] >> 6;
            data.WriteBits(code, l);
        }
        byte[] dataBytes = data.ToArray();

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(im);
        bw.Write(iM);
        bw.Write(tblBytes.Length);
        bw.Write(data.TotalBits);
        bw.Write(0); // reserved
        bw.Write(tblBytes);
        bw.Write(dataBytes);
        return ms.ToArray();
    }
}
