using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace HdrJxrWallpaper;

// Pure C# OpenEXR 2.0 single-part scanline decoder (NO_COMPRESSION, RLE, ZIPS, ZIP, PIZ, PXR24).
// Supports HALF (16-bit float) and FLOAT (32-bit float) RGB/RGBA channels + header chromaticities.
internal static class OpenExrDecoder
{
    private const uint ExrMagic = 20000630;
    private const int MaxDimension = 16384;
    private const long MaxTotalPixels = 100_000_000L; // 100 MP (~800 MB RGBA16F max, avoids 2 GB CLR single-object OOM)
    private const long MaxFileBytes = 512L * 1024 * 1024;
    private const int MaxUncompressedChunkBytes = 256 * 1024 * 1024;

    private const int CompNone = 0;
    private const int CompRle = 1;
    private const int CompZips = 2;
    private const int CompZip = 3;
    private const int CompPiz = 4;
    private const int CompPxr24 = 6;

    private const int PixelUint = 0;
    private const int PixelHalf = 1;
    private const int PixelFloat = 2;

    private sealed class ExrChannel
    {
        public string Name = "";
        public int PixelType;
        public int XSampling = 1;
        public int YSampling = 1;
        public int BytesPerPixel => PixelType == PixelHalf ? 2 : 4;
    }

    public readonly record struct DecodedExr(int Width, int Height, ushort[] RgbaHalfPixels, ColorPrimaries Primaries, float PeakNits, string CompressionName);

    public static DecodedExr Decode(string path)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists)
            throw new FileNotFoundException("OpenEXR file not found", path);
        if (fi.Length < 32 || fi.Length > MaxFileBytes)
            throw new InvalidDataException($"OpenEXR file size ({fi.Length} bytes) is outside supported bounds.");

        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: false);

        uint magic = br.ReadUInt32();
        if (magic != ExrMagic)
            throw new InvalidDataException("Not a valid OpenEXR file (bad magic).");

        uint versionField = br.ReadUInt32();
        uint version = versionField & 0xFF;
        bool isTiled = (versionField & 0x200) != 0;
        bool isDeep = (versionField & 0x800) != 0;
        bool isMultiPart = (versionField & 0x1000) != 0;

        if (version != 2)
            throw new NotSupportedException($"Unsupported OpenEXR version {version}.");
        if (isTiled || isDeep || isMultiPart)
            throw new NotSupportedException("Tiled, deep, and multi-part OpenEXR files are not yet supported (use scanline EXR).");

        var channels = new List<ExrChannel>();
        int compression = CompNone;
        int xMin = 0, yMin = 0, xMax = -1, yMax = -1;
        bool hasDataWindow = false;
        ColorPrimaries primaries = ColorPrimaries.Bt709;
        float whiteLuminanceScale = 1.0f;

        // Parse header attributes until empty attribute name (0x00)
        while (true)
        {
            string attrName = ReadNullTerminatedAscii(br, 256);
            if (attrName.Length == 0) break;

            string attrType = ReadNullTerminatedAscii(br, 256);
            int attrSize = br.ReadInt32();
            if (attrSize < 0 || fs.Position + attrSize > fs.Length)
                throw new InvalidDataException($"Corrupt OpenEXR attribute '{attrName}' size={attrSize}.");

            long attrEnd = fs.Position + attrSize;

            if (attrName == "channels" && attrType == "chlist")
            {
                while (fs.Position < attrEnd)
                {
                    string chName = ReadNullTerminatedAscii(br, 256);
                    if (chName.Length == 0) break;
                    int pixType = br.ReadInt32();
                    if (pixType != PixelUint && pixType != PixelHalf && pixType != PixelFloat)
                        throw new InvalidDataException($"Unsupported OpenEXR channel '{chName}' pixel type {pixType}.");
                    br.ReadByte(); // pLinear
                    br.ReadBytes(3); // reserved
                    int xSamp = br.ReadInt32();
                    int ySamp = br.ReadInt32();
                    channels.Add(new ExrChannel
                    {
                        Name = chName,
                        PixelType = pixType,
                        XSampling = Math.Max(1, xSamp),
                        YSampling = Math.Max(1, ySamp)
                    });
                }
            }
            else if (attrName == "compression" && attrSize >= 1)
            {
                compression = br.ReadByte();
            }
            else if (attrName == "dataWindow" && attrSize >= 16)
            {
                xMin = br.ReadInt32();
                yMin = br.ReadInt32();
                xMax = br.ReadInt32();
                yMax = br.ReadInt32();
                hasDataWindow = true;
            }
            else if (attrName == "chromaticities" && attrSize >= 32)
            {
                float rx = br.ReadSingle();
                float ry = br.ReadSingle();
                float gx = br.ReadSingle();
                float gy = br.ReadSingle();
                float bx = br.ReadSingle();
                float by = br.ReadSingle();
                _ = br.ReadSingle(); // wx
                _ = br.ReadSingle(); // wy
                primaries = ClassifyChromaticities(rx, ry, gx, gy, bx, by);
            }
            else if (attrName == "whiteLuminance" && attrType == "float" && attrSize >= 4)
            {
                float wl = br.ReadSingle();
                if (float.IsFinite(wl) && wl >= 1.0f && wl <= 10000.0f)
                    whiteLuminanceScale = wl / 80.0f;
            }

            fs.Position = attrEnd;
        }

        if (!hasDataWindow)
            throw new InvalidDataException("OpenEXR missing dataWindow attribute.");

        long widthL = (long)xMax - xMin + 1;
        long heightL = (long)yMax - yMin + 1;
        if (widthL <= 0 || heightL <= 0 || widthL > MaxDimension || heightL > MaxDimension)
            throw new InvalidDataException($"OpenEXR dimensions {widthL}x{heightL} exceed supported bounds (1..{MaxDimension}).");
        if (widthL * heightL > MaxTotalPixels)
            throw new InvalidDataException($"OpenEXR resolution {widthL}x{heightL} ({widthL * heightL / 1_000_000.0:F1} MP) exceeds the 100 MP safety limit.");

        int width = (int)widthL;
        int height = (int)heightL;

        if (channels.Count == 0)
            throw new InvalidDataException("OpenEXR header contains no channels.");

        foreach (var ch in channels)
        {
            if (ch.XSampling != 1 || ch.YSampling != 1)
                throw new NotSupportedException($"Subsampled OpenEXR channel '{ch.Name}' ({ch.XSampling}x{ch.YSampling}) is not supported.");
        }

        int rIdx = FindChannel(channels, "R");
        int gIdx = FindChannel(channels, "G");
        int bIdx = FindChannel(channels, "B");
        int yIdx = FindChannel(channels, "Y");
        bool isGray = (rIdx < 0 || gIdx < 0 || bIdx < 0) && yIdx >= 0;
        if (!isGray && (rIdx < 0 || gIdx < 0 || bIdx < 0))
            throw new NotSupportedException("OpenEXR does not contain R, G, B (or Y) channels.");

        int linesPerChunk = compression switch
        {
            CompNone => 1,
            CompRle => 1,
            CompZips => 1,
            CompZip => 16,
            CompPiz => 32,
            CompPxr24 => 16,
            _ => throw new NotSupportedException($"OpenEXR compression mode {compression} is not supported (supported: None, RLE, ZIPS, ZIP, PIZ, PXR24).")
        };

        string compName = compression switch
        {
            CompNone => "None",
            CompRle => "RLE",
            CompZips => "ZIPS",
            CompZip => "ZIP",
            CompPiz => "PIZ",
            CompPxr24 => "PXR24",
            _ => $"Comp{compression}"
        };

        int chunkCount = (height + linesPerChunk - 1) / linesPerChunk;
        if (fs.Position + (long)chunkCount * 8 > fs.Length)
            throw new InvalidDataException("Truncated OpenEXR offset table.");

        ulong[] offsets = new ulong[chunkCount];
        for (int i = 0; i < chunkCount; i++)
            offsets[i] = br.ReadUInt64();

        int bytesPerScanline = 0;
        foreach (var ch in channels)
        {
            checked { bytesPerScanline += width * ch.BytesPerPixel; }
        }

        // Precompute byte offset of each channel within a single planar scanline
        int[] chScanlineOffset = new int[channels.Count];
        int running = 0;
        for (int c = 0; c < channels.Count; c++)
        {
            chScanlineOffset[c] = running;
            running += width * channels[c].BytesPerPixel;
        }

        ushort[] rgbaHalf;
        checked { rgbaHalf = new ushort[width * height * 4]; }
        ushort halfOne = BitConverter.HalfToUInt16Bits((Half)1.0f);

        for (int ci = 0; ci < chunkCount; ci++)
        {
            long chunkPos = (long)offsets[ci];
            if (chunkPos < 0 || chunkPos + 8 > fs.Length)
                throw new InvalidDataException($"Invalid OpenEXR chunk offset at index {ci}.");

            fs.Position = chunkPos;
            int chunkY = br.ReadInt32();
            int packedSize = br.ReadInt32();
            if (packedSize < 0 || packedSize > MaxUncompressedChunkBytes || fs.Position + packedSize > fs.Length)
                throw new InvalidDataException($"Invalid OpenEXR chunk size {packedSize} at y={chunkY}.");

            int yStart = chunkY - yMin;
            if (yStart < 0 || yStart >= height)
                continue;
            int numLines = Math.Min(linesPerChunk, height - yStart);

            int expectedRawBytes;
            checked { expectedRawBytes = bytesPerScanline * numLines; }
            if (expectedRawBytes <= 0 || expectedRawBytes > MaxUncompressedChunkBytes)
                throw new InvalidDataException($"OpenEXR chunk size {expectedRawBytes} exceeds safety limit.");

            byte[] packed = br.ReadBytes(packedSize);
            if (packed.Length != packedSize)
                throw new InvalidDataException($"Truncated OpenEXR chunk at y={chunkY} ({packed.Length} < {packedSize}).");
            byte[] raw;

            if (compression == CompNone || packedSize == expectedRawBytes)
            {
                raw = packed;
            }
            else if (compression == CompRle)
            {
                byte[] dec = DecompressRle(packed, expectedRawBytes);
                UnpredictAndDeinterleave(dec);
                raw = dec;
            }
            else if (compression == CompZips || compression == CompZip)
            {
                byte[] dec = DecompressZlib(packed, expectedRawBytes);
                UnpredictAndDeinterleave(dec);
                raw = dec;
            }
            else if (compression == CompPxr24)
            {
                raw = DecompressPxr24(packed, channels, width, numLines, expectedRawBytes);
            }
            else if (compression == CompPiz)
            {
                raw = DecompressPiz(packed, channels, width, numLines, expectedRawBytes);
            }
            else
            {
                throw new NotSupportedException($"OpenEXR compression {compression} not supported.");
            }

            if (raw.Length < expectedRawBytes)
                throw new InvalidDataException($"Decompressed OpenEXR chunk too short ({raw.Length} < {expectedRawBytes}).");

            // Copy planar scanlines into interleaved RGBA16F (linear scRGB: 1.0 = 80 nits)
            for (int ly = 0; ly < numLines; ly++)
            {
                int rowBase = ly * bytesPerScanline;
                int dstRow = (yStart + ly) * width * 4;

                if (isGray)
                {
                    int offY = rowBase + chScanlineOffset[yIdx];
                    int ptY = channels[yIdx].PixelType;
                    for (int x = 0; x < width; x++)
                    {
                        float v = SanitizeFloat(ReadPixel(raw, offY, x, ptY) * whiteLuminanceScale);
                        ushort hv = BitConverter.HalfToUInt16Bits((Half)v);
                        int dst = dstRow + x * 4;
                        rgbaHalf[dst] = hv;
                        rgbaHalf[dst + 1] = hv;
                        rgbaHalf[dst + 2] = hv;
                        rgbaHalf[dst + 3] = halfOne;
                    }
                }
                else
                {
                    int offR = rowBase + chScanlineOffset[rIdx];
                    int offG = rowBase + chScanlineOffset[gIdx];
                    int offB = rowBase + chScanlineOffset[bIdx];
                    int ptR = channels[rIdx].PixelType;
                    int ptG = channels[gIdx].PixelType;
                    int ptB = channels[bIdx].PixelType;

                    for (int x = 0; x < width; x++)
                    {
                        float r = SanitizeFloat(ReadPixel(raw, offR, x, ptR) * whiteLuminanceScale);
                        float g = SanitizeFloat(ReadPixel(raw, offG, x, ptG) * whiteLuminanceScale);
                        float b = SanitizeFloat(ReadPixel(raw, offB, x, ptB) * whiteLuminanceScale);

                        int dst = dstRow + x * 4;
                        rgbaHalf[dst] = BitConverter.HalfToUInt16Bits((Half)r);
                        rgbaHalf[dst + 1] = BitConverter.HalfToUInt16Bits((Half)g);
                        rgbaHalf[dst + 2] = BitConverter.HalfToUInt16Bits((Half)b);
                        rgbaHalf[dst + 3] = halfOne;
                    }
                }
            }
        }

        float peakNits = EstimatePeakNitsPercentile999(rgbaHalf, width, height);
        return new DecodedExr(width, height, rgbaHalf, primaries, peakNits, compName);
    }

    private static float EstimatePeakNitsPercentile999(ushort[] rgbaHalf, int width, int height)
    {
        int step = Math.Max(1, (int)Math.Sqrt((double)width * height / 8000.0));
        var samples = new List<float>(8192);
        for (int y = 0; y < height; y += step)
        {
            long rowBase = (long)y * width * 4;
            for (int x = 0; x < width; x += step)
            {
                long idx = rowBase + (long)x * 4;
                float r = (float)BitConverter.UInt16BitsToHalf(rgbaHalf[idx]);
                float g = (float)BitConverter.UInt16BitsToHalf(rgbaHalf[idx + 1]);
                float b = (float)BitConverter.UInt16BitsToHalf(rgbaHalf[idx + 2]);
                if (!float.IsFinite(r) || !float.IsFinite(g) || !float.IsFinite(b)) continue;
                float m = MathF.Max(0f, MathF.Max(r, MathF.Max(g, b)));
                samples.Add(m * 80.0f);
            }
        }
        if (samples.Count == 0) return 80.0f;
        samples.Sort();
        int pIdx = Math.Clamp((int)(samples.Count * 0.999), 0, samples.Count - 1);
        return Math.Clamp(samples[pIdx], 80.0f, 10000.0f);
    }

    private static float ReadPixel(byte[] raw, int channelStart, int x, int pixelType)
    {
        if (pixelType == PixelHalf)
        {
            ushort bits = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(channelStart + x * 2, 2));
            return (float)BitConverter.UInt16BitsToHalf(bits);
        }
        if (pixelType == PixelFloat)
        {
            return BinaryPrimitives.ReadSingleLittleEndian(raw.AsSpan(channelStart + x * 4, 4));
        }
        // UINT fallback
        return BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(channelStart + x * 4, 4)) / (float)uint.MaxValue;
    }

    private static float SanitizeFloat(float v)
    {
        if (!float.IsFinite(v) || v < 0f) return 0f;
        return MathF.Min(v, 65504f);
    }

    private static int FindChannel(List<ExrChannel> channels, string name)
    {
        for (int i = 0; i < channels.Count; i++)
        {
            if (channels[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        // Also match "layer.R" suffix if a single RGBA layer is named
        for (int i = 0; i < channels.Count; i++)
        {
            if (channels[i].Name.EndsWith("." + name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    internal static ColorPrimaries ClassifyChromaticities(float rx, float ry, float gx, float gy, float bx, float by)
    {
        // ACEScg (AP1 D60): R(0.713, 0.293) G(0.165, 0.830) B(0.128, 0.044)
        if (MathF.Abs(rx - 0.713f) < 0.015f && MathF.Abs(gy - 0.830f) < 0.02f)
            return ColorPrimaries.AcesCg;
        // BT.2020: R(0.708, 0.292) G(0.170, 0.797) B(0.131, 0.046)
        if (MathF.Abs(rx - 0.708f) < 0.015f && MathF.Abs(gy - 0.797f) < 0.02f)
            return ColorPrimaries.Bt2020;
        // Display P3: R(0.680, 0.320) G(0.265, 0.690) B(0.150, 0.060)
        if (MathF.Abs(rx - 0.680f) < 0.015f && MathF.Abs(gy - 0.690f) < 0.02f)
            return ColorPrimaries.DisplayP3;
        return ColorPrimaries.Bt709;
    }

    private static string ReadNullTerminatedAscii(BinaryReader br, int maxLen)
    {
        var sb = new StringBuilder(32);
        for (int i = 0; i < maxLen; i++)
        {
            byte b = br.ReadByte();
            if (b == 0) return sb.ToString();
            sb.Append((char)b);
        }
        throw new InvalidDataException("OpenEXR header string exceeds maximum length.");
    }

    private static byte[] DecompressZlib(byte[] packed, int expectedSize)
    {
        using var ms = new MemoryStream(packed, writable: false);
        using var zlib = new ZLibStream(ms, CompressionMode.Decompress);
        byte[] output = new byte[expectedSize];
        int offset = 0;
        while (offset < expectedSize)
        {
            int n = zlib.Read(output, offset, expectedSize - offset);
            if (n <= 0) break;
            offset += n;
        }
        if (offset != expectedSize)
            throw new InvalidDataException($"Truncated OpenEXR zlib stream ({offset} < {expectedSize} bytes).");
        return output;
    }

    private static byte[] DecompressRle(byte[] packed, int expectedSize)
    {
        byte[] output = new byte[expectedSize];
        int src = 0, dst = 0;
        while (src < packed.Length && dst < expectedSize)
        {
            sbyte count = unchecked((sbyte)packed[src++]);
            if (count < 0)
            {
                int lit = -count;
                if (src + lit > packed.Length || dst + lit > expectedSize)
                    throw new InvalidDataException("OpenEXR RLE literal overflow.");
                Buffer.BlockCopy(packed, src, output, dst, lit);
                src += lit;
                dst += lit;
            }
            else
            {
                int run = count + 1;
                if (src >= packed.Length || dst + run > expectedSize)
                    throw new InvalidDataException("OpenEXR RLE run overflow.");
                byte val = packed[src++];
                output.AsSpan(dst, run).Fill(val);
                dst += run;
            }
        }
        if (dst != expectedSize)
            throw new InvalidDataException($"Truncated OpenEXR RLE stream ({dst} < {expectedSize} bytes).");
        return output;
    }

    // OpenEXR predictor + even/odd byte re-interleaving used by RLE, ZIPS, and ZIP
    private static void UnpredictAndDeinterleave(byte[] data)
    {
        int len = data.Length;
        // 1. Undo delta predictor
        for (int i = 1; i < len; i++)
        {
            int d = data[i - 1] + data[i] - 128;
            data[i] = unchecked((byte)d);
        }

        // 2. Interleave first half (even indices) and second half (odd indices)
        byte[] tmp = new byte[len];
        int t1 = 0;
        int t2 = (len + 1) / 2;
        int s = 0;
        while (true)
        {
            if (s < len) tmp[s++] = data[t1++]; else break;
            if (s < len) tmp[s++] = data[t2++]; else break;
        }
        Buffer.BlockCopy(tmp, 0, data, 0, len);
    }

    private static byte[] DecompressPxr24(byte[] packed, List<ExrChannel> channels, int width, int numLines, int expectedRawBytes)
    {
        // PXR24 stores HALF as 2 bytes, FLOAT as 3 bytes (top 24 bits), UINT as 4 bytes, delta-coded per channel then zlib-compressed
        int pxrScanlineBytes = 0;
        foreach (var ch in channels)
            pxrScanlineBytes += width * (ch.PixelType == PixelHalf ? 2 : ch.PixelType == PixelFloat ? 3 : 4);

        byte[] dec = DecompressZlib(packed, pxrScanlineBytes * numLines);
        byte[] output = new byte[expectedRawBytes];

        int srcPos = 0;
        int dstPos = 0;
        for (int y = 0; y < numLines; y++)
        {
            foreach (var ch in channels)
            {
                if (ch.PixelType == PixelHalf)
                {
                    int b0 = srcPos;
                    int b1 = srcPos + width;
                    srcPos += width * 2;
                    uint pixel = 0;
                    for (int x = 0; x < width; x++)
                    {
                        uint diff = ((uint)dec[b0 + x] << 8) | dec[b1 + x];
                        pixel += diff;
                        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(dstPos, 2), (ushort)pixel);
                        dstPos += 2;
                    }
                }
                else if (ch.PixelType == PixelFloat)
                {
                    int b0 = srcPos;
                    int b1 = srcPos + width;
                    int b2 = srcPos + width * 2;
                    srcPos += width * 3;
                    uint pixel = 0;
                    for (int x = 0; x < width; x++)
                    {
                        uint diff = ((uint)dec[b0 + x] << 24) | ((uint)dec[b1 + x] << 16) | ((uint)dec[b2 + x] << 8);
                        pixel += diff;
                        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(dstPos, 4), pixel);
                        dstPos += 4;
                    }
                }
                else
                {
                    int b0 = srcPos;
                    int b1 = srcPos + width;
                    int b2 = srcPos + width * 2;
                    int b3 = srcPos + width * 3;
                    srcPos += width * 4;
                    uint pixel = 0;
                    for (int x = 0; x < width; x++)
                    {
                        uint diff = ((uint)dec[b0 + x] << 24) | ((uint)dec[b1 + x] << 16) | ((uint)dec[b2 + x] << 8) | dec[b3 + x];
                        pixel += diff;
                        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(dstPos, 4), pixel);
                        dstPos += 4;
                    }
                }
            }
        }
        return output;
    }

    // --- OpenEXR PIZ Decompression (Bitmap LUT + Canonical Huffman + 2D 16-bit Haar Wavelet) ---

    private const int BitmapSize = 8192;
    private const int UShortRange = 65536;
    private const int HufEncBits = 16;
    private const int HufDecBits = 14;
    private const int HufEncSize = (1 << HufEncBits) + 1;
    private const int HufDecSize = 1 << HufDecBits;
    private const int HufDecMask = HufDecSize - 1;
    private const int ShortCodeBits = 6;
    private const int LongZeroCodeRun = 63;
    private const int ShortZeroCodeRun = 59;
    private const int ShortestLongRun = 2 + LongZeroCodeRun - ShortZeroCodeRun;

    private struct HufDecEntry
    {
        public int Len;
        public int Lit;
        public List<int>? LongCodes;
    }

    private static byte[] DecompressPiz(byte[] packed, List<ExrChannel> channels, int width, int numLines, int expectedRawBytes)
    {
        if (packed.Length < 4)
            throw new InvalidDataException("Truncated PIZ chunk.");

        int pos = 0;
        ushort minNonZero = BinaryPrimitives.ReadUInt16LittleEndian(packed.AsSpan(pos, 2)); pos += 2;
        ushort maxNonZero = BinaryPrimitives.ReadUInt16LittleEndian(packed.AsSpan(pos, 2)); pos += 2;

        if (maxNonZero >= BitmapSize)
            throw new InvalidDataException("Invalid PIZ bitmap range.");

        byte[] bitmap = new byte[BitmapSize];
        if (minNonZero <= maxNonZero)
        {
            int len = maxNonZero - minNonZero + 1;
            if (pos + len > packed.Length)
                throw new InvalidDataException("Truncated PIZ bitmap.");
            Buffer.BlockCopy(packed, pos, bitmap, minNonZero, len);
            pos += len;
        }

        ushort[] lut = new ushort[UShortRange];
        ushort maxValue = ReverseLutFromBitmap(bitmap, lut);

        if (pos + 4 > packed.Length)
            throw new InvalidDataException("Truncated PIZ Huffman length.");
        int hufLen = BinaryPrimitives.ReadInt32LittleEndian(packed.AsSpan(pos, 4)); pos += 4;
        if (hufLen < 0 || pos + hufLen > packed.Length)
            throw new InvalidDataException("Invalid PIZ Huffman payload length.");

        int totalU16 = expectedRawBytes / 2;
        ushort[] buf = new ushort[totalU16];
        HufUncompress(packed, pos, hufLen, buf, totalU16);

        // Apply inverse 2D wavelet per channel (in channel-contiguous layout)
        int chOffsetU16 = 0;
        foreach (var ch in channels)
        {
            int nSamplesPerPixel = ch.BytesPerPixel / 2; // 1 for HALF, 2 for FLOAT/UINT
            for (int s = 0; s < nSamplesPerPixel; s++)
            {
                Wav2Decode(buf, chOffsetU16 + s, width, nSamplesPerPixel, numLines, width * nSamplesPerPixel, maxValue);
            }
            chOffsetU16 += width * numLines * nSamplesPerPixel;
        }

        // Apply reverse LUT
        for (int i = 0; i < totalU16; i++)
            buf[i] = lut[buf[i]];

        // Reorder from channel-contiguous PIZ order back to planar scanline-interleaved EXR order
        byte[] output = new byte[expectedRawBytes];
        int[] chBufStart = new int[channels.Count];
        int runU16 = 0;
        for (int c = 0; c < channels.Count; c++)
        {
            chBufStart[c] = runU16;
            runU16 += width * numLines * (channels[c].BytesPerPixel / 2);
        }

        int dst = 0;
        for (int y = 0; y < numLines; y++)
        {
            for (int c = 0; c < channels.Count; c++)
            {
                int rowU16 = width * (channels[c].BytesPerPixel / 2);
                int srcU16 = chBufStart[c] + y * rowU16;
                for (int k = 0; k < rowU16; k++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(dst, 2), buf[srcU16 + k]);
                    dst += 2;
                }
            }
        }
        return output;
    }

    private static ushort ReverseLutFromBitmap(byte[] bitmap, ushort[] lut)
    {
        int k = 0;
        for (int i = 0; i < UShortRange; i++)
        {
            if (i == 0 || (bitmap[i >> 3] & (1 << (i & 7))) != 0)
                lut[k++] = (ushort)i;
        }
        int n = k - 1;
        while (k < UShortRange)
            lut[k++] = 0;
        return (ushort)Math.Max(0, n);
    }

    internal static void HufUncompress(byte[] compressed, int offset, int nCompressed, ushort[] raw, int nRaw)
    {
        if (nCompressed == 0)
        {
            if (nRaw != 0) throw new InvalidDataException("Empty PIZ Huffman stream.");
            return;
        }
        if (nCompressed < 20)
            throw new InvalidDataException("Truncated PIZ Huffman header.");

        int im = BinaryPrimitives.ReadInt32LittleEndian(compressed.AsSpan(offset, 4));
        int iM = BinaryPrimitives.ReadInt32LittleEndian(compressed.AsSpan(offset + 4, 4));
        // offset+8 is tableLength (unused), offset+12 is nBits, offset+16 is reserved
        int nBits = BinaryPrimitives.ReadInt32LittleEndian(compressed.AsSpan(offset + 12, 4));

        if (im < 0 || im >= HufEncSize || iM < 0 || iM >= HufEncSize || im > iM)
            throw new InvalidDataException("Invalid PIZ Huffman symbol range.");

        ulong[] freq = new ulong[HufEncSize];
        int ptr = offset + 20;
        int end = offset + nCompressed;

        HufUnpackEncTable(compressed, ref ptr, end, im, iM, freq);
        if (nBits < 0 || nBits > (long)(end - ptr) * 8L)
            throw new InvalidDataException("PIZ Huffman bit count out of range.");

        HufCanonicalCodeTable(freq);
        var decTable = HufBuildDecTable(freq, im, iM);
        HufDecode(freq, decTable, compressed, ptr, nBits, iM, raw, nRaw);
    }

    private static void HufUnpackEncTable(byte[] src, ref int pos, int end, int im, int iM, ulong[] hcode)
    {
        ulong c = 0;
        int lc = 0;

        for (int i = im; i <= iM; i++)
        {
            int l = (int)GetBits(ShortCodeBits, ref c, ref lc, src, ref pos, end);
            hcode[i] = (ulong)l;

            if (l == LongZeroCodeRun)
            {
                int zerun = (int)GetBits(8, ref c, ref lc, src, ref pos, end) + ShortestLongRun;
                if (i + zerun > iM + 1)
                    throw new InvalidDataException("PIZ Huffman table overflow (long zero run).");
                for (int k = 0; k < zerun; k++)
                    hcode[i + k] = 0;
                i += zerun - 1;
            }
            else if (l >= ShortZeroCodeRun)
            {
                int zerun = l - ShortZeroCodeRun + 2;
                if (i + zerun > iM + 1)
                    throw new InvalidDataException("PIZ Huffman table overflow (short zero run).");
                for (int k = 0; k < zerun; k++)
                    hcode[i + k] = 0;
                i += zerun - 1;
            }
        }
    }

    private static ulong GetBits(int nBits, ref ulong c, ref int lc, byte[] src, ref int pos, int end)
    {
        while (lc < nBits)
        {
            if (pos >= end)
                throw new InvalidDataException("Unexpected end of PIZ Huffman bitstream.");
            c = (c << 8) | src[pos++];
            lc += 8;
        }
        lc -= nBits;
        return (c >> lc) & ((1UL << nBits) - 1UL);
    }

    internal static void HufCanonicalCodeTable(ulong[] hcode)
    {
        ulong[] n = new ulong[59];
        for (int i = 0; i < HufEncSize; i++)
        {
            int len = (int)hcode[i];
            if (len < 0 || len > 58) throw new InvalidDataException("Invalid PIZ Huffman code length.");
            n[len]++;
        }

        // Validate Kraft inequality: sum(n[i] * 2^(58-i)) <= 2^58
        const ulong kraftLimit = 1UL << 58;
        ulong kraftSum = 0;
        for (int i = 1; i <= 58; i++)
        {
            if (n[i] == 0) continue;
            ulong weight = 1UL << (58 - i);
            if (n[i] > (kraftLimit - kraftSum) / weight)
                throw new InvalidDataException("Invalid PIZ Huffman table (violates Kraft inequality).");
            kraftSum += n[i] * weight;
        }

        ulong c = 0;
        for (int i = 58; i > 0; i--)
        {
            ulong nc = (c + n[i]) >> 1;
            n[i] = c;
            c = nc;
        }

        for (int i = 0; i < HufEncSize; i++)
        {
            int l = (int)hcode[i];
            if (l > 0)
            {
                ulong code = n[l]++;
                if (code >= (1UL << l))
                    throw new InvalidDataException("Invalid PIZ Huffman canonical code overflow.");
                hcode[i] = (uint)l | (code << 6);
            }
        }
    }

    private static HufDecEntry[] HufBuildDecTable(ulong[] hcode, int im, int iM)
    {
        var table = new HufDecEntry[HufDecSize];
        for (int i = im; i <= iM; i++)
        {
            ulong c = hcode[i] >> 6;
            int l = (int)(hcode[i] & 63);
            if (l == 0) continue;

            if (l > HufDecBits)
            {
                ulong idxU = c >> (l - HufDecBits);
                if (idxU >= HufDecSize)
                    throw new InvalidDataException("PIZ Huffman long code index out of range.");
                int idx = (int)idxU;
                if (table[idx].Len != 0)
                    throw new InvalidDataException("Invalid PIZ Huffman decoding table.");
                var longs = table[idx].LongCodes;
                if (longs == null)
                {
                    longs = new List<int>(4);
                    table[idx].LongCodes = longs;
                }
                longs.Add(i);
            }
            else
            {
                int shift = HufDecBits - l;
                ulong startU = c << shift;
                int count = 1 << shift;
                if (startU + (ulong)count > HufDecSize)
                    throw new InvalidDataException("PIZ Huffman short code index out of range.");
                int start = (int)startU;
                for (int j = 0; j < count; j++)
                {
                    if (table[start + j].Len != 0 || table[start + j].LongCodes != null)
                        throw new InvalidDataException("Invalid PIZ Huffman decoding table (prefix collision).");
                    table[start + j].Len = l;
                    table[start + j].Lit = i;
                }
            }
        }
        return table;
    }

    private static void HufDecode(
        ulong[] hcode,
        HufDecEntry[] decTable,
        byte[] src,
        int pos,
        int nBits,
        int rlc,
        ushort[] outBuf,
        int nOut)
    {
        ulong c = 0;
        int lc = 0;
        int outIdx = 0;
        int endByte = pos + (nBits + 7) / 8;

        void EmitSymbol(int sym)
        {
            if (sym == rlc)
            {
                if (lc < 8)
                {
                    if (pos < endByte) { c = (c << 8) | src[pos++]; lc += 8; }
                }
                if (lc < 8) throw new InvalidDataException("Truncated PIZ RLE count.");
                lc -= 8;
                int cs = (int)((c >> lc) & 0xFF);
                if (outIdx == 0 || outIdx + cs > nOut)
                    throw new InvalidDataException("Invalid PIZ RLE repeat.");
                ushort prev = outBuf[outIdx - 1];
                for (int k = 0; k < cs; k++)
                    outBuf[outIdx++] = prev;
            }
            else
            {
                if (outIdx >= nOut)
                    throw new InvalidDataException("PIZ Huffman output overflow.");
                outBuf[outIdx++] = (ushort)sym;
            }
        }

        while (pos < endByte)
        {
            c = (c << 8) | src[pos++];
            lc += 8;

            while (lc >= HufDecBits)
            {
                int idx = (int)((c >> (lc - HufDecBits)) & HufDecMask);
                ref var pl = ref decTable[idx];
                if (pl.Len > 0)
                {
                    lc -= pl.Len;
                    EmitSymbol(pl.Lit);
                }
                else
                {
                    var longs = pl.LongCodes;
                    if (longs == null)
                        throw new InvalidDataException("Invalid PIZ Huffman code.");

                    int found = -1;
                    for (int j = 0; j < longs.Count; j++)
                    {
                        int sym = longs[j];
                        int l = (int)(hcode[sym] & 63);
                        ulong targetCode = hcode[sym] >> 6;

                        // Fill buffer safely without ever overflowing 64-bit c (lc <= 56 -> lc + 8 <= 64)
                        while (lc < l && lc <= 56 && pos < endByte)
                        {
                            c = (c << 8) | src[pos++];
                            lc += 8;
                        }

                        if (lc >= l)
                        {
                            if (((c >> (lc - l)) & ((1UL << l) - 1UL)) == targetCode)
                            {
                                lc -= l;
                                found = sym;
                                break;
                            }
                        }
                        else if (lc > 56 && l - lc <= 8 && pos < endByte)
                        {
                            // Exact peek across the 64-bit boundary (e.g. lc == 57, l == 58) without dropping MSB
                            int need = l - lc;
                            ulong hi = c & ((1UL << lc) - 1UL);
                            ulong lo = (ulong)(src[pos] >> (8 - need));
                            if (((hi << need) | lo) == targetCode)
                            {
                                int rem = 8 - need;
                                c = (ulong)(src[pos++] & ((1 << rem) - 1));
                                lc = rem;
                                found = sym;
                                break;
                            }
                        }
                    }
                    if (found < 0)
                        throw new InvalidDataException("Unmatched long PIZ Huffman code.");
                    EmitSymbol(found);
                }
            }
        }

        // Flush remaining bits in last byte
        int trailingPad = (8 - nBits) & 7;
        c >>= trailingPad;
        lc -= trailingPad;
        if (lc < 0)
            throw new InvalidDataException("PIZ Huffman bitstream overrun.");

        while (lc > 0 && outIdx < nOut)
        {
            int idx = (int)((c << (HufDecBits - lc)) & HufDecMask);
            ref var pl = ref decTable[idx];
            if (pl.Len > 0 && pl.Len <= lc)
            {
                lc -= pl.Len;
                EmitSymbol(pl.Lit);
            }
            else
            {
                throw new InvalidDataException("Truncated trailing PIZ Huffman code.");
            }
        }

        if (outIdx != nOut)
            throw new InvalidDataException($"PIZ Huffman decoded {outIdx} symbols, expected {nOut}.");
    }

    // 2D 16-bit Haar inverse wavelet transform (OpenEXR wdec14 / wdec16)
    private static void Wav2Decode(ushort[] buf, int baseIdx, int nx, int ox, int ny, int oy, ushort mx)
    {
        bool w14 = mx < (1 << 14);
        int n = Math.Min(nx, ny);
        int p = 1;
        while (p <= n) p <<= 1;
        p >>= 1;
        int p2 = p;
        p >>= 1;

        while (p >= 1)
        {
            int py = baseIdx;
            int ey = baseIdx + oy * (ny - p2);
            int oy1 = oy * p;
            int oy2 = oy * p2;
            int ox1 = ox * p;
            int ox2 = ox * p2;

            for (; py <= ey; py += oy2)
            {
                int px = py;
                int ex = py + ox * (nx - p2);

                for (; px <= ex; px += ox2)
                {
                    int p01 = px + ox1;
                    int p10 = px + oy1;
                    int p11 = p10 + ox1;

                    ushort i00, i01, i10, i11;
                    if (w14)
                    {
                        Wdec14(buf[px], buf[p10], out i00, out i10);
                        Wdec14(buf[p01], buf[p11], out i01, out i11);
                        Wdec14(i00, i01, out buf[px], out buf[p01]);
                        Wdec14(i10, i11, out buf[p10], out buf[p11]);
                    }
                    else
                    {
                        Wdec16(buf[px], buf[p10], out i00, out i10);
                        Wdec16(buf[p01], buf[p11], out i01, out i11);
                        Wdec16(i00, i01, out buf[px], out buf[p01]);
                        Wdec16(i10, i11, out buf[p10], out buf[p11]);
                    }
                }

                if ((nx & p) != 0)
                {
                    int p10 = px + oy1;
                    if (w14) Wdec14(buf[px], buf[p10], out buf[px], out buf[p10]);
                    else Wdec16(buf[px], buf[p10], out buf[px], out buf[p10]);
                }
            }

            if ((ny & p) != 0)
            {
                int px = py;
                int ex = py + ox * (nx - p2);
                for (; px <= ex; px += ox2)
                {
                    int p01 = px + ox1;
                    if (w14) Wdec14(buf[px], buf[p01], out buf[px], out buf[p01]);
                    else Wdec16(buf[px], buf[p01], out buf[px], out buf[p01]);
                }
            }

            p2 = p;
            p >>= 1;
        }
    }

    private static void Wdec14(ushort l, ushort h, out ushort a, out ushort b)
    {
        short ls = unchecked((short)l);
        short hs = unchecked((short)h);
        int hi = hs;
        int ai = ls + (hi & 1) + (hi >> 1);
        a = unchecked((ushort)ai);
        b = unchecked((ushort)(ai - hi));
    }

    internal static void Wdec16(ushort l, ushort h, out ushort a, out ushort b)
    {
        const int aOffset = 1 << 15;
        const int modMask = (1 << 16) - 1;
        int m = l;
        int d = h;
        int bb = (m - (d >> 1)) & modMask;
        int aa = (d + bb - aOffset) & modMask;
        b = (ushort)bb;
        a = (ushort)aa;
    }
}
