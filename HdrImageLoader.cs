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
    public bool UseBaseColourSpace = true;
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
    public bool IsLimitedRange;
    public bool IsPreLinearized;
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
    private const int MaxTextureDim = 16384; // D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION
    private const long MaxUltraHdrFileBytes = 128L * 1024 * 1024;
    private static readonly byte[] Iso21496Signature = Encoding.ASCII.GetBytes("urn:iso:std:iso:ts:21496:-1\0");

    private static void ValidateDimensions(int w, int h, int bytesPerPixel, out uint stride, out nuint byteCount)
    {
        if (w <= 0 || h <= 0 || w > MaxTextureDim || h > MaxTextureDim)
            throw new InvalidDataException($"Image dimensions {w}x{h} exceed supported D3D11 bounds (1..{MaxTextureDim}).");

        checked
        {
            ulong s = (ulong)w * (ulong)bytesPerPixel;
            ulong total = s * (ulong)h;
            if (s > uint.MaxValue || total > uint.MaxValue)
                throw new InvalidDataException($"Image buffer size ({w}x{h}, {bytesPerPixel} Bpp) exceeds safe limits.");
            stride = (uint)s;
            byteCount = (nuint)total;
        }
    }

    public static LoadedHdrImage Load(ID3D11Device device, ID3D11DeviceContext ctx, string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Image file not found", path);

        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".hdr")
            return LoadRadianceHdr(device, ctx, path);
        if (ext == ".exr")
            return LoadOpenExr(device, ctx, path);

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

    private static bool Is8BitSourcePixelFormat(Guid fmt)
    {
        return fmt == PixelFormat.Format32bppBGR
            || fmt == PixelFormat.Format32bppBGRA
            || fmt == PixelFormat.Format32bppPBGRA
            || fmt == PixelFormat.Format32bppRGBA
            || fmt == PixelFormat.Format32bppPRGBA
            || fmt == PixelFormat.Format24bppBGR
            || fmt == PixelFormat.Format24bppRGB
            || fmt == PixelFormat.Format8bppGray
            || fmt == PixelFormat.Format8bppIndexed
            || fmt == PixelFormat.Format4bppIndexed
            || fmt == PixelFormat.Format1bppIndexed;
    }

    private static readonly Lazy<ushort[]> SrgbFullToHalfLut = new(() => Build16BitLinearLut(TransferFunction.Srgb, limitedRange: false));
    private static readonly Lazy<ushort[]> SrgbLimitedToHalfLut = new(() => Build16BitLinearLut(TransferFunction.Srgb, limitedRange: true));
    private static readonly Lazy<ushort[]> PqFullToHalfLut = new(() => Build16BitLinearLut(TransferFunction.PqSt2084, limitedRange: false));
    private static readonly Lazy<ushort[]> PqLimitedToHalfLut = new(() => Build16BitLinearLut(TransferFunction.PqSt2084, limitedRange: true));
    private static readonly Lazy<ushort[]> HlgFullToHalfLut = new(() => Build16BitLinearLut(TransferFunction.Hlg, limitedRange: false));
    private static readonly Lazy<ushort[]> HlgLimitedToHalfLut = new(() => Build16BitLinearLut(TransferFunction.Hlg, limitedRange: true));

    private static ushort[] Build16BitLinearLut(TransferFunction tf, bool limitedRange)
    {
        var lut = new ushort[65536];
        const float lo = 16.0f / 255.0f;
        float hi = (tf == TransferFunction.PqSt2084 || tf == TransferFunction.Hlg)
            ? (940.0f / 1023.0f)
            : (235.0f / 255.0f);
        float invSpan = 1.0f / (hi - lo);

        for (int i = 0; i < 65536; i++)
        {
            float v = i / 65535.0f;
            if (limitedRange)
                v = Math.Clamp((v - lo) * invSpan, 0f, 1f);

            float lin = tf switch
            {
                TransferFunction.Srgb => v <= 0.04045f ? (v / 12.92f) : MathF.Pow((v + 0.055f) / 1.055f, 2.4f),
                TransferFunction.PqSt2084 => PqScalarToNits(v) / 80.0f,
                TransferFunction.Hlg => HlgInvOetfScalar(v),
                _ => v
            };
            lut[i] = BitConverter.HalfToUInt16Bits((Half)Math.Clamp(lin, 0f, 65504f));
        }
        return lut;
    }

    private static float HlgInvOetfScalar(float hlg)
    {
        float v = Math.Clamp(hlg, 0f, 1f);
        const float a = 0.17883277f;
        const float b = 0.28466892f;
        const float c = 0.55991073f;
        return v <= 0.5f ? (v * v) / 3.0f : (MathF.Exp((v - c) / a) + b) / 12.0f;
    }

    private static unsafe void Linearize16BitBufferInPlace(ushort* buf, int w, int h, TransferFunction tf, bool limitedRange)
    {
        ushort[] lut = (tf, limitedRange) switch
        {
            (TransferFunction.PqSt2084, false) => PqFullToHalfLut.Value,
            (TransferFunction.PqSt2084, true) => PqLimitedToHalfLut.Value,
            (TransferFunction.Hlg, false) => HlgFullToHalfLut.Value,
            (TransferFunction.Hlg, true) => HlgLimitedToHalfLut.Value,
            (TransferFunction.Srgb, true) => SrgbLimitedToHalfLut.Value,
            _ => SrgbFullToHalfLut.Value
        };
        ushort halfOne = BitConverter.HalfToUInt16Bits((Half)1.0f);
        long count = (long)w * h;
        for (long idx = 0; idx < count; idx++)
        {
            long p = idx * 4;
            buf[p] = lut[buf[p]];
            buf[p + 1] = lut[buf[p + 1]];
            buf[p + 2] = lut[buf[p + 2]];
            buf[p + 3] = halfOne;
        }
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
                    var v = reader.GetMetadataByName(q);
                    if (v.Value == null) continue;
                    int orient = Convert.ToInt32(v.Value, CultureInfo.InvariantCulture);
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

    // Direct COM vtable call to IWICBitmapFrameDecode::GetColorContexts (slot 9).
    // Works around Vortice.WIC 3.6.2's [Out] array marshalling bug that nulls pre-allocated IWICColorContext elements.
    private static unsafe int CallGetColorContexts(IWICBitmapFrameDecode frame, uint count, IWICColorContext[]? contexts, out uint actualCount)
    {
        IntPtr pUnk = frame.NativePointer;
        IntPtr* vtbl = *(IntPtr**)pUnk;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, uint*, int>)vtbl[9];
        uint act = 0;
        int hr;
        if (contexts == null || count == 0)
        {
            hr = fn(pUnk, 0, null, &act);
        }
        else
        {
            IntPtr* ptrs = stackalloc IntPtr[(int)count];
            for (int i = 0; i < count; i++)
                ptrs[i] = contexts[i].NativePointer;
            hr = fn(pUnk, count, ptrs, &act);
        }
        actualCount = act;
        return hr;
    }

    private static unsafe ImageColorInfo? ReadWicIccColorInfo(IWICImagingFactory wic, IWICBitmapFrameDecode frame)
    {
        try
        {
            if (CallGetColorContexts(frame, 0, null, out uint ctxCount) != 0 || ctxCount == 0 || ctxCount > 16)
                return null;

            var contexts = new IWICColorContext[ctxCount];
            try
            {
                for (int i = 0; i < ctxCount; i++)
                    contexts[i] = wic.CreateColorContext();
                if (CallGetColorContexts(frame, ctxCount, contexts, out uint actualCount) != 0)
                    return null;
                uint countToRead = Math.Min(actualCount, ctxCount);
                for (int i = 0; i < countToRead; i++)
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
            var colorInfo = ColorMetadataParser.DetectFromContainer(path);
            if (colorInfo == null)
            {
                colorInfo = ReadWicIccColorInfo(wic, frame);
            }
            else if (colorInfo.PrimariesUnspecified)
            {
                // If nclx/cICP left primaries unspecified (cp=2), merge primaries from embedded ICC profile if present
                var iccFallback = ReadWicIccColorInfo(wic, frame);
                if (iccFallback != null && !iccFallback.PrimariesUnspecified)
                {
                    colorInfo.Primaries = iccFallback.Primaries;
                    colorInfo.PrimariesUnspecified = false;
                }
            }

            TransferFunction transfer;
            ColorPrimaries primaries;
            bool isLimitedRange = colorInfo?.IsLimitedRange ?? false;
            string tag;
            if (colorInfo != null && colorInfo.DetectedFromContainer)
            {
                primaries = colorInfo.Primaries;
                transfer = isLinearFloat && colorInfo.Transfer == TransferFunction.Srgb
                    ? TransferFunction.LinearScRgb
                    : colorInfo.Transfer;
                tag = colorInfo.SourceTag;

                // Windows Microsoft.HEIFImageExtension silently tone-maps 10-bit PQ/HLG HEIC to 8-bit sRGB Format32bppBGR.
                // Feeding those already-expanded 8-bit SDR pixels into PqToScRgb/HlgToScRgb causes a massive blowout.
                string extLower = Path.GetExtension(path).ToLowerInvariant();
                bool is8BitSdrWic = srcFmt == PixelFormat.Format32bppBGR
                                 || srcFmt == PixelFormat.Format32bppBGRA
                                 || srcFmt == PixelFormat.Format24bppBGR
                                 || srcFmt == PixelFormat.Format24bppRGB
                                 || srcFmt == PixelFormat.Format32bppRGBA;
                if ((extLower == ".heic" || extLower == ".heif" || extLower == ".hif")
                    && (transfer == TransferFunction.PqSt2084 || transfer == TransferFunction.Hlg)
                    && is8BitSdrWic)
                {
                    Program.Log($"Warning ({Path.GetFileName(path)}): Windows HEIF WIC codec decoded {transfer} HEIC to 8-bit SDR; falling back to sRGB to avoid blowout.");
                    transfer = TransferFunction.Srgb;
                    primaries = ColorPrimaries.Bt709;
                    isLimitedRange = false;
                    tag = "WIC-HEIF-8bit-SDR";
                }
            }
            else if (isLinearFloat)
            {
                primaries = ColorPrimaries.Bt709;
                transfer = TransferFunction.LinearScRgb;
                isLimitedRange = false;
                tag = "WIC-LinearFloat";
            }
            else
            {
                primaries = ColorPrimaries.Bt709;
                transfer = TransferFunction.Srgb;
                tag = "WIC-sRGB";
            }

            // Apply EXIF Orientation if present (critical for smartphone HDR HEIC / AVIF / JPEG photos).
            // Cache frame into an in-memory IWICBitmap before 90/270 rotation so WIC does not O(N^2) re-decode compressed scanlines!
            var orient = ReadExifOrientationTransform(frame);
            IWICBitmapSource source = frame;
            IWICBitmap? cachedForRotate = null;
            IWICBitmapFlipRotator? rotator = null;
            try
            {
                if (orient != BitmapTransformOptions.Rotate0)
                {
                    cachedForRotate = wic.CreateBitmapFromSource(frame, BitmapCreateCacheOption.CacheOnLoad);
                    rotator = wic.CreateBitmapFlipRotator();
                    rotator.Initialize(cachedForRotate, orient);
                    source = rotator;
                }

                var size = source.Size;
                int w = size.Width;
                int h = size.Height;

                // Fast hardware-linearized sRGB path for standard 8-bit full-range SDR images:
                // halves VRAM vs 64bpp AND lets D3D11 GenerateMips filter in physically linear light.
                bool useSrgb8Path = transfer == TransferFunction.Srgb && !isLimitedRange && Is8BitSourcePixelFormat(srcFmt);
                if (useSrgb8Path)
                {
                    ValidateDimensions(w, h, 4, out uint stride8, out nuint byteCount8);
                    using var converter8 = wic.CreateFormatConverter();
                    converter8.Initialize(source, PixelFormat.Format32bppRGBA);

                    void* nativeBuf8 = NativeMemory.Alloc(byteCount8);
                    try
                    {
                        converter8.CopyPixels(new RectI(0, 0, w, h), stride8, (uint)byteCount8, (nint)nativeBuf8);
                        var (tex8, srv8) = CreateMipmappedTexture(device, ctx, w, h, stride8, Format.R8G8B8A8_UNorm_SRgb, (IntPtr)nativeBuf8);
                        string shortTag8 = FormatShortTag(transfer, primaries, 0f);
                        return new LoadedHdrImage
                        {
                            MainTexture = tex8,
                            MainSrv = srv8,
                            Width = w,
                            Height = h,
                            Primaries = primaries,
                            Transfer = transfer,
                            IsLimitedRange = false,
                            IsPreLinearized = true,
                            EstimatedPeakNits = 0f,
                            ShortTag = shortTag8,
                            Description = $"{Path.GetFileName(path)} ({w}x{h}, {shortTag8}, {tag})"
                        };
                    }
                    finally
                    {
                        NativeMemory.Free(nativeBuf8);
                    }
                }

                ValidateDimensions(w, h, 8, out uint stride, out nuint byteCount);

                bool isNativeFp16 = (transfer == TransferFunction.LinearScRgb);
                Guid targetWicFmt = isNativeFp16 ? PixelFormat.Format64bppRGBAHalf : PixelFormat.Format64bppRGBA;

                using var converter = wic.CreateFormatConverter();
                converter.Initialize(source, targetWicFmt);

                void* nativeBuf = NativeMemory.Alloc(byteCount);
                try
                {
                    converter.CopyPixels(new RectI(0, 0, w, h), stride, (uint)byteCount, (nint)nativeBuf);

                    float peakNits = EstimatePeakNits16Bit((ushort*)nativeBuf, w, h, isNativeFp16, transfer, isLimitedRange);

                    // Pre-linearize non-linear 16-bit PQ / HLG / sRGB / Limited Range in-place into FP16
                    // so D3D11 GenerateMips filters in physically linear light without darkening highlights on 8K->1440p downscale.
                    bool preLinearized = false;
                    if (!isNativeFp16)
                    {
                        Linearize16BitBufferInPlace((ushort*)nativeBuf, w, h, transfer, isLimitedRange);
                        preLinearized = true;
                    }

                    var (tex, srv) = CreateMipmappedTexture(device, ctx, w, h, stride, Format.R16G16B16A16_Float, (IntPtr)nativeBuf);
                    string shortTag = FormatShortTag(transfer, primaries, peakNits);
                    return new LoadedHdrImage
                    {
                        MainTexture = tex,
                        MainSrv = srv,
                        Width = w,
                        Height = h,
                        Primaries = primaries,
                        Transfer = transfer,
                        IsLimitedRange = isLimitedRange,
                        IsPreLinearized = preLinearized,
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
                cachedForRotate?.Dispose();
            }
        }
    }

    // Fast streaming pre-check (64 KB buffer, zero LOH allocation) so regular SDR JPEGs skip File.ReadAllBytes,
    // while still catching non-standard Ultra HDR JPEGs whose hdrgm XMP or ISO 21496-1 APP2 exists only in the secondary JPEG.
    private static bool JpegMightContainGainMap(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length < 64 || fi.Length > MaxUltraHdrFileBytes)
                return false;

            using var fs = File.OpenRead(path);
            int b0 = fs.ReadByte(), b1 = fs.ReadByte();
            if (b0 != 0xFF || b1 != 0xD8) return false;
            fs.Position = 0;

            ReadOnlySpan<byte> sigIso = Iso21496Signature;
            ReadOnlySpan<byte> sigHdrgm = "hdrgm"u8;
            ReadOnlySpan<byte> sigGainMap = "GainMapMax"u8;

            const int chunkSize = 64 * 1024;
            const int overlap = 48;
            byte[] buf = new byte[chunkSize + overlap];
            int carry = 0;

            while (true)
            {
                int read = fs.Read(buf, carry, chunkSize);
                if (read <= 0) break;
                var span = buf.AsSpan(0, carry + read);

                if (span.IndexOf(sigIso) >= 0
                    || span.IndexOf(sigHdrgm) >= 0
                    || span.IndexOf(sigGainMap) >= 0)
                    return true;

                if (span.Length > overlap)
                {
                    span.Slice(span.Length - overlap).CopyTo(buf);
                    carry = overlap;
                }
                else
                {
                    carry = span.Length;
                }
            }
        }
        catch { }
        return false;
    }

    // Pure C# Google Ultra HDR + ISO 21496-1 (Android 14/15, iOS 18+, Lightroom/Photoshop) Gain Map JPEG decoder
    private static unsafe LoadedHdrImage? TryLoadUltraHdrJpeg(ID3D11Device device, ID3D11DeviceContext ctx, string path)
    {
        if (!JpegMightContainGainMap(path))
            return null;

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

        // 2. Decode primary SDR JPEG as R8G8B8A8_UNorm_SRgb (hardware linear mipmaps) and secondary Gain Map JPEG as UNorm
        using var wic = new IWICImagingFactory();
        var (w, h, baseTex, baseSrv, primaries, orient) = DecodeJpegMemoryToUnorm(
            wic, device, ctx, fileBytes, 0, gainStart, applyOrient: null, targetAspect: null, useSrgbFormat: true);
        ID3D11Texture2D gainTex;
        ID3D11ShaderResourceView gainSrv;
        ColorPrimaries gainPrimaries;
        try
        {
            (_, _, gainTex, gainSrv, gainPrimaries, _) = DecodeJpegMemoryToUnorm(
                wic, device, ctx, fileBytes, gainStart, gainLen, applyOrient: orient, targetAspect: (float)w / Math.Max(1, h), useSrgbFormat: false);
        }
        catch
        {
            baseSrv.Dispose();
            baseTex.Dispose();
            throw;
        }

        // ISO 21496-1: when use_base_colour_space == 0, prefer the alternate/gain map ICC gamut if explicitly specified
        if (!gm.UseBaseColourSpace && gainPrimaries != ColorPrimaries.Bt709)
            primaries = gainPrimaries;

        float maxStops = gm.BaseRenditionIsHdr
            ? gm.HdrCapacityMax
            : MathF.Max(gm.GainMapMax.X, MathF.Max(gm.GainMapMax.Y, gm.GainMapMax.Z));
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
            IsPreLinearized = true,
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
    internal static UltraHdrParams? TryParseIso21496App2(byte[] data, int startOffset)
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

            if (marker == 0xE2 && segLen >= 2 + Iso21496Signature.Length + 5)
            {
                int payOff = pos + 2;
                var segSpan = data.AsSpan(payOff, segLen - 2);
                if (segSpan.StartsWith(Iso21496Signature))
                {
                    var p = segSpan.Slice(Iso21496Signature.Length);
                    if (p.Length >= 5)
                    {
                        ushort minVer = BinaryPrimitives.ReadUInt16BigEndian(p[..2]);
                        if (minVer != 0) return null;
                        byte flags = p[4];
                        bool multiChannel = (flags & 0x80) != 0;
                        bool useBaseColourSpace = (flags & 0x40) != 0;
                        bool useCommonDenominator = (flags & 0x08) != 0;
                        bool backwardDirection = (flags & 0x04) != 0;
                        if (backwardDirection) return null;

                        int chCount = multiChannel ? 3 : 1;
                        float baseHeadroom;
                        float altHeadroom;
                        float[] gMin = new float[3], gMax = new float[3], gGam = new float[3], oBase = new float[3], oAlt = new float[3];

                        if (useCommonDenominator)
                        {
                            int expected = 5 + 4 + 8 + chCount * 20;
                            if (p.Length < expected) return null;

                            uint commonDen = BinaryPrimitives.ReadUInt32BigEndian(p.Slice(5, 4));
                            if (commonDen == 0) return null;
                            float invDen = 1.0f / commonDen;

                            baseHeadroom = BinaryPrimitives.ReadUInt32BigEndian(p.Slice(9, 4)) * invDen;
                            altHeadroom = BinaryPrimitives.ReadUInt32BigEndian(p.Slice(13, 4)) * invDen;

                            int cur = 17;
                            for (int c = 0; c < chCount; c++)
                            {
                                gMin[c] = BinaryPrimitives.ReadInt32BigEndian(p.Slice(cur, 4)) * invDen;
                                gMax[c] = BinaryPrimitives.ReadInt32BigEndian(p.Slice(cur + 4, 4)) * invDen;
                                gGam[c] = Math.Max(0.01f, BinaryPrimitives.ReadUInt32BigEndian(p.Slice(cur + 8, 4)) * invDen);
                                oBase[c] = BinaryPrimitives.ReadInt32BigEndian(p.Slice(cur + 12, 4)) * invDen;
                                oAlt[c] = BinaryPrimitives.ReadInt32BigEndian(p.Slice(cur + 16, 4)) * invDen;
                                cur += 20;
                            }
                        }
                        else
                        {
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

                            baseHeadroom = ReadURat(p, 5);
                            altHeadroom = ReadURat(p, 13);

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
                        }

                        bool baseIsHdr = baseHeadroom > altHeadroom;
                        if (!multiChannel)
                        {
                            gMin[1] = gMin[2] = gMin[0];
                            gMax[1] = gMax[2] = gMax[0];
                            gGam[1] = gGam[2] = gGam[0];
                            oBase[1] = oBase[2] = oBase[0];
                            oAlt[1] = oAlt[2] = oAlt[0];
                        }

                        // OffsetSdr stores offsetBase, OffsetHdr stores offsetAlt (canonical ISO 21496-1 base -> alternate order)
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
                            UseBaseColourSpace = useBaseColourSpace,
                            MetaSource = useCommonDenominator ? "ISO21496-1(CD)" : "ISO21496-1"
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

    internal static UltraHdrParams? ParseUltraHdrXmp(string xmp)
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

        var rawMin = ReadVec3(xmp, "GainMapMin") ?? Vector3.Zero;
        var rawMax = max.Value;
        var rawOffSdr = ReadVec3(xmp, "OffsetSDR") ?? new Vector3(1.0f / 64.0f);
        var rawOffHdr = ReadVec3(xmp, "OffsetHDR") ?? new Vector3(1.0f / 64.0f);

        float maxScalar = MathF.Max(rawMax.X, MathF.Max(rawMax.Y, rawMax.Z));

        // Canonicalize XMP (always SDR->HDR) into ISO 21496-1 base -> alternate direction & base/alt offsets
        Vector3 canonMin = baseIsHdr ? -rawMin : rawMin;
        Vector3 canonMax = baseIsHdr ? -rawMax : rawMax;
        Vector3 canonOffBase = baseIsHdr ? rawOffHdr : rawOffSdr;
        Vector3 canonOffAlt = baseIsHdr ? rawOffSdr : rawOffHdr;

        return new UltraHdrParams
        {
            GainMapMin = canonMin,
            GainMapMax = canonMax,
            Gamma = gamma,
            OffsetSdr = canonOffBase,
            OffsetHdr = canonOffAlt,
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
            BitmapTransformOptions? applyOrient,
            float? targetAspect,
            bool useSrgbFormat)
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

        var ownOrient = ReadExifOrientationTransform(frame);
        BitmapTransformOptions orient;
        if (applyOrient.HasValue)
        {
            if (ownOrient != BitmapTransformOptions.Rotate0)
            {
                // Gain map carries its own explicit EXIF orientation tag
                orient = ownOrient;
            }
            else if (targetAspect.HasValue)
            {
                // If an editor already physically rotated the gain map (aspect matches target without 90/270 rotation), do not rotate again
                var rawSz = frame.Size;
                float rawAspect = (float)Math.Max(1, rawSz.Width) / Math.Max(1, rawSz.Height);
                bool is90Or270 = (applyOrient.Value & (BitmapTransformOptions.Rotate90 | BitmapTransformOptions.Rotate270)) != 0;
                if (is90Or270 && MathF.Abs(rawAspect - targetAspect.Value) < MathF.Abs((1f / rawAspect) - targetAspect.Value))
                    orient = BitmapTransformOptions.Rotate0;
                else
                    orient = applyOrient.Value;
            }
            else
            {
                orient = applyOrient.Value;
            }
        }
        else
        {
            orient = ownOrient;
        }

        IWICBitmapSource source = frame;
        IWICBitmap? cachedForRotate = null;
        IWICBitmapFlipRotator? rotator = null;
        try
        {
            if (orient != BitmapTransformOptions.Rotate0)
            {
                cachedForRotate = wic.CreateBitmapFromSource(frame, BitmapCreateCacheOption.CacheOnLoad);
                rotator = wic.CreateBitmapFlipRotator();
                rotator.Initialize(cachedForRotate, orient);
                source = rotator;
            }

            var size = source.Size;
            int w = size.Width;
            int h = size.Height;
            ValidateDimensions(w, h, 4, out uint stride, out nuint byteCount);

            using var converter = wic.CreateFormatConverter();
            converter.Initialize(source, PixelFormat.Format32bppRGBA);

            void* buf = NativeMemory.Alloc(byteCount);
            try
            {
                converter.CopyPixels(new RectI(0, 0, w, h), stride, (uint)byteCount, (nint)buf);
                Format dxgiFmt = useSrgbFormat ? Format.R8G8B8A8_UNorm_SRgb : Format.R8G8B8A8_UNorm;
                var (tex, srv) = CreateMipmappedTexture(device, ctx, w, h, stride, dxgiFmt, (IntPtr)buf);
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
            cachedForRotate?.Dispose();
        }
    }

    // Pure C# Radiance RGBE (.hdr) decoder (supports new adaptive RLE, legacy RLE, uncompressed, and +/-Y orientation)
    private static unsafe LoadedHdrImage LoadRadianceHdr(ID3D11Device device, ID3D11DeviceContext ctx, string path)
    {
        using var rawFs = File.OpenRead(path);
        using var bs = new BufferedStream(rawFs, 65536);

        string ReadAsciiLine()
        {
            const int MaxHeaderLineLen = 4096;
            var sb = new StringBuilder();
            int b;
            while ((b = bs.ReadByte()) >= 0)
            {
                if (b == '\n') break;
                if (b != '\r')
                {
                    if (sb.Length >= MaxHeaderLineLen)
                        throw new InvalidDataException("Radiance HDR header line exceeds safe length.");
                    sb.Append((char)b);
                }
            }
            return sb.ToString();
        }

        string magic = ReadAsciiLine();
        if (!magic.StartsWith("#?RADIANCE", StringComparison.Ordinal) && !magic.StartsWith("#?RGBE", StringComparison.Ordinal))
            throw new InvalidDataException("Invalid Radiance HDR header");

        float headerExposure = 1.0f;
        int headerLines = 0;
        while (bs.Position < bs.Length)
        {
            if (++headerLines > 256)
                throw new InvalidDataException("Radiance HDR header has too many lines.");
            string line = ReadAsciiLine();
            if (line.Length == 0) break;
            if (line.StartsWith("EXPOSURE=", StringComparison.OrdinalIgnoreCase))
            {
                if (float.TryParse(line.Substring(9).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float e) && e > 0 && float.IsFinite(e))
                    headerExposure *= e;
            }
        }

        string resLine = ReadAsciiLine();
        var m = Regex.Match(resLine, @"([+-])Y\s+(\d+)\s+([+-])X\s+(\d+)");
        if (!m.Success)
            throw new InvalidDataException($"Unsupported Radiance HDR resolution string: {resLine}");

        bool flipY = m.Groups[1].Value == "+";
        if (!int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int h))
            throw new InvalidDataException("Invalid Radiance HDR height.");
        bool flipX = m.Groups[3].Value == "-";
        if (!int.TryParse(m.Groups[4].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w))
            throw new InvalidDataException("Invalid Radiance HDR width.");

        ValidateDimensions(w, h, 8, out uint stride, out nuint byteCount);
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
                            if (code == 0) throw new InvalidDataException("Corrupt Radiance HDR RLE packet (length 0).");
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
                            if (rshift >= 24)
                                throw new InvalidDataException("Corrupt Radiance HDR legacy RLE shift overflow.");
                            int repeat = e << rshift;
                            if (repeat == 0 && e == 0)
                                throw new InvalidDataException("Corrupt Radiance HDR legacy RLE zero repeat.");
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
                        rf = Math.Clamp((r + 0.5f) * f, 0f, 65504f);
                        gf = Math.Clamp((g + 0.5f) * f, 0f, 65504f);
                        bf = Math.Clamp((b + 0.5f) * f, 0f, 65504f);
                    }
                    row[dstX * 4]     = BitConverter.HalfToUInt16Bits((Half)rf);
                    row[dstX * 4 + 1] = BitConverter.HalfToUInt16Bits((Half)gf);
                    row[dstX * 4 + 2] = BitConverter.HalfToUInt16Bits((Half)bf);
                    row[dstX * 4 + 3] = oneHalf;
                }
            }

            float peakNits = EstimatePeakNits16Bit(dst, w, h, isFp16: true, TransferFunction.LinearScRgb, isLimitedRange: false);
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
    private static unsafe float EstimatePeakNits16Bit(ushort* buf, int w, int h, bool isFp16, TransferFunction tf, bool isLimitedRange = false)
    {
        if (tf == TransferFunction.Srgb) return 0f;
        int step = Math.Max(1, (int)Math.Sqrt((double)w * h / 8000.0));
        var samples = new List<float>(8192);
        const float limLo = 16.0f / 255.0f;
        float limInvSpan = 1.0f / ((940.0f / 1023.0f) - limLo);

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
                    if (isLimitedRange)
                    {
                        r = Math.Clamp((r - limLo) * limInvSpan, 0f, 1f);
                        g = Math.Clamp((g - limLo) * limInvSpan, 0f, 1f);
                        b = Math.Clamp((b - limLo) * limInvSpan, 0f, 1f);
                    }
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
        ColorPrimaries.AcesCg => "ACEScg",
        _ => "BT.709"
    };

    private static unsafe LoadedHdrImage LoadOpenExr(ID3D11Device device, ID3D11DeviceContext ctx, string path)
    {
        var exr = OpenExrDecoder.Decode(path);
        ValidateDimensions(exr.Width, exr.Height, 8, out uint stride, out _);

        fixed (ushort* pPixels = exr.RgbaHalfPixels)
        {
            var (tex, srv) = CreateMipmappedTexture(device, ctx, exr.Width, exr.Height, stride, Format.R16G16B16A16_Float, (IntPtr)pPixels);
            string tag = FormatShortTag(TransferFunction.LinearScRgb, exr.Primaries, exr.PeakNits);
            return new LoadedHdrImage
            {
                MainTexture = tex,
                MainSrv = srv,
                Width = exr.Width,
                Height = exr.Height,
                Primaries = exr.Primaries,
                Transfer = TransferFunction.LinearScRgb,
                EstimatedPeakNits = exr.PeakNits,
                ShortTag = tag,
                Description = $"{Path.GetFileName(path)} ({exr.Width}x{exr.Height}, EXR-{exr.CompressionName}/{PrimariesLabel(exr.Primaries)} ~{exr.PeakNits:F0} nits)"
            };
        }
    }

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
            try
            {
                ctx.UpdateSubresource(tex, 0, null, ptr, stride, 0);
                var srv = device.CreateShaderResourceView(tex);
                try
                {
                    ctx.GenerateMips(srv);
                    return (tex, srv);
                }
                catch
                {
                    srv.Dispose();
                    throw;
                }
            }
            catch
            {
                tex.Dispose();
                throw;
            }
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
            try
            {
                var srv = device.CreateShaderResourceView(tex);
                return (tex, srv);
            }
            catch
            {
                tex.Dispose();
                throw;
            }
        }
    }
}
