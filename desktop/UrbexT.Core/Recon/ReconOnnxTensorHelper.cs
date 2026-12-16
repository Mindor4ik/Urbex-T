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
    private static readonly float[] Std = [0.229f, 0.224f, 0.225f];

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
        if (srcW <= 0 || srcH <= 0 || bgra.Length < srcW * srcH * 4)
            throw new ArgumentException("Invalid BGRA pixel buffer dimensions.", nameof(bgra));
        if (targetSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(targetSize));

        var planeSize = targetSize * targetSize;
        var dst = new float[3 * planeSize];

        for (var dy = 0; dy < targetSize; dy++)
        {
            var sy = (dy + 0.5) * srcH / targetSize - 0.5;
            var y0 = Math.Clamp((int)Math.Floor(sy), 0, srcH - 1);
            var y1 = Math.Min(srcH - 1, y0 + 1);
            var fy = Math.Clamp(sy - y0, 0.0, 1.0);
            var invFy = 1.0 - fy;

            for (var dx = 0; dx < targetSize; dx++)
            {
                var sx = (dx + 0.5) * srcW / targetSize - 0.5;
                var x0 = Math.Clamp((int)Math.Floor(sx), 0, srcW - 1);
                var x1 = Math.Min(srcW - 1, x0 + 1);
                var fx = Math.Clamp(sx - x0, 0.0, 1.0);
                var invFx = 1.0 - fx;

                var w00 = invFx * invFy;
                var w10 = fx * invFy;
                var w01 = invFx * fy;
                var w11 = fx * fy;

                var i00 = (y0 * srcW + x0) * 4;
                var i10 = (y0 * srcW + x1) * 4;
                var i01 = (y1 * srcW + x0) * 4;
                var i11 = (y1 * srcW + x1) * 4;

                var b = (float)((bgra[i00] * w00 + bgra[i10] * w10 + bgra[i01] * w01 + bgra[i11] * w11) / 255.0);
                var g = (float)((bgra[i00 + 1] * w00 + bgra[i10 + 1] * w10 + bgra[i01 + 1] * w01 + bgra[i11 + 1] * w11) / 255.0);
                var r = (float)((bgra[i00 + 2] * w00 + bgra[i10 + 2] * w10 + bgra[i01 + 2] * w01 + bgra[i11 + 2] * w11) / 255.0);

                var nr = (r - Mean[0]) / Std[0];
                var ng = (g - Mean[1]) / Std[1];
                var nb = (b - Mean[2]) / Std[2];

                var idx = dy * targetSize + dx;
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
        for (var r = 0; r < size; r++)
        {
            var rowOut = r * size;
            for (var c = 0; c < size; c++)
            {
                var cc = flip ? size - 1 - c : c;
                int sr, sc;
                switch (rot)
                {
                    case 1: // 90 CW
                        sr = size - 1 - cc;
                        sc = r;
                        break;
                    case 2: // 180 CW
                        sr = size - 1 - r;
                        sc = size - 1 - cc;
                        break;
                    case 3: // 270 CW
                        sr = cc;
                        sc = size - 1 - r;
                        break;
                    default: // 0 + flip
                        sr = r;
                        sc = cc;
                        break;
                }

                var si = sr * size + sc;
                var di = rowOut + c;
                if (nhwc)
                {
                    var sOff = si * 3;
                    var dOff = di * 3;
                    dst[dOff] = src[sOff];
                    dst[dOff + 1] = src[sOff + 1];
                    dst[dOff + 2] = src[sOff + 2];
                }
                else
                {
                    dst[di] = src[si];
                    dst[planeSize + di] = src[planeSize + si];
                    dst[2 * planeSize + di] = src[2 * planeSize + si];
                }
            }
        }

        return dst;
    }
}
