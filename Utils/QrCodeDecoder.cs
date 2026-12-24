using System;
using System.Collections.Generic;
using ZXing;
using ZXing.Common;
using ZXing.Multi.QrCode;
using ZXing.QrCode;

namespace SinmaiAssist.Utils;

public sealed class QrDecodeOutcome
{
    public bool Success { get; }
    public string Text { get; }
    public bool IsMaimaiCode { get; }
    public int CandidateCount { get; }

    public QrDecodeOutcome(bool success, string text, bool isMaimaiCode, int candidateCount)
    {
        Success = success;
        Text = text ?? string.Empty;
        IsMaimaiCode = isMaimaiCode;
        CandidateCount = candidateCount;
    }

    public static QrDecodeOutcome NotFound() => new QrDecodeOutcome(false, string.Empty, false, 0);
}

public static class QrCodeDecoder
{
    private const int MaxSupportedDimension = 16384;

    private static readonly IDictionary<DecodeHintType, object> DecodeHints =
        new Dictionary<DecodeHintType, object>
        {
            { DecodeHintType.TRY_HARDER, true },
            { DecodeHintType.CHARACTER_SET, "UTF-8" },
            { DecodeHintType.POSSIBLE_FORMATS, new List<BarcodeFormat> { BarcodeFormat.QR_CODE } }
        };

    private sealed class CandidateInfo
    {
        public string Text;
        public bool IsMaimai;
        public long Timestamp; // YYMMDDHHMMSS parsed from SGWCMAID, or -1 if absent
        public double Area;    // Approximate bounding-box area in source pixels
    }

    public static bool IsMaimaiQr(string text)
    {
        string normalized = NormalizeQrText(text);
        return normalized.StartsWith("SGWCMAID", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryParseMaimaiTimestamp(string text, out long timestamp)
    {
        timestamp = -1;
        string normalized = NormalizeQrText(text);
        if (!normalized.StartsWith("SGWCMAID", StringComparison.OrdinalIgnoreCase) || normalized.Length < 20)
        {
            return false;
        }

        // Format: SGWCMAID + YYMMDDHHMMSS (12 ASCII digits at indices 8..19)
        long val = 0;
        for (int i = 8; i < 20; i++)
        {
            char ch = normalized[i];
            if (ch < '0' || ch > '9')
            {
                return false;
            }
            val = val * 10 + (ch - '0');
        }

        int month = (int)((val / 100000000L) % 100);
        int day = (int)((val / 1000000L) % 100);
        int hour = (int)((val / 10000L) % 100);
        int minute = (int)((val / 100L) % 100);
        int second = (int)(val % 100);
        if (month < 1 || month > 12 || day < 1 || day > 31 || hour > 23 || minute > 59 || second > 59)
        {
            return false;
        }

        timestamp = val;
        return true;
    }

    public static string NormalizeQrText(string text)
    {
        return string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();
    }

    public static QrDecodeOutcome DecodeBgra32(byte[] bgra, int width, int height, bool enableTileSearch = true)
    {
        if (!ValidateBuffer(bgra, width, height))
        {
            return QrDecodeOutcome.NotFound();
        }

        var candidates = new Dictionary<string, CandidateInfo>(StringComparer.Ordinal);

        // 1. Direct full-image decode (collects all visible QR codes, including multiple WeChat cards).
        TryCollectFromBgra(bgra, width, height, coordScale: 1.0, candidates);

        // 2. For large screenshots (4K / multi-monitor), also decode at 0.5x so oversized QR codes are not missed.
        if (Math.Max(width, height) > 1600)
        {
            byte[] half = DownscaleHalfBgra32(bgra, width, height, out int hw, out int hh);
            TryCollectFromBgra(half, hw, hh, coordScale: 2.0, candidates);
        }

        if (TryPickBest(candidates, requireMaimai: true, out var maimaiFull))
        {
            return maimaiFull;
        }

        // 3. Pad tightly-cropped images with a white quiet zone when direct pass found nothing.
        if (candidates.Count == 0 && Math.Max(width, height) <= 900)
        {
            byte[] padded = PadWhiteBgra32(bgra, width, height, 32, out int pw, out int ph);
            TryCollectFromBgra(padded, pw, ph, coordScale: 1.0, candidates);
            if (TryPickBest(candidates, requireMaimai: true, out var maimaiPadded))
            {
                return maimaiPadded;
            }
        }

        // 4. Overlapping tile search for small QR codes inside a full desktop capture.
        // Scan all tiles without stopping at the first match so older thumbnails never shadow a newer code.
        if (enableTileSearch && (width >= 900 || height >= 700))
        {
            SearchTiles(bgra, width, height, 720, 360, candidates);
            if (TryPickBest(candidates, requireMaimai: true, out var maimaiTiled))
            {
                return maimaiTiled;
            }
        }

        if (TryPickBest(candidates, requireMaimai: false, out var fallback))
        {
            return fallback;
        }

        return QrDecodeOutcome.NotFound();
    }

    public static byte[] CropBgra32(byte[] src, int srcW, int srcH, int x, int y, int w, int h)
    {
        if (!ValidateBuffer(src, srcW, srcH))
        {
            throw new ArgumentException("Invalid BGRA32 source buffer.");
        }

        int cx = Math.Max(0, Math.Min(x, srcW - 1));
        int cy = Math.Max(0, Math.Min(y, srcH - 1));
        int cw = Math.Max(1, Math.Min(w, srcW - cx));
        int ch = Math.Max(1, Math.Min(h, srcH - cy));

        byte[] dst = new byte[checked(cw * ch * 4)];
        int srcStride = srcW * 4;
        int dstStride = cw * 4;
        int xByteOffset = cx * 4;

        for (int row = 0; row < ch; row++)
        {
            Buffer.BlockCopy(src, (cy + row) * srcStride + xByteOffset, dst, row * dstStride, dstStride);
        }

        return dst;
    }

    public static byte[] PadWhiteBgra32(byte[] src, int srcW, int srcH, int margin, out int dstW, out int dstH)
    {
        dstW = checked(srcW + margin * 2);
        dstH = checked(srcH + margin * 2);
        byte[] dst = new byte[checked(dstW * dstH * 4)];
        for (int i = 0; i < dst.Length; i++)
        {
            dst[i] = 255;
        }

        int srcStride = srcW * 4;
        int dstStride = dstW * 4;
        int marginBytes = margin * 4;
        for (int row = 0; row < srcH; row++)
        {
            Buffer.BlockCopy(src, row * srcStride, dst, (row + margin) * dstStride + marginBytes, srcStride);
        }

        return dst;
    }

    public static byte[] DownscaleHalfBgra32(byte[] src, int srcW, int srcH, out int dstW, out int dstH)
    {
        dstW = Math.Max(1, srcW / 2);
        dstH = Math.Max(1, srcH / 2);
        byte[] dst = new byte[checked(dstW * dstH * 4)];
        int srcStride = srcW * 4;
        int dstStride = dstW * 4;

        for (int y = 0; y < dstH; y++)
        {
            int sy0 = Math.Min(y * 2, srcH - 1);
            int sy1 = Math.Min(sy0 + 1, srcH - 1);
            int row0 = sy0 * srcStride;
            int row1 = sy1 * srcStride;
            int dRow = y * dstStride;

            for (int x = 0; x < dstW; x++)
            {
                int sx0 = Math.Min(x * 2, srcW - 1) * 4;
                int sx1 = Math.Min(x * 2 + 1, srcW - 1) * 4;
                int p00 = row0 + sx0;
                int p01 = row0 + sx1;
                int p10 = row1 + sx0;
                int p11 = row1 + sx1;
                int d = dRow + x * 4;

                dst[d] = (byte)((src[p00] + src[p01] + src[p10] + src[p11]) >> 2);
                dst[d + 1] = (byte)((src[p00 + 1] + src[p01 + 1] + src[p10 + 1] + src[p11 + 1]) >> 2);
                dst[d + 2] = (byte)((src[p00 + 2] + src[p01 + 2] + src[p10 + 2] + src[p11 + 2]) >> 2);
                dst[d + 3] = 255;
            }
        }

        return dst;
    }

    public static bool TryConvertDibToBgra32(byte[] dib, out byte[] bgra, out int width, out int height)
    {
        bgra = null;
        width = 0;
        height = 0;

        if (dib == null || dib.Length < 40)
        {
            return false;
        }

        int headerSize = BitConverter.ToInt32(dib, 0);
        int rawW = BitConverter.ToInt32(dib, 4);
        int rawH = BitConverter.ToInt32(dib, 8);
        short planes = BitConverter.ToInt16(dib, 12);
        short bitCount = BitConverter.ToInt16(dib, 14);
        int compression = BitConverter.ToInt32(dib, 16);
        int clrUsed = BitConverter.ToInt32(dib, 32);

        if (headerSize < 40 || headerSize > dib.Length || planes != 1)
        {
            return false;
        }

        bool topDown = rawH < 0;
        int absH = rawH == int.MinValue ? 0 : Math.Abs(rawH);
        if (rawW <= 0 || absH <= 0 || rawW > MaxSupportedDimension || absH > MaxSupportedDimension)
        {
            return false;
        }

        // Only uncompressed BI_RGB (0) and BI_BITFIELDS (3) 24/32bpp DIBs are needed for Windows clipboard images.
        if ((bitCount != 24 && bitCount != 32) || (compression != 0 && compression != 3))
        {
            return false;
        }

        int pixelOffset = headerSize;
        if (headerSize == 40 && compression == 3)
        {
            pixelOffset += 12;
        }
        if (clrUsed > 0)
        {
            long paletteBytes = (long)clrUsed * 4L;
            if (paletteBytes > dib.Length - pixelOffset)
            {
                return false;
            }
            pixelOffset += (int)paletteBytes;
        }

        int bytesPerPixel = bitCount / 8;
        long srcStrideLong = (((long)rawW * bitCount + 31L) / 32L) * 4L;
        long requiredPixels = srcStrideLong * absH;
        if (pixelOffset < 0 || pixelOffset + requiredPixels > dib.Length)
        {
            return false;
        }

        int srcStride = (int)srcStrideLong;
        byte[] output = new byte[checked(rawW * absH * 4)];
        int dstStride = rawW * 4;

        int rShift = 16, gShift = 8, bShift = 0;
        bool useBitfields = bitCount == 32 && compression == 3;
        if (useBitfields)
        {
            const int maskOffset = 40;
            if (maskOffset + 12 <= dib.Length)
            {
                uint rMask = BitConverter.ToUInt32(dib, maskOffset);
                uint gMask = BitConverter.ToUInt32(dib, maskOffset + 4);
                uint bMask = BitConverter.ToUInt32(dib, maskOffset + 8);
                if (TryGetChannelShift(rMask, out int rs) &&
                    TryGetChannelShift(gMask, out int gs) &&
                    TryGetChannelShift(bMask, out int bs))
                {
                    rShift = rs;
                    gShift = gs;
                    bShift = bs;
                }
                else
                {
                    useBitfields = false;
                }
            }
            else
            {
                useBitfields = false;
            }
        }

        for (int y = 0; y < absH; y++)
        {
            int srcRow = topDown ? y : (absH - 1 - y);
            int sOff = pixelOffset + srcRow * srcStride;
            int dOff = y * dstStride;

            if (bitCount == 32 && !useBitfields)
            {
                Buffer.BlockCopy(dib, sOff, output, dOff, dstStride);
                for (int x = 3; x < dstStride; x += 4)
                {
                    output[dOff + x] = 255;
                }
            }
            else if (bitCount == 32)
            {
                for (int x = 0; x < rawW; x++)
                {
                    uint px = BitConverter.ToUInt32(dib, sOff + x * 4);
                    int d = dOff + x * 4;
                    output[d] = (byte)((px >> bShift) & 0xFF);
                    output[d + 1] = (byte)((px >> gShift) & 0xFF);
                    output[d + 2] = (byte)((px >> rShift) & 0xFF);
                    output[d + 3] = 255;
                }
            }
            else
            {
                for (int x = 0; x < rawW; x++)
                {
                    int s = sOff + x * bytesPerPixel;
                    int d = dOff + x * 4;
                    output[d] = dib[s];
                    output[d + 1] = dib[s + 1];
                    output[d + 2] = dib[s + 2];
                    output[d + 3] = 255;
                }
            }
        }

        bgra = output;
        width = rawW;
        height = absH;
        return true;
    }

    private static bool TryGetChannelShift(uint mask, out int shift)
    {
        switch (mask)
        {
            case 0x000000FFu: shift = 0; return true;
            case 0x0000FF00u: shift = 8; return true;
            case 0x00FF0000u: shift = 16; return true;
            case 0xFF000000u: shift = 24; return true;
            default: shift = 0; return false;
        }
    }

    private static bool ValidateBuffer(byte[] bgra, int width, int height)
    {
        if (bgra == null || width <= 0 || height <= 0 || width > MaxSupportedDimension || height > MaxSupportedDimension)
        {
            return false;
        }
        long required = (long)width * height * 4L;
        return required > 0 && bgra.Length >= required;
    }

    private static bool TryPickBest(Dictionary<string, CandidateInfo> candidates, bool requireMaimai, out QrDecodeOutcome outcome)
    {
        CandidateInfo best = null;
        foreach (CandidateInfo item in candidates.Values)
        {
            if (requireMaimai && !item.IsMaimai)
            {
                continue;
            }
            if (best == null || IsBetter(item, best))
            {
                best = item;
            }
        }

        if (best != null)
        {
            outcome = new QrDecodeOutcome(true, best.Text, best.IsMaimai, candidates.Count);
            return true;
        }

        outcome = QrDecodeOutcome.NotFound();
        return false;
    }

    private static bool IsBetter(CandidateInfo a, CandidateInfo b)
    {
        if (a.IsMaimai != b.IsMaimai)
        {
            return a.IsMaimai;
        }
        if (a.IsMaimai)
        {
            // 1. Prefer the newest embedded SGWCMAID YYMMDDHHMMSS timestamp.
            if (a.Timestamp != b.Timestamp)
            {
                return a.Timestamp > b.Timestamp;
            }
        }
        // 2. Prefer the larger QR bounding box in source pixels (opened popup over chat thumbnail).
        return a.Area > b.Area;
    }

    private static void SearchTiles(byte[] bgra, int width, int height, int tileSize, int step, Dictionary<string, CandidateInfo> candidates)
    {
        int effW = Math.Min(tileSize, width);
        int effH = Math.Min(tileSize, height);

        for (int y = 0; y < height; y += step)
        {
            int cy = Math.Min(y, Math.Max(0, height - effH));
            for (int x = 0; x < width; x += step)
            {
                int cx = Math.Min(x, Math.Max(0, width - effW));
                byte[] tile = CropBgra32(bgra, width, height, cx, cy, effW, effH);
                TryCollectFromBgra(tile, effW, effH, coordScale: 1.0, candidates);
                if (cx + effW >= width)
                {
                    break;
                }
            }
            if (cy + effH >= height)
            {
                break;
            }
        }
    }

    private static bool HasMaimai(Dictionary<string, CandidateInfo> candidates)
    {
        foreach (CandidateInfo item in candidates.Values)
        {
            if (item.IsMaimai)
            {
                return true;
            }
        }
        return false;
    }

    private static void TryCollectFromBgra(byte[] bgra, int width, int height, double coordScale, Dictionary<string, CandidateInfo> candidates)
    {
        var luminance = new RGBLuminanceSource(bgra, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
        TryDecodeLuminance(luminance, useGlobalHistogram: false, coordScale, candidates);
        if (!HasMaimai(candidates))
        {
            TryDecodeLuminance(luminance, useGlobalHistogram: true, coordScale, candidates);
        }
    }

    private static void TryDecodeLuminance(LuminanceSource luminance, bool useGlobalHistogram, double coordScale, Dictionary<string, CandidateInfo> candidates)
    {
        Binarizer binarizer = useGlobalHistogram
            ? (Binarizer)new GlobalHistogramBinarizer(luminance)
            : new HybridBinarizer(luminance);
        var binaryBitmap = new BinaryBitmap(binarizer);

        try
        {
            var multiReader = new QRCodeMultiReader();
            Result[] multiResults = multiReader.decodeMultiple(binaryBitmap, DecodeHints);
            if (multiResults != null && multiResults.Length > 0)
            {
                for (int i = 0; i < multiResults.Length; i++)
                {
                    AddCandidate(multiResults[i], coordScale, candidates);
                }
                return;
            }
        }
        catch
        {
            // Fall back to single QR decoder below.
        }

        try
        {
            var singleReader = new QRCodeReader();
            Result single = singleReader.decode(binaryBitmap, DecodeHints);
            AddCandidate(single, coordScale, candidates);
        }
        catch
        {
            // Ignore undecodable regions.
        }
    }

    private static void AddCandidate(Result result, double coordScale, Dictionary<string, CandidateInfo> candidates)
    {
        if (result == null)
        {
            return;
        }
        string text = NormalizeQrText(result.Text);
        if (text.Length == 0)
        {
            return;
        }

        double area = ComputeBoundingArea(result.ResultPoints, coordScale);
        if (candidates.TryGetValue(text, out CandidateInfo existing))
        {
            if (area > existing.Area)
            {
                existing.Area = area;
            }
            return;
        }

        bool isMaimai = IsMaimaiQr(text);
        TryParseMaimaiTimestamp(text, out long ts);
        candidates[text] = new CandidateInfo
        {
            Text = text,
            IsMaimai = isMaimai,
            Timestamp = ts,
            Area = area
        };
    }

    private static double ComputeBoundingArea(ResultPoint[] points, double coordScale)
    {
        if (points == null || points.Length == 0)
        {
            return 0.0;
        }

        float minX = float.MaxValue, maxX = float.MinValue;
        float minY = float.MaxValue, maxY = float.MinValue;
        int valid = 0;
        for (int i = 0; i < points.Length; i++)
        {
            ResultPoint pt = points[i];
            if (pt == null) continue;
            if (pt.X < minX) minX = pt.X;
            if (pt.X > maxX) maxX = pt.X;
            if (pt.Y < minY) minY = pt.Y;
            if (pt.Y > maxY) maxY = pt.Y;
            valid++;
        }

        if (valid < 2 || maxX <= minX || maxY <= minY)
        {
            return 0.0;
        }

        double w = (maxX - minX) * coordScale;
        double h = (maxY - minY) * coordScale;
        return w * h;
    }
}
