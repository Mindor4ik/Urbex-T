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
    public string? ModelVersion { get; set; }
    public double? ModelThreshold { get; set; }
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
    private readonly string _unreviewedDir;

    public const int MaxUnreviewedQueueCount = 500;
    public const int TargetDatasetSize = 1000;

    public ReconDatasetStore(string? baseDirectory = null)
    {
        var root = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UrbexT");
        _datasetDir = Path.Combine(root, "recon-dataset");
        _posDir = Path.Combine(_datasetDir, "positive");
        _negDir = Path.Combine(_datasetDir, "negative");
        _unreviewedDir = Path.Combine(_datasetDir, "unreviewed");
    }

    public string DatasetDirectory => _datasetDir;
    public string UnreviewedDirectory => _unreviewedDir;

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

        var sample = CreateSampleObject(stem, isPositive ? 1 : 0, candidate, options, snowCoverageFrac, cropFileName);
        var jsonPath = Path.Combine(targetDir, $"{stem}.json");
        var json = JsonSerializer.Serialize(sample, JsonOpts);
        WriteAllTextAtomic(jsonPath, json);

        return GetSummary();
    }

    private static ReconDatasetSample CreateSampleObject(
        string stem,
        int label,
        ReconCandidate candidate,
        ReconScanOptions options,
        double snowCoverageFrac,
        string? cropFileName) => new()
    {
        SampleId = stem,
        Label = label,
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
        ModelVersion = options.ActiveModelVersion,
        ModelThreshold = options.ActiveModelThreshold.HasValue ? Math.Round(options.ActiveModelThreshold.Value, 4) : null,
    };

    /// <summary>
    /// Saves raw candidate crops from a scan into the unreviewed/ queue for later
    /// card-by-card triage. Deduplicates nearby coordinates against existing queued
    /// and labeled samples so repeated scans of the same area don't flood the queue.
    /// </summary>
    public int RecordUnreviewedBatch(
        IEnumerable<(ReconCandidate Candidate, byte[]? RawCropPngBytes)> items,
        ReconScanOptions options,
        double snowCoverageFrac = 0.0,
        bool skipCoordDedup = false)
    {
        Directory.CreateDirectory(_unreviewedDir);

        var existingUnreviewed = LoadDir(_unreviewedDir, -1);
        if (existingUnreviewed.Count >= MaxUnreviewedQueueCount) return 0;

        var knownCoords = new List<(double Lat, double Lon)>(existingUnreviewed.Count + 64);
        if (!skipCoordDedup)
        {
            foreach (var s in existingUnreviewed)
            {
                if (HasRealCoords(s.Lat, s.Lon)) knownCoords.Add((s.Lat, s.Lon));
            }
            foreach (var s in LoadAllSamples())
            {
                if (HasRealCoords(s.Lat, s.Lon)) knownCoords.Add((s.Lat, s.Lon));
            }
        }

        var added = 0;
        var remainingCap = MaxUnreviewedQueueCount - existingUnreviewed.Count;
        foreach (var (candidate, rawPng) in items)
        {
            if (added >= remainingCap) break;
            if (rawPng is not { Length: > 32 }) continue;

            if (!skipCoordDedup && HasRealCoords(candidate.Lat, candidate.Lon) && IsDuplicateCoord(knownCoords, candidate.Lat, candidate.Lon))
                continue;

            var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff");
            var shortGuid = Guid.NewGuid().ToString("N")[..8];
            var stem = $"raw_{stamp}_{shortGuid}";
            var cropFileName = $"{stem}.png";

            WriteAllBytesAtomic(Path.Combine(_unreviewedDir, cropFileName), rawPng);
            var sample = CreateSampleObject(stem, -1, candidate, options, snowCoverageFrac, cropFileName);
            WriteAllTextAtomic(Path.Combine(_unreviewedDir, $"{stem}.json"), JsonSerializer.Serialize(sample, JsonOpts));

            if (HasRealCoords(candidate.Lat, candidate.Lon))
                knownCoords.Add((candidate.Lat, candidate.Lon));
            added++;
        }

        return added;
    }

    /// <summary>
    /// Imports raw PNG/JPG image files into the unreviewed/ queue as cards for manual triage.
    /// </summary>
    public int ImportRawImagesToUnreviewed(IEnumerable<string> imageFilePaths, string sourceLabel = "import")
    {
        Directory.CreateDirectory(_unreviewedDir);
        var added = 0;
        foreach (var path in imageFilePaths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp")) continue;

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(path);
                if (bytes.Length <= 32) continue;
            }
            catch
            {
                continue;
            }

            var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff");
            var shortGuid = Guid.NewGuid().ToString("N")[..8];
            var stem = $"raw_{stamp}_{shortGuid}";
            var cropFileName = $"{stem}{ext}";

            WriteAllBytesAtomic(Path.Combine(_unreviewedDir, cropFileName), bytes);
            var sample = new ReconDatasetSample
            {
                SampleId = stem,
                Label = -1,
                RecordedAtUtc = DateTime.UtcNow,
                Title = Path.GetFileNameWithoutExtension(path),
                Category = "import",
                SatelliteSource = sourceLabel,
                ScanZoom = 18,
                CropFileName = cropFileName,
            };
            WriteAllTextAtomic(Path.Combine(_unreviewedDir, $"{stem}.json"), JsonSerializer.Serialize(sample, JsonOpts));
            added++;
        }
        return added;
    }

    public int GetUnreviewedCount()
    {
        if (!Directory.Exists(_unreviewedDir)) return 0;
        return Directory.GetFiles(_unreviewedDir, "*.json").Length;
    }

    public List<ReconDatasetSample> LoadUnreviewedSamples()
    {
        var list = LoadDir(_unreviewedDir, -1);
        return list
            .Where(s =>
            {
                var cropPath = GetCropFullPath(s, _unreviewedDir);
                return cropPath is not null && File.Exists(cropPath);
            })
            // Uncertainty sampling: show samples whose MlModelScore is closest to 0.5 first.
            .OrderBy(s => s.MlModelScore.HasValue ? 0 : 1)
            .ThenBy(s => s.MlModelScore.HasValue ? Math.Abs(s.MlModelScore.Value - 0.5) : 1.0)
            .ThenBy(s => s.RecordedAtUtc)
            .ThenBy(s => s.SampleId, StringComparer.Ordinal)
            .ToList();
    }

    public string? GetSampleCropPath(ReconDatasetSample sample)
    {
        var dir = sample.Label switch
        {
            1 => _posDir,
            0 => _negDir,
            _ => _unreviewedDir,
        };
        return GetCropFullPath(sample, dir);
    }

    public bool ResolveUnreviewed(string sampleId, bool isPositive)
    {
        if (string.IsNullOrWhiteSpace(sampleId)) return false;
        var targetDir = isPositive ? _posDir : _negDir;
        var newLabel = isPositive ? 1 : 0;
        return MoveSampleBetweenDirs(sampleId, _unreviewedDir, targetDir, newLabel, updateTimestamp: true);
    }

    public bool UndoReviewToUnreviewed(string sampleId, bool wasPositive)
    {
        if (string.IsNullOrWhiteSpace(sampleId)) return false;
        var sourceDir = wasPositive ? _posDir : _negDir;
        return MoveSampleBetweenDirs(sampleId, sourceDir, _unreviewedDir, -1, updateTimestamp: false);
    }

    public bool DeleteUnreviewed(string sampleId) => DeleteSampleInDir(sampleId, _unreviewedDir);

    public bool RelabelSample(string sampleId, bool currentIsPositive, bool newIsPositive)
    {
        if (string.IsNullOrWhiteSpace(sampleId) || currentIsPositive == newIsPositive) return false;
        var src = currentIsPositive ? _posDir : _negDir;
        var dst = newIsPositive ? _posDir : _negDir;
        return MoveSampleBetweenDirs(sampleId, src, dst, newIsPositive ? 1 : 0, updateTimestamp: true);
    }

    public bool DeleteLabeledSample(string sampleId, bool isPositive) =>
        DeleteSampleInDir(sampleId, isPositive ? _posDir : _negDir);

    public List<ReconDatasetSample> LoadLabeledSamplesWithCrops(string filter = "all")
    {
        var acc = new List<ReconDatasetSample>();
        if (filter is "all" or "positive") acc.AddRange(LoadDir(_posDir, 1));
        if (filter is "all" or "negative") acc.AddRange(LoadDir(_negDir, 0));

        return acc
            .Where(s =>
            {
                var p = GetSampleCropPath(s);
                return p is not null && File.Exists(p);
            })
            .OrderByDescending(s => s.RecordedAtUtc)
            .ThenByDescending(s => s.SampleId, StringComparer.Ordinal)
            .ToList();
    }

    private bool MoveSampleBetweenDirs(string sampleId, string srcDir, string dstDir, int newLabel, bool updateTimestamp)
    {
        if (sampleId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || sampleId.Contains("..", StringComparison.Ordinal))
            return false;

        var srcJson = Path.Combine(srcDir, $"{sampleId}.json");
        if (!File.Exists(srcJson)) return false;

        Directory.CreateDirectory(dstDir);

        ReconDatasetSample? sample;
        try
        {
            sample = JsonSerializer.Deserialize<ReconDatasetSample>(File.ReadAllText(srcJson), JsonOpts);
        }
        catch
        {
            return false;
        }
        if (sample is null) return false;

        var cropFileName = sample.CropFileName;
        if (!string.IsNullOrWhiteSpace(cropFileName))
        {
            var srcCrop = Path.Combine(srcDir, cropFileName);
            var dstCrop = Path.Combine(dstDir, cropFileName);
            if (File.Exists(srcCrop))
            {
                if (File.Exists(dstCrop)) File.Delete(dstCrop);
                File.Move(srcCrop, dstCrop);
            }
        }
        else
        {
            var fallbackPng = Path.Combine(srcDir, $"{sampleId}.png");
            if (File.Exists(fallbackPng))
            {
                cropFileName = $"{sampleId}.png";
                sample.CropFileName = cropFileName;
                var dstCrop = Path.Combine(dstDir, cropFileName);
                if (File.Exists(dstCrop)) File.Delete(dstCrop);
                File.Move(fallbackPng, dstCrop);
            }
        }

        sample.Label = newLabel;
        if (updateTimestamp) sample.RecordedAtUtc = DateTime.UtcNow;

        var dstJson = Path.Combine(dstDir, $"{sampleId}.json");
        WriteAllTextAtomic(dstJson, JsonSerializer.Serialize(sample, JsonOpts));
        try { if (File.Exists(srcJson)) File.Delete(srcJson); } catch { }
        return true;
    }

    private static bool DeleteSampleInDir(string sampleId, string dir)
    {
        if (string.IsNullOrWhiteSpace(sampleId) ||
            sampleId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            sampleId.Contains("..", StringComparison.Ordinal))
            return false;

        var jsonPath = Path.Combine(dir, $"{sampleId}.json");
        var deletedAny = false;
        string? cropFileName = null;
        if (File.Exists(jsonPath))
        {
            try
            {
                var sample = JsonSerializer.Deserialize<ReconDatasetSample>(File.ReadAllText(jsonPath), JsonOpts);
                cropFileName = sample?.CropFileName;
            }
            catch
            {
                // Still remove malformed JSON below
            }
            try { File.Delete(jsonPath); deletedAny = true; } catch { }
        }

        if (!string.IsNullOrWhiteSpace(cropFileName))
        {
            var cropPath = Path.Combine(dir, cropFileName);
            if (File.Exists(cropPath))
            {
                try { File.Delete(cropPath); deletedAny = true; } catch { }
            }
        }

        var defaultPng = Path.Combine(dir, $"{sampleId}.png");
        if (File.Exists(defaultPng))
        {
            try { File.Delete(defaultPng); deletedAny = true; } catch { }
        }
        return deletedAny;
    }

    private static string? GetCropFullPath(ReconDatasetSample sample, string dir)
    {
        if (!string.IsNullOrWhiteSpace(sample.CropFileName))
            return Path.Combine(dir, sample.CropFileName);
        if (!string.IsNullOrWhiteSpace(sample.SampleId))
            return Path.Combine(dir, $"{sample.SampleId}.png");
        return null;
    }

    private static bool HasRealCoords(double lat, double lon) =>
        Math.Abs(lat) > 0.001 || Math.Abs(lon) > 0.001;

    private static bool IsDuplicateCoord(List<(double Lat, double Lon)> existing, double lat, double lon)
    {
        const double latEps = 0.00014; // ~15 m (keeps adjacent ~25m buildings distinct while deduplicating repeat scans)
        const double lonEps = 0.00022; // ~14-16 m at mid-latitudes
        foreach (var (eLat, eLon) in existing)
        {
            if (Math.Abs(eLat - lat) <= latEps && Math.Abs(eLon - lon) <= lonEps)
                return true;
        }
        return false;
    }

    public ReconDatasetSummary GetSummary()
    {
        var pos = Directory.Exists(_posDir) ? Directory.GetFiles(_posDir, "*.json").Length : 0;
        var neg = Directory.Exists(_negDir) ? Directory.GetFiles(_negDir, "*.json").Length : 0;
        return new ReconDatasetSummary(pos, neg, pos + neg, _datasetDir);
    }

    public (int PositivePng, int NegativePng, int TotalPng) GetPngCounts()
    {
        var pos = Directory.Exists(_posDir) ? Directory.GetFiles(_posDir, "*.png").Length : 0;
        var neg = Directory.Exists(_negDir) ? Directory.GetFiles(_negDir, "*.png").Length : 0;
        return (pos, neg, pos + neg);
    }

    public List<ReconDatasetSample> LoadAllSamples()
    {
        var list = new List<ReconDatasetSample>();
        list.AddRange(LoadDir(_posDir, 1));
        list.AddRange(LoadDir(_negDir, 0));
        return list;
    }

    private static List<ReconDatasetSample> LoadDir(string dir, int fallbackLabel)
    {
        var acc = new List<ReconDatasetSample>();
        if (!Directory.Exists(dir)) return acc;
        foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f))
        {
            try
            {
                var sample = JsonSerializer.Deserialize<ReconDatasetSample>(File.ReadAllText(file), JsonOpts);
                if (sample is null) continue;
                if (sample.Label is not (0 or 1 or -1)) sample.Label = fallbackLabel;
                if (fallbackLabel is 0 or 1) sample.Label = fallbackLabel;
                if (string.IsNullOrWhiteSpace(sample.SampleId))
                    sample.SampleId = Path.GetFileNameWithoutExtension(file);
                acc.Add(sample);
            }
            catch
            {
                // Skip malformed sample JSON cleanly
            }
        }
        return acc;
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
