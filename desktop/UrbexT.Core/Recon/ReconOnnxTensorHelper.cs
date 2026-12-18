namespace UrbexT.Core.Recon;

public sealed record OnnxInputLayout(
    bool IsValid,
    bool IsNhwc,
    bool DynamicBatch,
    string? Error);

public sealed record OnnxShapeValidation(
    bool IsValid,
    string? Error);

/// <summary>
/// Pure-C# tensor layout validation, BGRA -> NCHW/NHWC bilinear preprocessing (ImageNet normalization),
/// and D4 (8-way dihedral rotation/flip) test-time augmentation helpers.
/// </summary>
public static class ReconOnnxTensorHelper
{
    public const int DefaultInputSize = 224;

    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] Std = [0.229f, 0.224f, 0.225f];

    public static OnnxInputLayout ClassifyInputShape(int[] dims, int expectedSize = DefaultInputSize)
    {
        if (dims is not { Length: 4 })
        {
            return new OnnxInputLayout(
                false,
                false,
                false,
                $"Ожидался 4D входной тензор [N, 3, {expectedSize}, {expectedSize}] или [N, {expectedSize}, {expectedSize}, 3].");
        }

        var batch = dims[0];
        var batchOk = batch == 1 || batch < 0;
        if (!batchOk)
        {
            return new OnnxInputLayout(
                false,
                false,
                false,
                $"Неподдерживаемый размер батча {batch}. Ожидается 1 или динамический N (-1).");
        }

        var dynamicBatch = batch < 0;

        // NCHW: [N, 3, H, W]
        if (dims[1] == 3 && dims[2] == expectedSize && dims[3] == expectedSize)
            return new OnnxInputLayout(true, false, dynamicBatch, null);

        // NHWC: [N, H, W, 3]
        if (dims[1] == expectedSize && dims[2] == expectedSize && dims[3] == 3)
            return new OnnxInputLayout(true, true, dynamicBatch, null);

        return new OnnxInputLayout(
            false,
            false,
            false,
            $"Неподдерживаемая форма входа [{string.Join(", ", dims)}]. Ожидается [N, 3, {expectedSize}, {expectedSize}] (NCHW) или [N, {expectedSize}, {expectedSize}, 3] (NHWC).");
    }

    public static OnnxShapeValidation ValidateOutputShape(int[] dims)
    {
        if (dims is null || dims.Length == 0)
            return new OnnxShapeValidation(false, "В модели отсутствует размерность выходного тензора.");

        if (dims.Length == 1)
        {
            var len = dims[0];
            if (len is 1 or 2 || len < 0)
                return new OnnxShapeValidation(true, null);
            return new OnnxShapeValidation(false, FormatClassCountError(len, dims));
        }

        if (dims.Length == 2)
        {
            var classes = dims[1];
            if (classes is 1 or 2)
                return new OnnxShapeValidation(true, null);
            return new OnnxShapeValidation(false, FormatClassCountError(classes, dims));
        }

        return new OnnxShapeValidation(
            false,
            $"Неподдерживаемая форма выхода [{string.Join(", ", dims)}]. Ожидается [N, 1] или [N, 2].");
    }

    public static string FormatClassCountError(int classCount, int[] dims)
    {
        var shapeStr = $"[{string.Join(", ", dims)}]";
        if (classCount == 1000)
        {
            return $"Обнаружена модель ImageNet на 1000 классов {shapeStr}. Нужна бинарная модель классификации Urbex-T с выходом [N, 1] или [N, 2].";
        }
        return $"Неподдерживаемое число выходных классов ({classCount}) в {shapeStr}. Ожидается бинарная модель [N, 1] или [N, 2].";
    }

    public static float[] PreprocessBgraToTensor(byte[] bgra, int srcW, int srcH, bool isNhwc, int size = DefaultInputSize) =>
        isNhwc ? PreprocessBgraToNhwc(bgra, srcW, srcH, size) : PreprocessBgraToNchw(bgra, srcW, srcH, size);

    public static float[] PreprocessBgraToNchw(byte[] bgra, int srcW, int srcH, int size = DefaultInputSize)
    {
        var plane = size * size;
        var dst = new float[3 * plane];
        if (srcW <= 0 || srcH <= 0 || bgra.Length < srcW * srcH * 4)
            return dst;

        var scaleX = srcW / (float)size;
        var scaleY = srcH / (float)size;

        for (var y = 0; y < size; y++)
        {
            var sy = Math.Clamp((y + 0.5f) * scaleY - 0.5f, 0f, srcH - 1f);
            var y0 = (int)sy;
            var y1 = Math.Min(y0 + 1, srcH - 1);
            var fy = sy - y0;
            var row0 = y0 * srcW;
            var row1 = y1 * srcW;
            var dstRow = y * size;

            for (var x = 0; x < size; x++)
            {
                var sx = Math.Clamp((x + 0.5f) * scaleX - 0.5f, 0f, srcW - 1f);
                var x0 = (int)sx;
                var x1 = Math.Min(x0 + 1, srcW - 1);
                var fx = sx - x0;

                var i00 = (row0 + x0) * 4;
                var i10 = (row0 + x1) * 4;
                var i01 = (row1 + x0) * 4;
                var i11 = (row1 + x1) * 4;

                var w00 = (1f - fx) * (1f - fy);
                var w10 = fx * (1f - fy);
                var w01 = (1f - fx) * fy;
                var w11 = fx * fy;

                var b = (bgra[i00] * w00 + bgra[i10] * w10 + bgra[i01] * w01 + bgra[i11] * w11) / 255f;
                var g = (bgra[i00 + 1] * w00 + bgra[i10 + 1] * w10 + bgra[i01 + 1] * w01 + bgra[i11 + 1] * w11) / 255f;
                var r = (bgra[i00 + 2] * w00 + bgra[i10 + 2] * w10 + bgra[i01 + 2] * w01 + bgra[i11 + 2] * w11) / 255f;

                var p = dstRow + x;
                dst[p] = (r - Mean[0]) / Std[0];
                dst[plane + p] = (g - Mean[1]) / Std[1];
                dst[2 * plane + p] = (b - Mean[2]) / Std[2];
            }
        }

        return dst;
    }

    public static float[] PreprocessBgraToNhwc(byte[] bgra, int srcW, int srcH, int size = DefaultInputSize)
    {
        var dst = new float[3 * size * size];
        if (srcW <= 0 || srcH <= 0 || bgra.Length < srcW * srcH * 4)
            return dst;

        var scaleX = srcW / (float)size;
        var scaleY = srcH / (float)size;

        for (var y = 0; y < size; y++)
        {
            var sy = Math.Clamp((y + 0.5f) * scaleY - 0.5f, 0f, srcH - 1f);
            var y0 = (int)sy;
            var y1 = Math.Min(y0 + 1, srcH - 1);
            var fy = sy - y0;
            var row0 = y0 * srcW;
            var row1 = y1 * srcW;
            var dstRow = y * size;

            for (var x = 0; x < size; x++)
            {
                var sx = Math.Clamp((x + 0.5f) * scaleX - 0.5f, 0f, srcW - 1f);
                var x0 = (int)sx;
                var x1 = Math.Min(x0 + 1, srcW - 1);
                var fx = sx - x0;

                var i00 = (row0 + x0) * 4;
                var i10 = (row0 + x1) * 4;
                var i01 = (row1 + x0) * 4;
                var i11 = (row1 + x1) * 4;

                var w00 = (1f - fx) * (1f - fy);
                var w10 = fx * (1f - fy);
                var w01 = (1f - fx) * fy;
                var w11 = fx * fy;

                var b = (bgra[i00] * w00 + bgra[i10] * w10 + bgra[i01] * w01 + bgra[i11] * w11) / 255f;
                var g = (bgra[i00 + 1] * w00 + bgra[i10 + 1] * w10 + bgra[i01 + 1] * w01 + bgra[i11 + 1] * w11) / 255f;
                var r = (bgra[i00 + 2] * w00 + bgra[i10 + 2] * w10 + bgra[i01 + 2] * w01 + bgra[i11 + 2] * w11) / 255f;

                var o = (dstRow + x) * 3;
                dst[o] = (r - Mean[0]) / Std[0];
                dst[o + 1] = (g - Mean[1]) / Std[1];
                dst[o + 2] = (b - Mean[2]) / Std[2];
            }
        }

        return dst;
    }

    public static float[] TransformD4Tensor(float[] src, int k, bool isNhwc, int size = DefaultInputSize) =>
        isNhwc ? TransformD4Nhwc(src, k, size) : TransformD4Nchw(src, k, size);

    public static float[] TransformD4Nchw(float[] srcNchw, int k, int size = DefaultInputSize)
    {
        var t = k & 7;
        if (t == 0) return (float[])srcNchw.Clone();

        var plane = size * size;
        var dst = new float[3 * plane];
        var last = size - 1;

        for (var y = 0; y < size; y++)
        {
            var dstRow = y * size;
            for (var x = 0; x < size; x++)
            {
                var (sx, sy) = MapD4Source(x, y, t, last);
                var sp = sy * size + sx;
                var dp = dstRow + x;
                dst[dp] = srcNchw[sp];
                dst[plane + dp] = srcNchw[plane + sp];
                dst[2 * plane + dp] = srcNchw[2 * plane + sp];
            }
        }

        return dst;
    }

    public static float[] TransformD4Nhwc(float[] srcNhwc, int k, int size = DefaultInputSize)
    {
        var t = k & 7;
        if (t == 0) return (float[])srcNhwc.Clone();

        var dst = new float[3 * size * size];
        var last = size - 1;

        for (var y = 0; y < size; y++)
        {
            var dstRow = y * size;
            for (var x = 0; x < size; x++)
            {
                var (sx, sy) = MapD4Source(x, y, t, last);
                var so = (sy * size + sx) * 3;
                var doff = (dstRow + x) * 3;
                dst[doff] = srcNhwc[so];
                dst[doff + 1] = srcNhwc[so + 1];
                dst[doff + 2] = srcNhwc[so + 2];
            }
        }

        return dst;
    }

    private static (int Sx, int Sy) MapD4Source(int x, int y, int t, int last) => t switch
    {
        0 => (x, y),
        1 => (y, last - x),
        2 => (last - x, last - y),
        3 => (last - y, x),
        4 => (last - x, y),
        5 => (last - y, last - x),
        6 => (x, last - y),
        _ => (y, x),
    };
}
