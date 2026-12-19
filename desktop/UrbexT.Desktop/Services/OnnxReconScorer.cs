using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using UrbexT.Core.Recon;

namespace UrbexT.Desktop.Services;

public sealed record OnnxModelProbeResult(
    bool IsValid,
    string? Error,
    string InputName,
    string OutputName,
    int[] InputDims,
    int[] OutputDims,
    bool DynamicBatch,
    long FileSizeBytes,
    bool IsNhwc = false)
{
    public string ShapeLabel => InputDims.Length == 4
        ? $"[{(InputDims[0] < 0 ? "N" : InputDims[0].ToString())}, {InputDims[1]}, {InputDims[2]}, {InputDims[3]}] ({(IsNhwc ? "NHWC" : "NCHW")})"
        : string.Join("×", InputDims);
}

public sealed class OnnxReconScorer : IDisposable
{
    public const int InputSize = ReconOnnxTensorHelper.DefaultInputSize;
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
    private string? _lastAttemptedModelPath;
    private string? _lastError;
    private bool _dynamicBatch;
    private bool _isGpuProvider;
    private bool _isNhwc;
    private ReconModelMetadata? _metadata;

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

    public bool IsNhwc
    {
        get
        {
            EnsureInitialized();
            return _isNhwc;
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

    public ReconModelMetadata? Metadata
    {
        get
        {
            EnsureInitialized();
            return _metadata;
        }
    }

    public string? ModelVersion => Metadata?.ModelVersion;
    public double? ModelThreshold => Metadata?.Threshold;
    public double? ModelTemperature => Metadata?.Temperature;
    public string? LastError
    {
        get
        {
            lock (_sync) return _lastError;
        }
    }

    public static string DefaultUserModelsDir => ReconModelPaths.DefaultUserModelsDir;
    public static string DefaultUserModelFilePath => ReconModelPaths.DefaultUserModelFilePath;

    /// <summary>Освобождает активную сессию ONNX и закрывает файловый дескриптор перед заменой/удалением модели.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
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
            _isNhwc = false;
            _metadata = null;
            _lastError = null;
            _lastAttemptedModelPath = null;
            Volatile.Write(ref _initAttempted, false);
            ReconModelPaths.ClearRuntimeState();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void ReloadModel()
    {
        UnloadModel();
        EnsureInitialized();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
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
            var layoutCheck = ReconOnnxTensorHelper.ClassifyInputShape(inDims, InputSize);
            if (!layoutCheck.IsValid)
            {
                return new OnnxModelProbeResult(
                    false,
                    layoutCheck.Error,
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
                return new OnnxModelProbeResult(false, "В модели отсутствует выходной тензор.", inEntry.Key, "", inDims, [], false, fileSize, layoutCheck.IsNhwc);
            }

            if (outEntry.Value.ElementType != typeof(float))
            {
                return new OnnxModelProbeResult(false, $"Ожидается выход float32, получено: {outEntry.Value.ElementType.Name}.", inEntry.Key, outEntry.Key, inDims, outEntry.Value.Dimensions, false, fileSize, layoutCheck.IsNhwc);
            }

            var outDims = outEntry.Value.Dimensions ?? [];
            var outCheck = ReconOnnxTensorHelper.ValidateOutputShape(outDims);
            if (!outCheck.IsValid)
            {
                return new OnnxModelProbeResult(
                    false,
                    outCheck.Error,
                    inEntry.Key,
                    outEntry.Key,
                    inDims,
                    outDims,
                    false,
                    fileSize,
                    layoutCheck.IsNhwc);
            }

            // Dry-run [1, 3, 224, 224] or [1, 224, 224, 3] to ensure runtime execution succeeds without NaN/class mismatch.
            int[] dryDims = layoutCheck.IsNhwc
                ? [1, InputSize, InputSize, 3]
                : [1, 3, InputSize, InputSize];
            var testTensor = new DenseTensor<float>(new float[3 * InputSize * InputSize], dryDims);
            using var results = session.Run([NamedOnnxValue.CreateFromTensor(inEntry.Key, testTensor)]);
            var firstOut = results.FirstOrDefault(r => r.Name == outEntry.Key) ?? results.FirstOrDefault();
            if (firstOut is null)
            {
                return new OnnxModelProbeResult(false, "Модель не вернула выходной тензор при пробном прогоне.", inEntry.Key, outEntry.Key, inDims, outDims, false, fileSize, layoutCheck.IsNhwc);
            }

            var outTensor = firstOut.AsTensor<float>();
            if (outTensor.Length < 1 || float.IsNaN(outTensor.GetValue(0)) || float.IsInfinity(outTensor.GetValue(0)))
            {
                return new OnnxModelProbeResult(false, "Модель вернула некорректное значение (NaN/Inf) при проверке.", inEntry.Key, outEntry.Key, inDims, outDims, false, fileSize, layoutCheck.IsNhwc);
            }

            if (outTensor.Rank == 2 && outTensor.Dimensions[1] is not (1 or 2))
            {
                return new OnnxModelProbeResult(
                    false,
                    ReconOnnxTensorHelper.FormatClassCountError(outTensor.Dimensions[1], outTensor.Dimensions.ToArray()),
                    inEntry.Key,
                    outEntry.Key,
                    inDims,
                    outDims,
                    false,
                    fileSize,
                    layoutCheck.IsNhwc);
            }

            if (outTensor.Rank == 1 && outTensor.Length > 2)
            {
                return new OnnxModelProbeResult(
                    false,
                    ReconOnnxTensorHelper.FormatClassCountError((int)outTensor.Length, outTensor.Dimensions.ToArray()),
                    inEntry.Key,
                    outEntry.Key,
                    inDims,
                    outDims,
                    false,
                    fileSize,
                    layoutCheck.IsNhwc);
            }

            return new OnnxModelProbeResult(true, null, inEntry.Key, outEntry.Key, inDims, outDims, layoutCheck.DynamicBatch, fileSize, layoutCheck.IsNhwc);
        }
        catch (Exception ex)
        {
            return new OnnxModelProbeResult(false, $"Ошибка проверки ONNX: {ex.Message}", "", "", [], [], false, fileSize);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static InferenceSession CreateDirectMlSession(string foundPath)
    {
        using var dmlOpts = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            EnableMemoryPattern = false,
        };
        dmlOpts.AppendExecutionProvider_DML(0);
        return new InferenceSession(foundPath, dmlOpts);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static InferenceSession CreateCpuSession(string foundPath)
    {
        using var cpuOpts = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            EnableMemoryPattern = false,
        };
        return new InferenceSession(foundPath, cpuOpts);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void EnsureInitialized()
    {
        if (Volatile.Read(ref _initAttempted))
        {
            lock (_sync)
            {
                if (_session is not null) return;
                var currentPath = ReconModelPaths.FindCandidateModelFile();
                if (string.Equals(currentPath, _lastAttemptedModelPath, StringComparison.OrdinalIgnoreCase))
                    return;
                Volatile.Write(ref _initAttempted, false);
            }
        }
        lock (_sync)
        {
            var foundPath = ReconModelPaths.FindCandidateModelFile();
            if (_initAttempted && (_session is not null || string.Equals(foundPath, _lastAttemptedModelPath, StringComparison.OrdinalIgnoreCase)))
                return;

            _lastAttemptedModelPath = foundPath;
            _lastError = null;
            if (foundPath is null)
            {
                _providerLabel = "Модель не установлена";
                _inputShapeSummary = string.Empty;
                _lastError = "Файл модели .onnx не найден в папке models.";
                ReconModelPaths.UpdateRuntimeState(true, false, null, _providerLabel, string.Empty, false);
                Volatile.Write(ref _initAttempted, true);
                return;
            }

            try
            {
                InferenceSession? session = null;
                var provider = "CPU";

                var cpuOnlyEnv = string.Equals(
                    Environment.GetEnvironmentVariable("URBEX_ONNX_CPU_ONLY"),
                    "1",
                    StringComparison.Ordinal);

                var dmlDisabled = cpuOnlyEnv || File.Exists(ReconModelPaths.DirectMlDisabledMarkerPath);
                if (!dmlDisabled && File.Exists(ReconModelPaths.DirectMlProbingMarkerPath))
                {
                    // Previous run terminated natively during DirectML init; disable DirectML permanently to prevent crash loop.
                    dmlDisabled = true;
                    try
                    {
                        Directory.CreateDirectory(ReconModelPaths.DefaultUserModelsDir);
                        File.WriteAllText(ReconModelPaths.DirectMlDisabledMarkerPath, DateTime.UtcNow.ToString("O"));
                        File.Delete(ReconModelPaths.DirectMlProbingMarkerPath);
                    }
                    catch
                    {
                        // Ignore marker write error
                    }
                }

                if (!dmlDisabled)
                {
                    try
                    {
                        Directory.CreateDirectory(ReconModelPaths.DefaultUserModelsDir);
                        File.WriteAllText(ReconModelPaths.DirectMlProbingMarkerPath, DateTime.UtcNow.ToString("O"));
                        session = CreateDirectMlSession(foundPath);
                        provider = "DirectML (GPU)";
                    }
                    catch
                    {
                        session?.Dispose();
                        session = null;
                    }
                    finally
                    {
                        try
                        {
                            if (File.Exists(ReconModelPaths.DirectMlProbingMarkerPath))
                                File.Delete(ReconModelPaths.DirectMlProbingMarkerPath);
                        }
                        catch
                        {
                            // Ignore probe cleanup failure
                        }
                    }
                }

                if (session is null)
                {
                    session = CreateCpuSession(foundPath);
                    provider = dmlDisabled && !cpuOnlyEnv ? "CPU (защита DirectML)" : "CPU";
                }

                var inputName = session.InputMetadata.Keys.FirstOrDefault() ?? "input";
                var outputName = session.OutputMetadata.Keys.FirstOrDefault() ?? "logits";

                var dims = session.InputMetadata.TryGetValue(inputName, out var meta)
                    ? meta.Dimensions
                    : [];
                var outDims = session.OutputMetadata.TryGetValue(outputName, out var outMeta)
                    ? outMeta.Dimensions
                    : [];

                var layout = ReconOnnxTensorHelper.ClassifyInputShape(dims, InputSize);
                var outCheck = ReconOnnxTensorHelper.ValidateOutputShape(outDims);
                if (!layout.IsValid || !outCheck.IsValid)
                {
                    session.Dispose();
                    _session = null;
                    _inputName = null;
                    _outputName = null;
                    _modelPath = null;
                    _dynamicBatch = false;
                    _isNhwc = false;
                    _isGpuProvider = false;
                    _inputShapeSummary = string.Empty;
                    _providerLabel = "Несовместимая модель ONNX";
                    _lastError = !layout.IsValid ? layout.Error : outCheck.Error;
                    ReconModelPaths.UpdateRuntimeState(true, false, foundPath, _providerLabel, string.Empty, false);
                    return;
                }

                _session = session;
                _inputName = inputName;
                _outputName = outputName;
                _modelPath = foundPath;
                _providerLabel = provider;
                _isGpuProvider = provider.Contains("DirectML", StringComparison.OrdinalIgnoreCase);
                _dynamicBatch = layout.DynamicBatch;
                _isNhwc = layout.IsNhwc;
                _inputShapeSummary = dims.Length == 4
                    ? $"[{(dims[0] < 0 ? "N" : dims[0].ToString())}, {dims[1]}, {dims[2]}, {dims[3]}] ({(layout.IsNhwc ? "NHWC" : "NCHW")})"
                    : string.Join("×", dims);
                _metadata = ReconModelPaths.TryLoadMetadata(foundPath);
                _lastError = null;
                ReconModelPaths.UpdateRuntimeState(true, true, _modelPath, _providerLabel, _inputShapeSummary, _dynamicBatch);
            }
            catch (Exception ex)
            {
                _session?.Dispose();
                _session = null;
                _dynamicBatch = false;
                _isNhwc = false;
                _isGpuProvider = false;
                _inputShapeSummary = string.Empty;
                _providerLabel = "Ошибка загрузки ONNX";
                _lastError = ex.InnerException is not null ? $"{ex.Message} ({ex.InnerException.Message})" : ex.Message;
                ReconModelPaths.UpdateRuntimeState(true, false, foundPath, _providerLabel, string.Empty, false);
            }
            finally
            {
                Volatile.Write(ref _initAttempted, true);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public double? ScoreCandidateCrop(byte[] bgraPixels, int width, int height)
    {
        if (width <= 0 || height <= 0 || bgraPixels.Length < width * height * 4)
            return null;

        EnsureInitialized();
        InferenceSession? session;
        string? inputName;
        bool isNhwc;
        bool dynamicBatch;
        bool isGpuProvider;
        lock (_sync)
        {
            session = _session;
            inputName = _inputName;
            isNhwc = _isNhwc;
            dynamicBatch = _dynamicBatch;
            isGpuProvider = _isGpuProvider;
        }
        if (session is null || string.IsNullOrEmpty(inputName))
            return null;

        try
        {
            var baseTensor = ReconOnnxTensorHelper.PreprocessBgraToTensor(bgraPixels, width, height, isNhwc, InputSize);
            var orientations = !TtaEnabled
                ? SingleIndex
                : ((dynamicBatch || isGpuProvider) ? FullD4Indices : FastRotIndices);

            lock (_sync)
            {
                if (_session is null || !ReferenceEquals(_session, session))
                    return null;
                return ScorePreparedSingleLocked(session, inputName, baseTensor, orientations, isNhwc);
            }
        }
        catch (Exception ex)
        {
            lock (_sync) _lastError = ex.InnerException is not null ? $"{ex.Message} ({ex.InnerException.Message})" : ex.Message;
            return null;
        }
    }

    /// <summary>
    /// Параллельно готовит тензоры для всех кропов (NCHW или NHWC) и прогоняет их через ONNX Runtime мини-батчами
    /// (сохраняя точное усреднение D4 TTA, с безопасным откатом к одиночному прогону при ограничениях провайдера).
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public double?[] ScoreCandidateCropsBatch(IReadOnlyList<(byte[] Bgra, int Width, int Height)> crops)
    {
        var results = new double?[crops.Count];
        if (crops.Count == 0) return results;

        EnsureInitialized();
        InferenceSession? session;
        string? inputName;
        bool isNhwc;
        bool dynamicBatch;
        bool isGpuProvider;
        lock (_sync)
        {
            session = _session;
            inputName = _inputName;
            isNhwc = _isNhwc;
            dynamicBatch = _dynamicBatch;
            isGpuProvider = _isGpuProvider;
        }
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
                    prepared[i] = ReconOnnxTensorHelper.PreprocessBgraToTensor(bgra, w, h, isNhwc, InputSize);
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
                prepared[0] = ReconOnnxTensorHelper.PreprocessBgraToTensor(bgra, w, h, isNhwc, InputSize);
                validIndices.Add(0);
            }
        }

        if (validIndices.Count == 0) return results;

        var orientations = !TtaEnabled
            ? SingleIndex
            : ((dynamicBatch || isGpuProvider) ? FullD4Indices : FastRotIndices);
        var oriCount = orientations.Length;
        const int plane = 3 * InputSize * InputSize;

        lock (_sync)
        {
            if (_session is null || !ReferenceEquals(_session, session))
                return results;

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
                            var variant = k == 0
                                ? prepared[srcIdx]
                                : ReconOnnxTensorHelper.TransformD4Tensor(prepared[srcIdx], k, isNhwc, InputSize);
                            Buffer.BlockCopy(variant, 0, batchData, sampleIdx * plane * sizeof(float), plane * sizeof(float));
                        });

                        int[] batchDims = isNhwc
                            ? [totalSamples, InputSize, InputSize, 3]
                            : [totalSamples, 3, InputSize, InputSize];
                        var batchTensor = new DenseTensor<float>(batchData, batchDims);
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
                    results[cropIdx] = ScorePreparedSingleLocked(session, inputName, prepared[cropIdx], orientations, isNhwc);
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
        float[] baseTensor,
        int[] orientations,
        bool isNhwc)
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
                    var variant = k == 0
                        ? baseTensor
                        : ReconOnnxTensorHelper.TransformD4Tensor(baseTensor, k, isNhwc, InputSize);
                    Buffer.BlockCopy(variant, 0, batchData, i * plane * sizeof(float), plane * sizeof(float));
                });

                int[] batchDims = isNhwc
                    ? [n, InputSize, InputSize, 3]
                    : [n, 3, InputSize, InputSize];
                var batchTensor = new DenseTensor<float>(batchData, batchDims);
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
        int[] singleDims = isNhwc
            ? [1, InputSize, InputSize, 3]
            : [1, 3, InputSize, InputSize];
        foreach (var k in orientations)
        {
            var variant = k == 0
                ? baseTensor
                : ReconOnnxTensorHelper.TransformD4Tensor(baseTensor, k, isNhwc, InputSize);
            var inputTensor = new DenseTensor<float>(variant, singleDims);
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
        => ReconOnnxTensorHelper.TransformD4Nchw(srcNchw, k, size);

    /// <summary>k=0..3: поворот CW на 90°·k в NHWC-пространстве без интерполяции; k=4..7: то же + горизонтальное отражение.</summary>
    public static float[] TransformD4Nhwc(float[] srcNhwc, int k, int size = InputSize)
        => ReconOnnxTensorHelper.TransformD4Nhwc(srcNhwc, k, size);

    public static float[] PreprocessBgraToNchw(byte[] bgra, int srcW, int srcH)
        => ReconOnnxTensorHelper.PreprocessBgraToNchw(bgra, srcW, srcH, InputSize);

    public static float[] PreprocessBgraToNhwc(byte[] bgra, int srcW, int srcH)
        => ReconOnnxTensorHelper.PreprocessBgraToNhwc(bgra, srcW, srcH, InputSize);

    public void Dispose()
    {
        lock (_sync)
        {
            _session?.Dispose();
            _session = null;
        }
    }
}
