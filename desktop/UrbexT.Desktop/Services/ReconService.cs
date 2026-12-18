using System.Buffers;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UrbexT.Desktop.Services;

public static class ReconImageService
{
    public static (int Width, int Height, byte[] BgraPixels)? DecodeBgra32(byte[] encodedBytes)
    {
        try
        {
            using var ms = new MemoryStream(encodedBytes);
            var decoder = BitmapDecoder.Create(
                ms,
                BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;
            return ExtractBgra32(decoder.Frames[0]);
        }
        catch
        {
            return null;
        }
    }

    public static (int Width, int Height, byte[] BgraPixels)? LoadImageFileBgra32(string path, int maxDimension = 4096)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            BitmapSource src = bmp;
            if (src.PixelWidth > maxDimension || src.PixelHeight > maxDimension)
            {
                var scale = Math.Min((double)maxDimension / src.PixelWidth, (double)maxDimension / src.PixelHeight);
                var resized = new TransformedBitmap(src, new ScaleTransform(scale, scale));
                resized.Freeze();
                src = resized;
            }
            return ExtractBgra32(src);
        }
        catch
        {
            return null;
        }
    }

    public static (int Width, int Height, byte[] BgraPixels) ExtractBgra32(BitmapSource source)
    {
        var w = source.PixelWidth;
        var h = source.PixelHeight;
        if (w <= 0 || h <= 0 || (long)w * h * 4L > 128L * 1024L * 1024L)
        {
            return (0, 0, Array.Empty<byte>());
        }

        var pxCount = w * h;
        var dstStride = w * 4;

        if (source.Format == PixelFormats.Bgra32)
        {
            var pixels = new byte[dstStride * h];
            source.CopyPixels(pixels, dstStride, 0);
            return (w, h, pixels);
        }

        if (source.Format == PixelFormats.Bgr32)
        {
            var pixels = new byte[dstStride * h];
            source.CopyPixels(pixels, dstStride, 0);
            for (var i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
            }
            return (w, h, pixels);
        }

        if (source.Format == PixelFormats.Bgr24)
        {
            var srcStride = w * 3;
            var srcLen = srcStride * h;
            var srcBuf = ArrayPool<byte>.Shared.Rent(srcLen);
            try
            {
                source.CopyPixels(srcBuf, srcStride, 0);
                var pixels = new byte[dstStride * h];
                if (pxCount >= 65_536)
                {
                    Parallel.For(0, h, y =>
                    {
                        var si = y * srcStride;
                        var di = y * dstStride;
                        for (var x = 0; x < w; x++, si += 3, di += 4)
                        {
                            pixels[di] = srcBuf[si];
                            pixels[di + 1] = srcBuf[si + 1];
                            pixels[di + 2] = srcBuf[si + 2];
                            pixels[di + 3] = 255;
                        }
                    });
                }
                else
                {
                    for (int si = 0, di = 0, p = 0; p < pxCount; p++, si += 3, di += 4)
                    {
                        pixels[di] = srcBuf[si];
                        pixels[di + 1] = srcBuf[si + 1];
                        pixels[di + 2] = srcBuf[si + 2];
                        pixels[di + 3] = 255;
                    }
                }
                return (w, h, pixels);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(srcBuf);
            }
        }

        var formatted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        if (formatted.CanFreeze && !formatted.IsFrozen) formatted.Freeze();
        var fallbackPixels = new byte[dstStride * h];
        formatted.CopyPixels(fallbackPixels, dstStride, 0);
        return (w, h, fallbackPixels);
    }

    public sealed record CandidateCropBundle(
        BitmapSource? Bitmap,
        string? DataUri,
        byte[]? RawCropBgra,
        int RawWidth,
        int RawHeight,
        byte[]? RawPngBytes,
        byte[]? FramedPngBytes = null);

    public static (BitmapSource? Bitmap, string? DataUri) BuildCandidateCrop(
        byte[] mosaicBgra,
        int mosaicW,
        int mosaicH,
        int cropX,
        int cropY,
        int cropW,
        int cropH,
        bool drawCrosshairOverlay = true,
        double boxRelX = 0.16,
        double boxRelY = 0.16,
        double boxRelW = 0.68,
        double boxRelH = 0.68)
    {
        var bundle = BuildCandidateCropBundle(
            mosaicBgra, mosaicW, mosaicH, cropX, cropY, cropW, cropH,
            drawCrosshairOverlay, boxRelX, boxRelY, boxRelW, boxRelH);
        return (bundle.Bitmap, bundle.DataUri);
    }

    public static CandidateCropBundle BuildCandidateCropBundle(
        byte[] mosaicBgra,
        int mosaicW,
        int mosaicH,
        int cropX,
        int cropY,
        int cropW,
        int cropH,
        bool drawCrosshairOverlay = true,
        double boxRelX = 0.16,
        double boxRelY = 0.16,
        double boxRelW = 0.68,
        double boxRelH = 0.68)
    {
        if (mosaicW <= 0 || mosaicH <= 0 || cropW <= 0 || cropH <= 0 || mosaicBgra.LongLength < (long)mosaicW * mosaicH * 4L)
            return new CandidateCropBundle(null, null, null, 0, 0, null);

        var safeX = Math.Clamp(cropX, 0, mosaicW - 1);
        var safeY = Math.Clamp(cropY, 0, mosaicH - 1);
        var safeW = Math.Clamp(cropW, 1, mosaicW - safeX);
        var safeH = Math.Clamp(cropH, 1, mosaicH - safeY);

        const int maxCropDim = 512;
        byte[] cropBytes;
        int outW, outH;
        if (safeW > maxCropDim || safeH > maxCropDim)
        {
            var scale = Math.Min((double)maxCropDim / safeW, (double)maxCropDim / safeH);
            outW = Math.Max(32, (int)Math.Round(safeW * scale));
            outH = Math.Max(32, (int)Math.Round(safeH * scale));
            cropBytes = DownsampleBgraRegion(mosaicBgra, mosaicW, safeX, safeY, safeW, safeH, outW, outH);
        }
        else
        {
            outW = safeW;
            outH = safeH;
            cropBytes = new byte[outW * outH * 4];
            for (var y = 0; y < outH; y++)
            {
                var srcOffset = ((safeY + y) * mosaicW + safeX) * 4;
                var dstOffset = (y * outW) * 4;
                Buffer.BlockCopy(mosaicBgra, srcOffset, cropBytes, dstOffset, outW * 4);
            }
        }

        // Preserve unreticled clean BGRA & PNG for Stage 2 ONNX inference & ML training dataset
        var rawCleanBgra = (byte[])cropBytes.Clone();
        byte[]? rawPngBytes = EncodeBgraAsPng(rawCleanBgra, outW, outH);

        // Subtle local percentile luminance stretch so shadowed ruins/overgrown bunkers look crisp in UI
        EnhanceCropClarity(cropBytes, outW, outH);

        if (drawCrosshairOverlay)
        {
            DrawTacticalReticleOnBgra(cropBytes, outW, outH, boxRelX, boxRelY, boxRelW, boxRelH);
        }

        var bmp = BitmapSource.Create(outW, outH, 96, 96, PixelFormats.Bgra32, null, cropBytes, outW * 4);
        bmp.Freeze();

        string? dataUri = null;
        var uiPng = EncodeBitmapAsPng(bmp);
        if (uiPng is not null)
        {
            dataUri = $"data:image/png;base64,{Convert.ToBase64String(uiPng)}";
        }

        return new CandidateCropBundle(bmp, dataUri, rawCleanBgra, outW, outH, rawPngBytes, uiPng);
    }

    private static byte[]? EncodeBgraAsPng(byte[] bgra, int width, int height)
    {
        try
        {
            var rawBmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
            rawBmp.Freeze();
            return EncodeBitmapAsPng(rawBmp);
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? EncodeBitmapAsPng(BitmapSource bmp)
    {
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var outMs = new MemoryStream();
            encoder.Save(outMs);
            return outMs.ToArray();
        }
        catch
        {
            return null;
        }
    }

    public static BitmapSource? CreatePreviewBitmap(byte[] bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgra.LongLength < (long)width * height * 4L) return null;
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        bmp.Freeze();
        return bmp;
    }

    private static byte[] DownsampleBgraRegion(
        byte[] src,
        int srcStrideW,
        int srcX0,
        int srcY0,
        int srcW,
        int srcH,
        int dstW,
        int dstH)
    {
        var dst = new byte[dstW * dstH * 4];
        var x0Lut = new int[dstW];
        var x1Lut = new int[dstW];
        var fxLut = new double[dstW];
        var srcXMax = srcX0 + srcW - 1;
        var srcYMax = srcY0 + srcH - 1;
        for (var dx = 0; dx < dstW; dx++)
        {
            var sxFloat = srcX0 + (dx + 0.5) * srcW / dstW - 0.5;
            var x0 = Math.Clamp((int)Math.Floor(sxFloat), srcX0, srcXMax);
            x0Lut[dx] = x0;
            x1Lut[dx] = Math.Min(srcXMax, x0 + 1);
            fxLut[dx] = Math.Clamp(sxFloat - x0, 0.0, 1.0);
        }

        void ProcessRow(int dy)
        {
            var syFloat = srcY0 + (dy + 0.5) * srcH / dstH - 0.5;
            var y0 = Math.Clamp((int)Math.Floor(syFloat), srcY0, srcYMax);
            var y1 = Math.Min(srcYMax, y0 + 1);
            var fy = Math.Clamp(syFloat - y0, 0.0, 1.0);
            var invFy = 1.0 - fy;
            var row0 = y0 * srcStrideW;
            var row1 = y1 * srcStrideW;
            var dstRow = dy * dstW;

            for (var dx = 0; dx < dstW; dx++)
            {
                var x0 = x0Lut[dx];
                var x1 = x1Lut[dx];
                var fx = fxLut[dx];
                var invFx = 1.0 - fx;

                var w00 = invFx * invFy;
                var w10 = fx * invFy;
                var w01 = invFx * fy;
                var w11 = fx * fy;

                var i00 = (row0 + x0) * 4;
                var i10 = (row0 + x1) * 4;
                var i01 = (row1 + x0) * 4;
                var i11 = (row1 + x1) * 4;
                var di = (dstRow + dx) * 4;

                dst[di] = (byte)Math.Clamp(Math.Round(src[i00] * w00 + src[i10] * w10 + src[i01] * w01 + src[i11] * w11), 0, 255);
                dst[di + 1] = (byte)Math.Clamp(Math.Round(src[i00 + 1] * w00 + src[i10 + 1] * w10 + src[i01 + 1] * w01 + src[i11 + 1] * w11), 0, 255);
                dst[di + 2] = (byte)Math.Clamp(Math.Round(src[i00 + 2] * w00 + src[i10 + 2] * w10 + src[i01 + 2] * w01 + src[i11 + 2] * w11), 0, 255);
                dst[di + 3] = 255;
            }
        }

        if ((long)dstW * dstH >= 65_536)
        {
            Parallel.For(0, dstH, ProcessRow);
        }
        else
        {
            for (var dy = 0; dy < dstH; dy++) ProcessRow(dy);
        }
        return dst;
    }

    private static void EnhanceCropClarity(byte[] bgra, int w, int h)
    {
        var total = w * h;
        if (total < 64) return;
        int minL = 255, maxL = 0;
        for (var i = 0; i < total; i += 2)
        {
            var bi = i * 4;
            var l = (bgra[bi] * 29 + bgra[bi + 1] * 150 + bgra[bi + 2] * 77) >> 8;
            if (l < minL) minL = l;
            if (l > maxL) maxL = l;
        }
        var range = maxL - minL;
        if (range < 24 || range > 215) return;

        // Gentle 38% contrast blend via precomputed 256-entry LUT so dark ruins lift cleanly with minimal CPU cost
        var gain = Math.Clamp(225.0 / range, 1.05, 1.42);
        var center = (minL + maxL) * 0.5;
        var lut = new byte[256];
        for (var v = 0; v < 256; v++)
        {
            var stretched = center + (v - center) * gain;
            var blended = v * 0.62 + stretched * 0.38;
            lut[v] = (byte)Math.Clamp(Math.Round(blended), 0, 255);
        }

        void ProcessRow(int y)
        {
            var rowOff = y * w * 4;
            for (var x = 0; x < w; x++)
            {
                var bi = rowOff + x * 4;
                bgra[bi] = lut[bgra[bi]];
                bgra[bi + 1] = lut[bgra[bi + 1]];
                bgra[bi + 2] = lut[bgra[bi + 2]];
                bgra[bi + 3] = 255;
            }
        }

        if (total >= 65_536)
        {
            Parallel.For(0, h, ProcessRow);
        }
        else
        {
            for (var y = 0; y < h; y++) ProcessRow(y);
        }
    }

    private static void DrawTacticalReticleOnBgra(
        byte[] bgra,
        int w,
        int h,
        double boxRelX,
        double boxRelY,
        double boxRelW,
        double boxRelH)
    {
        if (w < 24 || h < 24) return;
        var maxX0 = Math.Max(4, w - 16);
        var maxY0 = Math.Max(4, h - 16);
        var x0 = Math.Clamp((int)Math.Round(w * boxRelX), 4, maxX0);
        var y0 = Math.Clamp((int)Math.Round(h * boxRelY), 4, maxY0);
        var minX1 = Math.Min(w - 5, x0 + 8);
        var minY1 = Math.Min(h - 5, y0 + 8);
        var x1 = Math.Clamp((int)Math.Round(w * (boxRelX + boxRelW)), minX1, Math.Max(minX1, w - 5));
        var y1 = Math.Clamp((int)Math.Round(h * (boxRelY + boxRelH)), minY1, Math.Max(minY1, h - 5));
        var len = Math.Clamp(Math.Min(x1 - x0, y1 - y0) / 3, 5, 18);

        void Plot(int px, int py, byte b, byte g, byte r)
        {
            if (px < 0 || px >= w || py < 0 || py >= h) return;
            var i = (py * w + px) * 4;
            bgra[i] = b;
            bgra[i + 1] = g;
            bgra[i + 2] = r;
            bgra[i + 3] = 255;
        }

        void PlotThick(int px, int py)
        {
            Plot(px + 1, py + 1, 0x0E, 0x12, 0x10);
            Plot(px, py, 0x43, 0x9E, 0xDF);
            Plot(px + 1, py, 0x43, 0x9E, 0xDF);
            Plot(px, py + 1, 0x43, 0x9E, 0xDF);
        }

        for (var k = 0; k < len; k++)
        {
            PlotThick(x0 + k, y0); PlotThick(x0, y0 + k);
            PlotThick(x1 - k, y0); PlotThick(x1, y0 + k);
            PlotThick(x0 + k, y1); PlotThick(x0, y1 - k);
            PlotThick(x1 - k, y1); PlotThick(x1, y1 - k);
        }

        // Subtle center reticle tick
        var cx = (x0 + x1) / 2;
        var cy = (y0 + y1) / 2;
        for (var d = 3; d <= 6; d++)
        {
            Plot(cx - d, cy, 0x86, 0xB3, 0x6D);
            Plot(cx + d, cy, 0x86, 0xB3, 0x6D);
            Plot(cx, cy - d, 0x86, 0xB3, 0x6D);
            Plot(cx, cy + d, 0x86, 0xB3, 0x6D);
        }
    }
}
