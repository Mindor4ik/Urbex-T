using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UrbexT.Core.Recon;

public sealed record ReconScanExportPhotoInput(
    string CandidateId,
    byte[]? CleanPngBytes,
    byte[]? FramedPngBytes);

public sealed record ReconScanExportRequest(
    SatelliteScanResult Result,
    ReconScanOptions Options,
    string? SourceLabel,
    IReadOnlyList<ReconScanExportPhotoInput> Photos,
    DateTimeOffset? TimestampUtc = null);

public sealed record ReconScanExportSummary(
    string ExportDirectory,
    string JsonPath,
    string MarkdownPath,
    string PhotosDirectory,
    int CandidateCount,
    int CleanPhotoCount,
    int FramedPhotoCount);

public sealed class ReconExportReportDocument
{
    [JsonPropertyName("exportVersion")]
    public string ExportVersion { get; init; } = "1.0";

    [JsonPropertyName("mode")]
    public string Mode { get; init; } = "non_ai_cv_only";

    [JsonPropertyName("aiExcluded")]
    public bool AiExcluded { get; init; } = true;

    [JsonPropertyName("exportedAtUtc")]
    public string ExportedAtUtc { get; init; } = string.Empty;

    [JsonPropertyName("sourceLabel")]
    public string SourceLabel { get; init; } = string.Empty;

    [JsonPropertyName("scanMetadata")]
    public ReconExportScanMetadata ScanMetadata { get; init; } = new();

    [JsonPropertyName("candidates")]
    public List<ReconExportCandidateEntry> Candidates { get; init; } = [];
}

public sealed class ReconExportScanMetadata
{
    [JsonPropertyName("centerLat")]
    public double CenterLat { get; init; }

    [JsonPropertyName("centerLon")]
    public double CenterLon { get; init; }

    [JsonPropertyName("scanZoom")]
    public int ScanZoom { get; init; }

    [JsonPropertyName("gridTilesSize")]
    public int GridTilesSize { get; init; }

    [JsonPropertyName("mosaicWidthPx")]
    public int MosaicWidthPx { get; init; }

    [JsonPropertyName("mosaicHeightPx")]
    public int MosaicHeightPx { get; init; }

    [JsonPropertyName("analyzedTilesCount")]
    public int AnalyzedTilesCount { get; init; }

    [JsonPropertyName("elapsedMs")]
    public long ElapsedMs { get; init; }

    [JsonPropertyName("coverageWidthM")]
    public double CoverageWidthM { get; init; }

    [JsonPropertyName("coverageHeightM")]
    public double CoverageHeightM { get; init; }

    [JsonPropertyName("maxCellScore")]
    public double MaxCellScore { get; init; }

    [JsonPropertyName("snowCoverageFrac")]
    public double SnowCoverageFrac { get; init; }

    [JsonPropertyName("isWinterScene")]
    public bool IsWinterScene { get; init; }

    [JsonPropertyName("heatmapCellsCount")]
    public int HeatmapCellsCount { get; init; }

    [JsonPropertyName("profile")]
    public string Profile { get; init; } = "all";

    [JsonPropertyName("satelliteSource")]
    public string SatelliteSource { get; init; } = "google";

    [JsonPropertyName("minConfidenceThreshold")]
    public int MinConfidenceThreshold { get; init; }

    [JsonPropertyName("excludeKnownObjects")]
    public bool ExcludeKnownObjects { get; init; }

    [JsonPropertyName("knownExclusionRadiusM")]
    public double KnownExclusionRadiusM { get; init; }

    [JsonPropertyName("verifyWithSecondarySource")]
    public bool VerifyWithSecondarySource { get; init; }

    [JsonPropertyName("preferFreshImagery")]
    public bool PreferFreshImagery { get; init; }
}

public sealed class ReconExportCandidateEntry
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("index")]
    public int Index { get; init; }

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; init; } = string.Empty;

    [JsonPropertyName("iconId")]
    public string IconId { get; init; } = string.Empty;

    [JsonPropertyName("nonAiConfidencePercent")]
    public int NonAiConfidencePercent { get; init; }

    [JsonPropertyName("rawCvConfidencePercent")]
    public int RawCvConfidencePercent { get; init; }

    [JsonPropertyName("rawHeuristicScore")]
    public double RawHeuristicScore { get; init; }

    [JsonPropertyName("lat")]
    public double Lat { get; init; }

    [JsonPropertyName("lon")]
    public double Lon { get; init; }

    [JsonPropertyName("bbox")]
    public ReconExportBbox Bbox { get; init; } = new();

    [JsonPropertyName("estimatedAreaM2")]
    public double EstimatedAreaM2 { get; init; }

    [JsonPropertyName("estimatedWidthM")]
    public double EstimatedWidthM { get; init; }

    [JsonPropertyName("estimatedLengthM")]
    public double EstimatedLengthM { get; init; }

    [JsonPropertyName("signals")]
    public ReconExportSignals Signals { get; init; } = new();

    [JsonPropertyName("reasonsCvOnly")]
    public List<string> ReasonsCvOnly { get; init; } = [];

    [JsonPropertyName("osmNote")]
    public string? OsmNote { get; init; }

    [JsonPropertyName("osmBoosted")]
    public bool OsmBoosted { get; init; }

    [JsonPropertyName("dualSourceVerified")]
    public bool DualSourceVerified { get; init; }

    [JsonPropertyName("temporalVerified")]
    public bool TemporalVerified { get; init; }

    [JsonPropertyName("temporalDeltaPercent")]
    public int TemporalDeltaPercent { get; init; }

    [JsonPropertyName("temporalNote")]
    public string? TemporalNote { get; init; }

    [JsonPropertyName("usedUpscaledFallback")]
    public bool UsedUpscaledFallback { get; init; }

    [JsonPropertyName("isDismissed")]
    public bool IsDismissed { get; init; }

    [JsonPropertyName("crop")]
    public ReconExportCropGeometry Crop { get; init; } = new();

    [JsonPropertyName("cleanPhotoPath")]
    public string? CleanPhotoPath { get; init; }

    [JsonPropertyName("framedPhotoPath")]
    public string? FramedPhotoPath { get; init; }
}

public sealed class ReconExportBbox
{
    [JsonPropertyName("latMin")]
    public double LatMin { get; init; }

    [JsonPropertyName("latMax")]
    public double LatMax { get; init; }

    [JsonPropertyName("lonMin")]
    public double LonMin { get; init; }

    [JsonPropertyName("lonMax")]
    public double LonMax { get; init; }
}

public sealed class ReconExportSignals
{
    [JsonPropertyName("edges")]
    public double Edges { get; init; }

    [JsonPropertyName("rust")]
    public double Rust { get; init; }

    [JsonPropertyName("overgrowth")]
    public double Overgrowth { get; init; }

    [JsonPropertyName("decay")]
    public double Decay { get; init; }
}

public sealed class ReconExportCropGeometry
{
    [JsonPropertyName("cropX")]
    public int CropX { get; init; }

    [JsonPropertyName("cropY")]
    public int CropY { get; init; }

    [JsonPropertyName("cropW")]
    public int CropW { get; init; }

    [JsonPropertyName("cropH")]
    public int CropH { get; init; }

    [JsonPropertyName("boxRelX")]
    public double BoxRelX { get; init; }

    [JsonPropertyName("boxRelY")]
    public double BoxRelY { get; init; }

    [JsonPropertyName("boxRelW")]
    public double BoxRelW { get; init; }

    [JsonPropertyName("boxRelH")]
    public double BoxRelH { get; init; }
}

public static class ReconScanExporter
{
    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string BuildExportFolderName(ReconScanOptions options, DateTimeOffset timestampUtc)
    {
        var source = SanitizeSlug(string.IsNullOrWhiteSpace(options.SatelliteSource) ? "sat" : options.SatelliteSource);
        var profile = SanitizeSlug(string.IsNullOrWhiteSpace(options.Profile) ? "all" : options.Profile);
        var stamp = timestampUtc.ToUniversalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        return $"recon-cv_{source}_{profile}_{options.GridTilesSize}x{options.GridTilesSize}_Z{options.ScanZoom}_{stamp}";
    }

    public static IReadOnlyList<string> FilterNonAiReasons(IReadOnlyList<string>? reasons)
    {
        if (reasons is null || reasons.Count == 0) return [];
        var list = new List<string>(reasons.Count);
        foreach (var raw in reasons)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var t = raw.Trim();
            if (t.Contains("ONNX", StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("Нейросеть", StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("AI:", StringComparison.OrdinalIgnoreCase) ||
                t.StartsWith("Stage 2 ML", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            list.Add(t);
        }
        return list;
    }

    public static int ResolveRawCvConfidencePercent(ReconCandidate candidate)
    {
        var calibrated = SatelliteAnalyzer.CalibrateScore01(candidate.RawHeuristicScore, candidate.UsedUpscaledFallback);
        return SatelliteAnalyzer.Score01ToPercent(calibrated, 10, 96);
    }

    public static int ResolveNonAiConfidencePercent(ReconCandidate candidate)
    {
        if (candidate.NonAiConfidencePercent.HasValue)
        {
            return Math.Clamp(candidate.NonAiConfidencePercent.Value, 1, 99);
        }

        var rawPct = ResolveRawCvConfidencePercent(candidate);
        if (candidate.MlModelScore.HasValue)
        {
            return rawPct;
        }
        return candidate.ConfidencePercent > 0 ? Math.Clamp(candidate.ConfidencePercent, 1, 99) : rawPct;
    }

    public static ReconExportReportDocument BuildReportDocument(
        ReconScanExportRequest request,
        IReadOnlyDictionary<string, (string? CleanRel, string? FramedRel)> photoPaths)
    {
        var ts = (request.TimestampUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var r = request.Result;
        var opt = request.Options;

        var entries = new List<ReconExportCandidateEntry>(r.Candidates.Count);
        for (var i = 0; i < r.Candidates.Count; i++)
        {
            var c = r.Candidates[i];
            var displayIdx = c.Index > 0 ? c.Index : i + 1;
            photoPaths.TryGetValue(c.Id, out var paths);
            entries.Add(new ReconExportCandidateEntry
            {
                Id = c.Id,
                Index = displayIdx,
                Title = c.Title,
                Category = c.Category,
                IconId = c.IconId,
                NonAiConfidencePercent = ResolveNonAiConfidencePercent(c),
                RawCvConfidencePercent = ResolveRawCvConfidencePercent(c),
                RawHeuristicScore = Math.Round(c.RawHeuristicScore, 4),
                Lat = Math.Round(c.Lat, 6),
                Lon = Math.Round(c.Lon, 6),
                Bbox = new ReconExportBbox
                {
                    LatMin = Math.Round(c.LatMin, 6),
                    LatMax = Math.Round(c.LatMax, 6),
                    LonMin = Math.Round(c.LonMin, 6),
                    LonMax = Math.Round(c.LonMax, 6),
                },
                EstimatedAreaM2 = Math.Round(c.EstimatedAreaM2, 1),
                EstimatedWidthM = Math.Round(c.EstimatedWidthM, 1),
                EstimatedLengthM = Math.Round(c.EstimatedLengthM, 1),
                Signals = new ReconExportSignals
                {
                    Edges = Math.Round(c.SignalEdges, 3),
                    Rust = Math.Round(c.SignalRust, 3),
                    Overgrowth = Math.Round(c.SignalOvergrowth, 3),
                    Decay = Math.Round(c.SignalDecay, 3),
                },
                ReasonsCvOnly = FilterNonAiReasons(c.Reasons).ToList(),
                OsmNote = c.OsmNote,
                OsmBoosted = c.OsmBoosted,
                DualSourceVerified = c.DualSourceVerified,
                TemporalVerified = c.TemporalVerified,
                TemporalDeltaPercent = c.TemporalDeltaPercent,
                TemporalNote = c.TemporalNote,
                UsedUpscaledFallback = c.UsedUpscaledFallback,
                IsDismissed = c.IsDismissed,
                Crop = new ReconExportCropGeometry
                {
                    CropX = c.CropX,
                    CropY = c.CropY,
                    CropW = c.CropW,
                    CropH = c.CropH,
                    BoxRelX = Math.Round(c.BoxRelX, 4),
                    BoxRelY = Math.Round(c.BoxRelY, 4),
                    BoxRelW = Math.Round(c.BoxRelW, 4),
                    BoxRelH = Math.Round(c.BoxRelH, 4),
                },
                CleanPhotoPath = paths.CleanRel,
                FramedPhotoPath = paths.FramedRel,
            });
        }

        return new ReconExportReportDocument
        {
            ExportedAtUtc = ts.ToString("O", CultureInfo.InvariantCulture),
            SourceLabel = request.SourceLabel ?? string.Empty,
            ScanMetadata = new ReconExportScanMetadata
            {
                CenterLat = Math.Round(r.CenterLat, 6),
                CenterLon = Math.Round(r.CenterLon, 6),
                ScanZoom = r.ScanZoom,
                GridTilesSize = r.GridTilesSize,
                MosaicWidthPx = r.MosaicWidthPx,
                MosaicHeightPx = r.MosaicHeightPx,
                AnalyzedTilesCount = r.AnalyzedTilesCount,
                ElapsedMs = r.ElapsedMs,
                CoverageWidthM = Math.Round(r.CoverageWidthM, 1),
                CoverageHeightM = Math.Round(r.CoverageHeightM, 1),
                MaxCellScore = Math.Round(r.MaxCellScore, 4),
                SnowCoverageFrac = Math.Round(r.SnowCoverageFrac, 3),
                IsWinterScene = r.IsWinterScene,
                HeatmapCellsCount = r.HeatmapCells.Count,
                Profile = opt.Profile,
                SatelliteSource = opt.SatelliteSource,
                MinConfidenceThreshold = opt.MinConfidence,
                ExcludeKnownObjects = opt.ExcludeKnownObjects,
                KnownExclusionRadiusM = opt.KnownExclusionRadiusM,
                VerifyWithSecondarySource = opt.VerifyWithSecondarySource,
                PreferFreshImagery = opt.PreferFreshImagery,
            },
            Candidates = entries,
        };
    }

    public static string BuildMarkdownReport(ReconExportReportDocument doc)
    {
        var ic = CultureInfo.InvariantCulture;
        var m = doc.ScanMetadata;
        var sb = new StringBuilder();
        sb.AppendLine("# Отчёт сканирования ИСЗ (чистый CV без ИИ)");
        sb.AppendLine();
        sb.AppendLine($"- **Дата выгрузки (UTC):** `{doc.ExportedAtUtc}`");
        if (!string.IsNullOrWhiteSpace(doc.SourceLabel))
        {
            sb.AppendLine($"- **Режим / источник:** {doc.SourceLabel}");
        }
        sb.AppendLine(string.Create(ic, $"- **Центр сектора:** `{m.CenterLat:F6}, {m.CenterLon:F6}`"));
        sb.AppendLine(string.Create(ic, $"- **Параметры скана:** профиль `{m.Profile}`, спутник `{m.SatelliteSource}`, зум `Z{m.ScanZoom}`, сетка `{m.GridTilesSize}×{m.GridTilesSize}`, порог `{m.MinConfidenceThreshold}%`"));
        sb.AppendLine(string.Create(ic, $"- **Охват и мозаика:** ~`{m.CoverageWidthM:0}×{m.CoverageHeightM:0}` м ({m.MosaicWidthPx}×{m.MosaicHeightPx} пикс., тайлов: `{m.AnalyzedTilesCount}`, ячеек теплокарты: `{m.HeatmapCellsCount}`)"));
        sb.AppendLine(string.Create(ic, $"- **Снег / время:** `{Math.Round(m.SnowCoverageFrac * 100)}%` (зима: {(m.IsWinterScene ? "да" : "нет")}), макс. ячейка `{m.MaxCellScore:F3}`, время `{m.ElapsedMs}` мс"));
        sb.AppendLine(string.Create(ic, $"- **Всего кандидатов CV (без ИИ):** `{doc.Candidates.Count}`"));
        sb.AppendLine();

        if (doc.Candidates.Count == 0)
        {
            sb.AppendLine("_Кандидаты по текущему порогу CV не обнаружены._");
            return sb.ToString();
        }

        sb.AppendLine("## Сводная таблица кандидатов");
        sb.AppendLine();
        sb.AppendLine("| # | Класс / заголовок | Non-AI % | Raw CV % | Raw Score | Размер / м² | Контур | Ржавчина | Зарастание | Разруш. | Статус | Фото (чистое / рамка) |");
        sb.AppendLine("|---:|---|---:|---:|---:|---|---:|---:|---:|---:|---|---|");
        foreach (var c in doc.Candidates)
        {
            var status = c.IsDismissed ? "скрыт пользователем" : "активен";
            var cleanCell = !string.IsNullOrEmpty(c.CleanPhotoPath) ? $"[clean]({c.CleanPhotoPath})" : "—";
            var framedCell = !string.IsNullOrEmpty(c.FramedPhotoPath) ? $"[framed]({c.FramedPhotoPath})" : "—";
            sb.AppendLine(string.Create(
                ic,
                $"| {c.Index} | {EscapePipe(c.Title)} (`{c.Category}`) | {c.NonAiConfidencePercent}% | {c.RawCvConfidencePercent}% | {c.RawHeuristicScore:F3} | ~{c.EstimatedAreaM2:0} м² ({c.EstimatedWidthM:0}×{c.EstimatedLengthM:0}) | {c.Signals.Edges:F2} | {c.Signals.Rust:F2} | {c.Signals.Overgrowth:F2} | {c.Signals.Decay:F2} | {status} | {cleanCell} / {framedCell} |"));
        }

        sb.AppendLine();
        sb.AppendLine("## Детальный разбор по целям (для разметки и тюнинга CV)");
        sb.AppendLine();

        foreach (var c in doc.Candidates)
        {
            sb.AppendLine(string.Create(ic, $"### #{c.Index} — {c.Title} (`{c.Id}`)"));
            sb.AppendLine();
            sb.AppendLine(string.Create(ic, $"- **Координаты:** `{c.Lat:F6}, {c.Lon:F6}` (bbox: `{c.Bbox.LatMin:F6}..{c.Bbox.LatMax:F6}`, `{c.Bbox.LonMin:F6}..{c.Bbox.LonMax:F6}`)"));
            sb.AppendLine(string.Create(ic, $"- **Оценка CV (без ИИ):** Non-AI `{c.NonAiConfidencePercent}%` · Raw CV `{c.RawCvConfidencePercent}%` · `rawHeuristicScore = {c.RawHeuristicScore:F4}`"));
            sb.AppendLine(string.Create(ic, $"- **Сигналы:** `edges={c.Signals.Edges:F3}`, `rust={c.Signals.Rust:F3}`, `overgrowth={c.Signals.Overgrowth:F3}`, `decay={c.Signals.Decay:F3}`"));
            sb.AppendLine(string.Create(ic, $"- **Геометрия:** ~`{c.EstimatedAreaM2:0}` м² (`{c.EstimatedWidthM:0}×{c.EstimatedLengthM:0}` м), кроп `{c.Crop.CropW}×{c.Crop.CropH}` @ `({c.Crop.CropX},{c.Crop.CropY})`, upscale fallback: {(c.UsedUpscaledFallback ? "да" : "нет")}"));
            sb.AppendLine($"- **Причины срабатывания (CV):** {(c.ReasonsCvOnly.Count > 0 ? string.Join("; ", c.ReasonsCvOnly) : "—")}");
            if (!string.IsNullOrWhiteSpace(c.OsmNote))
            {
                sb.AppendLine($"- **OSM-проверка:** {c.OsmNote}");
            }
            if (!string.IsNullOrWhiteSpace(c.TemporalNote))
            {
                sb.AppendLine(string.Create(ic, $"- **Временная / 2-ИСЗ сверка:** {c.TemporalNote} (delta `{c.TemporalDeltaPercent:+0;-0;0}%`)"));
            }
            if (c.IsDismissed)
            {
                sb.AppendLine("- **Отметка оператора:** объект скрыт вручную (`IsDismissed = true`).");
            }
            sb.AppendLine("- **Разметка для правки эвристики:** `[ ] Верно (заброшка)   [ ] Ложное (жилой дом / лес / пашня / ТЦ / тень / другое: __________)`");
            sb.AppendLine();

            if (!string.IsNullOrEmpty(c.CleanPhotoPath) || !string.IsNullOrEmpty(c.FramedPhotoPath))
            {
                sb.AppendLine("| Исходный снимок (без рамки) | Кроп со сканерной рамкой |");
                sb.AppendLine("|---|---|");
                var leftImg = !string.IsNullOrEmpty(c.CleanPhotoPath) ? $"![clean #{c.Index}]({c.CleanPhotoPath})" : "_нет фото_";
                var rightImg = !string.IsNullOrEmpty(c.FramedPhotoPath) ? $"![framed #{c.Index}]({c.FramedPhotoPath})" : "_нет фото_";
                sb.AppendLine($"| {leftImg} | {rightImg} |");
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    public static ReconScanExportSummary ExportBundleToDirectory(string parentDirectory, ReconScanExportRequest request)
    {
        if (string.IsNullOrWhiteSpace(parentDirectory))
            throw new ArgumentException("Target directory is required.", nameof(parentDirectory));

        var ts = (request.TimestampUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var baseFolder = BuildExportFolderName(request.Options, ts);
        var exportDir = Path.Combine(parentDirectory, baseFolder);
        var suffix = 2;
        while (Directory.Exists(exportDir))
        {
            exportDir = Path.Combine(parentDirectory, $"{baseFolder}_{suffix++}");
        }

        var photosDir = Path.Combine(exportDir, "photos");
        Directory.CreateDirectory(photosDir);

        var photosById = new Dictionary<string, ReconScanExportPhotoInput>(StringComparer.Ordinal);
        foreach (var p in request.Photos)
        {
            if (!string.IsNullOrEmpty(p.CandidateId))
                photosById[p.CandidateId] = p;
        }

        var relPaths = new Dictionary<string, (string? CleanRel, string? FramedRel)>(StringComparer.Ordinal);
        var cleanCount = 0;
        var framedCount = 0;

        for (var i = 0; i < request.Result.Candidates.Count; i++)
        {
            var cand = request.Result.Candidates[i];
            var displayIdx = cand.Index > 0 ? cand.Index : i + 1;
            var catSlug = SanitizeSlug(string.IsNullOrWhiteSpace(cand.Category) ? "site" : cand.Category);
            string? cleanRel = null;
            string? framedRel = null;

            if (photosById.TryGetValue(cand.Id, out var photo))
            {
                if (photo.CleanPngBytes is { Length: > 0 })
                {
                    var name = $"{displayIdx:00}_{catSlug}_clean.png";
                    File.WriteAllBytes(Path.Combine(photosDir, name), photo.CleanPngBytes);
                    cleanRel = $"photos/{name}";
                    cleanCount++;
                }

                if (photo.FramedPngBytes is { Length: > 0 })
                {
                    var name = $"{displayIdx:00}_{catSlug}_framed.png";
                    File.WriteAllBytes(Path.Combine(photosDir, name), photo.FramedPngBytes);
                    framedRel = $"photos/{name}";
                    framedCount++;
                }
            }

            relPaths[cand.Id] = (cleanRel, framedRel);
        }

        var doc = BuildReportDocument(request, relPaths);
        var jsonPath = Path.Combine(exportDir, "report.json");
        var mdPath = Path.Combine(exportDir, "REPORT.md");

        File.WriteAllText(jsonPath, JsonSerializer.Serialize(doc, PrettyJson), new UTF8Encoding(false));
        File.WriteAllText(mdPath, BuildMarkdownReport(doc), new UTF8Encoding(false));

        return new ReconScanExportSummary(
            exportDir,
            jsonPath,
            mdPath,
            photosDir,
            doc.Candidates.Count,
            cleanCount,
            framedCount);
    }

    private static string SanitizeSlug(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsAsciiLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (ch is '-' or '_') sb.Append(ch);
        }
        return sb.Length > 0 ? sb.ToString() : "item";
    }

    private static string EscapePipe(string text) => text.Replace('|', '/').Replace('\r', ' ').Replace('\n', ' ').Trim();
}
