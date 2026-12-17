using System.IO;

namespace UrbexT.Desktop.Services;

public sealed record ReconModelAvailabilitySnapshot(
    bool HasModelFile,
    string? CandidatePath,
    long FileSizeBytes,
    bool IsUserModelFile,
    bool IsRuntimeLoaded,
    string ProviderLabel,
    string InputShapeSummary,
    bool IsDynamicBatch,
    bool DirectMlDisabledByGuard);

/// <summary>
/// Чисто управляемый инспектор наличия .onnx моделей и состояния рантайма.
/// Намеренно не ссылается на типы Microsoft.ML.OnnxRuntime, чтобы при старте приложения
/// и открытии настроек не подгружались нативные DLL (onnxruntime.dll / DirectML.dll).
/// </summary>
public static class ReconModelPaths
{
    private static readonly object StateLock = new();
    private static bool _runtimeAttempted;
    private static bool _runtimeLoaded;
    private static string? _runtimeModelPath;
    private static string _runtimeProvider = "Не загружена";
    private static string _runtimeShapeSummary = string.Empty;
    private static bool _runtimeDynamicBatch;

    public static string DefaultUserModelsDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "UrbexT",
        "models");

    public static string DefaultUserModelFilePath =>
        Path.Combine(DefaultUserModelsDir, "recon-model.onnx");

    public static string DirectMlProbingMarkerPath =>
        Path.Combine(DefaultUserModelsDir, ".directml-probing");

    public static string DirectMlDisabledMarkerPath =>
        Path.Combine(DefaultUserModelsDir, ".directml-disabled");

    public static bool IsRuntimeSessionActive
    {
        get
        {
            lock (StateLock)
            {
                return _runtimeLoaded;
            }
        }
    }

    public static void UpdateRuntimeState(
        bool attempted,
        bool loaded,
        string? modelPath,
        string providerLabel,
        string shapeSummary,
        bool dynamicBatch)
    {
        lock (StateLock)
        {
            _runtimeAttempted = attempted;
            _runtimeLoaded = loaded;
            _runtimeModelPath = modelPath;
            _runtimeProvider = providerLabel;
            _runtimeShapeSummary = shapeSummary;
            _runtimeDynamicBatch = dynamicBatch;
        }
    }

    public static void ClearRuntimeState()
    {
        UpdateRuntimeState(false, false, null, "Не загружена", string.Empty, false);
    }

    public static string? FindCandidateModelFile()
    {
        try
        {
            string[] candidatePaths =
            [
                DefaultUserModelFilePath,
                Path.Combine(AppContext.BaseDirectory, "models", "recon-model.onnx"),
                Path.Combine(AppContext.BaseDirectory, "recon-model.onnx"),
            ];
            return candidatePaths.FirstOrDefault(File.Exists);
        }
        catch
        {
            return null;
        }
    }

    public static ReconModelAvailabilitySnapshot PeekModelAvailability()
    {
        string? candidatePath = null;
        long bytes = 0;
        var isUserFile = false;
        var dmlDisabled = false;

        try
        {
            var userExists = File.Exists(DefaultUserModelFilePath);
            candidatePath = FindCandidateModelFile();
            if (!string.IsNullOrEmpty(candidatePath) && File.Exists(candidatePath))
            {
                bytes = new FileInfo(candidatePath).Length;
                isUserFile = userExists && string.Equals(
                    Path.GetFullPath(candidatePath),
                    Path.GetFullPath(DefaultUserModelFilePath),
                    StringComparison.OrdinalIgnoreCase);
            }
            dmlDisabled = File.Exists(DirectMlDisabledMarkerPath);
        }
        catch
        {
            // Ignore non-critical file inspection failures
        }

        lock (StateLock)
        {
            var loaded = _runtimeLoaded && !string.IsNullOrEmpty(candidatePath);
            var provider = _runtimeAttempted
                ? _runtimeProvider
                : (!string.IsNullOrEmpty(candidatePath)
                    ? (dmlDisabled ? "Готова (CPU, отложенная загрузка)" : "Готова (отложенная загрузка)")
                    : "Модель не установлена");

            return new ReconModelAvailabilitySnapshot(
                HasModelFile: !string.IsNullOrEmpty(candidatePath),
                CandidatePath: candidatePath,
                FileSizeBytes: bytes,
                IsUserModelFile: isUserFile,
                IsRuntimeLoaded: loaded,
                ProviderLabel: provider,
                InputShapeSummary: loaded ? _runtimeShapeSummary : string.Empty,
                IsDynamicBatch: loaded && _runtimeDynamicBatch,
                DirectMlDisabledByGuard: dmlDisabled);
        }
    }
}
