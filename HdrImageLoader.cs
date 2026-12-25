using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.WIC;

namespace HdrJxrWallpaper;

internal sealed class UltraHdrParams
{
    public Vector3 GainMapMin = Vector3.Zero;
    public Vector3 GainMapMax = Vector3.One;
    public Vector3 Gamma = Vector3.One;
    public Vector3 OffsetSdr = new(1.0f / 64.0f);
    public Vector3 OffsetHdr = new(1.0f / 64.0f);
    public float HdrCapacityMin = 0.0f;
    public float HdrCapacityMax = 1.0f;
    public bool BaseRenditionIsHdr = false;
    public string MetaSource = "XMP";
}

internal sealed class LoadedHdrImage : IDisposable
{
    public ID3D11Texture2D MainTexture = null!;
    public ID3D11ShaderResourceView MainSrv = null!;
    public ID3D11Texture2D? GainMapTexture;
    public ID3D11ShaderResourceView? GainMapSrv;
    public int Width;
    public int Height;
    public ColorPrimaries Primaries = ColorPrimaries.Bt709;
    public TransferFunction Transfer = TransferFunction.LinearScRgb;
    public UltraHdrParams? GainMapParams;
    public float EstimatedPeakNits;
    public string ShortTag = "";
    public string Description = "";

    public void Dispose()
    {
        GainMapSrv?.Dispose();
        GainMapTexture?.Dispose();
        MainSrv?.Dispose();
        MainTexture?.Dispose();
    }
}

internal static class HdrImageLoader
{
    private static readonly byte[] Iso21496Signature = Encoding.ASCII.GetBytes("urn:iso:std:iso:ts:21496:-1\0");

    public static LoadedHdrImage Load(ID3D11Device device, ID3D11DeviceContext ctx, string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Image file not found", path);

        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".hdr")
            return LoadRadianceHdr(device, ctx, path);

        if (ext == ".jpg" || ext == ".jpeg")
        {
            var ultra = TryLoadUltraHdrJpeg(device, ctx, path);
            if (ultra != null)
                return ultra;
        }

        return LoadViaWic(device, ctx, path);
    }

    private static bool IsLinearFloatPixelFormat(Guid fmt)
    {
        return fmt == PixelFormat.Format64bppRGBAHalf
            || fmt == PixelFormat.Format64bppRGBHalf
            || fmt == PixelFormat.Format48bppRGBHalf
            || fmt == PixelFormat.Format128bppRGBAFloat
            || fmt == PixelFormat.Format128bppRGBFloat
            || fmt == PixelFormat.Format96bppRGBFloat
            || fmt == PixelFormat.Format64bppPRGBAHalf
            || fmt == PixelFormat.Format128bppPRGBAFloat;
    }

    private static BitmapTransformOptions ReadExifOrientationTransform(IWICBitmapFrameDecode frame)
    {
        try
        {
            using var reader = frame.MetadataQueryReader;
            if (reader == null) return BitmapTransformOptions.Rotate0;

            string[] queries = { "System.Photo.Orientation", "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}", "/xmp/tiff:Orientation" };
            foreach (var q in queries)
            {
                try
                {
                    object? val = reader.GetMetadataByName(q);
                    if (val == null) continue;
                    int orient = Convert.ToInt32(val, CultureInfo.InvariantCulture);
                    return orient switch
                    {
                        2 => BitmapTransformOptions.FlipHorizontal,
                        3 => BitmapTransformOptions.Rotate180,
                        4 => BitmapTransformOptions.FlipVertical,
                        5 => BitmapTransformOptions.Rotate90 | BitmapTransformOptions.FlipHorizontal,
                        6 => BitmapTransformOptions.Rotate90,
                        7 => BitmapTransformOptions.Rotate270 | BitmapTransformOptions.FlipHorizontal,
                        8 => BitmapTransformOptions.Rotate270,
                        _ => BitmapTransformOptions.Rotate0
                    };
                }
                catch { }
            }
        }
        catch { }
        return BitmapTransformOptions.Rotate0;
    }

    private static unsafe ImageColorInfo? ReadWicIccColorInfo(IWICImagingFactory wic, IWICBitmapFrameDecode frame)
    {
        try
        {
            frame.GetColorContexts(0, null!, out uint ctxCount);
            if (ctxCount == 0 || ctxCount > 16) return null;

            var contexts = new IWICColorContext[ctxCount];
            for (int i = 0; i < ctxCount; i++)
                contexts[i] = wic.CreateColorContext();
            try
            {
                frame.GetColorContexts(ctxCount, contexts, out uint actualCount);
                for (int i = 0; i < actualCount; i++)
                {
                    if (contexts[i].Type == ColorContextType.Profile)
                    {
                        contexts[i].GetProfileBytes(0, null, out uint profLen);
                        if (profLen >= 132 && profLen < 16 * 1024 * 1024)
                        {
                            byte[] bytes = new byte[profLen];
                            fixed (byte* pb = bytes)
                                contexts[i].GetProfileBytes(profLen, pb, out _);
                            var info = ColorMetadataParser.ParseIccProfile(bytes);
                            if (info != null) return info;
                        }
                    }
                }
            }
            finally
            {
                foreach (var c in contexts) c?.Dispose();
            }
        }
        catch { }
        return null;
    }

    private static unsafe LoadedHdrImage LoadViaWic(ID3D11Device device, ID3D11DeviceContext ctx, string path)
    {
        using var wic = new IWICImagingFactory();
        IWICBitmapDecoder decoder;
        try
        {
            decoder = wic.CreateDecoderFromFileName(path, FileAccess.Read, DecodeOptions.CacheOnDemand);
        }
        catch (SharpGen.Runtime.SharpGenException ex) when ((uint)ex.HResult == 0x88982F50)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            throw new InvalidOperationException(Strings.MissingCodecMessage(ext), ex);
        }

        using (decoder)
        using (var frame = decoder.GetFrame(0))
        {
            Guid srcFmt = frame.PixelFormat;
            bool isLinearFloat = IsLinearFloatPixelFormat(srcFmt);

            // Detect color space: container cICP/nclx first, then embedded WIC ICC profile
            var colorInfo = ColorMetadataParser.DetectFromContainer(path) ?? ReadWicIccColorInfo(wic, frame);

            TransferFunction transfer;
            ColorPrimaries primaries;
            string tag;
            if (colorInfo != null && colorInfo.DetectedFromContainer)
            {
                primaries = colorInfo.Primaries;
                transfer = isLinearFloat && colorInfo.Transfer == TransferFunction.Srgb
                    ? TransferFunction.LinearScRgb
                    : colorInfo.Transfer;
                tag = colorInfo.SourceTag;
            }
            else if (isLinearFloat)
            {
                primaries = ColorPrimaries.Bt709;
                transfer = TransferFunction.LinearScRgb;
                tag = "WIC-LinearFloat";
            }
            else
            {
                primaries = ColorPrimaries.Bt709;
                transfer = TransferFunction.Srgb;
                tag = "WIC-sRGB";
            }

            // Apply EXIF Orientation if present (critical for smartphone HDR HEIC / AVIF / JPEG photos)
            var orient = ReadExifOrientationTransform(frame);
            IWICBitmapSource source = frame;
            IWICBitmapFlipRotator? rotator = null;
            try
            {
                if (orient != BitmapTransformOptions.Rotate0)
                {
                    rotator = wic.CreateBitmapFlipRotator();
                    rotator.Initialize(frame, orient);
                    source = rotator;
                }

                var size = source.Size;
                int w = size.Width;
                int h = size.Height;

                bool useFp16 = (transfer == TransferFunction.LinearScRgb);
                Guid targetWicFmt = useFp16 ? PixelFormat.Format64bppRGBAHalf : PixelFormat.Format64bppRGBA;
                Format targetDxgiFmt = useFp16 ? Format.R16G16B16A16_Float : Format.R16G16B16A16_UNorm;

                using var converter = wic.CreateFormatConverter();
                converter.Initialize(source, targetWicFmt);

                uint stride = (uint)(w * 8);
                nuint byteCount = (nuint)stride * (nuint)h;
                void* nativeBuf = NativeMemory.Alloc(byteCount);
                try
                {
                    converter.CopyPixels(new RectI(0, 0, w, h), stride, (uint)byteCount, (nint)nativeBuf);

                    float peakNits = EstimatePeakNits16Bit((ushort*)nativeBuf, w, h, useFp16, transfer);
                    var (tex, srv) = CreateMipmappedTexture(device, ctx, w, h, stride, targetDxgiFmt, (IntPtr)nativeBuf);
                    string shortTag = FormatShortTag(transfer, primaries, peakNits);
                    return new LoadedHdrImage
                    {
                        MainTexture = tex,
                        MainSrv = srv,
                        Width = w,
                        Height = h,
                        Primaries = primaries,
                        Transfer = transfer,
                        EstimatedPeakNits = peakNits,
                        ShortTag = shortTag,
                        Description = $"{Path.GetFileName(path)} ({w}x{h}, {shortTag}, {tag})"
                    };
                }
                finally
                {
                    NativeMemory.Free(nativeBuf);
                }
            }
            finally
            {
                rotator?.Dispose();
            }
        }
    }

    // Pure C# Google Ultra HDR + ISO 21496-1 (Android 14/15, iOS 18+, Lightroom/Photoshop) Gain Map JPEG decoder
    private static unsafe LoadedHdrImage? TryLoadUltraHdrJpeg(ID3D11Device device, ID3D11DeviceContext ctx, string path)
    {
        byte[] fileBytes = File.ReadAllBytes(path);
        if (fileBytes.Length < 4 || fileBytes[0] != 0xFF || fileBytes[1] != 0xD8)
            return null;

        // 1. Find candidate secondary JPEG(s) via MPF directory first, falling back to EOI scan
        var candidates = FindSecondaryJpegCandidates(fileBytes);
        if (candidates.Count == 0)
            return null;

        string primaryXmp = ExtractXmpText(fileBytes, 0);
        int gainStart = -1;
        int gainLen = 0;
        UltraHdrParams? gm = null;

        foreach (var (offset, length) in candidates)
        {
            // Prefer ISO 21496-1 binary APP2 metadata (modern Android 15+, iOS 18+, Adobe)
            gm = TryParseIso21496App2(fileBytes, offset);
            if (gm != null)
            {
                gainStart = offset;
                gainLen = length;
                break;
            }

            // Fallback to XMP hdrgm: metadata in secondary or primary JPEG
            string combinedXmp = ExtractXmpText(fileBytes, offset) + "\n" + primaryXmp;
            if (combinedXmp.Contains("GainMapMax", StringComparison.OrdinalIgnoreCase)
                || combinedXmp.Contains("hdrgm", StringComparison.OrdinalIgnoreCase))
            {
                gm = ParseUltraHdrXmp(combinedXmp);
                if (gm != null)
                {
                    gainStart = offset;
                    gainLen = length;
                    break;
                }
            }
        }

        if (gm == null || gainStart <= 0 || gainLen <= 4)
            return null;

        // 2. Decode primary SDR JPEG (extracting its real ICC primaries & EXIF orientation!) and secondary Gain Map JPEG
        using var wic = new IWICImagingFactory();
        var (w, h, baseTex, baseSrv, primaries, orient) = DecodeJpegMemoryToUnorm(wic, device, ctx, fileBytes, 0, gainStart, applyOrient: null);
        var (_, _, gainTex, gainSrv, _, _) = DecodeJpegMemoryToUnorm(wic, device, ctx, fileBytes, gainStart, gainLen, applyOrient: orient);

        float maxStops = MathF.Max(gm.GainMapMax.X, MathF.Max(gm.GainMapMax.Y, gm.GainMapMax.Z));
        float estPeak = 203.0f * MathF.Pow(2.0f, Math.Clamp(maxStops, 0f, 6f));
        string shortTag = $"UltraHDR/{PrimariesLabel(primaries)} ~{estPeak:F0} nits";

        return new LoadedHdrImage
        {
            MainTexture = baseTex,
            MainSrv = baseSrv,
            GainMapTexture = gainTex,
            GainMapSrv = gainSrv,
            Width = w,
            Height = h,
            Primaries = primaries,
            Transfer = TransferFunction.UltraHdrGainMap,
            GainMapParams = gm,
            EstimatedPeakNits = estPeak,
            ShortTag = shortTag,
            Description = $"{Path.GetFileName(path)} ({w}x{h}, {shortTag}, {gm.MetaSource}, max={maxStops:F2} stops)"
        };
    }

    private static List<(int offset, int length)> FindSecondaryJpegCandidates(byte[] data)
    {
        var results = new List<(int offset, int length)>();
        var seenOffsets = new HashSet<int>();

        // 1. Parse APP2 MPF directory (multi-picture format) in primary JPEG headers
        int pos = 2;
        while (pos + 4 < data.Length)
        {
            if (data[pos] != 0xFF) break;
            while (pos < data.Length && data[pos] == 0xFF) pos++;
            if (pos >= data.Length) break;
            byte marker = data[pos++];

            if (marker == 0xD9 || marker == 0xDA) break;
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
            if (pos + 2 > data.Length) break;

            int segLen = (data[pos] << 8) | data[pos + 1];
            if (segLen < 2 || pos + segLen > data.Length) break;

            if (marker == 0xE2 && segLen > 16)
            {
                int payload = pos + 2;
                if (data[payload] == (byte)'M' && data[payload + 1] == (byte)'P'
                    && data[payload + 2] == (byte)'F' && data[payload + 3] == 0)
                {
                    ParseMpfEntries(data, payload + 4, segLen - 6, results, seenOffsets);
                }
            }
            pos += segLen;
        }

        // 2. Fallback: scan past primary SOS -> EOI for any embedded JPEG SOI (FF D8 FF)
        int eoiPos = FindPrimaryJpegEnd(data);
        if (eoiPos > 0)
        {
            for (int i = eoiPos; i + 3 < data.Length; i++)
            {
                if (data[i] == 0xFF && data[i + 1] == 0xD8 && data[i + 2] == 0xFF && seenOffsets.Add(i))
                {
                    results.Add((i, data.Length - i));
                }
            }
        }

        return results;
    }

    private static void ParseMpfEntries(byte[] data, int tiffStart, int tiffLen, List<(int offset, int length)> results, HashSet<int> seen)
    {
        if (tiffLen < 8 || tiffStart + tiffLen > data.Length) return;
        bool littleEndian;
        if (data[tiffStart] == (byte)'I' && data[tiffStart + 1] == (byte)'I') littleEndian = true;
        else if (data[tiffStart] == (byte)'M' && data[tiffStart + 1] == (byte)'M') littleEndian = false;
        else return;

        ushort ReadU16(int off) => littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(off, 2))
            : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(off, 2));
        uint ReadU32(int off) => littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(off, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(off, 4));

        uint ifdRel = ReadU32(tiffStart + 4);
        int ifdPos = tiffStart + (int)ifdRel;
        if (ifdPos < tiffStart || ifdPos + 2 > tiffStart + tiffLen) return;

        ushort count = ReadU16(ifdPos);
        int entryPos = ifdPos + 2;
        uint numImages = 0;
        int mpEntryOffset = -1;

        for (int i = 0; i < count && entryPos + 12 <= tiffStart + tiffLen; i++, entryPos += 12)
        {
            ushort tag = ReadU16(entryPos);
            if (tag == 0xB001) // NumberOfImages
                numImages = ReadU32(entryPos + 8);
            else if (tag == 0xB002) // MPEntry
                mpEntryOffset = tiffStart + (int)ReadU32(entryPos + 8);
        }

        if (numImages < 2 || numImages > 16 || mpEntryOffset < tiffStart) return;
        for (int i = 1; i < numImages; i++)
        {
            int pos = mpEntryOffset + i * 16;
            if (pos + 16 > tiffStart + tiffLen) break;
            uint imgSize = ReadU32(pos + 4);
            uint imgDataOffset = ReadU32(pos + 8);
            if (imgDataOffset == 0) continue;

            int absOffset = tiffStart + (int)imgDataOffset;
            if (absOffset > 0 && absOffset + 3 < data.Length
                && data[absOffset] == 0xFF && data[absOffset + 1] == 0xD8 && data[absOffset + 2] == 0xFF)
            {
                int clampedLen = imgSize > 0 ? (int)Math.Min(imgSize, (uint)(data.Length - absOffset)) : (data.Length - absOffset);
                if (seen.Add(absOffset))
                    results.Add((absOffset, clampedLen));
            }
        }
    }

    private static int FindPrimaryJpegEnd(byte[] data)
    {
        int pos = 2;
        while (pos + 4 < data.Length)
        {
            if (data[pos] != 0xFF) break;
            while (pos < data.Length && data[pos] == 0xFF) pos++;
            if (pos >= data.Length) break;
            byte marker = data[pos++];

            if (marker == 0xD9) return pos;
            if (marker == 0xDA) // SOS
            {
                while (pos + 1 < data.Length)
                {
                    if (data[pos] == 0xFF && data[pos + 1] == 0xD9)
                        return pos + 2;
                    pos++;
                }
                return -1;
            }
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
            if (pos + 2 > data.Length) break;
            int segLen = (data[pos] << 8) | data[pos + 1];
            if (segLen < 2) break;
            pos += segLen;
        }
        return -1;
    }

    // Parse ISO 21496-1 binary gain map metadata stored in APP2 ("urn:iso:std:iso:ts:21496:-1\0")
    private static UltraHdrParams? TryParseIso21496App2(byte[] data, int startOffset)
    {
        int pos = startOffset + 2;
        while (pos + 4 < data.Length)
        {
            if (data[pos] != 0xFF) break;
            while (pos < data.Length && data[pos] == 0xFF) pos++;
            if (pos >= data.Length) break;
            byte marker = data[pos++];

            if (marker == 0xDA || marker == 0xD9) break;
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
            if (pos + 2 > data.Length) break;

            int segLen = (data[pos] << 8) | data[pos + 1];
            if (segLen < 2 || pos + segLen > data.Length) break;

            if (marker == 0xE2 && segLen > 2 + Iso21496Signature.Length + 20)
            {
                int payOff = pos + 2;
                var segSpan = data.AsSpan(payOff, segLen - 2);
                if (segSpan.StartsWith(Iso21496Signature))
                {
                    var p = segSpan.Slice(Iso21496Signature.Length);
                    if (p.Length >= 5 + 16 + 40)
                    {
                        ushort minVer = BinaryPrimitives.ReadUInt16BigEndian(p[..2]);
                        if (minVer != 0) return null;
                        byte flags = p[4];
                        bool multiChannel = (flags & 0x80) != 0;
                        int chCount = multiChannel ? 3 : 1;
                        int expected = 5 + 16 + chCount * 40;
                        if (p.Length < expected) return null;

                        static float ReadURat(ReadOnlySpan<byte> s, int o)
                        {
                            uint n = BinaryPrimitives.ReadUInt32BigEndian(s.Slice(o, 4));
                            uint d = BinaryPrimitives.ReadUInt32BigEndian(s.Slice(o + 4, 4));
                            return d == 0 ? 0f : (float)n / d;
                        }
                        static float ReadSRat(ReadOnlySpan<byte> s, int o)
                        {
                            int n = BinaryPrimitives.ReadInt32BigEndian(s.Slice(o, 4));
                            uint d = BinaryPrimitives.ReadUInt32BigEndian(s.Slice(o + 4, 4));
                            return d == 0 ? 0f : (float)n / d;
                        }

                        float baseHeadroom = ReadURat(p, 5);
                        float altHeadroom = ReadURat(p, 13);
                        bool baseIsHdr = baseHeadroom > altHeadroom;

                        float[] gMin = new float[3], gMax = new float[3], gGam = new float[3], oBase = new float[3], oAlt = new float[3];
                        int cur = 21;
                        for (int c = 0; c < chCount; c++)
                        {
                            gMin[c] = ReadSRat(p, cur);
                            gMax[c] = ReadSRat(p, cur + 8);
                            gGam[c] = Math.Max(0.01f, ReadURat(p, cur + 16));
                            oBase[c] = ReadSRat(p, cur + 24);
                            oAlt[c] = ReadSRat(p, cur + 32);
                            cur += 40;
                        }
                        if (!multiChannel)
                        {
                            gMin[1] = gMin[2] = gMin[0];
                            gMax[1] = gMax[2] = gMax[0];
                            gGam[1] = gGam[2] = gGam[0];
                            oBase[1] = oBase[2] = oBase[0];
                            oAlt[1] = oAlt[2] = oAlt[0];
                        }

                        return new UltraHdrParams
                        {
                            GainMapMin = new Vector3(gMin[0], gMin[1], gMin[2]),
                            GainMapMax = new Vector3(gMax[0], gMax[1], gMax[2]),
                            Gamma = new Vector3(gGam[0], gGam[1], gGam[2]),
                            OffsetSdr = new Vector3(oBase[0], oBase[1], oBase[2]),
                            OffsetHdr = new Vector3(oAlt[0], oAlt[1], oAlt[2]),
                            HdrCapacityMin = MathF.Min(baseHeadroom, altHeadroom),
                            HdrCapacityMax = MathF.Max(baseHeadroom, altHeadroom),
                            BaseRenditionIsHdr = baseIsHdr,
                            MetaSource = "ISO21496-1"
                        };
                    }
                }
            }
            pos += segLen;
        }
        return null;
    }

    private static string ExtractXmpText(byte[] data, int startOffset)
    {
        var sb = new StringBuilder();
        int pos = startOffset + 2;
        while (pos + 4 < data.Length)
        {
            if (data[pos] != 0xFF) break;
            while (pos < data.Length && data[pos] == 0xFF) pos++;
            if (pos >= data.Length) break;
            byte marker = data[pos++];

            if (marker == 0xDA || marker == 0xD9) break;
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
            if (pos + 2 > data.Length) break;

            int segLen = (data[pos] << 8) | data[pos + 1];
            if (segLen < 2 || pos + segLen > data.Length) break;

            if (marker == 0xE1 && segLen > 31) // APP1
            {
                string hdr = Encoding.ASCII.GetString(data, pos + 2, Math.Min(29, segLen - 2));
                if (hdr.StartsWith("http://ns.adobe.com/xap/1.0/", StringComparison.Ordinal))
                {
                    int payloadOff = pos + 2 + 29;
                    int payloadLen = segLen - 2 - 29;
                    if (payloadLen > 0)
                        sb.AppendLine(Encoding.UTF8.GetString(data, payloadOff, payloadLen));
                }
            }
            pos += segLen;
        }
        return sb.ToString();
    }

    private static UltraHdrParams? ParseUltraHdrXmp(string xmp)
    {
        static Vector3? ReadVec3(string text, string key)
        {
            // 1. Check multi-channel <hdrgm:Key><rdf:Seq><rdf:li>r</rdf:li><rdf:li>g</rdf:li><rdf:li>b</rdf:li></rdf:Seq></hdrgm:Key>
            var block = Regex.Match(text, $@"<hdrgm:{key}[^>]*>(.*?)</hdrgm:{key}>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (block.Success)
            {
                var items = Regex.Matches(block.Groups[1].Value, @"<rdf:li[^>]*>\s*([^<\s]+)", RegexOptions.IgnoreCase);
                if (items.Count >= 3
                    && float.TryParse(items[0].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float r)
                    && float.TryParse(items[1].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float g)
                    && float.TryParse(items[2].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float b))
                {
                    return new Vector3(r, g, b);
                }
                if (items.Count == 1 && float.TryParse(items[0].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float singleLi))
                    return new Vector3(singleLi);
                if (float.TryParse(block.Groups[1].Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float inner))
                    return new Vector3(inner);
            }

            // 2. Attribute form: hdrgm:Key="1.23"
            var attr = Regex.Match(text, $@"hdrgm:{key}\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase);
            if (attr.Success && float.TryParse(attr.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                return new Vector3(v);

            return null;
        }

        static float? ReadScalar(string text, string key)
        {
            var v = ReadVec3(text, key);
            return v?.X;
        }

        var max = ReadVec3(xmp, "GainMapMax");
        if (max == null) return null;

        bool baseIsHdr = Regex.IsMatch(xmp, @"hdrgm:BaseRenditionIsHDR\s*=\s*""True""", RegexOptions.IgnoreCase)
                      || Regex.IsMatch(xmp, @"<hdrgm:BaseRenditionIsHDR[^>]*>\s*True", RegexOptions.IgnoreCase);

        var gamma = ReadVec3(xmp, "Gamma") ?? Vector3.One;
        gamma = new Vector3(Math.Max(0.01f, gamma.X), Math.Max(0.01f, gamma.Y), Math.Max(0.01f, gamma.Z));

        float maxScalar = MathF.Max(max.Value.X, MathF.Max(max.Value.Y, max.Value.Z));
        return new UltraHdrParams
        {
            GainMapMin = ReadVec3(xmp, "GainMapMin") ?? Vector3.Zero,
            GainMapMax = max.Value,
            Gamma = gamma,
            OffsetSdr = ReadVec3(xmp, "OffsetSDR") ?? new Vector3(1.0f / 64.0f),
            OffsetHdr = ReadVec3(xmp, "OffsetHDR") ?? new Vector3(1.0f / 64.0f),
            HdrCapacityMin = ReadScalar(xmp, "HDRCapacityMin") ?? 0.0f,
            HdrCapacityMax = ReadScalar(xmp, "HDRCapacityMax") ?? maxScalar,
            BaseRenditionIsHdr = baseIsHdr,
            MetaSource = "XMP-hdrgm"
        };
    }

    private static unsafe (int w, int h, ID3D11Texture2D tex, ID3D11ShaderResourceView srv, ColorPrimaries primaries, BitmapTransformOptions orient)
        DecodeJpegMemoryToUnorm(
            IWICImagingFactory wic,
            ID3D11Device device,
            ID3D11DeviceContext ctx,
            byte[] fullBytes,
            int offset,
            int length,
            BitmapTransformOptions? applyOrient)
    {
        byte[] slice = new byte[length];
        Buffer.BlockCopy(fullBytes, offset, slice, 0, length);
        using var wicStream = wic.CreateStream(slice);
        using var decoder = wic.CreateDecoderFromStream(wicStream, DecodeOptions.CacheOnDemand);
        using var frame = decoder.GetFrame(0);

        var primaries = ColorPrimaries.Bt709;
        var iccInfo = ReadWicIccColorInfo(wic, frame);
        if (iccInfo != null)
            primaries = iccInfo.Primaries;

        var orient = applyOrient ?? ReadExifOrientationTransform(frame);
        IWICBitmapSource source = frame;
        IWICBitmapFlipRotator? rotator = null;
        try
        {
            if (orient != BitmapTransformOptions.Rotate0)
            {
                rotator = wic.CreateBitmapFlipRotator();
                rotator.Initialize(frame, orient);
                source = rotator;
            }

            var size = source.Size;
            int w = size.Width;
            int h = size.Height;

            using var converter = wic.CreateFormatConverter();
            converter.Initialize(source, PixelFormat.Format32bppRGBA);

            uint stride = (uint)(w * 4);
            nuint byteCount = (nuint)stride * (nuint)h;
            void* buf = NativeMemory.Alloc(byteCount);
            try
            {
                converter.CopyPixels(new RectI(0, 0, w, h), stride, (uint)byteCount, (nint)buf);
                var (tex, srv) = CreateMipmappedTexture(device, ctx, w, h, stride, Format.R8G8B8A8_UNorm, (IntPtr)buf);
                return (w, h, tex, srv, primaries, orient);
            }
            finally
            {
                NativeMemory.Free(buf);
            }
        }
        finally
        {
            rotator?.Dispose();
        }
    }

    // Pure C# Radiance RGBE (.hdr) decoder (supports new adaptive RLE, legacy RLE, uncompressed, and +/-Y orientation)
    private static unsafe LoadedHdrImage LoadRadianceHdr(ID3D11Device device, ID3D11DeviceContext ctx, string path)
    {
        using var rawFs = File.OpenRead(path);
        using var bs = new BufferedStream(rawFs, 65536);

        string ReadAsciiLine()
        {
            var sb = new StringBuilder();
            int b;
            while ((b = bs.ReadByte()) >= 0)
            {
                if (b == '\n') break;
                if (b != '\r') sb.Append((char)b);
            }
            return sb.ToString();
        }

        string magic = ReadAsciiLine();
        if (!magic.StartsWith("#?RADIANCE", StringComparison.Ordinal) && !magic.StartsWith("#?RGBE", StringComparison.Ordinal))
            throw new InvalidDataException("Invalid Radiance HDR header");

        float headerExposure = 1.0f;
        while (bs.Position < bs.Length)
        {
            string line = ReadAsciiLine();
            if (line.Length == 0) break;
            if (line.StartsWith("EXPOSURE=", StringComparison.OrdinalIgnoreCase))
            {
                if (float.TryParse(line.Substring(9).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float e) && e > 0)
                    headerExposure *= e;
            }
        }

        string resLine = ReadAsciiLine();
        var m = Regex.Match(resLine, @"([+-])Y\s+(\d+)\s+([+-])X\s+(\d+)");
        if (!m.Success)
            throw new InvalidDataException($"Unsupported Radiance HDR resolution string: {resLine}");

        bool flipY = m.Groups[1].Value == "+";
        int h = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        bool flipX = m.Groups[3].Value == "-";
        int w = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);

        uint stride = (uint)(w * 8);
        nuint byteCount = (nuint)stride * (nuint)h;
        void* nativeBuf = NativeMemory.Alloc(byteCount);
        try
        {
            ushort* dst = (ushort*)nativeBuf;
            ushort oneHalf = BitConverter.HalfToUInt16Bits((Half)1.0f);
            byte[] scanline = new byte[w * 4];
            float invExp = 1.0f / headerExposure;

            for (int y = 0; y < h; y++)
            {
                int b0 = bs.ReadByte(), b1 = bs.ReadByte(), b2 = bs.ReadByte(), b3 = bs.ReadByte();
                if (b3 < 0) throw new EndOfStreamException("Unexpected EOF in Radiance HDR");

                if (b0 == 2 && b1 == 2 && ((b2 & 0x80) == 0) && (((b2 << 8) | b3) == w))
                {
                    // New-style adaptive RLE (planar R, G, B, E)
                    for (int ch = 0; ch < 4; ch++)
                    {
                        int x = 0;
                        while (x < w)
                        {
                            int code = bs.ReadByte();
                            if (code < 0) throw new EndOfStreamException();
                            if (code > 128)
                            {
                                int count = code - 128;
                                int val = bs.ReadByte();
                                if (val < 0) throw new EndOfStreamException();
                                byte bv = (byte)val;
                                for (int k = 0; k < count && x < w; k++, x++)
                                    scanline[x * 4 + ch] = bv;
                            }
                            else
                            {
                                for (int k = 0; k < code && x < w; k++, x++)
                                {
                                    int val = bs.ReadByte();
                                    if (val < 0) throw new EndOfStreamException();
                                    scanline[x * 4 + ch] = (byte)val;
                                }
                            }
                        }
                    }
                }
                else
                {
                    // Uncompressed or legacy RLE RGBE
                    scanline[0] = (byte)b0; scanline[1] = (byte)b1; scanline[2] = (byte)b2; scanline[3] = (byte)b3;
                    int x = 1;
                    int rshift = 0;
                    while (x < w)
                    {
                        int r = bs.ReadByte(), g = bs.ReadByte(), b = bs.ReadByte(), e = bs.ReadByte();
                        if (e < 0) throw new EndOfStreamException();
                        if (r == 1 && g == 1 && b == 1)
                        {
                            int repeat = e << rshift;
                            rshift += 8;
                            int prev = (x - 1) * 4;
                            for (int k = 0; k < repeat && x < w; k++, x++)
                            {
                                scanline[x * 4] = scanline[prev];
                                scanline[x * 4 + 1] = scanline[prev + 1];
                                scanline[x * 4 + 2] = scanline[prev + 2];
                                scanline[x * 4 + 3] = scanline[prev + 3];
                            }
                        }
                        else
                        {
                            scanline[x * 4] = (byte)r;
                            scanline[x * 4 + 1] = (byte)g;
                            scanline[x * 4 + 2] = (byte)b;
                            scanline[x * 4 + 3] = (byte)e;
                            x++;
                            rshift = 0;
                        }
                    }
                }

                int dstY = flipY ? (h - 1 - y) : y;
                ushort* row = dst + (long)dstY * w * 4;
                for (int x = 0; x < w; x++)
                {
                    int dstX = flipX ? (w - 1 - x) : x;
                    byte r = scanline[x * 4];
                    byte g = scanline[x * 4 + 1];
                    byte b = scanline[x * 4 + 2];
                    byte e = scanline[x * 4 + 3];

                    float rf = 0f, gf = 0f, bf = 0f;
                    if (e != 0)
                    {
                        float f = MathF.ScaleB(1.0f, e - 128 - 8) * invExp;
                        rf = (r + 0.5f) * f;
                        gf = (g + 0.5f) * f;
                        bf = (b + 0.5f) * f;
                    }
                    row[dstX * 4]     = BitConverter.HalfToUInt16Bits((Half)rf);
                    row[dstX * 4 + 1] = BitConverter.HalfToUInt16Bits((Half)gf);
                    row[dstX * 4 + 2] = BitConverter.HalfToUInt16Bits((Half)bf);
                    row[dstX * 4 + 3] = oneHalf;
                }
            }

            float peakNits = EstimatePeakNits16Bit(dst, w, h, isFp16: true, TransferFunction.LinearScRgb);
            var (tex, srv) = CreateMipmappedTexture(device, ctx, w, h, stride, Format.R16G16B16A16_Float, (IntPtr)nativeBuf);
            string shortTag = $"RGBE/Linear ~{peakNits:F0} nits";
            return new LoadedHdrImage
            {
                MainTexture = tex,
                MainSrv = srv,
                Width = w,
                Height = h,
                Primaries = ColorPrimaries.Bt709,
                Transfer = TransferFunction.LinearScRgb,
                EstimatedPeakNits = peakNits,
                ShortTag = shortTag,
                Description = $"{Path.GetFileName(path)} ({w}x{h}, {shortTag})"
            };
        }
        finally
        {
            NativeMemory.Free(nativeBuf);
        }
    }

    // Fast strided sampling (~8000 samples, < 2 ms) to estimate the 99.9th percentile HDR peak luminance in nits
    private static unsafe float EstimatePeakNits16Bit(ushort* buf, int w, int h, bool isFp16, TransferFunction tf)
    {
        if (tf == TransferFunction.Srgb) return 0f;
        int step = Math.Max(1, (int)Math.Sqrt((double)w * h / 8000.0));
        var samples = new List<float>(8192);

        for (int y = 0; y < h; y += step)
        {
            ushort* row = buf + (long)y * w * 4;
            for (int x = 0; x < w; x += step)
            {
                float r, g, b;
                if (isFp16)
                {
                    r = (float)BitConverter.UInt16BitsToHalf(row[x * 4]);
                    g = (float)BitConverter.UInt16BitsToHalf(row[x * 4 + 1]);
                    b = (float)BitConverter.UInt16BitsToHalf(row[x * 4 + 2]);
                    if (!float.IsFinite(r) || !float.IsFinite(g) || !float.IsFinite(b)) continue;
                }
                else
                {
                    r = row[x * 4] / 65535.0f;
                    g = row[x * 4 + 1] / 65535.0f;
                    b = row[x * 4 + 2] / 65535.0f;
                }

                float peakCh = MathF.Max(r, MathF.Max(g, b));
                float nits = tf switch
                {
                    TransferFunction.LinearScRgb => MathF.Max(0f, peakCh) * 80.0f,
                    TransferFunction.PqSt2084 => PqScalarToNits(peakCh),
                    TransferFunction.Hlg => HlgScalarToNits(peakCh),
                    _ => 0f
                };
                samples.Add(nits);
            }
        }

        if (samples.Count == 0) return 0f;
        samples.Sort();
        int idx = Math.Clamp((int)(samples.Count * 0.999), 0, samples.Count - 1);
        return samples[idx];
    }

    private static float PqScalarToNits(float pq)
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

    private static float HlgScalarToNits(float hlg)
    {
        float v = Math.Clamp(hlg, 0f, 1f);
        const float a = 0.17883277f;
        const float b = 0.28466892f;
        const float c = 0.55991073f;
        float scene = v <= 0.5f ? (v * v) / 3.0f : (MathF.Exp((v - c) / a) + b) / 12.0f;
        return MathF.Pow(MathF.Max(scene, 1e-6f), 1.2f) * 1000.0f;
    }

    private static string PrimariesLabel(ColorPrimaries p) => p switch
    {
        ColorPrimaries.Bt2020 => "BT.2020",
        ColorPrimaries.DisplayP3 => "P3",
        _ => "BT.709"
    };

    private static string FormatShortTag(TransferFunction tf, ColorPrimaries cp, float peakNits)
    {
        string t = tf switch
        {
            TransferFunction.LinearScRgb => "scRGB",
            TransferFunction.PqSt2084 => "PQ",
            TransferFunction.Hlg => "HLG",
            TransferFunction.UltraHdrGainMap => "UltraHDR",
            _ => "SDR"
        };
        string baseTag = $"{t}/{PrimariesLabel(cp)}";
        return peakNits >= 10f ? $"{baseTag} ~{peakNits:F0} nits" : baseTag;
    }

    private static (ID3D11Texture2D tex, ID3D11ShaderResourceView srv) CreateMipmappedTexture(
        ID3D11Device device, ID3D11DeviceContext ctx, int w, int h, uint stride, Format fmt, IntPtr ptr)
    {
        var support = device.CheckFormatSupport(fmt);
        bool canAutoMips = (support & FormatSupport.MipAutogen) != 0
                        && (support & FormatSupport.RenderTarget) != 0
                        && (support & FormatSupport.ShaderSample) != 0;

        if (canAutoMips)
        {
            var desc = new Texture2DDescription
            {
                Width = (uint)w,
                Height = (uint)h,
                MipLevels = 0,
                ArraySize = 1,
                Format = fmt,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                MiscFlags = ResourceOptionFlags.GenerateMips
            };
            var tex = device.CreateTexture2D(desc);
            ctx.UpdateSubresource(tex, 0, null, ptr, stride, 0);
            var srv = device.CreateShaderResourceView(tex);
            ctx.GenerateMips(srv);
            return (tex, srv);
        }
        else
        {
            var desc = new Texture2DDescription
            {
                Width = (uint)w,
                Height = (uint)h,
                MipLevels = 1,
                ArraySize = 1,
                Format = fmt,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Immutable,
                BindFlags = BindFlags.ShaderResource
            };
            var init = new SubresourceData(ptr, stride, 0);
            var tex = device.CreateTexture2D(desc, new[] { init });
            var srv = device.CreateShaderResourceView(tex);
            return (tex, srv);
        }
    }
}
