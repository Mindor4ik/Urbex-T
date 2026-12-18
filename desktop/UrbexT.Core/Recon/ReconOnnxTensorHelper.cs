namespace UrbexT.Core.Recon;

public sealed record OnnxInputLayoutCheck(
    bool IsValid,
    bool IsNhwc,
    bool DynamicBatch,
    string? Error);

public sealed record OnnxOutputShapeCheck(
    bool IsValid,
    string? Error);

/// <summary>
/// Чистые хелперы проверки форм тензоров ONNX (NCHW [N, 3, 224, 224] и NHWC [N, 224, 224, 3]),
/// билинейной предобработки BGRA->float32 и D4-аугментации без зависимости от WPF/OnnxRuntime.
/// </summary>
public static class ReconOnnxTensorHelper
{
    public const int DefaultInputSize = 224;
    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] InvStd = [1f / 0.229f, 1f / 0.224f, 1f / 0.225f];

    public static OnnxInputLayoutCheck ClassifyInputShape(int[]? inDims, int expectedSize = DefaultInputSize)
    {
        if (inDims is null || inDims.Length != 4)
        {
            return new OnnxInputLayoutCheck(
                false,
                false,
                false,
                $"Ожидается 4D-вход [N, 3, {expectedSize}, {expectedSize}] или [N, {expectedSize}, {expectedSize}, 3], найдено измерений: {inDims?.Length ?? 0}.");
        }

        var dynamicBatch = inDims[0] < 0;
        var hOrWMatches = (int d) => d == expectedSize || d < 0;

        // Предпочитаем явный канал = 3 до динамического (< 0), чтобы [-1, 224, 224, 3] однозначно определялся как NHWC.
        if (inDims[1] == 3 && hOrWMatches(inDims[2]) && hOrWMatches(inDims[3]))
        {
            return new OnnxInputLayoutCheck(true, IsNhwc: false, dynamicBatch, null);
        }

        if (inDims[3] == 3 && hOrWMatches(inDims[1]) && hOrWMatches(inDims[2]))
        {
            return new OnnxInputLayoutCheck(true, IsNhwc: true, dynamicBatch, null);
        }

        if (inDims[1] < 0 && hOrWMatches(inDims[2]) && hOrWMatches(inDims[3]))
        {
            return new OnnxInputLayoutCheck(true, IsNhwc: false, dynamicBatch, null);
        }

        if (inDims[3] < 0 && hOrWMatches(inDims[1]) && hOrWMatches(inDims[2]))
        {
            return new OnnxInputLayoutCheck(true, IsNhwc: true, dynamicBatch, null);
        }

        return new OnnxInputLayoutCheck(
            false,
            false,
            false,
            $"Несовместимый размер входа [{string.Join(", ", inDims)}], требуется [N, 3, {expectedSize}, {expectedSize}] (NCHW) или [N, {expectedSize}, {expectedSize}, 3] (NHWC).");
    }

    public static OnnxOutputShapeCheck ValidateOutputShape(int[]? outDims)
    {
        if (outDims is null)
        {
            return new OnnxOutputShapeCheck(false, "Ожидается бинарный выход [N, 1] или [N, 2], получено пустое описание формы.");
        }

        if (outDims.Length == 2)
        {
            if (outDims[1] is 1 or 2 or < 0)
            {
                return new OnnxOutputShapeCheck(true, null);
            }

            return new OnnxOutputShapeCheck(false, FormatClassCountError(outDims[1], outDims));
        }

        if (outDims.Length == 1)
        {
            if (outDims[0] > 2)
            {
                return new OnnxOutputShapeCheck(false, FormatClassCountError(outDims[0], outDims));
            }
            return new OnnxOutputShapeCheck(true, null);
        }

        return new OnnxOutputShapeCheck(
            false,
            $"Ожидается бинарный выход [N, 1] или [N, 2], получено [{string.Join(", ", outDims)}].");
    }

    public static string FormatClassCountError(int classCount, int[]? outDims = null)
    {
        var shapeStr = outDims is { Length: > 0 } ? $" [{string.Join(", ", outDims)}]" : string.Empty;
        var extraHint = classCount == 1000
            ? " Это предобученный 1000-классовый классификатор ImageNet, а не бинарная Stage 2 модель («заброшка / фон»)."
            : string.Empty;

        return $"Ожидается бинарный выход [N, 1] или [N, 2], а модель выдаёт {classCount} классов{shapeStr}.{extraHint} Дообучите модель через desktop/ml/train_recon_classifier.py или загрузите готовую бинарную Stage 2 модель.";
    }

    public static float[] PreprocessBgraToNchw(byte[] bgra, int srcW, int srcH, int targetSize = DefaultInputSize)
        => PreprocessBgraToTensor(bgra, srcW, srcH, nhwc: false, targetSize);

    public static float[] PreprocessBgraToNhwc(byte[] bgra, int srcW, int srcH, int targetSize = DefaultInputSize)
        => PreprocessBgraToTensor(bgra, srcW, srcH, nhwc: true, targetSize);

    public static float[] PreprocessBgraToTensor(byte[] bgra, int srcW, int srcH, bool nhwc, int targetSize = DefaultInputSize)
    {
        if (srcW <= 0 || srcH <= 0 || bgra.LongLength < (long)srcW * srcH * 4L)
            throw new ArgumentException("Invalid BGRA pixel buffer dimensions.", nameof(bgra));
        if (targetSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetSize));

        var planeSize = targetSize * targetSize;
        var dst = new float[3 * planeSize];

        Span<int> x0Lut = targetSize <= 512 ? stackalloc int[targetSize] : new int[targetSize];
        Span<int> x1Lut = targetSize <= 512 ? stackalloc int[targetSize] : new int[targetSize];
        Span<float> fxLut = targetSize <= 512 ? stackalloc float[targetSize] : new float[targetSize];
        var scaleX = (float)srcW / targetSize;
        var maxX = srcW - 1;
        for (var dx = 0; dx < targetSize; dx++)
        {
            var sx = (dx + 0.5f) * scaleX - 0.5f;
            var x0 = Math.Clamp((int)MathF.Floor(sx), 0, maxX);
            x0Lut[dx] = x0;
            x1Lut[dx] = Math.Min(maxX, x0 + 1);
            fxLut[dx] = Math.Clamp(sx - x0, 0f, 1f);
        }

        const float inv255 = 1f / 255f;
        var mean0 = Mean[0];
        var mean1 = Mean[1];
        var mean2 = Mean[2];
        var invStd0 = InvStd[0];
        var invStd1 = InvStd[1];
        var invStd2 = InvStd[2];
        var scaleY = (float)srcH / targetSize;
        var maxY = srcH - 1;

        for (var dy = 0; dy < targetSize; dy++)
        {
            var sy = (dy + 0.5f) * scaleY - 0.5f;
            var y0 = Math.Clamp((int)MathF.Floor(sy), 0, maxY);
            var y1 = Math.Min(maxY, y0 + 1);
            var fy = Math.Clamp(sy - y0, 0f, 1f);
            var invFy = 1f - fy;
            var row0 = y0 * srcW;
            var row1 = y1 * srcW;
            var dstRow = dy * targetSize;

            for (var dx = 0; dx < targetSize; dx++)
            {
                var x0 = x0Lut[dx];
                var x1 = x1Lut[dx];
                var fx = fxLut[dx];
                var invFx = 1f - fx;

                var w00 = invFx * invFy;
                var w10 = fx * invFy;
                var w01 = invFx * fy;
                var w11 = fx * fy;

                var i00 = (row0 + x0) * 4;
                var i10 = (row0 + x1) * 4;
                var i01 = (row1 + x0) * 4;
                var i11 = (row1 + x1) * 4;

                var b = (bgra[i00] * w00 + bgra[i10] * w10 + bgra[i01] * w01 + bgra[i11] * w11) * inv255;
                var g = (bgra[i00 + 1] * w00 + bgra[i10 + 1] * w10 + bgra[i01 + 1] * w01 + bgra[i11 + 1] * w11) * inv255;
                var r = (bgra[i00 + 2] * w00 + bgra[i10 + 2] * w10 + bgra[i01 + 2] * w01 + bgra[i11 + 2] * w11) * inv255;

                var nr = (r - mean0) * invStd0;
                var ng = (g - mean1) * invStd1;
                var nb = (b - mean2) * invStd2;

                var idx = dstRow + dx;
                if (nhwc)
                {
                    var off = idx * 3;
                    dst[off] = nr;
                    dst[off + 1] = ng;
                    dst[off + 2] = nb;
                }
                else
                {
                    dst[idx] = nr;
                    dst[planeSize + idx] = ng;
                    dst[2 * planeSize + idx] = nb;
                }
            }
        }

        return dst;
    }

    public static float[] TransformD4Nchw(float[] srcNchw, int k, int size = DefaultInputSize)
        => TransformD4Tensor(srcNchw, k, nhwc: false, size);

    public static float[] TransformD4Nhwc(float[] srcNhwc, int k, int size = DefaultInputSize)
        => TransformD4Tensor(srcNhwc, k, nhwc: true, size);

    /// <summary>
    /// k=0..3: поворот CW на 90°·k в пространстве NCHW или NHWC без интерполяции; k=4..7: то же + горизонтальное отражение.
    /// </summary>
    public static float[] TransformD4Tensor(float[] src, int k, bool nhwc, int size = DefaultInputSize)
    {
        var planeSize = size * size;
        var expectedLen = 3 * planeSize;
        if (src.Length < expectedLen)
            throw new ArgumentException($"Invalid {(nhwc ? "NHWC" : "NCHW")} buffer length.", nameof(src));

        var rot = ((k % 4) + 4) % 4;
        var flip = (k & 4) != 0;
        if (rot == 0 && !flip)
        {
            var copy = new float[expectedLen];
            Buffer.BlockCopy(src, 0, copy, 0, expectedLen * sizeof(float));
            return copy;
        }

        var dst = new float[expectedLen];
        var last = size - 1;
        var mode = (rot << 1) | (flip ? 1 : 0);

        if (nhwc)
        {
            for (var r = 0; r < size; r++)
            {
                var rowOut = r * size;
                for (var c = 0; c < size; c++)
                {
                    int si;
                    switch (mode)
                    {
                        case 1: si = r * size + (last - c); break;                     // 0 + flip
                        case 2: si = (last - c) * size + r; break;                     // 90 CW
                        case 3: si = c * size + r; break;                              // 90 CW + flip
                        case 4: si = (last - r) * size + (last - c); break;            // 180 CW
                        case 5: si = (last - r) * size + c; break;                     // 180 CW + flip
                        case 6: si = c * size + (last - r); break;                     // 270 CW
                        default: si = (last - c) * size + (last - r); break;           // 270 CW + flip
                    }
                    var sOff = si * 3;
                    var dOff = (rowOut + c) * 3;
                    dst[dOff] = src[sOff];
                    dst[dOff + 1] = src[sOff + 1];
                    dst[dOff + 2] = src[sOff + 2];
                }
            }
        }
        else
        {
            for (var r = 0; r < size; r++)
            {
                var rowOut = r * size;
                for (var c = 0; c < size; c++)
                {
                    int si;
                    switch (mode)
                    {
                        case 1: si = r * size + (last - c); break;
                        case 2: si = (last - c) * size + r; break;
                        case 3: si = c * size + r; break;
                        case 4: si = (last - r) * size + (last - c); break;
                        case 5: si = (last - r) * size + c; break;
                        case 6: si = c * size + (last - r); break;
                        default: si = (last - c) * size + (last - r); break;
                    }
                    var di = rowOut + c;
                    dst[di] = src[si];
                    dst[planeSize + di] = src[planeSize + si];
                    dst[2 * planeSize + di] = src[2 * planeSize + si];
                }
            }
        }

        return dst;
    }
}
