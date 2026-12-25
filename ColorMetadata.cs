using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace HdrJxrWallpaper;

internal enum ColorPrimaries
{
    Bt709 = 0,
    Bt2020 = 1,
    DisplayP3 = 2
}

internal enum TransferFunction
{
    LinearScRgb = 0,
    Srgb = 1,
    PqSt2084 = 2,
    Hlg = 3,
    UltraHdrGainMap = 4
}

internal sealed class ImageColorInfo
{
    public ColorPrimaries Primaries = ColorPrimaries.Bt709;
    public TransferFunction Transfer = TransferFunction.Srgb;
    public bool DetectedFromContainer;
    public string SourceTag = "default";
}

internal static class ColorMetadataParser
{
    public static ImageColorInfo? DetectFromContainer(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        try
        {
            return ext switch
            {
                ".png" => ParsePngMetadata(path),
                ".avif" or ".heic" or ".heif" or ".hif" => ParseIsoBmffColr(path),
                _ => null
            };
        }
        catch (Exception ex)
        {
            Program.Log($"Metadata parse warning ({Path.GetFileName(path)}): {ex.Message}");
            return null;
        }
    }

    public static ImageColorInfo? ParseIccProfile(byte[] iccBytes)
    {
        if (iccBytes.Length < 132) return null;

        // 1. Check standard ICC v4.4 'cicp' tag (0x63696370)
        uint tagCount = BinaryPrimitives.ReadUInt32BigEndian(iccBytes.AsSpan(128, 4));
        if (tagCount > 0 && tagCount < 512 && 132 + tagCount * 12 <= iccBytes.Length)
        {
            for (int i = 0; i < tagCount; i++)
            {
                int entryOff = 132 + i * 12;
                uint sig = BinaryPrimitives.ReadUInt32BigEndian(iccBytes.AsSpan(entryOff, 4));
                uint dataOff = BinaryPrimitives.ReadUInt32BigEndian(iccBytes.AsSpan(entryOff + 4, 4));
                uint dataLen = BinaryPrimitives.ReadUInt32BigEndian(iccBytes.AsSpan(entryOff + 8, 4));

                if (sig == 0x63696370 && dataLen >= 12 && dataOff + 12 <= iccBytes.Length) // 'cicp'
                {
                    byte cp = iccBytes[dataOff + 8];
                    byte tc = iccBytes[dataOff + 9];
                    return FromCicp(cp, tc, "ICC-cicp");
                }
            }
        }

        // 2. Fallback heuristic on ASCII/UTF-16 profile description
        string ascii = Encoding.ASCII.GetString(iccBytes);
        bool hasPq = ascii.Contains("PQ", StringComparison.Ordinal)
                  || ascii.Contains("2084", StringComparison.Ordinal)
                  || ascii.Contains("ST2084", StringComparison.OrdinalIgnoreCase);
        bool hasHlg = ascii.Contains("HLG", StringComparison.OrdinalIgnoreCase);
        bool has2020 = ascii.Contains("2020", StringComparison.Ordinal)
                    || ascii.Contains("2100", StringComparison.Ordinal);
        bool hasP3 = ascii.Contains("Display P3", StringComparison.OrdinalIgnoreCase)
                  || ascii.Contains("DCI-P3", StringComparison.OrdinalIgnoreCase)
                  || ascii.Contains("P3-D65", StringComparison.OrdinalIgnoreCase);

        if (hasPq || hasHlg)
        {
            return new ImageColorInfo
            {
                Primaries = has2020 ? ColorPrimaries.Bt2020 : (hasP3 ? ColorPrimaries.DisplayP3 : ColorPrimaries.Bt709),
                Transfer = hasPq ? TransferFunction.PqSt2084 : TransferFunction.Hlg,
                DetectedFromContainer = true,
                SourceTag = "ICC-desc"
            };
        }

        if (has2020 || hasP3)
        {
            return new ImageColorInfo
            {
                Primaries = has2020 ? ColorPrimaries.Bt2020 : ColorPrimaries.DisplayP3,
                Transfer = TransferFunction.Srgb,
                DetectedFromContainer = true,
                SourceTag = "ICC-gamut"
            };
        }

        return null;
    }

    private static ImageColorInfo? ParsePngMetadata(string path)
    {
        using var fs = File.OpenRead(path);
        Span<byte> sig = stackalloc byte[8];
        if (fs.Read(sig) != 8 || sig[0] != 0x89 || sig[1] != (byte)'P' || sig[2] != (byte)'N' || sig[3] != (byte)'G')
            return null;

        Span<byte> hdr = stackalloc byte[8];
        Span<byte> data = stackalloc byte[4];
        while (fs.Read(hdr) == 8)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(hdr[..4]);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(hdr[4..8]);

            if (type == 0x63494350 && len >= 4) // 'cICP'
            {
                if (fs.Read(data) == 4)
                    return FromCicp(data[0], data[1], "PNG-cICP");
            }
            else if (type == 0x49444154 || type == 0x49454E44) // 'IDAT' or 'IEND'
            {
                break;
            }

            long skip = (long)len + 4; // payload + CRC
            if (fs.Position + skip > fs.Length) break;
            fs.Seek(skip, SeekOrigin.Current);
        }
        return null;
    }

    private static ImageColorInfo? ParseIsoBmffColr(string path)
    {
        // Read first 256 KB (covers meta/iprp/ipco/colr boxes in AVIF/HEIF)
        using var fs = File.OpenRead(path);
        int readLen = (int)Math.Min(fs.Length, 262144);
        byte[] buf = new byte[readLen];
        int actual = fs.Read(buf, 0, readLen);
        var span = buf.AsSpan(0, actual);

        // Scan for 'colr' + 'nclx' box pattern: [size:4]['c','o','l','r']['n','c','l','x'][cp:2][tc:2][mc:2][flags:1]
        for (int i = 4; i <= span.Length - 15; i++)
        {
            if (span[i] == (byte)'c' && span[i + 1] == (byte)'o' && span[i + 2] == (byte)'l' && span[i + 3] == (byte)'r'
                && span[i + 4] == (byte)'n' && span[i + 5] == (byte)'c' && span[i + 6] == (byte)'l' && span[i + 7] == (byte)'x')
            {
                ushort cp = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(i + 8, 2));
                ushort tc = BinaryPrimitives.ReadUInt16BigEndian(span.Slice(i + 10, 2));
                return FromCicp(cp, tc, "ISOBMFF-nclx");
            }
        }
        return null;
    }

    private static ImageColorInfo FromCicp(int primaries, int transfer, string sourceTag)
    {
        var cp = primaries switch
        {
            9 => ColorPrimaries.Bt2020,
            12 or 11 => ColorPrimaries.DisplayP3,
            _ => ColorPrimaries.Bt709
        };
        var tf = transfer switch
        {
            16 => TransferFunction.PqSt2084,
            18 => TransferFunction.Hlg,
            8 => TransferFunction.LinearScRgb,
            _ => TransferFunction.Srgb
        };
        return new ImageColorInfo
        {
            Primaries = cp,
            Transfer = tf,
            DetectedFromContainer = true,
            SourceTag = $"{sourceTag}(cp={primaries},tc={transfer})"
        };
    }
}
