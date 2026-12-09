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
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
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
        var formatted = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        if (formatted.CanFreeze && !formatted.IsFrozen) formatted.Freeze();

        var w = formatted.PixelWidth;
        var h = formatted.PixelHeight;
        var stride = w * 4;
        var pixels = new byte[stride * h];
        formatted.CopyPixels(pixels, stride, 0);
        return (w, h, pixels);
    }

    public static (BitmapSource? Bitmap, string? DataUri) BuildCandidateCrop(
        byte[] mosaicBgra,
        int mosaicW,
        int mosaicH,
        int cropX,
        int cropY,
        int cropW,
        int cropH,
        bool drawCrosshairOverlay = true)
    {
        if (mosaicW <= 0 || mosaicH <= 0 || cropW <= 0 || cropH <= 0 || mosaicBgra.Length < mosaicW * mosaicH * 4)
            return (null, null);

        var safeX = Math.Clamp(cropX, 0, mosaicW - 1);
        var safeY = Math.Clamp(cropY, 0, mosaicH - 1);
        var safeW = Math.Clamp(cropW, 1, mosaicW - safeX);
        var safeH = Math.Clamp(cropH, 1, mosaicH - safeY);

        var cropBytes = new byte[safeW * safeH * 4];
        for (var y = 0; y < safeH; y++)
        {
            var srcOffset = ((safeY + y) * mosaicW + safeX) * 4;
            var dstOffset = (y * safeW) * 4;
            Buffer.BlockCopy(mosaicBgra, srcOffset, cropBytes, dstOffset, safeW * 4);
        }

        if (drawCrosshairOverlay)
        {
            DrawTacticalReticleOnBgra(cropBytes, safeW, safeH);
        }

        var bmp = BitmapSource.Create(safeW, safeH, 96, 96, PixelFormats.Bgra32, null, cropBytes, safeW * 4);
        bmp.Freeze();

        string? dataUri = null;
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var outMs = new MemoryStream();
            encoder.Save(outMs);
            dataUri = $"data:image/png;base64,{Convert.ToBase64String(outMs.ToArray())}";
        }
        catch
        {
            // Ignore encoding failure
        }

        return (bmp, dataUri);
    }

    public static BitmapSource? CreatePreviewBitmap(byte[] bgra, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) return null;
        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        bmp.Freeze();
        return bmp;
    }

    private static void DrawTacticalReticleOnBgra(byte[] bgra, int w, int h)
    {
        // Subtle amber/green corner brackets at 16% inset to frame detected structure cleanly
        var padX = Math.Max(6, (int)(w * 0.16));
        var padY = Math.Max(6, (int)(h * 0.16));
        var len = Math.Max(6, Math.Min(w, h) / 7);

        void Plot(int px, int py)
        {
            if (px < 0 || px >= w || py < 0 || py >= h) return;
            var i = (py * w + px) * 4;
            // Amber #DF9E43 in BGRA
            bgra[i] = 0x43;
            bgra[i + 1] = 0x9E;
            bgra[i + 2] = 0xDF;
            bgra[i + 3] = 0xFF;
        }

        var x0 = padX;
        var y0 = padY;
        var x1 = w - 1 - padX;
        var y1 = h - 1 - padY;
        for (var k = 0; k < len; k++)
        {
            Plot(x0 + k, y0); Plot(x0, y0 + k);
            Plot(x1 - k, y0); Plot(x1, y0 + k);
            Plot(x0 + k, y1); Plot(x0, y1 - k);
            Plot(x1 - k, y1); Plot(x1, y1 - k);
        }
    }
}
