using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace HdrJxrWallpaper;

internal enum ColorPrimaries
{
    Bt709 = 0,
    Bt2020 = 1,
    DisplayP3 = 2,
    AcesCg = 3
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
    public bool IsLimitedRange;
    public bool PrimariesUnspecified;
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

        uint tagCount = BinaryPrimitives.ReadUInt32BigEndian(iccBytes.AsSpan(128, 4));
        if (tagCount == 0 || tagCount >= 512 || (ulong)132 + (ulong)tagCount * 12 > (ulong)iccBytes.Length)
            return null;

        var descBuilder = new StringBuilder();
        ColorPrimaries? xyzPrimaries = null;

        for (int i = 0; i < tagCount; i++)
        {
            int entryOff = 132 + i * 12;
            uint sig = BinaryPrimitives.ReadUInt32BigEndian(iccBytes.AsSpan(entryOff, 4));
            uint dataOff = BinaryPrimitives.ReadUInt32BigEndian(iccBytes.AsSpan(entryOff + 4, 4));
            uint dataLen = BinaryPrimitives.ReadUInt32BigEndian(iccBytes.AsSpan(entryOff + 8, 4));

            if ((ulong)dataOff + dataLen > (ulong)iccBytes.Length)
                continue;

            // 1. Standard ICC v4.4 'cicp' tag (0x63696370)
            if (sig == 0x63696370 && dataLen >= 12)
            {
                byte cp = iccBytes[dataOff + 8];
                byte tc = iccBytes[dataOff + 9];
                bool fullRange = iccBytes[dataOff + 11] != 0;
                var cicp = FromCicp(cp, tc, fullRange, "ICC-cicp");
                if (cicp != null) return cicp;
            }

            // 2. Collect text ONLY from official description tags ('desc' / 'dmdd') to avoid false positives on binary LUT bytes
            if (sig == 0x64657363 || sig == 0x646D6464) // 'desc' or 'dmdd'
            {
                ExtractIccTextTag(iccBytes.AsSpan((int)dataOff, (int)dataLen), descBuilder);
            }
            // 3. Fallback: inspect D50-adapted Red primary ('rXYZ') for Display P3 / BT.2020 matrix profiles
            else if (sig == 0x7258595A && dataLen >= 20) // 'rXYZ'
            {
                xyzPrimaries = DetectPrimariesFromRedXyz(iccBytes.AsSpan((int)dataOff, (int)dataLen));
            }
        }

        string desc = descBuilder.ToString();
        bool hasPq = ContainsToken(desc, "PQ")
                  || ContainsToken(desc, "2084")
                  || desc.Contains("ST2084", StringComparison.OrdinalIgnoreCase)
                  || desc.Contains("ST.2084", StringComparison.OrdinalIgnoreCase);
        bool hasHlg = ContainsToken(desc, "HLG");
        bool has2020 = desc.Contains("BT.2020", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("BT2020", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("BT 2020", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Rec.2020", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Rec2020", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Rec 2020", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Rec. 2020", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("BT.2100", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("BT2100", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("BT 2100", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Rec.2100", StringComparison.OrdinalIgnoreCase)
                    || desc.Contains("Rec2100", StringComparison.OrdinalIgnoreCase);
        bool hasP3 = desc.Contains("Display P3", StringComparison.OrdinalIgnoreCase)
                  || desc.Contains("DCI-P3", StringComparison.OrdinalIgnoreCase)
                  || desc.Contains("P3-D65", StringComparison.OrdinalIgnoreCase)
                  || desc.Contains("P3 D65", StringComparison.OrdinalIgnoreCase)
                  || desc.Contains("Image P3", StringComparison.OrdinalIgnoreCase);

        ColorPrimaries detectedPrimaries = has2020
            ? ColorPrimaries.Bt2020
            : (hasP3 ? ColorPrimaries.DisplayP3 : (xyzPrimaries ?? ColorPrimaries.Bt709));

        if (hasPq || hasHlg)
        {
            return new ImageColorInfo
            {
                Primaries = detectedPrimaries,
                Transfer = hasPq ? TransferFunction.PqSt2084 : TransferFunction.Hlg,
                DetectedFromContainer = true,
                SourceTag = "ICC-desc"
            };
        }

        if (has2020 || hasP3 || (xyzPrimaries.HasValue && xyzPrimaries.Value != ColorPrimaries.Bt709))
        {
            return new ImageColorInfo
            {
                Primaries = detectedPrimaries,
                Transfer = TransferFunction.Srgb,
                DetectedFromContainer = true,
                SourceTag = (has2020 || hasP3) ? "ICC-gamut" : "ICC-rXYZ"
            };
        }

        return null;
    }

    private static ColorPrimaries? DetectPrimariesFromRedXyz(ReadOnlySpan<byte> tag)
    {
        if (tag.Length < 20) return null;
        uint typeSig = BinaryPrimitives.ReadUInt32BigEndian(tag[..4]);
        if (typeSig != 0x58595A20) return null; // 'XYZ '

        // s15Fixed16Number D50-adapted red primary X and Y
        double rx = BinaryPrimitives.ReadInt32BigEndian(tag.Slice(8, 4)) / 65536.0;
        double ry = BinaryPrimitives.ReadInt32BigEndian(tag.Slice(12, 4)) / 65536.0;

        // BT.2020 D50 red: X ~ 0.6735, Y ~ 0.2790
        if (rx > 0.63 && rx < 0.72 && ry > 0.24 && ry < 0.32)
            return ColorPrimaries.Bt2020;
        // Display P3 D50 red: X ~ 0.5151, Y ~ 0.2412
        if (rx > 0.49 && rx < 0.55 && ry > 0.21 && ry < 0.27)
            return ColorPrimaries.DisplayP3;
        // sRGB / BT.709 D50 red: X ~ 0.4361, Y ~ 0.2225
        if (rx > 0.40 && rx < 0.47 && ry > 0.19 && ry < 0.25)
            return ColorPrimaries.Bt709;

        return null;
    }

    private static bool ContainsToken(string text, string token)
    {
        int idx = 0;
        while ((idx = text.IndexOf(token, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            bool leftOk = idx == 0 || !char.IsLetter(text[idx - 1]);
            int end = idx + token.Length;
            bool rightOk = end >= text.Length || !char.IsLetter(text[end]);
            if (leftOk && rightOk)
                return true;
            idx += token.Length;
        }
        return false;
    }

    private static void ExtractIccTextTag(ReadOnlySpan<byte> tag, StringBuilder sb)
    {
        if (tag.Length < 12) return;
        uint typeSig = BinaryPrimitives.ReadUInt32BigEndian(tag[..4]);

        if (typeSig == 0x64657363) // ICC v2 'desc' (textDescriptionType)
        {
            uint asciiLen = BinaryPrimitives.ReadUInt32BigEndian(tag.Slice(8, 4));
            if (asciiLen > 0 && (ulong)12 + asciiLen <= (ulong)tag.Length)
            {
                string s = Encoding.ASCII.GetString(tag.Slice(12, (int)asciiLen)).TrimEnd('\0');
                if (s.Length > 0) sb.Append(' ').Append(s);
            }
        }
        else if (typeSig == 0x6D6C7563 && tag.Length >= 16) // ICC v4 'mluc' (multiLocalizedUnicodeType)
        {
            uint recordCount = BinaryPrimitives.ReadUInt32BigEndian(tag.Slice(8, 4));
            uint recordSize = BinaryPrimitives.ReadUInt32BigEndian(tag.Slice(12, 4));
            if (recordCount == 0 || recordCount > 128 || recordSize < 12) return;

            for (uint r = 0; r < recordCount; r++)
            {
                ulong recOff = 16 + (ulong)r * recordSize;
                if (recOff + 12 > (ulong)tag.Length) break;
                uint strLen = BinaryPrimitives.ReadUInt32BigEndian(tag.Slice((int)recOff + 4, 4));
                uint strOff = BinaryPrimitives.ReadUInt32BigEndian(tag.Slice((int)recOff + 8, 4));
                if (strLen > 0 && (ulong)strOff + strLen <= (ulong)tag.Length)
                {
                    string s = Encoding.BigEndianUnicode.GetString(tag.Slice((int)strOff, (int)strLen)).TrimEnd('\0');
                    if (s.Length > 0) sb.Append(' ').Append(s);
                }
            }
        }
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
                    return FromCicp(data[0], data[1], fullRange: data[3] != 0, "PNG-cICP");
            }
            else if (type == 0x49444154 || type == 0x49454E44) // 'IDAT' or 'IEND'
            {
                break;
            }

            long skip = (long)len + 4; // payload + CRC
            if (skip < 0 || fs.Position + skip > fs.Length) break;
            fs.Seek(skip, SeekOrigin.Current);
        }
        return null;
    }

    // Box-aware ISO-BMFF (AVIF / HEIC / HEIF) parser:
    // walks top-level boxes (skipping mdat so end-of-file 'meta' boxes are found)
    // and resolves 'pitm' + 'ipma' + 'ipco' so the primary image's 'colr' is selected instead of a thumbnail's.
    private static ImageColorInfo? ParseIsoBmffColr(string path)
    {
        using var fs = File.OpenRead(path);
        long fileLen = fs.Length;
        Span<byte> hdr = stackalloc byte[16];

        while (fs.Position + 8 <= fileLen)
        {
            long boxStart = fs.Position;
            if (fs.Read(hdr[..8]) != 8) break;
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(hdr[..4]);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(hdr[4..8]);
            long headerLen = 8;

            if (size == 1)
            {
                if (fs.Read(hdr.Slice(8, 8)) != 8) break;
                size = BinaryPrimitives.ReadUInt64BigEndian(hdr.Slice(8, 8));
                headerLen = 16;
            }
            else if (size == 0)
            {
                size = (ulong)(fileLen - boxStart);
            }

            if (size < (ulong)headerLen) break;
            long boxEnd = boxStart + (long)Math.Min(size, (ulong)(fileLen - boxStart));

            if (type == 0x6D657461) // 'meta'
            {
                long payloadLen = boxEnd - (boxStart + headerLen);
                if (payloadLen > 4 && payloadLen <= 4 * 1024 * 1024)
                {
                    byte[] metaBuf = new byte[payloadLen];
                    try
                    {
                        fs.ReadExactly(metaBuf, 0, (int)payloadLen);
                    }
                    catch (EndOfStreamException)
                    {
                        break;
                    }
                    var info = ParseIsoBmffMetaPayload(metaBuf.AsSpan(4, (int)payloadLen - 4)); // skip 4-byte FullBox version+flags
                    if (info != null) return info;
                }
            }

            if (boxEnd <= boxStart) break;
            fs.Position = boxEnd;
        }
        return null;
    }

    private static ImageColorInfo? ParseIsoBmffMetaPayload(ReadOnlySpan<byte> meta)
    {
        uint? primaryItemId = null;
        var colrByPropertyIndex = new Dictionary<int, ImageColorInfo>();
        ImageColorInfo? firstColr = null;
        var ipmaMap = new Dictionary<uint, List<int>>();

        int pos = 0;
        while (pos + 8 <= meta.Length)
        {
            if (!TryReadBox(meta, pos, out uint type, out int payloadStart, out int boxEnd))
                break;

            var payload = meta.Slice(payloadStart, boxEnd - payloadStart);
            if (type == 0x7069746D && payload.Length >= 6) // 'pitm'
            {
                byte ver = payload[0];
                if (ver == 0 && payload.Length >= 6)
                    primaryItemId = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(4, 2));
                else if (ver >= 1 && payload.Length >= 8)
                    primaryItemId = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4));
            }
            else if (type == 0x69707270) // 'iprp'
            {
                ParseIprpBox(payload, colrByPropertyIndex, ref firstColr, ipmaMap);
            }

            pos = boxEnd;
        }

        if (primaryItemId.HasValue && ipmaMap.TryGetValue(primaryItemId.Value, out var propIndices))
        {
            // Prefer explicit 'nclx' over ICC if multiple colr boxes are attached to the primary item,
            // merging primaries from an accompanying ICC box when nclx specifies cp=2 (Unspecified).
            ImageColorInfo? nclxPrimary = null;
            ImageColorInfo? iccPrimary = null;
            foreach (int idx in propIndices)
            {
                if (colrByPropertyIndex.TryGetValue(idx, out var ci))
                {
                    if (ci.SourceTag.StartsWith("ISOBMFF-nclx", StringComparison.Ordinal))
                        nclxPrimary ??= ci;
                    else
                        iccPrimary ??= ci;
                }
            }
            if (nclxPrimary != null)
            {
                if (nclxPrimary.PrimariesUnspecified && iccPrimary != null && !iccPrimary.PrimariesUnspecified)
                {
                    nclxPrimary.Primaries = iccPrimary.Primaries;
                    nclxPrimary.PrimariesUnspecified = false;
                }
                return nclxPrimary;
            }
            if (iccPrimary != null)
                return iccPrimary;
        }

        return firstColr;
    }

    private static void ParseIprpBox(
        ReadOnlySpan<byte> iprp,
        Dictionary<int, ImageColorInfo> colrByPropIndex,
        ref ImageColorInfo? firstColr,
        Dictionary<uint, List<int>> ipmaMap)
    {
        int pos = 0;
        while (pos + 8 <= iprp.Length)
        {
            if (!TryReadBox(iprp, pos, out uint type, out int payloadStart, out int boxEnd))
                break;

            var payload = iprp.Slice(payloadStart, boxEnd - payloadStart);
            if (type == 0x6970636F) // 'ipco' (1-indexed property container)
            {
                int p = 0;
                int propIdx = 1;
                while (p + 8 <= payload.Length)
                {
                    if (!TryReadBox(payload, p, out uint pType, out int pStart, out int pEnd))
                        break;

                    if (pType == 0x636F6C72) // 'colr'
                    {
                        var colrInfo = ParseColrPayload(payload.Slice(pStart, pEnd - pStart));
                        if (colrInfo != null)
                        {
                            colrByPropIndex[propIdx] = colrInfo;
                            firstColr ??= colrInfo;
                        }
                    }

                    propIdx++;
                    p = pEnd;
                }
            }
            else if (type == 0x69706D61 && payload.Length >= 8) // 'ipma'
            {
                byte ver = payload[0];
                uint flags = ((uint)payload[1] << 16) | ((uint)payload[2] << 8) | payload[3];
                bool largePropIdx = (flags & 1) != 0;
                uint entryCount = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4));
                int off = 8;

                for (uint e = 0; e < entryCount && off < payload.Length; e++)
                {
                    uint itemId;
                    if (ver < 1)
                    {
                        if (off + 2 > payload.Length) break;
                        itemId = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(off, 2));
                        off += 2;
                    }
                    else
                    {
                        if (off + 4 > payload.Length) break;
                        itemId = BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(off, 4));
                        off += 4;
                    }

                    if (off >= payload.Length) break;
                    int assocCount = payload[off++];
                    if (!ipmaMap.TryGetValue(itemId, out var list))
                    {
                        list = new List<int>(assocCount);
                        ipmaMap[itemId] = list;
                    }

                    for (int a = 0; a < assocCount; a++)
                    {
                        if (largePropIdx)
                        {
                            if (off + 2 > payload.Length) break;
                            ushort raw = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(off, 2));
                            off += 2;
                            list.Add(raw & 0x7FFF);
                        }
                        else
                        {
                            if (off + 1 > payload.Length) break;
                            byte raw = payload[off++];
                            list.Add(raw & 0x7F);
                        }
                    }
                }
            }

            pos = boxEnd;
        }
    }

    private static ImageColorInfo? ParseColrPayload(ReadOnlySpan<byte> colr)
    {
        if (colr.Length < 4) return null;
        uint colourType = BinaryPrimitives.ReadUInt32BigEndian(colr[..4]);

        if (colourType == 0x6E636C78 && colr.Length >= 10) // 'nclx'
        {
            ushort cp = BinaryPrimitives.ReadUInt16BigEndian(colr.Slice(4, 2));
            ushort tc = BinaryPrimitives.ReadUInt16BigEndian(colr.Slice(6, 2));
            // ISO/IEC 14496-12 nclx byte 10: bit 7 = full_range_flag (1 = full range, 0 = limited range 16-235 / 64-940)
            bool fullRange = colr.Length < 11 || (colr[10] & 0x80) != 0;
            return FromCicp(cp, tc, fullRange, "ISOBMFF-nclx");
        }
        if ((colourType == 0x70726F66 || colourType == 0x72494343) && colr.Length > 136) // 'prof' or 'rICC'
        {
            return ParseIccProfile(colr.Slice(4).ToArray());
        }
        return null;
    }

    private static bool TryReadBox(ReadOnlySpan<byte> buf, int pos, out uint type, out int payloadStart, out int boxEnd)
    {
        type = 0;
        payloadStart = 0;
        boxEnd = 0;
        if (pos + 8 > buf.Length) return false;

        ulong size = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(pos, 4));
        type = BinaryPrimitives.ReadUInt32BigEndian(buf.Slice(pos + 4, 4));
        int hdrLen = 8;

        if (size == 1)
        {
            if (pos + 16 > buf.Length) return false;
            size = BinaryPrimitives.ReadUInt64BigEndian(buf.Slice(pos + 8, 8));
            hdrLen = 16;
        }
        else if (size == 0)
        {
            size = (ulong)(buf.Length - pos);
        }

        if (size < (ulong)hdrLen) return false;
        long end = pos + (long)Math.Min(size, (ulong)(buf.Length - pos));
        if (end <= pos) return false;

        payloadStart = pos + hdrLen;
        boxEnd = (int)end;
        return true;
    }

    internal static ImageColorInfo? FromCicp(int primaries, int transfer, bool fullRange, string sourceTag)
    {
        // CICP value 2 = Unspecified; if both are unspecified and range is full, fall back to other tags/heuristics
        if (primaries == 2 && transfer == 2 && fullRange)
            return null;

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
        string rangeTag = fullRange ? "" : ",limited";
        return new ImageColorInfo
        {
            Primaries = cp,
            Transfer = tf,
            IsLimitedRange = !fullRange,
            PrimariesUnspecified = (primaries == 2),
            DetectedFromContainer = true,
            SourceTag = $"{sourceTag}(cp={primaries},tc={transfer}{rangeTag})"
        };
    }
}
