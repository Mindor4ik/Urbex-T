using System.IO;
using System.Text.Json;

namespace UrbexT.Desktop.Services;

public sealed record ReconModelMetadata(
    string? ModelVersion,
    string? TrainedAtUtc,
    string? Arch,
    double? Temperature,
    double? Threshold,
    int? TotalSamples,
    double? OofAuc,
    double? OofPrecision,
    double? OofRecall,
    double? TestAuc,
    double? TestPrecision,
    double? TestRecall);

public sealed record ReconModelAvailability(
    bool HasModelFile,
    bool IsRuntimeAttempted,
    bool IsRuntimeLoaded,
    string? CandidatePath,
    bool IsUserModelFile,
    long FileSizeBytes,
    string ProviderLabel,
    string InputShapeSummary,
    bool IsDynamicBatch);

/// <summary>
/// Lightweight path and runtime-availability registry for Stage 2 ONNX models.
/// Deliberately avoids referencing Microsoft.ML.OnnxRuntime so startup and UI probes stay fast and crash-free.
/// </summary>
public static class ReconModelPaths
{
    public const string DefaultModelFileName = "recon-model.onnx";

    private static readonly object StateLock = new();
    private static bool _runtimeAttempted;
    private static bool _runtimeLoaded;
    private static string? _runtimeModelPath;
    private static string _providerLabel = "Stage 1 CV";
    private static string _inputShapeSummary = string.Empty;
    private static bool _dynamicBatch;

    public static string DefaultUserModelsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UrbexT",
        "models");

    public static string DefaultUserModelFilePath => Path.Combine(DefaultUserModelsDir, DefaultModelFileName);
    public static string DefaultUserModelMetadataPath => Path.ChangeExtension(DefaultUserModelFilePath, ".json");
    public static string DirectMlDisabledMarkerPath => Path.Combine(DefaultUserModelsDir, "directml_disabled.flag");
    public static string DirectMlProbingMarkerPath => Path.Combine(DefaultUserModelsDir, "directml_probing.flag");

    public static ReconModelMetadata? TryLoadMetadata(string? modelPath)
    {
        if (string.IsNullOrWhiteSpace(modelPath)) return null;
        try
        {
            var metaPath = Path.ChangeExtension(modelPath, ".json");
            if (!File.Exists(metaPath)) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            static string? ReadStr(JsonElement el, string name)
                => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            static double? ReadDbl(JsonElement el, string name)
                => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d)
                    ? d : null;

            static int? ReadInt(JsonElement el, string name)
                => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)
                    ? i : null;

            double? th = ReadDbl(root, "threshold");
            if (th.HasValue) th = Math.Clamp(th.Value, 0.05, 0.95);

            int? total = null;
            if (root.TryGetProperty("sample_counts", out var sc) && sc.ValueKind == JsonValueKind.Object)
                total = ReadInt(sc, "total");

            double? oofAuc = null, oofP = null, oofR = null;
            if (root.TryGetProperty("oof_metrics", out var oof) && oof.ValueKind == JsonValueKind.Object)
            {
                oofAuc = ReadDbl(oof, "auc");
                oofP = ReadDbl(oof, "precision");
                oofR = ReadDbl(oof, "recall");
            }

            double? testAuc = null, testP = null, testR = null;
            if (root.TryGetProperty("test_metrics", out var test) && test.ValueKind == JsonValueKind.Object)
            {
                testAuc = ReadDbl(test, "auc");
                testP = ReadDbl(test, "precision");
                testR = ReadDbl(test, "recall");
            }

            return new ReconModelMetadata(
                ReadStr(root, "model_version"),
                ReadStr(root, "trained_at_utc"),
                ReadStr(root, "arch"),
                ReadDbl(root, "temperature"),
                th,
                total,
                oofAuc,
                oofP,
                oofR,
                testAuc,
                testP,
                testR);
        }
        catch
        {
            return null;
        }
    }

    public static string? FindCandidateModelFile()
    {
        try
        {
            if (File.Exists(DefaultUserModelFilePath))
                return DefaultUserModelFilePath;

            if (Directory.Exists(DefaultUserModelsDir))
            {
                var userAny = Directory.GetFiles(DefaultUserModelsDir, "*.onnx")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (!string.IsNullOrEmpty(userAny))
                    return userAny;
            }

            var exeDir = Path.GetDirectoryName(Environment.ProcessPath);
            var bundledDir = Path.Combine(!string.IsNullOrWhiteSpace(exeDir) ? exeDir : AppContext.BaseDirectory, "models");
            var bundledPath = Path.Combine(bundledDir, DefaultModelFileName);
            if (File.Exists(bundledPath))
                return bundledPath;

            if (Directory.Exists(bundledDir))
            {
                var bundledAny = Directory.GetFiles(bundledDir, "*.onnx")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (!string.IsNullOrEmpty(bundledAny))
                    return bundledAny;
            }
        }
        catch
        {
            // Ignore filesystem errors during model discovery.
        }
        return null;
    }

    public static ReconModelAvailability PeekModelAvailability()
    {
        var candidate = FindCandidateModelFile();
        long size = 0;
        var hasFile = !string.IsNullOrEmpty(candidate) && File.Exists(candidate);
        if (hasFile)
        {
            try { size = new FileInfo(candidate!).Length; } catch { size = 0; }
        }

        var isUser = hasFile && candidate!.StartsWith(DefaultUserModelsDir, StringComparison.OrdinalIgnoreCase);

        lock (StateLock)
        {
            var loaded = _runtimeLoaded && hasFile;
            var label = loaded
                ? _providerLabel
                : (hasFile ? (_runtimeAttempted ? _providerLabel : "ONNX (ожидает запуска)") : "Модель не установлена");
            return new ReconModelAvailability(
                hasFile,
                _runtimeAttempted,
                loaded,
                hasFile ? candidate : null,
                isUser,
                size,
                label,
                loaded ? _inputShapeSummary : string.Empty,
                loaded && _dynamicBatch);
        }
    }

    public static void UpdateRuntimeState(
        bool attempted,
        bool loaded,
        string? modelPath,
        string providerLabel,
        string inputShapeSummary,
        bool dynamicBatch)
    {
        lock (StateLock)
        {
            _runtimeAttempted = attempted;
            _runtimeLoaded = loaded;
            _runtimeModelPath = modelPath;
            _providerLabel = string.IsNullOrWhiteSpace(providerLabel) ? "Stage 1 CV" : providerLabel;
            _inputShapeSummary = inputShapeSummary ?? string.Empty;
            _dynamicBatch = dynamicBatch;
        }
    }

    public static void ClearRuntimeState()
    {
        lock (StateLock)
        {
            _runtimeAttempted = false;
            _runtimeLoaded = false;
            _runtimeModelPath = null;
            _providerLabel = "Stage 1 CV";
            _inputShapeSummary = string.Empty;
            _dynamicBatch = false;
        }
    }
}
