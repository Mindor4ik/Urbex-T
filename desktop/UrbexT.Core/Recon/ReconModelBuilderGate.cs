using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UrbexT.Core.Recon;

public sealed class ModelBuilderProgressState
{
    public int CompletedScansCount { get; set; }
    public DateTime? LastScanUtc { get; set; }
    public DateTime? LastCalibrationUtc { get; set; }
    public int? LastCalibratedSampleCount { get; set; }
    public int? LastCalibratedThreshold { get; set; }
    public double? LastCalibratedF1 { get; set; }
}

public sealed record ModelBuilderReadiness(
    bool IsUnlocked,
    int CompletedSteps,
    int CompletedScans,
    int PositivePng,
    int NegativePng,
    int TotalPng,
    bool HasScanStep,
    bool HasPositiveStep,
    bool HasNegativeAndTotalStep,
    bool HasCalibrationStep,
    int? LastCalibratedThreshold,
    double? LastCalibratedF1,
    string StatusHint);

public sealed record TrainerEpochUpdate(
    int Epoch,
    int TotalEpochs,
    double? Loss,
    double? ValAuc,
    double? ValF1,
    double? BestThreshold);

/// <summary>
/// Tracks real in-app prerequisites required to unlock the built-in Stage 2 ONNX Model Builder.
/// No manual toggle is provided: users must actually scan, label positive/negative PNG crops
/// (matching train_recon_classifier.py minimums), and run dataset threshold calibration.
/// </summary>
public sealed class ReconModelBuilderGate
{
    public const int RequiredScans = 1;
    public const int RequiredPositivePng = 4;
    public const int RequiredNegativePng = 4;
    public const int RequiredTotalPng = 16;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
    };

    private static readonly Regex EpochLineRegex = new(
        @"Epoch\s+(?<ep>\d+)\s*/\s*(?<tot>\d+)(?:.*?loss=(?<loss>[0-9]+(?:\.[0-9]+)?))?(?:.*?val_auc=(?<auc>[0-9]+(?:\.[0-9]+)?))?(?:.*?val_f1=(?<f1>[0-9]+(?:\.[0-9]+)?))?(?:.*?th=(?<th>[0-9]+(?:\.[0-9]+)?))?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private readonly string _rootDir;
    private readonly string _statePath;
    private readonly object _fileLock = new();

    public ReconModelBuilderGate(string? baseDirectory = null)
    {
        _rootDir = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UrbexT");
        _statePath = Path.Combine(_rootDir, "ml-builder", "progress.json");
    }

    public string StateFilePath => _statePath;

    public static void TryRecordScanCompletedSafe()
    {
        try
        {
            new ReconModelBuilderGate().RecordScanCompleted();
        }
        catch
        {
            // Non-critical progress tracking failure must never affect scanning
        }
    }

    public ModelBuilderProgressState LoadState()
    {
        lock (_fileLock)
        {
            try
            {
                if (!File.Exists(_statePath)) return new ModelBuilderProgressState();
                var json = File.ReadAllText(_statePath);
                return JsonSerializer.Deserialize<ModelBuilderProgressState>(json, JsonOpts)
                       ?? new ModelBuilderProgressState();
            }
            catch
            {
                return new ModelBuilderProgressState();
            }
        }
    }

    public void RecordScanCompleted()
    {
        lock (_fileLock)
        {
            var state = LoadStateUnlocked();
            state.CompletedScansCount = Math.Max(0, state.CompletedScansCount) + 1;
            state.LastScanUtc = DateTime.UtcNow;
            SaveStateUnlocked(state);
        }
    }

    public (bool Accepted, ThresholdCalibrationResult Result, string Message) RunDatasetCalibration(ReconDatasetStore dataset)
    {
        var png = dataset.GetPngCounts();
        var samples = dataset.LoadAllSamples();
        var cal = ReconDatasetStore.CalibrateOptimalThreshold(samples);

        if (png.TotalPng < RequiredTotalPng || png.PositivePng < RequiredPositivePng || png.NegativePng < RequiredNegativePng)
        {
            return (
                false,
                cal,
                $"Для калибровки и разблокировки нужно минимум {RequiredTotalPng} PNG-кропов (сейчас {png.TotalPng}), из них ≥{RequiredPositivePng} «+» ({png.PositivePng}) и ≥{RequiredNegativePng} «−» ({png.NegativePng}).");
        }

        lock (_fileLock)
        {
            var state = LoadStateUnlocked();
            state.LastCalibrationUtc = DateTime.UtcNow;
            state.LastCalibratedSampleCount = cal.SampleCount;
            state.LastCalibratedThreshold = cal.BestThreshold;
            state.LastCalibratedF1 = cal.BestF1;
            SaveStateUnlocked(state);
        }

        return (
            true,
            cal,
            $"Калибровка выполнена по {cal.SampleCount} примерам: оптим. порог {cal.BestThreshold}%, F1={cal.BestF1:0.000}, точность={cal.Precision:0.000}.");
    }

    public ModelBuilderReadiness Evaluate(ReconDatasetStore dataset)
    {
        var state = LoadState();
        var (posPng, negPng, totalPng) = dataset.GetPngCounts();

        var hasScan = state.CompletedScansCount >= RequiredScans;
        var hasPos = posPng >= RequiredPositivePng;
        var hasNegAndTotal = negPng >= RequiredNegativePng && totalPng >= RequiredTotalPng;
        var hasCalibration = hasPos && hasNegAndTotal && state.LastCalibrationUtc.HasValue;

        var done = (hasScan ? 1 : 0) + (hasPos ? 1 : 0) + (hasNegAndTotal ? 1 : 0) + (hasCalibration ? 1 : 0);
        var unlocked = done == 4;

        var hint = unlocked
            ? "Все условия выполнены — встроенный сборщик ONNX-модели разблокирован."
            : !hasScan
                ? "Сначала выполните хотя бы 1 сканирование сектора в разделе «Разведка»."
                : !hasPos
                    ? $"Подтвердите ещё {RequiredPositivePng - posPng} объектов кнопкой «+» (с сохранением кропа) в «Разведке»."
                    : !hasNegAndTotal
                        ? $"Доберите негативы и общий объём разметки до ≥{RequiredTotalPng} PNG (сейчас +{posPng} / −{negPng})."
                        : "Нажмите «Проверить и откалибровать», чтобы завершить разблокировку сборщика.";

        return new ModelBuilderReadiness(
            unlocked,
            done,
            state.CompletedScansCount,
            posPng,
            negPng,
            totalPng,
            hasScan,
            hasPos,
            hasNegAndTotal,
            hasCalibration,
            state.LastCalibratedThreshold,
            state.LastCalibratedF1,
            hint);
    }

    public static TrainerEpochUpdate? ParseTrainerEpochLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var m = EpochLineRegex.Match(line);
        if (!m.Success) return null;
        if (!int.TryParse(m.Groups["ep"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ep) ||
            !int.TryParse(m.Groups["tot"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tot) ||
            tot <= 0)
        {
            return null;
        }

        static double? ParseOpt(Group g) =>
            g.Success && double.TryParse(g.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

        return new TrainerEpochUpdate(
            ep,
            tot,
            ParseOpt(m.Groups["loss"]),
            ParseOpt(m.Groups["auc"]),
            ParseOpt(m.Groups["f1"]),
            ParseOpt(m.Groups["th"]));
    }

    private ModelBuilderProgressState LoadStateUnlocked()
    {
        try
        {
            if (!File.Exists(_statePath)) return new ModelBuilderProgressState();
            var json = File.ReadAllText(_statePath);
            return JsonSerializer.Deserialize<ModelBuilderProgressState>(json, JsonOpts)
                   ?? new ModelBuilderProgressState();
        }
        catch
        {
            return new ModelBuilderProgressState();
        }
    }

    private void SaveStateUnlocked(ModelBuilderProgressState state)
    {
        var dir = Path.GetDirectoryName(_statePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = $"{_statePath}.{Guid.NewGuid():N}.tmp";
        var moved = false;
        try
        {
            var json = JsonSerializer.Serialize(state, JsonOpts);
            File.WriteAllText(tmp, json);
            File.Move(tmp, _statePath, overwrite: true);
            moved = true;
        }
        finally
        {
            if (!moved)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }
}
