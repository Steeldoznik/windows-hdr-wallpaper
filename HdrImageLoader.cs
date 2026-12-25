using System;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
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
    public float GainMapMin = 0.0f;
    public float GainMapMax = 1.0f;
    public float Gamma = 1.0f;
    public float OffsetSdr = 1.0f / 64.0f;
    public float OffsetHdr = 1.0f / 64.0f;
    public float HdrCapacityMin = 0.0f;
    public float HdrCapacityMax = 1.0f;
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
    public static LoadedHdrImage Load(ID3D11Device device, string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Image file not found", path);

        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".hdr")
            return LoadRadianceHdr(device, path);

        if (ext == ".jpg" || ext == ".jpeg")
        {
            var ultra = TryLoadUltraHdrJpeg(device, path);
            if (ultra != null)
                return ultra;
        }

        return LoadViaWic(device, path);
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

    private static unsafe LoadedHdrImage LoadViaWic(ID3D11Device device, string path)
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
            var size = frame.Size;
            int w = size.Width;
            int h = size.Height;
            Guid srcFmt = frame.PixelFormat;
            bool isLinearFloat = IsLinearFloatPixelFormat(srcFmt);

            // Detect color space: container cICP/nclx first, then embedded WIC ICC profile
            var colorInfo = ColorMetadataParser.DetectFromContainer(path);
            if (colorInfo == null)
            {
                try
                {
                    frame.GetColorContexts(0, null!, out uint ctxCount);
                    if (ctxCount > 0 && ctxCount <= 16)
                    {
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
                                        colorInfo = ColorMetadataParser.ParseIccProfile(bytes);
                                        if (colorInfo != null) break;
                                    }
                                }
                            }
                        }
                        finally
                        {
                            foreach (var ctx in contexts) ctx?.Dispose();
                        }
                    }
                }
                catch { }
            }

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

            // Use full 16-bit UNORM for integer PQ/HLG/sRGB (preserves full 10-16 bit precision in PQ shadows!),
            // and FP16 for linear float scRGB (preserves negative WCG and >1.0 HDR peaks).
            bool useFp16 = (transfer == TransferFunction.LinearScRgb);
            Guid targetWicFmt = useFp16 ? PixelFormat.Format64bppRGBAHalf : PixelFormat.Format64bppRGBA;
            Format targetDxgiFmt = useFp16 ? Format.R16G16B16A16_Float : Format.R16G16B16A16_UNorm;

            using var converter = wic.CreateFormatConverter();
            converter.Initialize(frame, targetWicFmt);

            uint stride = (uint)(w * 8);
            nuint byteCount = (nuint)stride * (nuint)h;
            void* nativeBuf = NativeMemory.Alloc(byteCount);
            try
            {
                converter.CopyPixels(new RectI(0, 0, w, h), stride, (uint)byteCount, (nint)nativeBuf);

                var tex = CreateImmutableTexture(device, w, h, stride, targetDxgiFmt, (IntPtr)nativeBuf);
                var srv = device.CreateShaderResourceView(tex);
                return new LoadedHdrImage
                {
                    MainTexture = tex,
                    MainSrv = srv,
                    Width = w,
                    Height = h,
                    Primaries = primaries,
                    Transfer = transfer,
                    Description = $"{Path.GetFileName(path)} ({w}x{h}, {transfer}/{primaries}, {tag})"
                };
            }
            finally
            {
                NativeMemory.Free(nativeBuf);
            }
        }
    }

    // Pure C# Google Ultra HDR / Lightroom Gain Map JPEG decoder (XMP hdrgm: + secondary JPEG in MPF/EOI)
    private static unsafe LoadedHdrImage? TryLoadUltraHdrJpeg(ID3D11Device device, string path)
    {
        byte[] fileBytes = File.ReadAllBytes(path);
        if (fileBytes.Length < 4 || fileBytes[0] != 0xFF || fileBytes[1] != 0xD8)
            return null;

        // 1. Find secondary JPEG image (SOI FF D8 FF after primary EOI or MPF offset)
        int secondaryStart = FindSecondaryJpegOffset(fileBytes);
        if (secondaryStart <= 0 || secondaryStart >= fileBytes.Length - 4)
            return null;

        // 2. Extract XMP hdrgm metadata (can live in secondary gain-map XMP or primary XMP)
        string xmpText = ExtractXmpText(fileBytes, secondaryStart) + "\n" + ExtractXmpText(fileBytes, 0);
        if (!xmpText.Contains("GainMapMax", StringComparison.OrdinalIgnoreCase)
            && !xmpText.Contains("hdrgm", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var gm = ParseUltraHdrXmp(xmpText);
        if (gm == null)
            return null;

        // 3. Decode primary SDR JPEG and secondary Gain Map JPEG via WIC
        using var wic = new IWICImagingFactory();
        var (w, h, baseTex, baseSrv) = DecodeJpegMemoryToUnorm(wic, device, fileBytes, 0, secondaryStart);
        var (_, _, gainTex, gainSrv) = DecodeJpegMemoryToUnorm(wic, device, fileBytes, secondaryStart, fileBytes.Length - secondaryStart);

        return new LoadedHdrImage
        {
            MainTexture = baseTex,
            MainSrv = baseSrv,
            GainMapTexture = gainTex,
            GainMapSrv = gainSrv,
            Width = w,
            Height = h,
            Primaries = ColorPrimaries.Bt709,
            Transfer = TransferFunction.UltraHdrGainMap,
            GainMapParams = gm,
            Description = $"{Path.GetFileName(path)} ({w}x{h}, UltraHDR GainMap max={gm.GainMapMax:F2} stops)"
        };
    }

    private static int FindSecondaryJpegOffset(byte[] data)
    {
        // Walk JPEG segments of the primary image until SOS (FF DA), then scan for EOI (FF D9) followed by SOI (FF D8 FF)
        int pos = 2;
        while (pos + 4 < data.Length)
        {
            if (data[pos] != 0xFF) break;
            while (pos < data.Length && data[pos] == 0xFF) pos++;
            if (pos >= data.Length) break;
            byte marker = data[pos++];

            if (marker == 0xD9) // EOI
                break;
            if (marker == 0xDA) // SOS - scan entropy data to EOI
            {
                while (pos + 1 < data.Length)
                {
                    if (data[pos] == 0xFF && data[pos + 1] == 0xD9)
                    {
                        pos += 2;
                        break;
                    }
                    pos++;
                }
                break;
            }
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
                continue;

            if (pos + 2 > data.Length) break;
            int segLen = (data[pos] << 8) | data[pos + 1];
            if (segLen < 2) break;
            pos += segLen;
        }

        // Look for secondary SOI FF D8 FF starting from end of primary image
        for (int i = pos; i + 3 < data.Length; i++)
        {
            if (data[i] == 0xFF && data[i + 1] == 0xD8 && data[i + 2] == 0xFF)
                return i;
        }
        return -1;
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
        static float? ReadVal(string text, string key)
        {
            // Match attribute hdrgm:Key="1.23" or element <hdrgm:Key>1.23</hdrgm:Key> or <rdf:li> inside <hdrgm:Key>
            var m = Regex.Match(text, $@"hdrgm:{key}\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase);
            if (!m.Success)
                m = Regex.Match(text, $@"<hdrgm:{key}[^>]*>\s*([^<\s]+)", RegexOptions.IgnoreCase);
            if (!m.Success)
                m = Regex.Match(text, $@"<hdrgm:{key}[^>]*>.*?<rdf:li[^>]*>\s*([^<\s]+)", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (m.Success && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                return v;
            return null;
        }

        float? max = ReadVal(xmp, "GainMapMax");
        if (max == null) return null;

        return new UltraHdrParams
        {
            GainMapMin = ReadVal(xmp, "GainMapMin") ?? 0.0f,
            GainMapMax = max.Value,
            Gamma = Math.Max(0.01f, ReadVal(xmp, "Gamma") ?? 1.0f),
            OffsetSdr = ReadVal(xmp, "OffsetSDR") ?? (1.0f / 64.0f),
            OffsetHdr = ReadVal(xmp, "OffsetHDR") ?? (1.0f / 64.0f),
            HdrCapacityMin = ReadVal(xmp, "HDRCapacityMin") ?? 0.0f,
            HdrCapacityMax = ReadVal(xmp, "HDRCapacityMax") ?? max.Value
        };
    }

    private static unsafe (int w, int h, ID3D11Texture2D tex, ID3D11ShaderResourceView srv) DecodeJpegMemoryToUnorm(
        IWICImagingFactory wic, ID3D11Device device, byte[] fullBytes, int offset, int length)
    {
        byte[] slice = new byte[length];
        Buffer.BlockCopy(fullBytes, offset, slice, 0, length);
        using var wicStream = wic.CreateStream(slice);
        using var decoder = wic.CreateDecoderFromStream(wicStream, DecodeOptions.CacheOnDemand);
        using var frame = decoder.GetFrame(0);
        var size = frame.Size;
        int w = size.Width;
        int h = size.Height;

        using var converter = wic.CreateFormatConverter();
        converter.Initialize(frame, PixelFormat.Format32bppRGBA);

        uint stride = (uint)(w * 4);
        nuint byteCount = (nuint)stride * (nuint)h;
        void* buf = NativeMemory.Alloc(byteCount);
        try
        {
            converter.CopyPixels(new RectI(0, 0, w, h), stride, (uint)byteCount, (nint)buf);
            var tex = CreateImmutableTexture(device, w, h, stride, Format.R8G8B8A8_UNorm, (IntPtr)buf);
            var srv = device.CreateShaderResourceView(tex);
            return (w, h, tex, srv);
        }
        finally
        {
            NativeMemory.Free(buf);
        }
    }

    // Pure C# Radiance RGBE (.hdr) decoder (supports both new-style adaptive RLE and uncompressed scanlines)
    private static unsafe LoadedHdrImage LoadRadianceHdr(ID3D11Device device, string path)
    {
        using var fs = File.OpenRead(path);
        using var br = new BinaryReader(fs, Encoding.ASCII);

        string ReadAsciiLine()
        {
            var sb = new StringBuilder();
            while (fs.Position < fs.Length)
            {
                byte b = br.ReadByte();
                if (b == (byte)'\n') break;
                if (b != (byte)'\r') sb.Append((char)b);
            }
            return sb.ToString();
        }

        string magic = ReadAsciiLine();
        if (!magic.StartsWith("#?RADIANCE", StringComparison.Ordinal) && !magic.StartsWith("#?RGBE", StringComparison.Ordinal))
            throw new InvalidDataException("Invalid Radiance HDR header");

        float headerExposure = 1.0f;
        while (fs.Position < fs.Length)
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
        var m = Regex.Match(resLine, @"-Y\s+(\d+)\s+\+X\s+(\d+)");
        if (!m.Success)
            throw new InvalidDataException($"Unsupported Radiance HDR resolution string: {resLine}");

        int h = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        int w = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);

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
                int b0 = fs.ReadByte(), b1 = fs.ReadByte(), b2 = fs.ReadByte(), b3 = fs.ReadByte();
                if (b3 < 0) throw new EndOfStreamException("Unexpected EOF in Radiance HDR");

                if (b0 == 2 && b1 == 2 && ((b2 & 0x80) == 0) && (((b2 << 8) | b3) == w))
                {
                    // New-style adaptive RLE (planar R, G, B, E)
                    for (int ch = 0; ch < 4; ch++)
                    {
                        int x = 0;
                        while (x < w)
                        {
                            int code = fs.ReadByte();
                            if (code < 0) throw new EndOfStreamException();
                            if (code > 128)
                            {
                                int count = code - 128;
                                byte val = br.ReadByte();
                                for (int k = 0; k < count && x < w; k++, x++)
                                    scanline[x * 4 + ch] = val;
                            }
                            else
                            {
                                for (int k = 0; k < code && x < w; k++, x++)
                                    scanline[x * 4 + ch] = br.ReadByte();
                            }
                        }
                    }
                }
                else
                {
                    // Uncompressed RGBE
                    scanline[0] = (byte)b0; scanline[1] = (byte)b1; scanline[2] = (byte)b2; scanline[3] = (byte)b3;
                    if (w > 1)
                    {
                        int rem = (w - 1) * 4;
                        int got = fs.Read(scanline, 4, rem);
                        if (got != rem) throw new EndOfStreamException();
                    }
                }

                ushort* row = dst + (long)y * w * 4;
                for (int x = 0; x < w; x++)
                {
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
                    row[x * 4]     = BitConverter.HalfToUInt16Bits((Half)rf);
                    row[x * 4 + 1] = BitConverter.HalfToUInt16Bits((Half)gf);
                    row[x * 4 + 2] = BitConverter.HalfToUInt16Bits((Half)bf);
                    row[x * 4 + 3] = oneHalf;
                }
            }

            var tex = CreateImmutableTexture(device, w, h, stride, Format.R16G16B16A16_Float, (IntPtr)nativeBuf);
            var srv = device.CreateShaderResourceView(tex);
            return new LoadedHdrImage
            {
                MainTexture = tex,
                MainSrv = srv,
                Width = w,
                Height = h,
                Primaries = ColorPrimaries.Bt709,
                Transfer = TransferFunction.LinearScRgb,
                Description = $"{Path.GetFileName(path)} ({w}x{h}, Radiance RGBE Linear)"
            };
        }
        finally
        {
            NativeMemory.Free(nativeBuf);
        }
    }

    private static ID3D11Texture2D CreateImmutableTexture(ID3D11Device device, int w, int h, uint stride, Format fmt, IntPtr ptr)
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
        return device.CreateTexture2D(desc, new[] { init });
    }
}
