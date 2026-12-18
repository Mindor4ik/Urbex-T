using System.Text.Json;

namespace UrbexT.Core.Recon;

public sealed class ReconDatasetSample
{
    public string SampleId { get; set; } = string.Empty;
    public int Label { get; set; } // 1 = confirmed target (+ в базу), 0 = rejected / dismissed
    public DateTime RecordedAtUtc { get; set; } = DateTime.UtcNow;
    public string CandidateId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Category { get; set; } = "ruins";
    public string Profile { get; set; } = "all";
    public string SatelliteSource { get; set; } = "google";
    public int ScanZoom { get; set; } = 18;
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double EstimatedAreaM2 { get; set; }
    public int ConfidencePercent { get; set; }
    public double RawHeuristicScore { get; set; }
    public double? MlModelScore { get; set; }
    public double SignalEdges { get; set; }
    public double SignalRust { get; set; }
    public double SignalOvergrowth { get; set; }
    public double SignalDecay { get; set; }
    public double SnowCoverageFrac { get; set; }
    public bool UsedUpscaledFallback { get; set; }
    public bool OsmBoosted { get; set; }
    public bool DualSourceVerified { get; set; }
    public bool TemporalVerified { get; set; }
    public int TemporalDeltaPercent { get; set; }
    public string? OsmNote { get; set; }
    public List<string> Reasons { get; set; } = new();
    public string? CropFileName { get; set; }
}

public sealed record ReconDatasetSummary(
    int PositiveCount,
    int NegativeCount,
    int TotalCount,
    string DatasetDirectory);

public sealed record ThresholdCalibrationResult(
    int SampleCount,
    int BestThreshold,
    double BestF1,
    double Precision,
    double Recall,
    double BalancedAccuracy);

public sealed class ReconDatasetStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _datasetDir;
    private readonly string _posDir;
    private readonly string _negDir;

    public ReconDatasetStore(string? baseDirectory = null)
    {
        var root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UrbexT");
        _datasetDir = Path.Combine(root, "recon-dataset");
        _posDir = Path.Combine(_datasetDir, "positive");
        _negDir = Path.Combine(_datasetDir, "negative");
    }

    public string DatasetDirectory => _datasetDir;

    public ReconDatasetSummary RecordFeedback(
        ReconCandidate candidate,
        bool isPositive,
        ReconScanOptions options,
        double snowCoverageFrac = 0.0,
        byte[]? rawCropPngBytes = null)
    {
        Directory.CreateDirectory(_posDir);
        Directory.CreateDirectory(_negDir);

        var targetDir = isPositive ? _posDir : _negDir;
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
        var shortGuid = Guid.NewGuid().ToString("N")[..8];
        var stem = $"sample_{stamp}_{shortGuid}";

        string? cropFileName = null;
        if (rawCropPngBytes is { Length: > 32 })
        {
            cropFileName = $"{stem}.png";
            var pngPath = Path.Combine(targetDir, cropFileName);
            WriteAllBytesAtomic(pngPath, rawCropPngBytes);
        }

        var sample = new ReconDatasetSample
        {
            SampleId = stem,
            Label = isPositive ? 1 : 0,
            RecordedAtUtc = DateTime.UtcNow,
            CandidateId = candidate.Id,
            Title = candidate.Title,
            Category = candidate.Category,
            Profile = options.Profile,
            SatelliteSource = options.SatelliteSource,
            ScanZoom = options.ScanZoom,
            Lat = candidate.Lat,
            Lon = candidate.Lon,
            EstimatedAreaM2 = candidate.EstimatedAreaM2,
            ConfidencePercent = candidate.ConfidencePercent,
            RawHeuristicScore = Math.Round(candidate.RawHeuristicScore, 4),
            MlModelScore = candidate.MlModelScore.HasValue ? Math.Round(candidate.MlModelScore.Value, 4) : null,
            SignalEdges = candidate.SignalEdges,
            SignalRust = candidate.SignalRust,
            SignalOvergrowth = candidate.SignalOvergrowth,
            SignalDecay = candidate.SignalDecay,
            SnowCoverageFrac = Math.Round(snowCoverageFrac, 3),
            UsedUpscaledFallback = candidate.UsedUpscaledFallback,
            OsmBoosted = candidate.OsmBoosted,
            DualSourceVerified = candidate.DualSourceVerified,
            TemporalVerified = candidate.TemporalVerified,
            TemporalDeltaPercent = candidate.TemporalDeltaPercent,
            OsmNote = candidate.OsmNote,
            Reasons = candidate.Reasons.ToList(),
            CropFileName = cropFileName,
        };

        var jsonPath = Path.Combine(targetDir, $"{stem}.json");
        var json = JsonSerializer.Serialize(sample, JsonOpts);
        WriteAllTextAtomic(jsonPath, json);

        return GetSummary();
    }

    public ReconDatasetSummary GetSummary()
    {
        var pos = Directory.Exists(_posDir) ? Directory.GetFiles(_posDir, "*.json").Length : 0;
        var neg = Directory.Exists(_negDir) ? Directory.GetFiles(_negDir, "*.json").Length : 0;
        return new ReconDatasetSummary(pos, neg, pos + neg, _datasetDir);
    }

    public List<ReconDatasetSample> LoadAllSamples()
    {
        var list = new List<ReconDatasetSample>();
        ReadDir(_posDir, 1, list);
        ReadDir(_negDir, 0, list);
        return list;

        static void ReadDir(string dir, int fallbackLabel, List<ReconDatasetSample> acc)
        {
            if (!Directory.Exists(dir)) return;
            foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f))
            {
                try
                {
                    var sample = JsonSerializer.Deserialize<ReconDatasetSample>(File.ReadAllText(file), JsonOpts);
                    if (sample is null) continue;
                    if (sample.Label is not (0 or 1)) sample.Label = fallbackLabel;
                    acc.Add(sample);
                }
                catch
                {
                    // Skip malformed sample JSON cleanly
                }
            }
        }
    }

    public static ThresholdCalibrationResult CalibrateOptimalThreshold(IReadOnlyList<ReconDatasetSample> samples)
    {
        if (samples.Count == 0)
            return new ThresholdCalibrationResult(0, 60, 0, 0, 0, 0);

        var positives = samples.Count(s => s.Label == 1);
        var negatives = samples.Count(s => s.Label == 0);
        if (positives == 0 || negatives == 0)
            return new ThresholdCalibrationResult(samples.Count, 60, 0, 0, 0, 0);

        var bestThresh = 60;
        var bestScore = -1.0;
        var bestF1 = 0.0;
        var bestPrec = 0.0;
        var bestRec = 0.0;
        var bestBalAcc = 0.0;

        for (var th = 36; th <= 88; th++)
        {
            int tp = 0, fp = 0, fn = 0, tn = 0;
            foreach (var s in samples)
            {
                var predPos = s.ConfidencePercent >= th;
                if (s.Label == 1)
                {
                    if (predPos) tp++;
                    else fn++;
                }
                else
                {
                    if (predPos) fp++;
                    else tn++;
                }
            }

            var precision = (tp + fp) > 0 ? tp / (double)(tp + fp) : 0.0;
            var recall = positives > 0 ? tp / (double)positives : 0.0;
            var specificity = negatives > 0 ? tn / (double)negatives : 0.0;
            var f1 = (precision + recall) > 1e-9 ? 2.0 * precision * recall / (precision + recall) : 0.0;
            var balAcc = 0.5 * (recall + specificity);
            var combined = f1 * 0.65 + balAcc * 0.35;

            if (combined > bestScore)
            {
                bestScore = combined;
                bestThresh = th;
                bestF1 = Math.Round(f1, 3);
                bestPrec = Math.Round(precision, 3);
                bestRec = Math.Round(recall, 3);
                bestBalAcc = Math.Round(balAcc, 3);
            }
        }

        return new ThresholdCalibrationResult(samples.Count, bestThresh, bestF1, bestPrec, bestRec, bestBalAcc);
    }

    public static byte[]? TryExtractPngFromDataUri(string? dataUri)
    {
        if (string.IsNullOrWhiteSpace(dataUri)) return null;
        const string prefix = "data:image/png;base64,";
        var idx = dataUri.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        try
        {
            return Convert.FromBase64String(dataUri[(idx + prefix.Length)..]);
        }
        catch
        {
            return null;
        }
    }

    private static void WriteAllBytesAtomic(string path, byte[] data)
    {
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        var moved = false;
        try
        {
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, overwrite: true);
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

    private static void WriteAllTextAtomic(string path, string content)
    {
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        var moved = false;
        try
        {
            File.WriteAllText(tmp, content);
            File.Move(tmp, path, overwrite: true);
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
