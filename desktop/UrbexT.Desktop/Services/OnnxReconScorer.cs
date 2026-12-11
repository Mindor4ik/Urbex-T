using System.IO;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace UrbexT.Desktop.Services;

public sealed class OnnxReconScorer : IDisposable
{
    public const int InputSize = 224;
    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] Std = [0.229f, 0.224f, 0.225f];

    private static readonly Lazy<OnnxReconScorer> LazyInstance = new(() => new OnnxReconScorer());
    public static OnnxReconScorer Instance => LazyInstance.Value;

    private readonly object _sync = new();
    private InferenceSession? _session;
    private string? _inputName;
    private string? _outputName;
    private string? _modelPath;
    private string _providerLabel = "Не загружена";
    private bool _initAttempted;

    private OnnxReconScorer()
    {
    }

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

    public static string DefaultUserModelsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UrbexT",
        "models");

    public void ReloadModel()
    {
        lock (_sync)
        {
            _session?.Dispose();
            _session = null;
            _inputName = null;
            _outputName = null;
            _modelPath = null;
            _providerLabel = "Не загружена";
            _initAttempted = false;
        }
        EnsureInitialized();
    }

    private void EnsureInitialized()
    {
        if (_initAttempted) return;
        lock (_sync)
        {
            if (_initAttempted) return;
            _initAttempted = true;

            var candidatePaths = new[]
            {
                Path.Combine(DefaultUserModelsDir, "recon-model.onnx"),
                Path.Combine(AppContext.BaseDirectory, "models", "recon-model.onnx"),
                Path.Combine(AppContext.BaseDirectory, "recon-model.onnx"),
            };

            var foundPath = candidatePaths.FirstOrDefault(File.Exists);
            if (foundPath is null)
            {
                _providerLabel = "Модель не установлена";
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
                    };
                    session = new InferenceSession(foundPath, cpuOpts);
                    provider = "CPU";
                }

                _session = session;
                _inputName = _session.InputMetadata.Keys.FirstOrDefault() ?? "input";
                _outputName = _session.OutputMetadata.Keys.FirstOrDefault() ?? "logits";
                _modelPath = foundPath;
                _providerLabel = provider;
            }
            catch
            {
                _session?.Dispose();
                _session = null;
                _providerLabel = "Ошибка загрузки ONNX";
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
            var tensorData = PreprocessBgraToNchw(bgraPixels, width, height);
            var inputTensor = new DenseTensor<float>(tensorData, [1, 3, InputSize, InputSize]);
            var inputs = new List<NamedOnnxValue>(1)
            {
                NamedOnnxValue.CreateFromTensor(inputName, inputTensor),
            };

            lock (_sync)
            {
                using var results = session.Run(inputs);
                var output = _outputName is not null
                    ? results.FirstOrDefault(r => r.Name == _outputName) ?? results.FirstOrDefault()
                    : results.FirstOrDefault();
                if (output is null) return null;

                var outTensor = output.AsTensor<float>();
                var len = (int)outTensor.Length;
                if (len == 1)
                {
                    var v = outTensor.GetValue(0);
                    // Handle either raw logit or already-sigmoid value robustly if exported with logit head
                    return v is >= 0f and <= 1f && _outputName?.Contains("prob", StringComparison.OrdinalIgnoreCase) == true
                        ? Math.Clamp(v, 0.0, 1.0)
                        : Math.Clamp(1.0 / (1.0 + Math.Exp(-v)), 0.0, 1.0);
                }
                if (len >= 2)
                {
                    var l0 = outTensor.GetValue(0);
                    var l1 = outTensor.GetValue(1);
                    var maxL = Math.Max(l0, l1);
                    var e0 = Math.Exp(l0 - maxL);
                    var e1 = Math.Exp(l1 - maxL);
                    return Math.Clamp(e1 / (e0 + e1), 0.0, 1.0);
                }
            }
        }
        catch
        {
            return null;
        }

        return null;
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
