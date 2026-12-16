using System.IO;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace UrbexT.Desktop.Services;

public sealed record OnnxModelProbeResult(
    bool IsValid,
    string? Error,
    string InputName,
    string OutputName,
    int[] InputDims,
    int[] OutputDims,
    bool DynamicBatch,
    long FileSizeBytes)
{
    public string ShapeLabel => InputDims.Length == 4
        ? $"[{(InputDims[0] < 0 ? "N" : InputDims[0].ToString())}, {InputDims[1]}, {InputDims[2]}, {InputDims[3]}]"
        : string.Join("×", InputDims);
}

public sealed class OnnxReconScorer : IDisposable
{
    public const int InputSize = 224;
    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] Std = [0.229f, 0.224f, 0.225f];
    private static readonly int[] FullD4Indices = [0, 1, 2, 3, 4, 5, 6, 7];
    private static readonly int[] FastRotIndices = [0, 1, 2, 3];
    private static readonly int[] SingleIndex = [0];

    private static readonly Lazy<OnnxReconScorer> LazyInstance = new(() => new OnnxReconScorer());
    public static OnnxReconScorer Instance => LazyInstance.Value;

    private readonly object _sync = new();
    private InferenceSession? _session;
    private string? _inputName;
    private string? _outputName;
    private string? _modelPath;
    private string _providerLabel = "Не загружена";
    private string _inputShapeSummary = string.Empty;
    private bool _initAttempted;
    private bool _dynamicBatch;
    private bool _isGpuProvider;

    private OnnxReconScorer()
    {
    }

    /// <summary>D4 test-time augmentation (повороты 90° и отражения). Отключается при необходимости.</summary>
    public bool TtaEnabled { get; set; } = true;

    public bool IsModelLoaded
    {
        get
        {
            EnsureInitialized();
            return _session is not null;
        }
    }

    public string ExecutionProviderLabel
    {
        get
        {
            EnsureInitialized();
            return _providerLabel;
        }
    }

    public string? ModelPath
    {
        get
        {
            EnsureInitialized();
            return _modelPath;
        }
    }

    public bool IsDynamicBatch
    {
        get
        {
            EnsureInitialized();
            return _dynamicBatch;
        }
    }

    public string InputShapeSummary
    {
        get
        {
            EnsureInitialized();
            return _inputShapeSummary;
        }
    }

    public static string DefaultUserModelsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UrbexT",
        "models");

    public static string DefaultUserModelFilePath =>
        Path.Combine(DefaultUserModelsDir, "recon-model.onnx");

    /// <summary>Освобождает активную сессию ONNX и закрывает файловый дескриптор перед заменой/удалением модели.</summary>
    public void UnloadModel()
    {
        lock (_sync)
        {
            _session?.Dispose();
            _session = null;
            _inputName = null;
            _outputName = null;
            _modelPath = null;
            _providerLabel = "Не загружена";
            _inputShapeSummary = string.Empty;
            _dynamicBatch = false;
            _isGpuProvider = false;
            Volatile.Write(ref _initAttempted, false);
        }
    }

    public void ReloadModel()
    {
        UnloadModel();
        EnsureInitialized();
    }

    public static OnnxModelProbeResult ValidateModelFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new OnnxModelProbeResult(false, "Файл модели не найден.", "", "", [], [], false, 0);
        }

        var fileSize = new FileInfo(filePath).Length;
        if (fileSize < 1024)
        {
            return new OnnxModelProbeResult(false, "Файл слишком мал для модели ONNX.", "", "", [], [], false, fileSize);
        }

        try
        {
            using var cpuOpts = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_BASIC,
                EnableMemoryPattern = false,
            };
            using var session = new InferenceSession(filePath, cpuOpts);

            var inEntry = session.InputMetadata.FirstOrDefault();
            if (string.IsNullOrEmpty(inEntry.Key) || inEntry.Value is null)
            {
                return new OnnxModelProbeResult(false, "В модели отсутствует входной тензор.", "", "", [], [], false, fileSize);
            }

            if (inEntry.Value.ElementType != typeof(float))
            {
                return new OnnxModelProbeResult(false, $"Ожидается тип входа float32, получено: {inEntry.Value.ElementType.Name}.", inEntry.Key, "", inEntry.Value.Dimensions, [], false, fileSize);
            }

            var inDims = inEntry.Value.Dimensions ?? [];
            if (inDims.Length != 4)
            {
                return new OnnxModelProbeResult(false, $"Ожидается 4D-вход [N, 3, 224, 224], найдено измерений: {inDims.Length}.", inEntry.Key, "", inDims, [], false, fileSize);
            }

            if (inDims[1] is not (3 or < 0) || inDims[2] is not (InputSize or < 0) || inDims[3] is not (InputSize or < 0))
            {
                return new OnnxModelProbeResult(
                    false,
                    $"Несовместимый размер входа [{string.Join(", ", inDims)}], требуется [N, 3, {InputSize}, {InputSize}].",
                    inEntry.Key,
                    "",
                    inDims,
                    [],
                    false,
                    fileSize);
            }

            var outEntry = session.OutputMetadata.FirstOrDefault();
            if (string.IsNullOrEmpty(outEntry.Key) || outEntry.Value is null)
            {
                return new OnnxModelProbeResult(false, "В модели отсутствует выходной тензор.", inEntry.Key, "", inDims, [], false, fileSize);
            }

            if (outEntry.Value.ElementType != typeof(float))
            {
                return new OnnxModelProbeResult(false, $"Ожидается выход float32, получено: {outEntry.Value.ElementType.Name}.", inEntry.Key, outEntry.Key, inDims, outEntry.Value.Dimensions, false, fileSize);
            }

            var outDims = outEntry.Value.Dimensions ?? [];
            var validOutShape = outDims.Length switch
            {
                2 => outDims[1] is 1 or 2 or < 0,
                1 => true,
                _ => false,
            };
            if (!validOutShape)
            {
                return new OnnxModelProbeResult(
                    false,
                    $"Ожидается бинарный выход [N, 1] или [N, 2], получено [{string.Join(", ", outDims)}].",
                    inEntry.Key,
                    outEntry.Key,
                    inDims,
                    outDims,
                    false,
                    fileSize);
            }

            // Dry-run [1, 3, 224, 224] to ensure runtime execution succeeds without NaN/runtime failure.
            var testTensor = new DenseTensor<float>(new float[3 * InputSize * InputSize], [1, 3, InputSize, InputSize]);
            using var results = session.Run([NamedOnnxValue.CreateFromTensor(inEntry.Key, testTensor)]);
            var firstOut = results.FirstOrDefault(r => r.Name == outEntry.Key) ?? results.FirstOrDefault();
            if (firstOut is null)
            {
                return new OnnxModelProbeResult(false, "Модель не вернула выходной тензор при пробном прогоне.", inEntry.Key, outEntry.Key, inDims, outDims, false, fileSize);
            }

            var outTensor = firstOut.AsTensor<float>();
            if (outTensor.Length < 1 || float.IsNaN(outTensor.GetValue(0)) || float.IsInfinity(outTensor.GetValue(0)))
            {
                return new OnnxModelProbeResult(false, "Модель вернула некорректное значение (NaN/Inf) при проверке.", inEntry.Key, outEntry.Key, inDims, outDims, false, fileSize);
            }

            if (outTensor.Rank == 2 && outTensor.Dimensions[1] is not (1 or 2))
            {
                return new OnnxModelProbeResult(
                    false,
                    $"Модель классифицирует {outTensor.Dimensions[1]} классов вместо 1 или 2 (заброшка/фон).",
                    inEntry.Key,
                    outEntry.Key,
                    inDims,
                    outDims,
                    false,
                    fileSize);
            }

            var dynamicBatch = inDims.Length > 0 && inDims[0] < 0;
            return new OnnxModelProbeResult(true, null, inEntry.Key, outEntry.Key, inDims, outDims, dynamicBatch, fileSize);
        }
        catch (Exception ex)
        {
            return new OnnxModelProbeResult(false, $"Ошибка проверки ONNX: {ex.Message}", "", "", [], [], false, fileSize);
        }
    }

    private void EnsureInitialized()
    {
        if (Volatile.Read(ref _initAttempted)) return;
        lock (_sync)
        {
            if (_initAttempted) return;

            var candidatePaths = new[]
            {
                DefaultUserModelFilePath,
                Path.Combine(AppContext.BaseDirectory, "models", "recon-model.onnx"),
                Path.Combine(AppContext.BaseDirectory, "recon-model.onnx"),
            };

            var foundPath = candidatePaths.FirstOrDefault(File.Exists);
            if (foundPath is null)
            {
                _providerLabel = "Модель не установлена";
                _inputShapeSummary = string.Empty;
                Volatile.Write(ref _initAttempted, true);
                return;
            }

            try
            {
                // Try DirectML (DX12 GPU acceleration) first; fall back cleanly to CPU on any driver/VM restriction
                InferenceSession? session = null;
                var provider = "CPU";
                try
                {
                    using var dmlOpts = new SessionOptions
                    {
                        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                        EnableMemoryPattern = false,
                    };
                    dmlOpts.AppendExecutionProvider_DML(0);
                    session = new InferenceSession(foundPath, dmlOpts);
                    provider = "DirectML (GPU)";
                }
                catch
                {
                    session?.Dispose();
                    using var cpuOpts = new SessionOptions
                    {
                        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                        EnableMemoryPattern = false,
                    };
                    session = new InferenceSession(foundPath, cpuOpts);
                    provider = "CPU";
                }

                _session = session;
                _inputName = _session.InputMetadata.Keys.FirstOrDefault() ?? "input";
                _outputName = _session.OutputMetadata.Keys.FirstOrDefault() ?? "logits";
                _modelPath = foundPath;
                _providerLabel = provider;
                _isGpuProvider = provider.Contains("DirectML", StringComparison.OrdinalIgnoreCase);

                var dims = _session.InputMetadata.TryGetValue(_inputName, out var meta)
                    ? meta.Dimensions
                    : [];
                _dynamicBatch = dims.Length > 0 && dims[0] < 0;
                _inputShapeSummary = dims.Length == 4
                    ? $"[{(dims[0] < 0 ? "N" : dims[0].ToString())}, {dims[1]}, {dims[2]}, {dims[3]}]"
                    : string.Join("×", dims);
            }
            catch
            {
                _session?.Dispose();
                _session = null;
                _dynamicBatch = false;
                _isGpuProvider = false;
                _inputShapeSummary = string.Empty;
                _providerLabel = "Ошибка загрузки ONNX";
            }
            finally
            {
                Volatile.Write(ref _initAttempted, true);
            }
        }
    }

    public double? ScoreCandidateCrop(byte[] bgraPixels, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgraPixels.Length < width * height * 4)
            return null;

        EnsureInitialized();
        var session = _session;
        var inputName = _inputName;
        if (session is null || string.IsNullOrEmpty(inputName))
            return null;

        try
        {
            var baseNchw = PreprocessBgraToNchw(bgraPixels, width, height);
            var orientations = !TtaEnabled
                ? SingleIndex
                : ((_dynamicBatch || _isGpuProvider) ? FullD4Indices : FastRotIndices);

            lock (_sync)
            {
                return ScorePreparedSingleLocked(session, inputName, baseNchw, orientations);
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Параллельно готовит тензоры для всех кропов и прогоняет их через ONNX Runtime мини-батчами
    /// (сохраняя точное усреднение D4 TTA, с безопасным откатом к одиночному прогону при ограничениях провайдера).
    /// </summary>
    public double?[] ScoreCandidateCropsBatch(IReadOnlyList<(byte[] Bgra, int Width, int Height)> crops)
    {
        var results = new double?[crops.Count];
        if (crops.Count == 0) return results;

        EnsureInitialized();
        var session = _session;
        var inputName = _inputName;
        if (session is null || string.IsNullOrEmpty(inputName))
            return results;

        var prepared = new float[crops.Count][];
        var validIndices = new List<int>(crops.Count);
        var validFlags = new bool[crops.Count];

        if (crops.Count > 1)
        {
            Parallel.For(0, crops.Count, i =>
            {
                var (bgra, w, h) = crops[i];
                if (w > 0 && h > 0 && bgra is not null && bgra.Length >= w * h * 4)
                {
                    prepared[i] = PreprocessBgraToNchw(bgra, w, h);
                    validFlags[i] = true;
                }
            });
            for (var i = 0; i < crops.Count; i++)
            {
                if (validFlags[i]) validIndices.Add(i);
            }
        }
        else
        {
            var (bgra, w, h) = crops[0];
            if (w > 0 && h > 0 && bgra is not null && bgra.Length >= w * h * 4)
            {
                prepared[0] = PreprocessBgraToNchw(bgra, w, h);
                validIndices.Add(0);
            }
        }

        if (validIndices.Count == 0) return results;

        var orientations = !TtaEnabled
            ? SingleIndex
            : ((_dynamicBatch || _isGpuProvider) ? FullD4Indices : FastRotIndices);
        var oriCount = orientations.Length;
        const int plane = 3 * InputSize * InputSize;

        lock (_sync)
        {
            var idxPos = 0;
            if (_dynamicBatch && validIndices.Count * oriCount > 1)
            {
                var cropsPerBatch = Math.Max(1, 32 / oriCount);
                while (idxPos < validIndices.Count && _dynamicBatch)
                {
                    var take = Math.Min(cropsPerBatch, validIndices.Count - idxPos);
                    var totalSamples = take * oriCount;
                    try
                    {
                        var batchData = new float[totalSamples * plane];
                        Parallel.For(0, totalSamples, sampleIdx =>
                        {
                            var localCrop = sampleIdx / oriCount;
                            var oriIdx = sampleIdx % oriCount;
                            var srcIdx = validIndices[idxPos + localCrop];
                            var k = orientations[oriIdx];
                            var variantNchw = k == 0 ? prepared[srcIdx] : TransformD4Nchw(prepared[srcIdx], k);
                            Buffer.BlockCopy(variantNchw, 0, batchData, sampleIdx * plane * sizeof(float), plane * sizeof(float));
                        });

                        var batchTensor = new DenseTensor<float>(batchData, [totalSamples, 3, InputSize, InputSize]);
                        using var runOut = session.Run([NamedOnnxValue.CreateFromTensor(inputName, batchTensor)]);
                        var probs = ReadProbabilities(runOut);
                        if (probs is null || probs.Length < totalSamples)
                        {
                            _dynamicBatch = false;
                            break;
                        }

                        for (var c = 0; c < take; c++)
                        {
                            double sum = 0;
                            var baseOff = c * oriCount;
                            for (var o = 0; o < oriCount; o++) sum += probs[baseOff + o];
                            results[validIndices[idxPos + c]] = Math.Clamp(sum / oriCount, 0.0, 1.0);
                        }

                        idxPos += take;
                    }
                    catch
                    {
                        // Provider or static-batch model rejected batched inference; fall back cleanly to remaining items
                        _dynamicBatch = false;
                        break;
                    }
                }
            }

            for (; idxPos < validIndices.Count; idxPos++)
            {
                var cropIdx = validIndices[idxPos];
                try
                {
                    results[cropIdx] = ScorePreparedSingleLocked(session, inputName, prepared[cropIdx], orientations);
                }
                catch
                {
                    results[cropIdx] = null;
                }
            }
        }

        return results;
    }

    private double? ScorePreparedSingleLocked(
        InferenceSession session,
        string inputName,
        float[] baseNchw,
        int[] orientations)
    {
        if (_dynamicBatch && orientations.Length > 1)
        {
            try
            {
                var n = orientations.Length;
                const int plane = 3 * InputSize * InputSize;
                var batchData = new float[n * plane];
                Parallel.For(0, n, i =>
                {
                    var k = orientations[i];
                    var variantNchw = k == 0 ? baseNchw : TransformD4Nchw(baseNchw, k);
                    Buffer.BlockCopy(variantNchw, 0, batchData, i * plane * sizeof(float), plane * sizeof(float));
                });

                var batchTensor = new DenseTensor<float>(batchData, [n, 3, InputSize, InputSize]);
                using var results = session.Run([NamedOnnxValue.CreateFromTensor(inputName, batchTensor)]);
                var probs = ReadProbabilities(results);
                if (probs is { Length: > 0 })
                {
                    return Math.Clamp(probs.Average(), 0.0, 1.0);
                }
            }
            catch
            {
                _dynamicBatch = false;
            }
        }

        double sum = 0;
        var ok = 0;
        foreach (var k in orientations)
        {
            var variantNchw = k == 0 ? baseNchw : TransformD4Nchw(baseNchw, k);
            var inputTensor = new DenseTensor<float>(variantNchw, [1, 3, InputSize, InputSize]);
            using var results = session.Run([NamedOnnxValue.CreateFromTensor(inputName, inputTensor)]);
            var probs = ReadProbabilities(results);
            if (probs is { Length: > 0 })
            {
                sum += probs[0];
                ok++;
            }
        }

        return ok > 0 ? Math.Clamp(sum / ok, 0.0, 1.0) : null;
    }

    private double[]? ReadProbabilities(IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results)
    {
        var output = _outputName is not null
            ? results.FirstOrDefault(r => r.Name == _outputName) ?? results.FirstOrDefault()
            : results.FirstOrDefault();
        if (output is null) return null;

        var outTensor = output.AsTensor<float>();
        var isProbHead = _outputName?.Contains("prob", StringComparison.OrdinalIgnoreCase) == true;

        int rows, cols;
        if (outTensor.Rank == 2)
        {
            rows = outTensor.Dimensions[0];
            cols = outTensor.Dimensions[1];
        }
        else if (outTensor.Rank == 1)
        {
            rows = outTensor.Dimensions[0];
            cols = 1;
        }
        else
        {
            var len = (int)outTensor.Length;
            if (len <= 0) return null;
            if (len == 1)
            {
                var v = outTensor.GetValue(0);
                return
                [
                    isProbHead && v is >= 0f and <= 1f
                        ? Math.Clamp(v, 0.0, 1.0)
                        : Math.Clamp(1.0 / (1.0 + Math.Exp(-v)), 0.0, 1.0),
                ];
            }
            var l0 = outTensor.GetValue(0);
            var l1 = outTensor.GetValue(1);
            var maxL = Math.Max(l0, l1);
            var e0 = Math.Exp(l0 - maxL);
            var e1 = Math.Exp(l1 - maxL);
            return [Math.Clamp(e1 / (e0 + e1), 0.0, 1.0)];
        }

        if (rows <= 0 || cols <= 0) return null;

        var probs = new double[rows];
        for (var r = 0; r < rows; r++)
        {
            if (cols == 1)
            {
                var v = outTensor.Rank == 2 ? outTensor[r, 0] : outTensor[r];
                probs[r] = isProbHead && v is >= 0f and <= 1f
                    ? Math.Clamp(v, 0.0, 1.0)
                    : Math.Clamp(1.0 / (1.0 + Math.Exp(-v)), 0.0, 1.0);
            }
            else
            {
                var l0 = outTensor[r, 0];
                var l1 = outTensor[r, 1];
                var maxL = Math.Max(l0, l1);
                var e0 = Math.Exp(l0 - maxL);
                var e1 = Math.Exp(l1 - maxL);
                probs[r] = Math.Clamp(e1 / (e0 + e1), 0.0, 1.0);
            }
        }

        return probs;
    }

    /// <summary>k=0..3: поворот CW на 90°·k в NCHW-пространстве без интерполяции; k=4..7: то же + горизонтальное отражение.</summary>
    public static float[] TransformD4Nchw(float[] srcNchw, int k, int size = InputSize)
    {
        var planeSize = size * size;
        var expectedLen = 3 * planeSize;
        if (srcNchw.Length < expectedLen)
            throw new ArgumentException("Invalid NCHW buffer length.", nameof(srcNchw));

        var rot = ((k % 4) + 4) % 4;
        var flip = (k & 4) != 0;
        if (rot == 0 && !flip)
        {
            var copy = new float[expectedLen];
            Buffer.BlockCopy(srcNchw, 0, copy, 0, expectedLen * sizeof(float));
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
                dst[di] = srcNchw[si];
                dst[planeSize + di] = srcNchw[planeSize + si];
                dst[2 * planeSize + di] = srcNchw[2 * planeSize + si];
            }
        }

        return dst;
    }

    public static float[] PreprocessBgraToNchw(byte[] bgra, int srcW, int srcH)
    {
        const int planeSize = InputSize * InputSize;
        var dst = new float[3 * planeSize];

        for (var dy = 0; dy < InputSize; dy++)
        {
            var sy = (dy + 0.5) * srcH / InputSize - 0.5;
            var y0 = Math.Clamp((int)Math.Floor(sy), 0, srcH - 1);
            var y1 = Math.Min(srcH - 1, y0 + 1);
            var fy = Math.Clamp(sy - y0, 0.0, 1.0);
            var invFy = 1.0 - fy;

            for (var dx = 0; dx < InputSize; dx++)
            {
                var sx = (dx + 0.5) * srcW / InputSize - 0.5;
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

                var idx = dy * InputSize + dx;
                dst[idx] = (r - Mean[0]) / Std[0];
                dst[planeSize + idx] = (g - Mean[1]) / Std[1];
                dst[2 * planeSize + idx] = (b - Mean[2]) / Std[2];
            }
        }

        return dst;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _session?.Dispose();
            _session = null;
        }
    }
}
