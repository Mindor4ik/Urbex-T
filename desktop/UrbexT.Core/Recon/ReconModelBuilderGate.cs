using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UrbexT.Core.Recon;

public sealed record ModelBuilderReadiness(
    bool HasScanStep,
    bool HasPositivePngStep,
    bool HasNegativePngStep,
    bool HasCalibrationStep,
    int CompletedSteps,
    int PositivePng,
    int NegativePng,
    int TotalPng,
    int? LastCalibratedThreshold,
    bool IsUnlocked);

public sealed record DatasetCalibrationResult(
    bool Accepted,
    string Message,
    ThresholdCalibrationResult? Metrics);

public sealed record TrainerEpochMetrics(
    int Epoch,
    int TotalEpochs,
    double Loss,
    double ValAuc,
    double ValF1,
    double BestThreshold);

/// <summary>
/// Tracks real prerequisite actions for unlocking the Stage 2 ONNX model builder
/// and parses epoch progress lines emitted by desktop/ml/train_recon_classifier.py.
/// </summary>
public sealed partial class ReconModelBuilderGate
{
    public const int MinPositivePng = 4;
    public const int MinNegativePng = 4;
    public const int MinTotalPng = 16;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _statePath;

    public ReconModelBuilderGate(string? baseDirectory = null)
    {
        var root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UrbexT");
        _statePath = Path.Combine(root, "recon-builder-state.json");
    }

    public void RecordScanCompleted()
    {
        var state = LoadState();
        state.HasScanCompleted = true;
        state.LastScanAtUtc = DateTime.UtcNow;
        SaveState(state);
    }

    public static void TryRecordScanCompletedSafe(string? baseDirectory = null)
    {
        try
        {
            new ReconModelBuilderGate(baseDirectory).RecordScanCompleted();
        }
        catch
        {
            // Non-critical gate persistence must never interrupt scan completion.
        }
    }

    public ModelBuilderReadiness Evaluate(ReconDatasetStore datasetStore)
    {
        var state = LoadState();
        var (posPng, negPng, totalPng) = datasetStore.GetPngCounts();

        var hasScan = state.HasScanCompleted;
        var hasPos = posPng >= MinPositivePng;
        var hasNeg = negPng >= MinNegativePng;
        var hasEnoughTotal = totalPng >= MinTotalPng;
        var hasCal = state.LastCalibratedThreshold.HasValue && hasPos && hasNeg && hasEnoughTotal;

        var completed = (hasScan ? 1 : 0)
            + (hasPos ? 1 : 0)
            + (hasNeg ? 1 : 0)
            + (hasCal ? 1 : 0);

        return new ModelBuilderReadiness(
            hasScan,
            hasPos,
            hasNeg,
            hasCal,
            completed,
            posPng,
            negPng,
            totalPng,
            hasCal ? state.LastCalibratedThreshold : null,
            completed == 4);
    }

    public DatasetCalibrationResult RunDatasetCalibration(ReconDatasetStore datasetStore)
    {
        var (posPng, negPng, totalPng) = datasetStore.GetPngCounts();
        if (posPng < MinPositivePng || negPng < MinNegativePng || totalPng < MinTotalPng)
        {
            return new DatasetCalibrationResult(
                false,
                $"Недостаточно PNG-кропов для калибровки: сейчас {totalPng}/{MinTotalPng} (+{posPng} / -{negPng}). Нужно минимум {MinTotalPng} (из них +{MinPositivePng} и -{MinNegativePng}).",
                null);
        }

        var samples = datasetStore.LoadAllSamples();
        var metrics = ReconDatasetStore.CalibrateOptimalThreshold(samples);
        var state = LoadState();
        state.LastCalibratedThreshold = metrics.BestThreshold;
        state.LastCalibratedAtUtc = DateTime.UtcNow;
        SaveState(state);

        return new DatasetCalibrationResult(
            true,
            $"Калибровка выполнена: оптимальный порог {metrics.BestThreshold}% (F1={metrics.BestF1:0.00}, точность={metrics.Precision:0.00}, полнота={metrics.Recall:0.00}).",
            metrics);
    }

    public static TrainerEpochMetrics? ParseTrainerEpochLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var match = EpochLineRegex().Match(line);
        if (!match.Success) return null;

        if (!int.TryParse(match.Groups["epoch"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var epoch))
            return null;
        if (!int.TryParse(match.Groups["total"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var total))
            return null;
        if (!double.TryParse(match.Groups["loss"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var loss))
            return null;
        if (!double.TryParse(match.Groups["auc"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var auc))
            return null;
        if (!double.TryParse(match.Groups["f1"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f1))
            return null;
        if (!double.TryParse(match.Groups["th"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var th))
            return null;

        return new TrainerEpochMetrics(epoch, total, loss, auc, f1, th);
    }

    private GateState LoadState()
    {
        try
        {
            if (File.Exists(_statePath))
            {
                var raw = File.ReadAllText(_statePath);
                return JsonSerializer.Deserialize<GateState>(raw, JsonOpts) ?? new GateState();
            }
        }
        catch
        {
            // Corrupted state falls back to locked defaults.
        }
        return new GateState();
    }

    private void SaveState(GateState state)
    {
        var dir = Path.GetDirectoryName(_statePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = $"{_statePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOpts));
            File.Move(tmp, _statePath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    private sealed class GateState
    {
        public bool HasScanCompleted { get; set; }
        public DateTime? LastScanAtUtc { get; set; }
        public int? LastCalibratedThreshold { get; set; }
        public DateTime? LastCalibratedAtUtc { get; set; }
    }

    [GeneratedRegex(@"Epoch\s+(?<epoch>\d+)/(?<total>\d+)\s*\|\s*loss=(?<loss>[0-9.]+)\s*\|\s*val_auc=(?<auc>[0-9.]+)\s*\|\s*val_f1=(?<f1>[0-9.]+)\s*@\s*th=(?<th>[0-9.]+)", RegexOptions.CultureInvariant)]
    private static partial Regex EpochLineRegex();
}
