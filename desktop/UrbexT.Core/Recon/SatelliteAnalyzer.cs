using System.Buffers;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Geo;
using UrbexT.Core.Models;

namespace UrbexT.Core.Recon;

public sealed record ReconTilePatch(
    int TileX,
    int TileY,
    int Width,
    int Height,
    byte[] BgraPixels,
    bool IsUpscaled = false);

public readonly record struct SubZoneChunk(
    int ChunkIndex,
    int TotalChunks,
    int OffsetCol,
    int OffsetRow,
    int MinTileX,
    int MinTileY,
    int Cols,
    int Rows);

public sealed record WaybackReleaseInfo(
    int ReleaseNum,
    string ReleaseDateLabel,
    string ItemUrlTemplate,
    long ReleaseEpochMs);

public sealed record ScannedZoneRecord(
    double LatMin,
    double LatMax,
    double LonMin,
    double LonMax,
    int ScanZoom,
    int GridSize,
    int CandidatesCount,
    DateTime TimestampUtc);

public sealed class ReconScanOptions
{
    public string Profile { get; set; } = "all"; // all | industrial | overgrown_ruins | forest_bunker
    public string SatelliteSource { get; set; } = "google"; // google | arcgis
    public bool PreferFreshImagery { get; set; } = true;
    public bool VerifyWithSecondarySource { get; set; } = true;
    public int ScanZoom { get; set; } = 18; // 16 | 17 | 18 (18 = max satellite resolution)
    public int GridTilesSize { get; set; } = 15; // 5..360 Z18-equivalent grid tiles (~0.4..30 km)
    public int MinConfidence { get; set; } = 60; // 40..88
    public bool ExcludeKnownObjects { get; set; } = true;
    public double KnownExclusionRadiusM { get; set; } = 75.0;
}

public sealed class ReconHeatCell
{
    public int GridX { get; set; }
    public int GridY { get; set; }
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double LatMin { get; set; }
    public double LatMax { get; set; }
    public double LonMin { get; set; }
    public double LonMax { get; set; }
    public double Score { get; set; }
    public double StructuralScore { get; set; }
    public double RustScore { get; set; }
    public double OvergrowthScore { get; set; }
    public double DecayScore { get; set; }
}

public sealed class ReconCandidate
{
    public string Id { get; set; } = string.Empty;
    public int Index { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Category { get; set; } = "ruins";
    public string IconId { get; set; } = "ruins";
    public int ConfidencePercent { get; set; }
    public int? NonAiConfidencePercent { get; set; }
    public double RawHeuristicScore { get; set; }
    public double? MlModelScore { get; set; }
    public double Lat { get; set; }
    public double Lon { get; set; }
    public double LatMin { get; set; }
    public double LatMax { get; set; }
    public double LonMin { get; set; }
    public double LonMax { get; set; }
    public double EstimatedAreaM2 { get; set; }
    public double EstimatedWidthM { get; set; }
    public double EstimatedLengthM { get; set; }
    public double SignalEdges { get; set; }
    public double SignalRust { get; set; }
    public double SignalOvergrowth { get; set; }
    public double SignalDecay { get; set; }
    public List<string> Reasons { get; set; } = new();
    public string? OsmNote { get; set; }
    public bool OsmBoosted { get; set; }
    public int CropX { get; set; }
    public int CropY { get; set; }
    public int CropW { get; set; }
    public int CropH { get; set; }
    public double BoxRelX { get; set; } = 0.16;
    public double BoxRelY { get; set; } = 0.16;
    public double BoxRelW { get; set; } = 0.68;
    public double BoxRelH { get; set; } = 0.68;
    public bool DualSourceVerified { get; set; }
    public bool TemporalVerified { get; set; }
    public int TemporalDeltaPercent { get; set; }
    public string? TemporalNote { get; set; }
    public bool UsedUpscaledFallback { get; set; }
    public List<GeoPoint> Polygon { get; set; } = new();
    public bool IsDismissed { get; set; }
}

public sealed class SatelliteScanResult
{
    public double CenterLat { get; set; }
    public double CenterLon { get; set; }
    public int ScanZoom { get; set; }
    public int GridTilesSize { get; set; }
    public int MosaicWidthPx { get; set; }
    public int MosaicHeightPx { get; set; }
    public int AnalyzedTilesCount { get; set; }
    public long ElapsedMs { get; set; }
    public double CoverageWidthM { get; set; }
    public double CoverageHeightM { get; set; }
    public double MaxCellScore { get; set; }
    public double SnowCoverageFrac { get; set; }
    public bool IsWinterScene => SnowCoverageFrac >= 0.28;
    public List<ReconHeatCell> HeatmapCells { get; set; } = new();
    public List<ReconCandidate> Candidates { get; set; } = new();
}

public sealed record OsmFeatureHint(
    string Name,
    double Lat,
    double Lon,
    bool IsAbandonedOrRuins,
    bool IsActiveCivicOrResidential,
    string TagSummary,
    bool IsNonAbandonedLanduse = false,
    bool IsDenseUrbanCivic = false,
    bool IsActiveInfrastructure = false);

public static class SatelliteAnalyzer
{
    public const int CellSizePx = 16;
    public const int MaxHeatmapCells = 4200;

    public static List<ReconHeatCell> CompactHeatmapCells(
        IReadOnlyList<ReconHeatCell> cells,
        int maxCells = MaxHeatmapCells)
    {
        if (cells.Count <= maxCells) return cells is List<ReconHeatCell> l ? l : cells.ToList();
        return cells
            .OrderByDescending(c => c.Score)
            .Take(Math.Max(1, maxCells))
            .ToList();
    }

    public static readonly IReadOnlyList<(string Id, string Label)> Profiles =
    [
        ("all", "Комплексный (все признаки)"),
        ("industrial", "Промзоны, цеха и ангары"),
        ("overgrown_ruins", "Заросшие руины и лагеря"),
        ("forest_bunker", "Объекты и ВЧ в лесу"),
    ];

    public static readonly IReadOnlyList<(string Id, string Label)> SatelliteSources =
    [
        ("google", "Google ИСЗ (актуальные)"),
        ("arcgis", "ArcGIS World Imagery"),
    ];

    public static string BuildSatelliteTileUrl(string? sourceId, int z, int x, int y)
    {
        var maxTile = 1 << Math.Clamp(z, 1, 20);
        var wrappedX = ((x % maxTile) + maxTile) % maxTile;
        var sub = ((wrappedX + y) & 3);
        return string.Equals(sourceId, "arcgis", StringComparison.OrdinalIgnoreCase)
            ? $"https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{wrappedX}"
            : $"https://mt{sub}.google.com/vt/lyrs=s&hl=ru&x={wrappedX}&y={y}&z={z}";
    }

    public const int MinGridTilesSize = 5;
    public const int MaxGridTilesSize = 360;
    public const int SubZoneChunkTiles = 10;
    public const int SubZoneStrideTiles = 8; // 2-tile (512 px) overlap prevents splitting objects on chunk edges

    public static int ClampGridTilesSize(int gridTilesSize) =>
        Math.Clamp(gridTilesSize, MinGridTilesSize, MaxGridTilesSize);

    public static int SliderPosToGridSize(double sliderPos0To100)
    {
        var t = Math.Clamp(sliderPos0To100 / 100.0, 0.0, 1.0);
        var val = MinGridTilesSize + (MaxGridTilesSize - MinGridTilesSize) * (0.30 * t + 0.70 * Math.Pow(t, 2.5));
        return Math.Clamp((int)Math.Round(val), MinGridTilesSize, MaxGridTilesSize);
    }

    public static int GridSizeToSliderPos(int gridTilesSize)
    {
        var target = ClampGridTilesSize(gridTilesSize);
        var bestPos = 0;
        var bestDiff = int.MaxValue;
        for (var p = 0; p <= 100; p++)
        {
            var diff = Math.Abs(SliderPosToGridSize(p) - target);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestPos = p;
                if (diff == 0) break;
            }
        }
        return bestPos;
    }

    public static int GetEffectiveGridTilesAtZoom(int z18EquivalentTiles, int scanZoom)
    {
        var z18 = ClampGridTilesSize(z18EquivalentTiles);
        var z = Math.Clamp(scanZoom, 15, 18);
        var divisor = 1 << (18 - z);
        return Math.Max(3, (int)Math.Round((double)z18 / divisor));
    }

    public static bool IsMacroSectorGrid(int gridTilesSize) => gridTilesSize >= 48;

    public static (int OverviewZoom, int MacroTilesSide) GetMacroOverviewConfig(int gridTilesSize)
    {
        var clamped = Math.Clamp(gridTilesSize, 48, 400);
        var side = Math.Clamp((int)Math.Round(clamped / 8.0), 6, 50);
        return (15, side);
    }

    public static List<SubZoneChunk> BuildSubZoneChunks(
        int minTileX,
        int minTileY,
        int gridCols,
        int gridRows,
        int chunkTiles = SubZoneChunkTiles,
        int strideTiles = SubZoneStrideTiles)
    {
        gridCols = Math.Max(1, gridCols);
        gridRows = Math.Max(1, gridRows);
        chunkTiles = Math.Clamp(chunkTiles, 4, 14);
        strideTiles = Math.Clamp(strideTiles, 2, chunkTiles);

        if (gridCols <= chunkTiles + 2 && gridRows <= chunkTiles + 2)
        {
            return [new SubZoneChunk(0, 1, 0, 0, minTileX, minTileY, gridCols, gridRows)];
        }

        static List<(int Offset, int Span)> BuildAxisSlices(int total, int win, int stride)
        {
            if (total <= win + 2) return [(0, total)];
            var slices = new List<(int, int)>();
            var pos = 0;
            while (true)
            {
                if (pos + win >= total)
                {
                    var snapped = Math.Max(0, total - win);
                    if (slices.Count == 0 || slices[^1].Item1 != snapped)
                    {
                        slices.Add((snapped, Math.Min(win, total - snapped)));
                    }
                    break;
                }
                slices.Add((pos, win));
                pos += stride;
            }
            return slices;
        }

        var colSlices = BuildAxisSlices(gridCols, chunkTiles, strideTiles);
        var rowSlices = BuildAxisSlices(gridRows, chunkTiles, strideTiles);
        var totalChunks = colSlices.Count * rowSlices.Count;
        var result = new List<SubZoneChunk>(totalChunks);
        var idx = 0;

        foreach (var (cy, cRows) in rowSlices)
        {
            foreach (var (cx, cCols) in colSlices)
            {
                result.Add(new SubZoneChunk(
                    idx++,
                    totalChunks,
                    cx,
                    cy,
                    minTileX + cx,
                    minTileY + cy,
                    cCols,
                    cRows));
            }
        }
        return result;
    }

    public static List<ReconCandidate> DeduplicateAndRankCandidates(
        IEnumerable<ReconCandidate> rawCandidates,
        int zoom,
        int maxCandidates)
    {
        var dedupDistM = zoom <= 15 ? 90.0 : 48.0;
        var deduped = new List<ReconCandidate>(Math.Min(256, maxCandidates));
        foreach (var cand in rawCandidates
                     .OrderByDescending(c => c.ConfidencePercent)
                     .ThenByDescending(c => c.EstimatedAreaM2))
        {
            var overlaps = deduped.Any(prev =>
                GeoMath.HaversineDistanceM(prev.Lat, prev.Lon, cand.Lat, cand.Lon) < dedupDistM);
            if (!overlaps)
            {
                deduped.Add(cand);
                if (deduped.Count >= maxCandidates) break;
            }
        }
        for (var i = 0; i < deduped.Count; i++)
        {
            deduped[i].Index = i + 1;
        }
        return deduped;
    }

    public static (int minTx, int maxTx, int minTy, int maxTy) GetTargetZ18Window(ReconCandidate roi, int padTiles = 1)
    {
        var txMin = (int)Math.Floor(GeoMath.LonToTileX(roi.LonMin, 18)) - padTiles;
        var txMax = (int)Math.Floor(GeoMath.LonToTileX(roi.LonMax, 18)) + padTiles;
        var tyMin = (int)Math.Floor(GeoMath.LatToTileY(roi.LatMax, 18)) - padTiles;
        var tyMax = (int)Math.Floor(GeoMath.LatToTileY(roi.LatMin, 18)) + padTiles;

        const int maxZ18 = (1 << 18) - 1;
        tyMin = Math.Clamp(tyMin, 0, maxZ18);
        tyMax = Math.Clamp(tyMax, tyMin, maxZ18);

        // Keep per-ROI Z18 verification window bounded to at most 5x5 Z18 tiles (~425x425 m)
        if (txMax - txMin + 1 > 5)
        {
            var cx = (int)Math.Floor(GeoMath.LonToTileX(roi.Lon, 18));
            txMin = cx - 2;
            txMax = cx + 2;
        }
        if (tyMax - tyMin + 1 > 5)
        {
            var cy = (int)Math.Floor(GeoMath.LatToTileY(roi.Lat, 18));
            tyMin = Math.Clamp(cy - 2, 0, maxZ18);
            tyMax = Math.Clamp(cy + 2, tyMin, maxZ18);
        }

        return (txMin, txMax, tyMin, tyMax);
    }

    public static (byte[] Bgra, int Width, int Height)? ExtractTilePatchCrop(
        IReadOnlyDictionary<(int tx, int ty), byte[]> tileBgraByCoord,
        int minTileX,
        int minTileY,
        int gridCols,
        int gridRows,
        int cropX,
        int cropY,
        int cropW,
        int cropH)
    {
        if (cropW <= 0 || cropH <= 0) return null;
        const int tilePx = 256;
        var outBuf = new byte[cropW * cropH * 4];
        var copiedAny = false;

        var txStart = Math.Max(0, cropX / tilePx);
        var txEnd = Math.Min(gridCols - 1, (cropX + cropW - 1) / tilePx);
        var tyStart = Math.Max(0, cropY / tilePx);
        var tyEnd = Math.Min(gridRows - 1, (cropY + cropH - 1) / tilePx);

        for (var ty = tyStart; ty <= tyEnd; ty++)
        {
            for (var tx = txStart; tx <= txEnd; tx++)
            {
                if (!tileBgraByCoord.TryGetValue((minTileX + tx, minTileY + ty), out var tileBgra) ||
                    tileBgra.Length < tilePx * tilePx * 4)
                    continue;

                copiedAny = true;
                var tilePxX0 = tx * tilePx;
                var tilePxY0 = ty * tilePx;
                var x0 = Math.Max(cropX, tilePxX0);
                var x1 = Math.Min(cropX + cropW, tilePxX0 + tilePx);
                var y0 = Math.Max(cropY, tilePxY0);
                var y1 = Math.Min(cropY + cropH, tilePxY0 + tilePx);
                var copyW = x1 - x0;
                if (copyW <= 0) continue;

                for (var py = y0; py < y1; py++)
                {
                    var srcIdx = ((py - tilePxY0) * tilePx + (x0 - tilePxX0)) * 4;
                    var dstIdx = ((py - cropY) * cropW + (x0 - cropX)) * 4;
                    Buffer.BlockCopy(tileBgra, srcIdx, outBuf, dstIdx, copyW * 4);
                }
            }
        }

        return copiedAny ? (outBuf, cropW, cropH) : null;
    }

    private sealed class CellMetrics
    {
        public int Gx;
        public int Gy;
        public double EdgeDensity;
        public double RectilinearRatio;
        public double CornerBalance;
        public double RustFrac;
        public double ConcreteFrac;
        public double BrightConcreteFrac;
        public double WarmConcreteFrac;
        public double HiConcreteFrac;
        public double MineralFrac;
        public double VegFrac;
        public double SnowFrac;
        public double DarkVoidFrac;
        public double BrightFrac;
        public double VividFrac;
        public double WaterFrac;
        public double WhiteLineFrac;
        public double SmoothFlatFrac;
        public double DecayScore;
        public double SubBlockCollapse;
        public double HoleScore;
        public double HoleAsymmetry;
        public double Str8Frac;
        public double OffAxisRatio;
        public double OvergrowthInterleave;
        public double UniformRoofPenalty;
        public double CanopyContrast;
        public double SurroundVeg;
        public double SurroundWater;
        public double SurroundVivid;
        public double SurroundWhiteLine;
        public double SurroundVivid3;
        public double SurroundWhiteLine3;
        public double StdDev;
        public bool UniformRoof;
        public bool IsUpscaled;
        public double RawScore;
        public double SmoothedScore;
    }

    public static SatelliteScanResult AnalyzeTileMosaic(
        IReadOnlyList<ReconTilePatch> tiles,
        int minTileX,
        int minTileY,
        int gridTilesSize,
        int zoom,
        ReconScanOptions options,
        IReadOnlyList<UrbexObject>? existingObjects = null)
    {
        return AnalyzeTileMosaicRect(
            tiles, minTileX, minTileY, gridTilesSize, gridTilesSize, zoom, options, existingObjects);
    }

    public static SatelliteScanResult AnalyzeTileMosaicRect(
        IReadOnlyList<ReconTilePatch> tiles,
        int minTileX,
        int minTileY,
        int gridCols,
        int gridRows,
        int zoom,
        ReconScanOptions options,
        IReadOnlyList<UrbexObject>? existingObjects = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        const int tilePx = 256;
        gridCols = Math.Max(1, gridCols);
        gridRows = Math.Max(1, gridRows);
        var mosaicW = gridCols * tilePx;
        var mosaicH = gridRows * tilePx;
        var mosaicByteLenLong = (long)mosaicW * mosaicH * 4L;
        if (mosaicByteLenLong <= 0 || mosaicByteLenLong > 256L * 1024L * 1024L)
        {
            throw new ArgumentOutOfRangeException(nameof(gridCols), "Tile mosaic dimensions exceed safe buffer limit.");
        }

        var mosaicByteLen = (int)mosaicByteLenLong;
        var mosaic = ArrayPool<byte>.Shared.Rent(mosaicByteLen);
        Array.Clear(mosaic, 0, mosaicByteLen);
        var upscaledTileMask = new bool[gridCols * gridRows];
        try
        {
            var validTiles = 0;

            foreach (var tile in tiles)
            {
                var offsetTileX = tile.TileX - minTileX;
                var offsetTileY = tile.TileY - minTileY;
                if (offsetTileX < 0 || offsetTileX >= gridCols || offsetTileY < 0 || offsetTileY >= gridRows)
                    continue;
                if (tile.Width != tilePx || tile.Height != tilePx || tile.BgraPixels.Length < tilePx * tilePx * 4)
                    continue;

                validTiles++;
                if (tile.IsUpscaled)
                {
                    upscaledTileMask[offsetTileY * gridCols + offsetTileX] = true;
                }
                var dstX0 = offsetTileX * tilePx;
                var dstY0 = offsetTileY * tilePx;
                for (var row = 0; row < tilePx; row++)
                {
                    var srcIdx = row * tilePx * 4;
                    var dstIdx = ((dstY0 + row) * mosaicW + dstX0) * 4;
                    Buffer.BlockCopy(tile.BgraPixels, srcIdx, mosaic, dstIdx, tilePx * 4);
                }
            }

            double PxToLat(double py) => GeoMath.TileYToLat(minTileY + py / tilePx, zoom);
            double PxToLon(double px) => GeoMath.TileXToLon(minTileX + px / tilePx, zoom);

            var centerLat = PxToLat(mosaicH / 2.0);
            var centerLon = PxToLon(mosaicW / 2.0);
            var res = AnalyzeMosaicBuffer(
                mosaic, mosaicW, mosaicH,
                PxToLat, PxToLon,
                centerLat, centerLon, zoom, Math.Max(gridCols, gridRows), validTiles,
                options, existingObjects, upscaledTileMask, gridCols, gridRows);
            sw.Stop();
            res.ElapsedMs = sw.ElapsedMilliseconds;
            return res;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(mosaic);
        }
    }

    public static SatelliteScanResult AnalyzeLargeTileGrid(
        IReadOnlyDictionary<(int tx, int ty), byte[]> tileBgraByCoord,
        int minTileX,
        int minTileY,
        int gridCols,
        int gridRows,
        int zoom,
        ReconScanOptions options,
        IReadOnlyList<UrbexObject>? existingObjects = null,
        int maxCandidates = 65,
        IReadOnlyDictionary<(int tx, int ty), bool>? upscaledTileFlags = null,
        Action<int, int, int, int, int, int>? onChunkProgress = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        const int tilePx = 256;
        const int chunkTiles = 10;
        const int strideTiles = 8; // 2-tile overlap prevents splitting structures on chunk boundaries

        var chunks = BuildSubZoneChunks(minTileX, minTileY, gridCols, gridRows, chunkTiles, strideTiles);
        if (chunks.Count == 1 && gridCols <= 12 && gridRows <= 12)
        {
            onChunkProgress?.Invoke(minTileX, minTileY, gridCols, gridRows, 1, 1);
            var directPatches = new List<ReconTilePatch>(tileBgraByCoord.Count);
            foreach (var kv in tileBgraByCoord)
            {
                var isUp = upscaledTileFlags is not null && upscaledTileFlags.TryGetValue(kv.Key, out var u) && u;
                directPatches.Add(new ReconTilePatch(kv.Key.tx, kv.Key.ty, tilePx, tilePx, kv.Value, isUp));
            }
            var directRes = AnalyzeTileMosaicRect(
                directPatches, minTileX, minTileY, gridCols, gridRows, zoom, options, existingObjects);
            directRes.Candidates = directRes.Candidates.Take(maxCandidates).ToList();
            for (var i = 0; i < directRes.Candidates.Count; i++) directRes.Candidates[i].Index = i + 1;
            return directRes;
        }

        var allHeat = new List<ReconHeatCell>(Math.Min(25000, tileBgraByCoord.Count * 12));
        var rawCandidates = new List<ReconCandidate>();
        var seenHeatKeys = new HashSet<(int tx, int ty, int gx, int gy)>();
        var maxCellScore = 0.0;
        var snowSumWeighted = 0.0;
        var snowChunksWeight = 0;

        foreach (var ch in chunks)
        {
            onChunkProgress?.Invoke(ch.MinTileX, ch.MinTileY, ch.Cols, ch.Rows, ch.ChunkIndex + 1, ch.TotalChunks);

            var chunkPatches = new List<ReconTilePatch>(ch.Cols * ch.Rows);
            for (var ry = 0; ry < ch.Rows; ry++)
            {
                for (var rx = 0; rx < ch.Cols; rx++)
                {
                    var key = (ch.MinTileX + rx, ch.MinTileY + ry);
                    if (tileBgraByCoord.TryGetValue(key, out var bgra) && bgra.Length >= tilePx * tilePx * 4)
                    {
                        var isUp = upscaledTileFlags is not null && upscaledTileFlags.TryGetValue(key, out var u) && u;
                        chunkPatches.Add(new ReconTilePatch(key.Item1, key.Item2, tilePx, tilePx, bgra, isUp));
                    }
                }
            }

            if (chunkPatches.Count == 0) continue;

            var chunkRes = AnalyzeTileMosaicRect(
                chunkPatches, ch.MinTileX, ch.MinTileY, ch.Cols, ch.Rows, zoom, options, existingObjects);

            if (chunkRes.MaxCellScore > maxCellScore) maxCellScore = chunkRes.MaxCellScore;
            snowSumWeighted += chunkRes.SnowCoverageFrac * chunkPatches.Count;
            snowChunksWeight += chunkPatches.Count;

            foreach (var hc in chunkRes.HeatmapCells)
            {
                if (hc.Score < 0.26) continue;
                var gxTile = hc.GridX / (tilePx / CellSizePx);
                var gyTile = hc.GridY / (tilePx / CellSizePx);
                var localGx = hc.GridX % (tilePx / CellSizePx);
                var localGy = hc.GridY % (tilePx / CellSizePx);
                var hKey = (ch.MinTileX + gxTile, ch.MinTileY + gyTile, localGx, localGy);
                if (seenHeatKeys.Add(hKey))
                {
                    allHeat.Add(hc);
                }
            }

            foreach (var cand in chunkRes.Candidates)
            {
                // Translate chunk-local CropX/CropY into full-grid pixel coordinates
                cand.CropX += ch.OffsetCol * tilePx;
                cand.CropY += ch.OffsetRow * tilePx;
                rawCandidates.Add(cand);
            }
        }

        // Non-maximum suppression across chunks
        var sorted = DeduplicateAndRankCandidates(rawCandidates, zoom, maxCandidates);

        var compactHeat = CompactHeatmapCells(allHeat, MaxHeatmapCells);

        var topLeftLat = GeoMath.TileYToLat(minTileY, zoom);
        var topLeftLon = GeoMath.TileXToLon(minTileX, zoom);
        var botRightLat = GeoMath.TileYToLat(minTileY + gridRows, zoom);
        var botRightLon = GeoMath.TileXToLon(minTileX + gridCols, zoom);
        var centerLat = GeoMath.TileYToLat(minTileY + gridRows / 2.0, zoom);
        var centerLon = GeoMath.TileXToLon(minTileX + gridCols / 2.0, zoom);

        sw.Stop();
        return new SatelliteScanResult
        {
            CenterLat = Math.Round(centerLat, 6),
            CenterLon = Math.Round(centerLon, 6),
            ScanZoom = zoom,
            GridTilesSize = Math.Max(gridCols, gridRows),
            MosaicWidthPx = gridCols * tilePx,
            MosaicHeightPx = gridRows * tilePx,
            AnalyzedTilesCount = tileBgraByCoord.Count,
            ElapsedMs = sw.ElapsedMilliseconds,
            CoverageWidthM = Math.Round(GeoMath.HaversineDistanceM(centerLat, topLeftLon, centerLat, botRightLon)),
            CoverageHeightM = Math.Round(GeoMath.HaversineDistanceM(topLeftLat, centerLon, botRightLat, centerLon)),
            MaxCellScore = maxCellScore,
            SnowCoverageFrac = snowChunksWeight > 0 ? Math.Round(snowSumWeighted / snowChunksWeight, 3) : 0.0,
            HeatmapCells = compactHeat,
            Candidates = sorted,
        };
    }

    public static SatelliteScanResult AnalyzeStandaloneImage(
        int width,
        int height,
        byte[] bgraPixels,
        double anchorLat,
        double anchorLon,
        double metersPerPixel,
        ReconScanOptions options,
        IReadOnlyList<UrbexObject>? existingObjects = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var mpp = Math.Clamp(metersPerPixel, 0.25, 12.0);
        const double metersPerDegLat = 111_320.0;
        var metersPerDegLon = 111_320.0 * Math.Max(0.1, Math.Cos(anchorLat * Math.PI / 180.0));

        double PxToLat(double py) => Math.Clamp(anchorLat + ((height / 2.0) - py) * mpp / metersPerDegLat, -85.0, 85.0);
        double PxToLon(double px) => Math.Clamp(anchorLon + (px - (width / 2.0)) * mpp / metersPerDegLon, -179.999999, 179.999999);

        var res = AnalyzeMosaicBuffer(
            bgraPixels, width, height,
            PxToLat, PxToLon,
            anchorLat, anchorLon, options.ScanZoom, 1, 1,
            options, existingObjects, null, 1, 1);
        sw.Stop();
        res.ElapsedMs = sw.ElapsedMilliseconds;
        return res;
    }

    private static SatelliteScanResult AnalyzeMosaicBuffer(
        byte[] bgra,
        int width,
        int height,
        Func<double, double> pxToLat,
        Func<double, double> pxToLon,
        double centerLat,
        double centerLon,
        int zoom,
        int gridTilesSize,
        int analyzedTiles,
        ReconScanOptions options,
        IReadOnlyList<UrbexObject>? existingObjects,
        bool[]? upscaledTileMask,
        int gridCols,
        int gridRows)
    {
        var cols = Math.Max(1, width / CellSizePx);
        var rows = Math.Max(1, height / CellSizePx);
        var grid = new CellMetrics[cols, rows];
        var isCoarseZoom = zoom <= 15;
        var isFineZoom = zoom >= 17;
        var isUltraFineZoom = zoom >= 18;

        // 1. Scene radiometric calibration (P5..P95 luminance stretch) + pixel material classes:
        //    0 = neutral / bare soil / structural void
        //    1 = vegetation / foliage canopy shadow (never triggers roof perforation/decay)
        //    2 = vivid modern synthetic paint (bright blue/cyan/modern red/greenhouse tint)
        //    3 = mineral / man-made roof & wall surface (concrete, weathered slate, true oxidized rust)
        //    4 = water / wet glint / pond (never mimics dark roof bay void)
        //    5 = snow / frost / ice glare (suppresses winter roofs & false bright perforation)
        var pxTotal = width * height;
        var lum = ArrayPool<float>.Shared.Rent(pxTotal);
        var pClass = ArrayPool<byte>.Shared.Rent(pxTotal);
        var pSubFlags = ArrayPool<byte>.Shared.Rent(pxTotal);
        Array.Clear(pClass, 0, pxTotal);
        Array.Clear(pSubFlags, 0, pxTotal);
        try
        {
        var hist = new int[256];
        var histCount = 0;
        var strideSample = pxTotal > 200_000 ? 4 : 2;
        for (var i = 0; i < pxTotal; i += strideSample)
        {
            var bi = i * 4;
            var lRaw = (int)Math.Clamp(Math.Round(0.114f * bgra[bi] + 0.587f * bgra[bi + 1] + 0.299f * bgra[bi + 2]), 0, 255);
            hist[lRaw]++;
            histCount++;
        }
        int p2 = 12, p98 = 235;
        if (histCount > 32)
        {
            int target2 = (int)(histCount * 0.02);
            int target98 = (int)(histCount * 0.98);
            int acc = 0;
            bool got2 = false;
            for (var k = 0; k < 256; k++)
            {
                acc += hist[k];
                if (!got2 && acc >= target2) { p2 = k; got2 = true; }
                if (acc >= target98) { p98 = k; break; }
            }
        }
        var span2_98 = p98 - p2;
        // Apply bounded lift only when highlights are genuinely compressed (dim exposure) or haze-lifted,
        // preventing noise amplification on normal daylight tiles dominated by uniform forest.
        var applyStretch = span2_98 >= 30 && (p98 < 140 || (p2 > 48 && p98 < 220));
        var stretchGain = Math.Clamp(195f / Math.Max(45f, span2_98), 1.0f, 1.85f);
        var stretchTargetLow = Math.Max(14f, p2 * 0.45f);
        var snowPixelCount = 0L;

        for (var i = 0; i < pxTotal; i++)
        {
            var bi = i * 4;
            int b = bgra[bi];
            int g = bgra[bi + 1];
            int r = bgra[bi + 2];
            var lRaw = 0.114f * b + 0.587f * g + 0.299f * r;
            var l = applyStretch
                ? Math.Clamp(0.35f * lRaw + 0.65f * ((lRaw - p2) * stretchGain + stretchTargetLow), 0f, 255f)
                : lRaw;
            lum[i] = l;

            var maxRgb = Math.Max(r, Math.Max(g, b));
            var minRgb = Math.Min(r, Math.Min(g, b));
            var chroma = maxRgb - minRgb;
            var exg = (2 * g) - r - b;

            // Winter snow cover: snow-glare white or genuinely cool-tinted snow (never neutral sunlit weathered concrete panels)
            if ((lRaw >= 234f && chroma <= 20) || (lRaw >= 196f && chroma <= 20 && b >= r + 3 && (g - b <= 6)))
            {
                pClass[i] = 5;
                snowPixelCount++;
                continue;
            }

            // Clear/pond water bodies BEFORE cool-teal conifer classification so blue ponds don't enter veg/concrete
            if (b >= r + 18 && b >= g + 6 && l < 92f)
            {
                pClass[i] = 4;
                continue;
            }

            // Vegetation: classic green deciduous + northern cool-teal conifer crowns + foliage shadow
            if (IsVegetationOrShadowPixel(b, g, r, l, lRaw))
            {
                pClass[i] = 1;
                continue;
            }

            // Vivid synthetic paint: sunlit blue semi-trailers/roofs & crimson modern metal roofs (keeps dark shadows & aged brick safe)
            var isVividBlueOrCyan = b > r + 18 && b > g + 6 && chroma > 32 && l > 96f;
            var isVividModernRed = (r - g > 46 && r - b > 70 && chroma > 80 && lRaw > 108f)
                || (r - g >= 24 && r - b >= 45 && lRaw > 148f && chroma > 45);
            var isOxidizedHue = r > g + 10 && g >= b + 10 && (r - g) <= 85 && chroma <= 122 && lRaw <= 152f;
            if (isVividBlueOrCyan || isVividModernRed || (chroma > 68 && l > 136f && !isOxidizedHue))
            {
                pClass[i] = 2;
                continue;
            }

            var rgDiff = Math.Abs(r - g);
            var gbDiff = Math.Abs(g - b);
            var rbDiff = Math.Abs(r - b);
            if (lRaw >= 222f && r >= 216 && g >= 216 && b >= 216 && rgDiff <= 14 && gbDiff <= 14 && rbDiff <= 16)
            {
                pSubFlags[i] |= 2; // Crisp white lane markings / zebra crosswalks / roof trim
            }

            // Adaptive oxidized iron rust vs dry autumn dirt/plowed soil
            var redDomG = (r - g) / Math.Max(32.0, r);
            var redDomB = (r - b) / Math.Max(32.0, r);
            var isRust = !isVividModernRed
                && g >= b + 10
                && ((r - g >= 18 && r - b >= 30 && g <= r * 0.76) || (redDomG >= 0.26 && redDomB >= 0.42 && r - g >= 12))
                && chroma <= 122
                && l >= 32f && l <= 154f
                && (g - b) <= 38;
            // Warm brownish sandy dirt / forest trails must not pretend to be neutral grey concrete roofs
            var isWarmDirt = r > b + 10 && g > b + 6 && l < 185f && chroma >= 14;
            // Weathered concrete (from L=74 tar/concrete slabs up to L=234 Soviet panels), skipping dim forest needle floor <74
            var isConcreteOrSlate = !isWarmDirt && rgDiff <= 18 && gbDiff <= 18 && rbDiff <= 22 && l >= 74f && l <= 234f;
            if (isRust || isConcreteOrSlate)
            {
                pClass[i] = 3;
                if (isRust) pSubFlags[i] |= 1;
                else if (r >= b + 8 && l < 155f) pSubFlags[i] |= 4; // Warm neutral sand / dry needle tint
            }
        }
        var sceneSnowFrac = pxTotal > 0 ? (double)snowPixelCount / pxTotal : 0.0;
        var isWinterScene = sceneSnowFrac >= 0.22;

        // 2. Per-cell spectral, 4-orientation tensor, long straight wall segments, 8x8 sub-block collapse & bracketed cavity extraction
        var step = isUltraFineZoom ? 4 : 3;
        for (var gy = 0; gy < rows; gy++)
        {
            for (var gx = 0; gx < cols; gx++)
            {
                var x0 = gx * CellSizePx;
                var y0 = gy * CellSizePx;
                var x1 = Math.Min(width - 1, x0 + CellSizePx);
                var y1 = Math.Min(height - 1, y0 + CellSizePx);

                var tileIdxX = Math.Clamp(x0 / 256, 0, Math.Max(0, gridCols - 1));
                var tileIdxY = Math.Clamp(y0 / 256, 0, Math.Max(0, gridRows - 1));
                var cellIsUpscaled = upscaledTileMask is not null
                    && tileIdxY * gridCols + tileIdxX < upscaledTileMask.Length
                    && upscaledTileMask[tileIdxY * gridCols + tileIdxX];

                double sumLum = 0, sumLum2 = 0;
                int count = 0;
                int vegCount = 0, rustCount = 0, concreteCount = 0, brightConcreteCount = 0, warmConcreteCount = 0, hiConcreteCount = 0;
                int darkVoidCount = 0, brightCount = 0, snowCount = 0;
                int vividColorCount = 0, waterCount = 0, murkyWatCount = 0, whiteLineCount = 0, smoothFlatCount = 0;
                int shadowAdjCount = 0, perforationCount = 0, holeH = 0, holeV = 0;
                int strongEdgeCount = 0, horizEdgeCount = 0, vertEdgeCount = 0, diag45Count = 0, diag135Count = 0, str8Count = 0;

                // Four 8x8 sub-quadrants to measure structural bay/roof collapse contrast inside the 16x16 cell
                double qSum0 = 0, qSum1 = 0, qSum2 = 0, qSum3 = 0;
                int qCnt0 = 0, qCnt1 = 0, qCnt2 = 0, qCnt3 = 0;

                for (var y = y0; y < y1; y++)
                {
                    var qBottom = (y - y0) >= (CellSizePx / 2);
                    for (var x = x0; x < x1; x++)
                    {
                        var p = y * width + x;
                        var bi = p * 4;
                        int b = bgra[bi];
                        int g = bgra[bi + 1];
                        int r = bgra[bi + 2];
                        var l = lum[p];
                        var cls = pClass[p];
                        var subFlags = pSubFlags[p];

                        count++;
                        sumLum += l;
                        sumLum2 += l * l;

                        if (cls == 1 && g >= r + 12 && b >= r + 18 && (g - b) <= 18 && l >= 62f && l < 130f)
                        {
                            murkyWatCount++;
                        }

                        // Suppress isolated pine/tree cast shadows on needles or clearings from dark void & cavity metrics (keep Sobel intact)
                        var isTreeShadow = false;
                        if (cls == 0 && l < 72f && x >= step && x < width - step && y >= step && y < height - step)
                        {
                            var foliageNeighbors = (pClass[p - 1] == 1 ? 1 : 0)
                                + (pClass[p + 1] == 1 ? 1 : 0)
                                + (pClass[p - width] == 1 ? 1 : 0)
                                + (pClass[p + width] == 1 ? 1 : 0)
                                + (pClass[p - 2 * width] == 1 ? 1 : 0)
                                + (pClass[p + 2 * width] == 1 ? 1 : 0)
                                + (pClass[p - 2] == 1 ? 1 : 0)
                                + (pClass[p + 2] == 1 ? 1 : 0);
                            if (foliageNeighbors >= 2)
                            {
                                var brH = pClass[p - step] == 3 && pClass[p + step] == 3 && lum[p - step] >= 92f && lum[p + step] >= 92f;
                                var brV = pClass[p - step * width] == 3 && pClass[p + step * width] == 3 && lum[p - step * width] >= 92f && lum[p + step * width] >= 92f;
                                if (!brH && !brV) isTreeShadow = true;
                            }
                        }

                        if (cls != 1 && cls != 4 && cls != 5)
                        {
                            var qRight = (x - x0) >= (CellSizePx / 2);
                            if (!qBottom && !qRight) { qSum0 += l; qCnt0++; }
                            else if (!qBottom) { qSum1 += l; qCnt1++; }
                            else if (!qRight) { qSum2 += l; qCnt2++; }
                            else { qSum3 += l; qCnt3++; }
                        }

                        if (cls == 1)
                        {
                            vegCount++;
                        }
                        else if (cls == 5)
                        {
                            snowCount++;
                        }
                        else if (cls == 2)
                        {
                            vividColorCount++;
                        }
                        else if (cls == 4)
                        {
                            waterCount++;
                        }
                        else if (cls == 3)
                        {
                            if ((subFlags & 1) != 0)
                            {
                                rustCount++;
                            }
                            else
                            {
                                concreteCount++;
                                if (l >= 112f) brightConcreteCount++;
                                if (l >= 145f) hiConcreteCount++;
                                if ((subFlags & 4) != 0) warmConcreteCount++;
                            }
                        }

                        if ((subFlags & 2) != 0) whiteLineCount++;

                        var rbDiff = Math.Abs(r - b);
                        if (cls == 0 && l < 72f && !isTreeShadow) darkVoidCount++;
                        if (cls != 1 && cls != 4 && cls != 5 && l > 188f && rbDiff < 24) brightCount++;
                        if (x < width - 1 && y < height - 1 && cls != 1 && cls != 4 && l >= 80f)
                        {
                            if (Math.Abs(l - lum[p + 1]) + Math.Abs(l - lum[p + width]) < 12f)
                            {
                                smoothFlatCount++;
                            }
                        }

                        if (x > 2 && x < width - 3 && y > 2 && y < height - 3)
                        {
                            var hasNonVegSupport = (cls != 1 && cls != 4)
                                || pClass[p - 1] == 3
                                || pClass[p + 1] == 3
                                || pClass[p - width] == 3
                                || pClass[p + width] == 3;

                            if (hasNonVegSupport)
                            {
                                var tl = lum[p - width - 1];
                                var t = lum[p - width];
                                var tr = lum[p - width + 1];
                                var lPx = lum[p - 1];
                                var rPx = lum[p + 1];
                                var bl = lum[p + width - 1];
                                var bPx = lum[p + width];
                                var br = lum[p + width + 1];

                                var sgx = (-tl - 2f * lPx - bl) + (tr + 2f * rPx + br);
                                var sgy = (-tl - 2f * t - tr) + (bl + 2f * bPx + br);
                                var ax = Math.Abs(sgx);
                                var ay = Math.Abs(sgy);
                                var mag = ax + ay;
                                if (mag > (isCoarseZoom ? 68f : 82f))
                                {
                                    strongEdgeCount++;
                                    if (ax > 1.75f * ay)
                                    {
                                        vertEdgeCount++;
                                        if (x >= 7 && x < width - 7 && y >= 7 && y < height - 7)
                                        {
                                            var sg1 = lum[p - 6 * width + 1] - lum[p - 6 * width - 1];
                                            var sg2 = lum[p + 6 * width + 1] - lum[p + 6 * width - 1];
                                            if ((sgx > 0f && sg1 > 10f && sg2 > 10f) || (sgx < 0f && sg1 < -10f && sg2 < -10f))
                                            {
                                                str8Count++;
                                            }
                                        }
                                    }
                                    else if (ay > 1.75f * ax)
                                    {
                                        horizEdgeCount++;
                                        if (x >= 7 && x < width - 7 && y >= 7 && y < height - 7)
                                        {
                                            var sg1 = lum[p - 6 + width] - lum[p - 6 - width];
                                            var sg2 = lum[p + 6 + width] - lum[p + 6 - width];
                                            if ((sgy > 0f && sg1 > 10f && sg2 > 10f) || (sgy < 0f && sg1 < -10f && sg2 < -10f))
                                            {
                                                str8Count++;
                                            }
                                        }
                                    }
                                    else if ((sgx >= 0f && sgy >= 0f) || (sgx < 0f && sgy < 0f))
                                    {
                                        diag45Count++;
                                    }
                                    else
                                    {
                                        diag135Count++;
                                    }
                                }
                            }

                            // Directional structural shadow relief: dark non-veg/non-water void directly adjacent to concrete/slate/rust
                            if (cls == 0 && l < 70f && !isTreeShadow &&
                                (pClass[p + 2] == 3 || pClass[p + 2 * width] == 3 || pClass[p - 2 * width] == 3))
                            {
                                shadowAdjCount++;
                            }

                            // Roof perforation / collapsed bay transitions: strictly non-veg, non-water, non-snow mineral <-> dark void
                            if (cls != 1 && cls != 4 && cls != 5 && !isTreeShadow)
                            {
                                var pH = p + 3;
                                var pV = p + 3 * width;
                                if (pClass[pH] != 1 && pClass[pH] != 4 && pClass[pH] != 5 && (cls == 3 || pClass[pH] == 3) &&
                                    (l < 72f || lum[pH] < 72f) && Math.Abs(l - lum[pH]) > 34f)
                                {
                                    perforationCount++;
                                }
                                if (pClass[pV] != 1 && pClass[pV] != 4 && pClass[pV] != 5 && (cls == 3 || pClass[pV] == 3) &&
                                    (l < 72f || lum[pV] < 72f) && Math.Abs(l - lum[pV]) > 34f)
                                {
                                    perforationCount++;
                                }
                            }

                            // Two-sided bracketed roof holes & panel joints (eliminates one-sided bush/eave shadows)
                            if (x >= step && x < width - step && y >= step && y < height - step
                                && cls != 1 && cls != 4 && cls != 5 && !isTreeShadow && l < 78f)
                            {
                                var lH = pClass[p - step] == 3 && pClass[p + step] == 3
                                    && lum[p - step] >= 92f && lum[p + step] >= 92f
                                    && lum[p - step] > l + 34f && lum[p + step] > l + 34f
                                    && Math.Abs(lum[p - step] - lum[p + step]) <= 36f;
                                var lV = pClass[p - step * width] == 3 && pClass[p + step * width] == 3
                                    && lum[p - step * width] >= 92f && lum[p + step * width] >= 92f
                                    && lum[p - step * width] > l + 34f && lum[p + step * width] > l + 34f
                                    && Math.Abs(lum[p - step * width] - lum[p + step * width]) <= 36f;
                                if (lH) holeH++;
                                if (lV) holeV++;
                            }
                        }
                    }
                }

                if (count == 0) count = 1;
                var meanL = sumLum / count;
                var variance = Math.Max(0.0, (sumLum2 / count) - meanL * meanL);
                var stdDev = Math.Sqrt(variance);

                var vegFrac = (double)vegCount / count;
                var snowFrac = (double)snowCount / count;
                var isOpenLake = ((double)murkyWatCount / count) >= 0.68 && stdDev < 14.5 && str8Count == 0 && strongEdgeCount <= 14;
                var rawWatFrac = stdDev < 13.5 ? (double)waterCount / count : 0.0;
                var waterFrac = rawWatFrac + (isOpenLake ? 0.95 : 0.0);
                var rustFrac = (double)rustCount / count;
                var concreteFrac = (double)concreteCount / count;
                var brightConcreteFrac = (double)brightConcreteCount / count;
                var warmConcreteFrac = (double)warmConcreteCount / count;
                var hiConcreteFrac = (double)hiConcreteCount / count;
                var mineralFrac = rustFrac + concreteFrac;
                var mineralCoverage = Math.Clamp(mineralFrac / 0.20, 0.0, 1.0);
                var darkFrac = (double)darkVoidCount / count;
                var brightFrac = (double)brightCount / count;
                var vividFrac = (double)vividColorCount / count;
                var whiteLineFrac = (double)whiteLineCount / count;
                var smoothFlatFrac = (double)smoothFlatCount / count;
                var edgeDenom = (isCoarseZoom ? 0.22 : (isFineZoom ? 0.25 : 0.23)) * (cellIsUpscaled ? 0.88 : 1.0);
                var edgeDensity = Math.Clamp(strongEdgeCount / (count * edgeDenom), 0.0, 1.0);

                // 4-orientation orthogonal tensor: detects both axis-aligned (0/90) and rotated (45/135) architecture,
                // while rejecting 1D fences/roads at ANY angle and chaotic multi-angle rock/canopy scatter.
                var cardinalSum = horizEdgeCount + vertEdgeCount;
                var diagSum = diag45Count + diag135Count;
                var domPairSum = Math.Max(cardinalSum, diagSum);
                var offPairSum = Math.Min(cardinalSum, diagSum);
                var offAxisRatio = (double)offPairSum / Math.Max(1.0, domPairSum);
                var useDiagonal = diagSum > cardinalSum * 1.15;
                var domAxisA = useDiagonal ? diag45Count : horizEdgeCount;
                var domAxisB = useDiagonal ? diag135Count : vertEdgeCount;
                var minAxis = Math.Min(domAxisA, domAxisB);
                var maxAxis = Math.Max(1, Math.Max(domAxisA, domAxisB));
                var rectRatio = strongEdgeCount > 0 ? Math.Clamp((double)domPairSum / strongEdgeCount, 0.0, 1.0) : 0.0;
                var cornerBalance = strongEdgeCount > 5 ? Math.Clamp((double)minAxis / (maxAxis * 0.65), 0.0, 1.0) : 0.28;
                var chaoticScatter = domPairSum > 10 && offAxisRatio > 0.68;

                double holeEff = holeH + holeV;
                var holeTotal = holeH + holeV;
                var holeAsymmetry = holeTotal > 4 ? Math.Abs(holeH - holeV) / (double)holeTotal : 0.0;
                if (Math.Max(holeH, holeV) > 5 && Math.Min(holeH, holeV) < Math.Max(holeH, holeV) * 0.24 && rustFrac < 0.12)
                {
                    holeEff *= 0.30;
                }
                var holeScore = Math.Clamp(holeEff / (count * 0.048), 0.0, 1.0);
                var str8Frac = Math.Clamp(str8Count / (count * 0.085), 0.0, 1.0);

                var shadowRelief = Math.Clamp((double)shadowAdjCount / (count * 0.11), 0.0, 1.0);
                var perfScore = Math.Clamp((double)perforationCount / (count * 0.14), 0.0, 1.0);

                // 8x8 Sub-block collapse contrast (separates damaged multi-bay ruins from flat intact roofs or uniform ground)
                double subBlockCollapse = 0.0;
                double qMinL = double.MaxValue, qMaxL = double.MinValue;
                int validQuads = 0;
                if (qCnt0 >= 8) { var m = qSum0 / qCnt0; qMinL = Math.Min(qMinL, m); qMaxL = Math.Max(qMaxL, m); validQuads++; }
                if (qCnt1 >= 8) { var m = qSum1 / qCnt1; qMinL = Math.Min(qMinL, m); qMaxL = Math.Max(qMaxL, m); validQuads++; }
                if (qCnt2 >= 8) { var m = qSum2 / qCnt2; qMinL = Math.Min(qMinL, m); qMaxL = Math.Max(qMaxL, m); validQuads++; }
                if (qCnt3 >= 8) { var m = qSum3 / qCnt3; qMinL = Math.Min(qMinL, m); qMaxL = Math.Max(qMaxL, m); validQuads++; }
                if (validQuads >= 3 && qMinL < 86.0 && qMaxL >= 92.0)
                {
                    subBlockCollapse = Math.Clamp(((qMaxL - qMinL) - 32.0) / 76.0, 0.0, 1.0);
                }

                var isLinearRoad = rectRatio > 0.70
                    && cornerBalance < 0.22
                    && rustFrac < 0.05
                    && perforationCount < count * 0.06
                    && subBlockCollapse < 0.14
                    && (vegFrac < 0.14 || (cornerBalance < 0.14 && rectRatio > 0.80));

                // Broken/damaged roof texture MUST be anchored on mineral/roof mass; only apply winter dampening on snowy scenes
                var snowDampen = isWinterScene && snowFrac > 0.25 ? Math.Clamp(1.0 - (snowFrac - 0.22) * 1.15, 0.25, 1.0) : 1.0;
                var voidContrast = Math.Clamp(Math.Min(darkFrac, mineralFrac + brightFrac) * 4.8, 0.0, 1.0);
                var textureScore = Math.Clamp((stdDev - 12.0) / 36.0, 0.0, 1.0);
                var rawDecay = voidContrast * 0.26 + perfScore * 0.22 + holeScore * 0.22 + subBlockCollapse * 0.18 + textureScore * 0.05 + shadowRelief * 0.07;
                var decayScore = Math.Clamp(rawDecay * (0.18 + 0.82 * mineralCoverage) * snowDampen, 0.0, 1.0);

                // Nature reclaiming man-made contours: anchored to straight walls, roof holes, rust, or bay collapse (not bushes on sand)
                var vegPatchBell = vegFrac is >= 0.06 and <= 0.80
                    ? Math.Sin(Math.Clamp((vegFrac - 0.06) / 0.74, 0.0, 1.0) * Math.PI)
                    : 0.0;
                var archAnchor = Math.Min(1.0, str8Frac * 1.4 + holeScore * 1.1 + rustFrac * 3.0 + perfScore * 0.8 + subBlockCollapse * 0.9);
                var manMadePresence = mineralFrac >= 0.12 && (concreteFrac >= 0.16 || rustFrac >= 0.06)
                    ? Math.Clamp(
                        concreteFrac * 1.20 + rustFrac * 1.85 + edgeDensity * rectRatio * cornerBalance * mineralCoverage * 0.95 + shadowRelief * 0.35,
                        0.0, 1.0)
                    : 0.0;
                if (archAnchor < 0.18) manMadePresence *= (archAnchor / 0.18);
                var overgrowth = Math.Clamp(vegPatchBell * manMadePresence * 1.32 * snowDampen, 0.0, 1.0);
                if (isLinearRoad) overgrowth *= 0.25;

                // Active modern roofs, logistics yards, white road stripes, smooth docks, water shorelines, winter snow, and fences/bushes penalties
                var uniformRoof = stdDev < 21.5 && rustFrac < 0.04 && vegFrac < 0.06 && perfScore < 0.14 && subBlockCollapse < 0.15 && (brightFrac + concreteFrac) > 0.42;
                var vividModernRoof = vividFrac > 0.10 && perfScore < 0.22 && rustFrac < 0.06;
                var brightGreenhouse = brightFrac > 0.56 && rustFrac < 0.03 && darkFrac < 0.05 && subBlockCollapse < 0.15;
                var waterShoreGuard = waterFrac > 0.14;
                var snowWinterGuard = isWinterScene && snowFrac > 0.32 ? Math.Clamp((snowFrac - 0.28) * 0.72, 0.0, 0.50) : 0.0;
                var fenceOrBushPenalty = vegFrac > 0.24 && mineralFrac < 0.14 && cornerBalance < 0.46;
                var whiteLinePenalty = whiteLineFrac > 0.030 && rustFrac < 0.05 && holeScore < 0.25;
                var smoothActivePenalty = smoothFlatFrac > 0.45 && stdDev < 26.0 && rustFrac < 0.04 && holeScore < 0.32 && subBlockCollapse < 0.22;
                var activePenalty = (uniformRoof ? 0.28 : 0.0)
                    + (vividModernRoof ? 0.34 : 0.0)
                    + (brightGreenhouse ? 0.28 : 0.0)
                    + (waterShoreGuard ? 0.38 : 0.0)
                    + snowWinterGuard
                    + (isLinearRoad ? 0.38 : 0.0)
                    + (chaoticScatter ? 0.20 : 0.0)
                    + (fenceOrBushPenalty ? 0.28 : 0.0)
                    + (whiteLinePenalty ? 0.24 : 0.0)
                    + (smoothActivePenalty ? 0.26 : 0.0);

                var structuralGate = (isCoarseZoom ? (0.48 + 0.52 * mineralCoverage) : (0.30 + 0.70 * mineralCoverage)) * snowDampen;
                var structuralCombined = Math.Clamp(
                    (edgeDensity * (0.30 + 0.38 * rectRatio + 0.32 * cornerBalance) + shadowRelief * 0.14) * structuralGate,
                    0.0, 1.0);

                grid[gx, gy] = new CellMetrics
                {
                    Gx = gx,
                    Gy = gy,
                    EdgeDensity = structuralCombined,
                    RectilinearRatio = rectRatio,
                    CornerBalance = cornerBalance,
                    RustFrac = Math.Clamp(rustFrac * 3.0, 0.0, 1.0),
                    ConcreteFrac = concreteFrac,
                    BrightConcreteFrac = brightConcreteFrac,
                    WarmConcreteFrac = warmConcreteFrac,
                    HiConcreteFrac = hiConcreteFrac,
                    MineralFrac = mineralFrac,
                    VegFrac = vegFrac,
                    SnowFrac = snowFrac,
                    DarkVoidFrac = darkFrac,
                    BrightFrac = brightFrac,
                    VividFrac = vividFrac,
                    WaterFrac = waterFrac,
                    WhiteLineFrac = whiteLineFrac,
                    SmoothFlatFrac = smoothFlatFrac,
                    DecayScore = decayScore,
                    SubBlockCollapse = subBlockCollapse,
                    HoleScore = holeScore,
                    HoleAsymmetry = holeAsymmetry,
                    Str8Frac = str8Frac,
                    OffAxisRatio = offAxisRatio,
                    OvergrowthInterleave = overgrowth,
                    UniformRoofPenalty = Math.Clamp(activePenalty, 0.0, 0.85),
                    StdDev = stdDev,
                    UniformRoof = uniformRoof,
                    IsUpscaled = cellIsUpscaled,
                };
            }
        }

        // 3. Canopy contrast, water-shore propagation, active logistics neighborhood suppression & forest-embedded concrete recognition
        for (var gy = 0; gy < rows; gy++)
        {
            for (var gx = 0; gx < cols; gx++)
            {
                var c = grid[gx, gy];
                double ringVegSum = 0, ringConcSum = 0, ringEdgeSum = 0, ringWatSum = 0, ringVivSum = 0, ringWlSum = 0;
                int ringCount = 0;
                for (var dy = -2; dy <= 2; dy++)
                {
                    for (var dx = -2; dx <= 2; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        var nx = gx + dx;
                        var ny = gy + dy;
                        if (nx >= 0 && nx < cols && ny >= 0 && ny < rows)
                        {
                            var n = grid[nx, ny];
                            ringVegSum += n.VegFrac;
                            ringConcSum += n.ConcreteFrac;
                            ringEdgeSum += n.EdgeDensity;
                            ringWatSum += n.WaterFrac;
                            ringVivSum += n.VividFrac;
                            ringWlSum += n.WhiteLineFrac;
                            ringCount++;
                        }
                    }
                }
                double ringViv3Sum = 0, ringWl3Sum = 0;
                int ring3Count = 0;
                for (var dy = -3; dy <= 3; dy++)
                {
                    for (var dx = -3; dx <= 3; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        var nx = gx + dx;
                        var ny = gy + dy;
                        if (nx >= 0 && nx < cols && ny >= 0 && ny < rows)
                        {
                            ringViv3Sum += grid[nx, ny].VividFrac;
                            ringWl3Sum += grid[nx, ny].WhiteLineFrac;
                            ring3Count++;
                        }
                    }
                }

                var surroundVeg = ringCount > 0 ? ringVegSum / ringCount : 0.0;
                var surroundConc = ringCount > 0 ? ringConcSum / ringCount : 0.0;
                var surroundEdge = ringCount > 0 ? ringEdgeSum / ringCount : 0.0;
                var surroundWat = ringCount > 0 ? ringWatSum / ringCount : 0.0;
                var surroundViv = ringCount > 0 ? ringVivSum / ringCount : 0.0;
                var surroundWl = ringCount > 0 ? ringWlSum / ringCount : 0.0;
                var surroundViv3 = ring3Count > 0 ? ringViv3Sum / ring3Count : 0.0;
                var surroundWl3 = ring3Count > 0 ? ringWl3Sum / ring3Count : 0.0;

                c.SurroundVeg = surroundVeg;
                c.SurroundWater = surroundWat;
                c.SurroundVivid = surroundViv;
                c.SurroundWhiteLine = surroundWl;
                c.SurroundVivid3 = surroundViv3;
                c.SurroundWhiteLine3 = surroundWl3;

                if (surroundWat >= 0.06)
                {
                    c.UniformRoofPenalty = Math.Min(0.85, c.UniformRoofPenalty + 0.38);
                }
                if ((surroundViv >= 0.045 || surroundWl >= 0.025 || surroundViv3 >= 0.032 || surroundWl3 >= 0.016)
                    && c.HoleScore < 0.35 && c.RustFrac < 0.25)
                {
                    c.UniformRoofPenalty = Math.Min(0.85, c.UniformRoofPenalty + 0.30);
                }

                var hasArchConcrete = c.ConcreteFrac >= 0.28
                    && (c.EdgeDensity >= 0.16 || surroundConc >= 0.18)
                    && (c.CornerBalance >= 0.22 || surroundConc >= 0.22);
                var hasArchConcreteAll = c.DecayScore >= 0.24 || c.HoleScore >= 0.14 || c.SubBlockCollapse >= 0.20 || c.RustFrac >= 0.12;
                if (surroundVeg >= 0.42
                    && ((hasArchConcrete && (options.Profile != "all" || hasArchConcreteAll))
                        || (options.Profile == "forest_bunker" && c.MineralFrac >= 0.14 && c.EdgeDensity >= 0.14)))
                {
                    c.CanopyContrast = Math.Clamp((surroundVeg - c.VegFrac) * 1.55, 0.0, 1.0);
                }

                // Weathered concrete blocks engulfed by forest (e.g. Pripyat intact panel roofs surrounded by trees)
                if (c.UniformRoof && surroundVeg >= 0.44 && c.ConcreteFrac >= 0.40 &&
                    (c.StdDev >= 9.0 || surroundConc >= 0.22 || surroundEdge >= 0.22))
                {
                    c.UniformRoofPenalty = Math.Max(0.0, c.UniformRoofPenalty - 0.22);
                }

                c.RawScore = ComputeProfileScore(c, options.Profile);
            }
        }

        // 4. Spatial 3x3 smoothing + morphological gap-bridge so fractured ruin wings unify cleanly
        var heatCells = new List<ReconHeatCell>(cols * rows);
        var maxScore = 0.0;
        for (var gy = 0; gy < rows; gy++)
        {
            for (var gx = 0; gx < cols; gx++)
            {
                var center = grid[gx, gy];
                double nSum = 0;
                int nCount = 0;
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        var nx = gx + dx;
                        var ny = gy + dy;
                        if (nx >= 0 && nx < cols && ny >= 0 && ny < rows)
                        {
                            nSum += grid[nx, ny].RawScore;
                            nCount++;
                        }
                    }
                }
                var neighborAvg = nCount > 0 ? nSum / nCount : center.RawScore;
                var smoothed = Math.Clamp(center.RawScore * 0.64 + neighborAvg * 0.36, 0.0, 1.0);
                if (isCoarseZoom)
                {
                    // Preserve standalone 30-60m buildings inside 76m Z15 cells so forest doesn't wash out Phase 1 lock
                    smoothed = Math.Max(smoothed, center.RawScore * 0.86);
                }

                // Bridge narrow shadow courtyards between two high-anomaly facility wings
                if (gx > 0 && gx < cols - 1 && gy > 0 && gy < rows - 1 && smoothed >= 0.30)
                {
                    var hBridge = Math.Min(grid[gx - 1, gy].RawScore, grid[gx + 1, gy].RawScore);
                    var vBridge = Math.Min(grid[gx, gy - 1].RawScore, grid[gx, gy + 1].RawScore);
                    var bestBridge = Math.Max(hBridge, vBridge);
                    if (bestBridge > smoothed + 0.12)
                    {
                        smoothed = Math.Clamp(smoothed * 0.65 + bestBridge * 0.35, 0.0, 1.0);
                    }
                }

                center.SmoothedScore = smoothed;
                if (smoothed > maxScore) maxScore = smoothed;

                var emitHeatMin = gridTilesSize <= 6 ? 0.14 : (isCoarseZoom ? 0.22 : 0.24);
                if (smoothed >= emitHeatMin)
                {
                    var px0 = gx * CellSizePx;
                    var py0 = gy * CellSizePx;
                    var px1 = Math.Min(width, px0 + CellSizePx);
                    var py1 = Math.Min(height, py0 + CellSizePx);

                    var latTop = pxToLat(py0);
                    var latBot = pxToLat(py1);
                    var lonLeft = pxToLon(px0);
                    var lonRight = pxToLon(px1);

                    heatCells.Add(new ReconHeatCell
                    {
                        GridX = gx,
                        GridY = gy,
                        Lat = (latTop + latBot) / 2.0,
                        Lon = (lonLeft + lonRight) / 2.0,
                        LatMin = Math.Min(latTop, latBot),
                        LatMax = Math.Max(latTop, latBot),
                        LonMin = Math.Min(lonLeft, lonRight),
                        LonMax = Math.Max(lonLeft, lonRight),
                        Score = smoothed,
                        StructuralScore = center.EdgeDensity,
                        RustScore = center.RustFrac,
                        OvergrowthScore = center.OvergrowthInterleave,
                        DecayScore = center.DecayScore,
                    });
                }
            }
        }

        // 5. Peak-first bounded 8-connected clustering into candidate sites (prevents mega-blob chaining across dense yards)
        var threshold = Math.Clamp(options.MinConfidence / 100.0, 0.30, 0.90);
        var seeds = new List<(double Score, int Gx, int Gy)>();
        for (var gy = 0; gy < rows; gy++)
        {
            for (var gx = 0; gx < cols; gx++)
            {
                if (grid[gx, gy].SmoothedScore >= threshold)
                {
                    seeds.Add((grid[gx, gy].SmoothedScore, gx, gy));
                }
            }
        }
        seeds.Sort((a, b) => b.Score.CompareTo(a.Score));

        var visited = new bool[cols, rows];
        var rawCandidates = new List<ReconCandidate>();
        var queue = new Queue<(int x, int y)>();
        var maxClusterSpan = isCoarseZoom ? 12 : (isFineZoom ? 7 : 9);
        var maxClusterCells = isCoarseZoom ? 120 : 64;

        foreach (var (_, sgx, sgy) in seeds)
        {
            if (visited[sgx, sgy]) continue;

            var cluster = new List<CellMetrics>();
            visited[sgx, sgy] = true;
            queue.Clear();
            queue.Enqueue((sgx, sgy));
            int cMinGx = sgx, cMaxGx = sgx, cMinGy = sgy, cMaxGy = sgy;

            while (queue.Count > 0 && cluster.Count < maxClusterCells)
            {
                var (cx, cy) = queue.Dequeue();
                cluster.Add(grid[cx, cy]);

                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        var nx = cx + dx;
                        var ny = cy + dy;
                        if (nx >= 0 && nx < cols && ny >= 0 && ny < rows &&
                            !visited[nx, ny] && grid[nx, ny].SmoothedScore >= threshold * 0.85)
                        {
                            var nMinGx = Math.Min(cMinGx, nx);
                            var nMaxGx = Math.Max(cMaxGx, nx);
                            var nMinGy = Math.Min(cMinGy, ny);
                            var nMaxGy = Math.Max(cMaxGy, ny);
                            if ((nMaxGx - nMinGx + 1) <= maxClusterSpan
                                && (nMaxGy - nMinGy + 1) <= maxClusterSpan
                                && (cluster.Count + queue.Count) < maxClusterCells)
                            {
                                visited[nx, ny] = true;
                                cMinGx = nMinGx;
                                cMaxGx = nMaxGx;
                                cMinGy = nMinGy;
                                cMaxGy = nMaxGy;
                                queue.Enqueue((nx, ny));
                            }
                        }
                    }
                }
            }

            // 5b. Cluster evidence gates & environmental anti-FP guards (zoom-aware, no artificial peak bypass)
            var minClusterCells = (options.Profile == "forest_bunker" || isCoarseZoom)
                ? 1
                : (isUltraFineZoom ? 4 : (isFineZoom ? 3 : 2));
            if (cluster.Count < minClusterCells) continue;

            var spanX = cMaxGx - cMinGx + 1;
            var spanY = cMaxGy - cMinGy + 1;
            var aspectRatio = Math.Max(spanX, spanY) / (double)Math.Max(1, Math.Min(spanX, spanY));
            var thickness = cluster.Count / (double)Math.Max(spanX, spanY);
            var solidity = cluster.Count / (double)Math.Max(1, spanX * spanY);
            var avgMineral = cluster.Average(c => c.MineralFrac);
            var avgVeg = cluster.Average(c => c.VegFrac);
            var avgCorner = cluster.Average(c => c.CornerBalance);

            var cellSet = new HashSet<(int x, int y)>(cluster.Count);
            foreach (var cl in cluster) cellSet.Add((cl.Gx, cl.Gy));
            var coreCells = 0;
            foreach (var cl in cluster)
            {
                var cardN = (cellSet.Contains((cl.Gx - 1, cl.Gy)) ? 1 : 0)
                    + (cellSet.Contains((cl.Gx + 1, cl.Gy)) ? 1 : 0)
                    + (cellSet.Contains((cl.Gx, cl.Gy - 1)) ? 1 : 0)
                    + (cellSet.Contains((cl.Gx, cl.Gy + 1)) ? 1 : 0);
                if (cardN >= 3) coreCells++;
            }

            if (!isCoarseZoom)
            {
                // Reject thin 1D linear features (fences, guardrails, ditches, hedgerows)
                if (thickness < 1.55 && aspectRatio >= 2.6 && avgMineral < 0.28)
                    continue;

                // Reject skeletal, non-cohesive meandering shrub/shore/fence ribbons
                if (Math.Max(spanX, spanY) >= 4 && solidity < 0.36 && coreCells == 0 && avgMineral < 0.32)
                    continue;

                // Reject parallel plowed field rows / single-axis furrows lacking 2D building corners
                if (avgCorner < 0.28 && avgMineral < 0.24)
                    continue;

                // Reject pure bush / shrub patches lacking cohesive concrete/roof mineral footprint
                if (avgMineral < 0.14 && (avgVeg > 0.30 || avgCorner < 0.30) && options.Profile != "forest_bunker")
                    continue;

                // Multi-signal evidence gate & forest/sand/linear-corridor/active-logistics rejection
                var cAvgEdge = cluster.Average(c => c.EdgeDensity);
                var cAvgRust = cluster.Average(c => c.RustFrac);
                var cAvgDecay = cluster.Average(c => c.DecayScore);
                var cAvgOver = cluster.Average(c => c.OvergrowthInterleave);
                var cAvgConc = cluster.Average(c => c.ConcreteFrac);
                var cAvgBrightConc = cluster.Average(c => c.BrightConcreteFrac);
                var cAvgWarmConc = cluster.Average(c => c.WarmConcreteFrac);
                var cAvgHiConc = cluster.Average(c => c.HiConcreteFrac);
                var cAvgCanopy = cluster.Average(c => c.CanopyContrast);
                var cAvgHole = cluster.Average(c => c.HoleScore);
                var cAvgHoleAsym = cluster.Average(c => c.HoleAsymmetry);
                var cAvgStr8 = cluster.Average(c => c.Str8Frac);
                var cAvgOff = cluster.Average(c => c.OffAxisRatio);
                var cAvgBright = cluster.Average(c => c.BrightFrac);
                var cAvgViv = cluster.Average(c => c.VividFrac);
                var cAvgWl = cluster.Average(c => c.WhiteLineFrac);
                var cAvgSm = cluster.Average(c => c.SmoothFlatFrac);
                var cAvgStd = cluster.Average(c => c.StdDev);
                var cAvgSveg = cluster.Average(c => c.SurroundVeg);
                var cAvgSviv = cluster.Average(c => c.SurroundVivid);
                var cAvgSwl = cluster.Average(c => c.SurroundWhiteLine);
                var cAvgSviv3 = cluster.Average(c => c.SurroundVivid3);
                var cAvgSwl3 = cluster.Average(c => c.SurroundWhiteLine3);
                var cAvgSwat = cluster.Average(c => c.SurroundWater);

                // Orientation-invariant PCA elongation & corridor continuation guard (catches diagonal dirt tracks, shorelines & rail corridors)
                if (cluster.Count >= 3)
                {
                    double meanGx = 0, meanGy = 0;
                    foreach (var cl in cluster) { meanGx += cl.Gx; meanGy += cl.Gy; }
                    meanGx /= cluster.Count;
                    meanGy /= cluster.Count;

                    double varX = 0, varY = 0, covXY = 0;
                    foreach (var cl in cluster)
                    {
                        var dx = cl.Gx - meanGx;
                        var dy = cl.Gy - meanGy;
                        varX += dx * dx;
                        varY += dy * dy;
                        covXY += dx * dy;
                    }
                    varX /= cluster.Count;
                    varY /= cluster.Count;
                    covXY /= cluster.Count;

                    var trace = varX + varY;
                    var diff = varX - varY;
                    var disc = Math.Sqrt(diff * diff + 4.0 * covXY * covXY);
                    var lambda1 = 0.5 * (trace + disc);
                    var lambda2 = Math.Max(0.08, 0.5 * (trace - disc));
                    var pcaRatio = Math.Sqrt(lambda1 / lambda2);

                    var corridorContinuity = 0;
                    if (pcaRatio >= 2.05)
                    {
                        double ux, uy;
                        if (Math.Abs(covXY) > 1e-6)
                        {
                            ux = lambda1 - varY;
                            uy = covXY;
                        }
                        else if (varX >= varY)
                        {
                            ux = 1.0;
                            uy = 0.0;
                        }
                        else
                        {
                            ux = 0.0;
                            uy = 1.0;
                        }
                        var uLen = Math.Sqrt(ux * ux + uy * uy);
                        if (uLen > 1e-6)
                        {
                            ux /= uLen;
                            uy /= uLen;
                        }

                        double minProj = double.MaxValue, maxProj = double.MinValue;
                        foreach (var cl in cluster)
                        {
                            var proj = (cl.Gx - meanGx) * ux + (cl.Gy - meanGy) * uy;
                            if (proj < minProj) minProj = proj;
                            if (proj > maxProj) maxProj = proj;
                        }

                        var checkedPts = new HashSet<(int, int)>();
                        for (var stepOut = 1; stepOut <= 3; stepOut++)
                        {
                            foreach (var targetProj in new[] { minProj - stepOut, maxProj + stepOut })
                            {
                                var pgx = (int)Math.Round(meanGx + ux * targetProj);
                                var pgy = (int)Math.Round(meanGy + uy * targetProj);
                                if (pgx < 0 || pgx >= cols || pgy < 0 || pgy >= rows) continue;
                                if (cellSet.Contains((pgx, pgy)) || !checkedPts.Add((pgx, pgy))) continue;
                                var ext = grid[pgx, pgy];
                                if (ext.WaterFrac >= 0.08
                                    || (ext.MineralFrac >= 0.14 && ext.DecayScore < 0.30 && ext.RustFrac < 0.10)
                                    || (ext.EdgeDensity >= 0.22 && ext.DecayScore < 0.28 && ext.RustFrac < 0.10))
                                {
                                    corridorContinuity++;
                                }
                            }
                        }
                    }

                    var isCorridorRibbon = (pcaRatio >= 2.55 || (pcaRatio >= 2.15 && corridorContinuity >= 2))
                        && cAvgRust < 0.12
                        && cAvgHole < 0.32
                        && (corridorContinuity >= 2 || cAvgWarmConc >= 0.14 || cAvgSwat >= 0.03 || (cAvgConc < 0.35 && avgVeg < 0.22));
                    if (isCorridorRibbon)
                        continue;
                }

                if (options.Profile != "forest_bunker")
                {
                    if (avgCorner < 0.24 && cAvgRust < 0.12)
                        continue;
                    if (cAvgDecay < 0.20 && cAvgRust < 0.12 && cAvgHole < 0.12)
                        continue;
                    // Reject dark shaded pine forest needle litter lacking bright exposed concrete or true rust
                    if (cAvgBrightConc < 0.18 && cAvgRust < 0.10)
                        continue;
                    // Reject active logistics yards, vivid painted buildings, semi-trailers & white parking lines
                    if ((cAvgViv > 0.04 || cAvgSviv > 0.04 || cAvgSviv3 >= 0.014 || cAvgWl > 0.025 || cAvgSwl >= 0.004 || cAvgSwl3 >= 0.002)
                        && cAvgHole < 0.65 && cAvgRust < 0.18)
                        continue;
                    if (cAvgSwl3 >= 0.004 && avgVeg < 0.05)
                        continue;
                    // Reject sterile semi-trailer rows, container yards & aligned parking alleys (1D dark shadow gaps between bright trailers)
                    if (avgVeg < 0.05 && cAvgCanopy < 0.10 && cAvgSveg < 0.24
                        && (cAvgHiConc >= 0.22 || cAvgBright >= 0.16)
                        && (cAvgSm >= 0.24 || cAvgSviv3 >= 0.008 || cAvgSwl3 >= 0.0015 || (cAvgHoleAsym >= 0.44 && cAvgRust < 0.45)))
                        continue;
                    if (cAvgHoleAsym >= 0.62 && avgVeg < 0.08 && cAvgRust < 0.18 && cAvgDecay < 0.58)
                        continue;
                    if (cAvgSwat >= 0.05 && cAvgRust < 0.10)
                        continue;
                    if (cAvgSm > 0.40 && cAvgRust < 0.08 && cAvgDecay < 0.26)
                        continue;
                    if (cAvgSm >= 0.36 && avgCorner < 0.35 && cAvgRust < 0.08 && avgVeg < 0.06)
                        continue;
                    // Reject warm dry forest grass clearings / pine-needle clearings lacking sharp structural contrast
                    if (cAvgWarmConc >= 0.17 && cAvgRust < 0.10 && cAvgOff >= 0.25 && cAvgStd < 36.0)
                        continue;
                    // Reject low-contrast uniform meadows / sand clearings
                    if (cAvgStd < 28.0 && cAvgRust < 0.10)
                        continue;
                    // Reject high-contrast urban metallic yards & freight railcars completely devoid of colonizing foliage
                    if (cAvgStd >= 46.0 && avgVeg < 0.06 && cAvgRust < 0.30)
                        continue;
                    // Reject scattered organic bushes/trees on neutral sand lacking dominant straight masonry walls
                    if (cAvgOff > 0.54 && cAvgRust < 0.08 && cAvgStr8 < 0.68)
                        continue;

                    var strongClues = (cAvgEdge >= 0.24 && avgCorner >= 0.28 ? 1 : 0)
                        + (cAvgRust >= 0.18 ? 1 : 0)
                        + (cAvgDecay >= 0.30 ? 1 : 0)
                        + (cAvgOver >= 0.24 && cAvgConc >= 0.25 ? 1 : 0)
                        + (cAvgCanopy >= 0.30 && cAvgConc >= 0.32 && cAvgEdge >= 0.20 ? 1 : 0);
                    if (strongClues == 0)
                        continue;
                }
            }

            var candidate = BuildCandidateFromCluster(
                cluster, width, height, pxToLat, pxToLon, options.Profile);

            // Local 2-cell halo contrast guard: suppresses uniform suburban/cottage sprawl without hurting industrial ruins
            if (!isCoarseZoom && cluster.Count > 0)
            {
                double haloMinSum = 0, haloEdgeSum = 0, haloDecaySum = 0, haloRustSum = 0;
                int haloCnt = 0;
                for (var hy = Math.Max(0, cMinGy - 2); hy <= Math.Min(rows - 1, cMaxGy + 2); hy++)
                {
                    for (var hx = Math.Max(0, cMinGx - 2); hx <= Math.Min(cols - 1, cMaxGx + 2); hx++)
                    {
                        if (cellSet.Contains((hx, hy))) continue;
                        haloMinSum += grid[hx, hy].MineralFrac;
                        haloEdgeSum += grid[hx, hy].EdgeDensity;
                        haloDecaySum += grid[hx, hy].DecayScore;
                        haloRustSum += grid[hx, hy].RustFrac;
                        haloCnt++;
                    }
                }
                if (haloCnt >= 8)
                {
                    var haloMin = haloMinSum / haloCnt;
                    var haloEdge = haloEdgeSum / haloCnt;
                    var haloDecay = haloDecaySum / haloCnt;
                    var haloRust = haloRustSum / haloCnt;
                    if (haloMin > 0.24 && haloEdge > 0.32 && haloDecay < 0.26 && haloRust < 0.10 &&
                        candidate.SignalRust < 0.20 && candidate.SignalDecay < 0.42 && candidate.SignalOvergrowth < 0.30)
                    {
                        candidate.ConfidencePercent = Math.Clamp(candidate.ConfidencePercent - 10, 8, 95);
                        candidate.NonAiConfidencePercent = candidate.ConfidencePercent;
                        if (candidate.ConfidencePercent < options.MinConfidence) continue;
                    }
                }
            }

            // Reject tiny micro-sheds/cars/gazebos at fine Z17/Z18 resolution
            var minFootprintM2 = options.Profile == "forest_bunker" ? 85.0 : 125.0;
            if (isFineZoom && !isCoarseZoom && candidate.EstimatedAreaM2 < minFootprintM2 && candidate.ConfidencePercent < 76)
                continue;

            if (options.ExcludeKnownObjects && existingObjects is { Count: > 0 })
            {
                var tooClose = existingObjects.Any(obj =>
                    GeoMath.HaversineDistanceM(candidate.Lat, candidate.Lon, obj.Lat, obj.Lon) <= options.KnownExclusionRadiusM);
                if (tooClose) continue;
            }

            rawCandidates.Add(candidate);
        }

        // 6. Non-maximum suppression: merge redundant detections within 42 m
        var deduped = new List<ReconCandidate>(rawCandidates.Count);
        foreach (var cand in rawCandidates.OrderByDescending(c => c.ConfidencePercent).ThenByDescending(c => c.EstimatedAreaM2))
        {
            var overlaps = deduped.Any(prev =>
                GeoMath.HaversineDistanceM(prev.Lat, prev.Lon, cand.Lat, cand.Lon) < (isCoarseZoom ? 85.0 : 42.0));
            if (!overlaps) deduped.Add(cand);
        }

        var maxLimit = gridTilesSize >= 9 ? 65 : 40;
        var sorted = deduped.Take(maxLimit).ToList();

        for (var i = 0; i < sorted.Count; i++)
        {
            sorted[i].Index = i + 1;
        }

        var topLeftLat = pxToLat(0);
        var topLeftLon = pxToLon(0);
        var botRightLat = pxToLat(height);
        var botRightLon = pxToLon(width);

        return new SatelliteScanResult
        {
            CenterLat = Math.Round(centerLat, 6),
            CenterLon = Math.Round(centerLon, 6),
            ScanZoom = zoom,
            GridTilesSize = gridTilesSize,
            MosaicWidthPx = width,
            MosaicHeightPx = height,
            AnalyzedTilesCount = analyzedTiles,
            CoverageWidthM = Math.Round(GeoMath.HaversineDistanceM(centerLat, topLeftLon, centerLat, botRightLon)),
            CoverageHeightM = Math.Round(GeoMath.HaversineDistanceM(topLeftLat, centerLon, botRightLat, centerLon)),
            MaxCellScore = maxScore,
            SnowCoverageFrac = Math.Round(sceneSnowFrac, 3),
            HeatmapCells = CompactHeatmapCells(heatCells, MaxHeatmapCells),
            Candidates = sorted,
        };
        }
        finally
        {
            ArrayPool<float>.Shared.Return(lum);
            ArrayPool<byte>.Shared.Return(pClass);
            ArrayPool<byte>.Shared.Return(pSubFlags);
        }
    }

    private static double ComputeProfileScore(CellMetrics c, string profile)
    {
        var structScore = c.EdgeDensity;
        var pureForestPenalty = c.VegFrac > 0.78 && structScore < 0.25 && c.ConcreteFrac < 0.08
            ? 0.30
            : 0.0;

        if (profile == "industrial")
        {
            var ind = Math.Max(
                structScore * 0.38 + c.RustFrac * 0.34 + c.DecayScore * 0.28,
                c.DecayScore * 0.54 + structScore * 0.32 + Math.Clamp(c.ConcreteFrac * 1.4, 0.0, 1.0) * 0.14);
            return Math.Clamp(ind + (c.RustFrac + c.DecayScore) * 0.05 - c.UniformRoofPenalty * 0.75 - pureForestPenalty, 0.0, 1.0);
        }

        if (profile == "overgrown_ruins")
        {
            var og = Math.Max(
                c.OvergrowthInterleave * 0.54 + structScore * 0.24 + c.DecayScore * 0.22,
                c.DecayScore * 0.52 + c.OvergrowthInterleave * 0.28 + structScore * 0.20);
            return Math.Clamp(og + (c.OvergrowthInterleave + c.RustFrac) * 0.05 - c.UniformRoofPenalty - pureForestPenalty * 0.75, 0.0, 1.0);
        }

        if (profile == "forest_bunker")
        {
            var fb = c.CanopyContrast * 0.48 + structScore * 0.28 + Math.Clamp(c.ConcreteFrac * 1.6, 0.0, 1.0) * 0.24;
            return Math.Clamp(fb + c.OvergrowthInterleave * 0.08 - c.UniformRoofPenalty - pureForestPenalty * 0.6, 0.0, 1.0);
        }

        // "all": Evaluate dominant physical abandonment regime grounded in structural concrete/decay/corrosion
        var collapsePath = c.DecayScore * 0.62 + structScore * 0.38;
        var overgrownPath = c.OvergrowthInterleave * 0.50 + structScore * 0.28 + c.DecayScore * 0.22;
        var industrialPath = c.RustFrac * 0.44 + structScore * 0.34 + c.DecayScore * 0.22;
        var bunkerPath = c.CanopyContrast * 0.42 + structScore * 0.30 + Math.Clamp(c.ConcreteFrac * 1.35, 0.0, 1.0) * 0.28;
        var dominantPath = Math.Max(Math.Max(collapsePath, overgrownPath), Math.Max(industrialPath, bunkerPath));
        var multiSynergy = (c.DecayScore + c.OvergrowthInterleave + c.RustFrac + c.CanopyContrast) * 0.05;

        return Math.Clamp(dominantPath + multiSynergy - c.UniformRoofPenalty - pureForestPenalty, 0.0, 1.0);
    }

    private static ReconCandidate BuildCandidateFromCluster(
        List<CellMetrics> cluster,
        int mosaicW,
        int mosaicH,
        Func<double, double> pxToLat,
        Func<double, double> pxToLon,
        string profile)
    {
        double weightSum = 0;
        double weightedPxX = 0, weightedPxY = 0;
        int minGx = int.MaxValue, maxGx = int.MinValue, minGy = int.MaxValue, maxGy = int.MinValue;
        double sumEdge = 0, sumRust = 0, sumVeg = 0, sumDecay = 0, sumCanopy = 0, maxScore = 0;
        var upscaledCount = 0;

        foreach (var c in cluster)
        {
            var w = Math.Max(0.1, c.SmoothedScore);
            weightSum += w;
            weightedPxX += (c.Gx + 0.5) * CellSizePx * w;
            weightedPxY += (c.Gy + 0.5) * CellSizePx * w;

            if (c.Gx < minGx) minGx = c.Gx;
            if (c.Gx > maxGx) maxGx = c.Gx;
            if (c.Gy < minGy) minGy = c.Gy;
            if (c.Gy > maxGy) maxGy = c.Gy;

            sumEdge += c.EdgeDensity;
            sumRust += c.RustFrac;
            sumVeg += c.OvergrowthInterleave;
            sumDecay += c.DecayScore;
            sumCanopy += c.CanopyContrast;
            if (c.IsUpscaled) upscaledCount++;
            if (c.SmoothedScore > maxScore) maxScore = c.SmoothedScore;
        }

        var count = cluster.Count;
        var avgScore = weightSum / count;
        var avgEdge = sumEdge / count;
        var avgRust = sumRust / count;
        var avgOvergrowth = sumVeg / count;
        var avgDecay = sumDecay / count;
        var avgCanopy = sumCanopy / count;
        var usedUpscaled = upscaledCount * 2 >= count;

        var centerPxX = weightedPxX / weightSum;
        var centerPxY = weightedPxY / weightSum;

        var boxLeftPx = minGx * CellSizePx;
        var boxTopPx = minGy * CellSizePx;
        var boxRightPx = Math.Min(mosaicW, (maxGx + 1) * CellSizePx);
        var boxBotPx = Math.Min(mosaicH, (maxGy + 1) * CellSizePx);

        var centerLat = pxToLat(centerPxY);
        var centerLon = pxToLon(centerPxX);
        var latTop = pxToLat(boxTopPx);
        var latBot = pxToLat(boxBotPx);
        var lonLeft = pxToLon(boxLeftPx);
        var lonRight = pxToLon(boxRightPx);

        var latMin = Math.Min(latTop, latBot);
        var latMax = Math.Max(latTop, latBot);
        var lonMin = Math.Min(lonLeft, lonRight);
        var lonMax = Math.Max(lonLeft, lonRight);

        var widthM = Math.Max(12.0, GeoMath.HaversineDistanceM(centerLat, lonMin, centerLat, lonMax));
        var lengthM = Math.Max(12.0, GeoMath.HaversineDistanceM(latMin, centerLon, latMax, centerLon));
        var areaM2 = Math.Round(widthM * lengthM * 0.78);

        // Padded satellite preview crop (at least 128x128 px centered around candidate)
        const int minCrop = 128;
        var pad = 32;
        var rawW = Math.Max(minCrop, (boxRightPx - boxLeftPx) + pad * 2);
        var rawH = Math.Max(minCrop, (boxBotPx - boxTopPx) + pad * 2);
        var side = Math.Min(Math.Max(rawW, rawH), Math.Min(mosaicW, mosaicH));
        var cropX = Math.Clamp((int)Math.Round(centerPxX - side / 2.0), 0, Math.Max(0, mosaicW - side));
        var cropY = Math.Clamp((int)Math.Round(centerPxY - side / 2.0), 0, Math.Max(0, mosaicH - side));

        var (title, category, iconId) = ClassifyCandidate(
            avgEdge, avgRust, avgOvergrowth, avgDecay, avgCanopy, areaM2, profile);

        var reasons = new List<string>();
        if (avgDecay >= 0.42) reasons.Add("Пробоины / фрагментация кровли");
        if (avgRust >= 0.25) reasons.Add("Следы коррозии / ржавчина");
        if (avgOvergrowth >= 0.28) reasons.Add("Зарастание контура");
        if (avgEdge >= 0.36) reasons.Add("Прямоугольная сетка стен и углов");
        if (avgCanopy >= 0.25) reasons.Add("Бетонная прогалина в массиве");
        if (usedUpscaled) reasons.Add("Пониженная точность: резервный зум (апскейл)");
        if (reasons.Count == 0) reasons.Add("Спектральная аномалия поверхности");

        // Calibrated logistic confidence over normalized evidence cues (avoids uncalibrated score saturation)
        var sizeBonus = Math.Min(0.04, Math.Max(0, count - 2) * 0.006);
        var activeSignals = (avgEdge >= 0.34 ? 1 : 0) + (avgRust >= 0.24 ? 1 : 0) + (avgOvergrowth >= 0.26 ? 1 : 0) + (avgDecay >= 0.40 ? 1 : 0);
        var synergyBonus = activeSignals >= 3 ? 0.04 : 0.0;
        var rawHeuristicScore = Math.Clamp(avgScore * 0.62 + maxScore * 0.38 + sizeBonus + synergyBonus, 0.0, 1.0);
        var calibrated01 = CalibrateScore01(rawHeuristicScore, usedUpscaled);
        var conf = Score01ToPercent(calibrated01, 10, 96);

        var polygon = new List<GeoPoint>
        {
            new() { Lat = Math.Round(latMax, 6), Lon = Math.Round(lonMin, 6) },
            new() { Lat = Math.Round(latMax, 6), Lon = Math.Round(lonRight, 6) },
            new() { Lat = Math.Round(latBot, 6), Lon = Math.Round(lonRight, 6) },
            new() { Lat = Math.Round(latBot, 6), Lon = Math.Round(lonMin, 6) },
        };

        var cropW = Math.Max(32, Math.Min(side, mosaicW - cropX));
        var cropH = Math.Max(32, Math.Min(side, mosaicH - cropY));
        var boxRelX = Math.Clamp((boxLeftPx - cropX) / (double)cropW, 0.04, 0.82);
        var boxRelY = Math.Clamp((boxTopPx - cropY) / (double)cropH, 0.04, 0.82);
        var maxRelW = Math.Max(0.10, 0.96 - boxRelX);
        var maxRelH = Math.Max(0.10, 0.96 - boxRelY);
        var boxRelW = Math.Clamp((boxRightPx - boxLeftPx) / (double)cropW, 0.10, maxRelW);
        var boxRelH = Math.Clamp((boxBotPx - boxTopPx) / (double)cropH, 0.10, maxRelH);

        return new ReconCandidate
        {
            Id = $"recon-{Guid.NewGuid():N}"[..14],
            Title = title,
            Category = category,
            IconId = iconId,
            ConfidencePercent = conf,
            NonAiConfidencePercent = conf,
            RawHeuristicScore = Math.Round(rawHeuristicScore, 4),
            Lat = Math.Round(centerLat, 6),
            Lon = Math.Round(centerLon, 6),
            LatMin = Math.Round(latMin, 6),
            LatMax = Math.Round(latMax, 6),
            LonMin = Math.Round(lonMin, 6),
            LonMax = Math.Round(lonMax, 6),
            EstimatedAreaM2 = areaM2,
            EstimatedWidthM = Math.Round(widthM),
            EstimatedLengthM = Math.Round(lengthM),
            SignalEdges = Math.Round(avgEdge, 3),
            SignalRust = Math.Round(avgRust, 3),
            SignalOvergrowth = Math.Round(avgOvergrowth, 3),
            SignalDecay = Math.Round(avgDecay, 3),
            Reasons = reasons,
            CropX = cropX,
            CropY = cropY,
            CropW = cropW,
            CropH = cropH,
            BoxRelX = boxRelX,
            BoxRelY = boxRelY,
            BoxRelW = boxRelW,
            BoxRelH = boxRelH,
            UsedUpscaledFallback = usedUpscaled,
            Polygon = polygon,
        };
    }

    public static double CalibrateScore01(double rawEvidenceScore, bool usedUpscaledFallback = false)
    {
        var logit = (rawEvidenceScore - 0.52) * 4.6 - (usedUpscaledFallback ? 0.36 : 0.0);
        return Math.Clamp(1.0 / (1.0 + Math.Exp(-logit)), 0.06, 0.97);
    }

    public static double BlendHeuristicAndModelScore(double heuristicScore01, double modelProb01, double modelWeight = 0.58)
    {
        var h = Math.Clamp(heuristicScore01, 0.02, 0.98);
        var m = Math.Clamp(modelProb01, 0.02, 0.98);
        var w = Math.Clamp(modelWeight, 0.0, 1.0);
        var logitH = Math.Log(h / (1.0 - h));
        var logitM = Math.Log(m / (1.0 - m));
        var fusedLogit = logitH * (1.0 - w) + logitM * w;
        return Math.Clamp(1.0 / (1.0 + Math.Exp(-fusedLogit)), 0.04, 0.98);
    }

    public static int Score01ToPercent(double score01, int min = 8, int max = 98)
        => (int)Math.Clamp(Math.Round(score01 * 100.0), min, max);

    public static int ApplyLogitDelta(int currentConfidencePercent, int effectiveDelta, int min = 8, int max = 98)
    {
        if (effectiveDelta == 0) return Math.Clamp(currentConfidencePercent, min, max);
        var p = Math.Clamp(currentConfidencePercent / 100.0, 0.03, 0.97);
        var logit = Math.Log(p / (1.0 - p)) + (effectiveDelta / 22.0);
        var next = 1.0 / (1.0 + Math.Exp(-logit));
        return Score01ToPercent(next, min, max);
    }

    private static (string title, string category, string iconId) ClassifyCandidate(
        double edge, double rust, double overgrowth, double decay, double canopy, double areaM2, string profile)
    {
        if (profile == "forest_bunker" || (canopy >= 0.30 && areaM2 < 650))
        {
            return ("Предп. спецобъект / оголовок в массиве", "bunker", "bunker");
        }
        if (canopy >= 0.28 && areaM2 >= 650 && decay < 0.35 && rust < 0.24)
        {
            return ("Заросший бетонный корпус в массиве", "ruins", "sanatorium");
        }
        if (rust >= 0.35 && areaM2 >= 1400)
        {
            return ("Предп. заброшенный цех / ангар", "industrial", "factory");
        }
        if (overgrowth >= 0.38 && decay >= 0.42)
        {
            return areaM2 >= 2200
                ? ("Заросшая промплощадка / руины", "ruins", "ruins")
                : ("Заросший корпус / фундамент", "ruins", "sanatorium");
        }
        if (decay >= 0.52 && edge >= 0.34)
        {
            return ("Разрушенная кровля / недострой", "ruins", "crane");
        }
        if (areaM2 >= 3500 && edge >= 0.32)
        {
            return ("Крупная техногенная зона", "industrial", "warehouse");
        }
        if (rust >= 0.26)
        {
            return ("Ветхая постройка (коррозия)", "industrial", "workshop");
        }
        return ("Подозрительная структура на снимке", "ruins", "building");
    }

    public static string BuildOverpassQuery(double south, double west, double north, double east)
    {
        var bbox = string.Create(
            CultureInfo.InvariantCulture,
            $"{south:F5},{west:F5},{north:F5},{east:F5}");
        var sb = new StringBuilder();
        sb.Append("[out:json][timeout:18];(");
        sb.Append($"nwr[~\"^(abandoned|disused|ruins)(:|$)\"~\".\"]({bbox});");
        sb.Append($"nwr[\"building\"~\"ruins|collapsed\"]({bbox});");
        sb.Append($"nwr[\"landuse\"=\"brownfield\"]({bbox});");
        sb.Append($"nwr[\"military\"=\"bunker\"]({bbox});");
        sb.Append($"nwr[\"historic\"=\"ruins\"]({bbox});");
        sb.Append($"way[\"building\"~\"apartments|school|hospital|commercial|retail|office|university|supermarket|mall|house|detached|residential|garage|garages|warehouse|logistics|greenhouse|civic|kindergarten\"]({bbox});");
        sb.Append($"nwr[\"landuse\"~\"residential|allotments|cemetery|farmland|orchard|commercial|retail|railway\"]({bbox});");
        sb.Append($"way[\"amenity\"~\"parking|school|hospital|kindergarten|university\"]({bbox});");
        sb.Append($"nwr[\"railway\"~\"yard|station|turntable\"]({bbox});");
        sb.Append($"nwr[\"power\"~\"tower|substation\"]({bbox});");
        sb.Append(");out center tags 1200;");
        return sb.ToString();
    }

    public static List<OsmFeatureHint> ParseOverpassJson(string json)
    {
        var list = new List<OsmFeatureHint>();
        if (string.IsNullOrWhiteSpace(json)) return list;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("elements", out var elements) || elements.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var el in elements.EnumerateArray())
            {
                double lat = 0, lon = 0;
                if (el.TryGetProperty("lat", out var latProp) && el.TryGetProperty("lon", out var lonProp))
                {
                    lat = latProp.GetDouble();
                    lon = lonProp.GetDouble();
                }
                else if (el.TryGetProperty("center", out var centerEl) &&
                         centerEl.TryGetProperty("lat", out var clat) &&
                         centerEl.TryGetProperty("lon", out var clon))
                {
                    lat = clat.GetDouble();
                    lon = clon.GetDouble();
                }
                else continue;

                if (!GeoMath.IsValidCoordinate(lat, lon)) continue;
                if (!el.TryGetProperty("tags", out var tagsEl) || tagsEl.ValueKind != JsonValueKind.Object) continue;

                var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in tagsEl.EnumerateObject())
                {
                    tags[prop.Name] = prop.Value.ToString();
                }

                var hasPrefixAbandonedTag = tags.Any(kv =>
                    !kv.Value.Equals("no", StringComparison.OrdinalIgnoreCase) &&
                    (kv.Key.Equals("abandoned", StringComparison.OrdinalIgnoreCase)
                     || kv.Key.Equals("disused", StringComparison.OrdinalIgnoreCase)
                     || kv.Key.Equals("ruins", StringComparison.OrdinalIgnoreCase)
                     || kv.Key.StartsWith("abandoned:", StringComparison.OrdinalIgnoreCase)
                     || kv.Key.StartsWith("disused:", StringComparison.OrdinalIgnoreCase)
                     || kv.Key.StartsWith("ruins:", StringComparison.OrdinalIgnoreCase)));

                var isAbandoned = hasPrefixAbandonedTag
                    || (tags.TryGetValue("building", out var bVal) &&
                        (bVal.Equals("ruins", StringComparison.OrdinalIgnoreCase) || bVal.Equals("collapsed", StringComparison.OrdinalIgnoreCase)))
                    || (tags.TryGetValue("landuse", out var lVal) && lVal.Equals("brownfield", StringComparison.OrdinalIgnoreCase))
                    || (tags.TryGetValue("military", out var mVal) && mVal.Equals("bunker", StringComparison.OrdinalIgnoreCase))
                    || (tags.TryGetValue("historic", out var hVal) && hVal.Equals("ruins", StringComparison.OrdinalIgnoreCase));

                var isDenseUrbanCivic = !isAbandoned && (
                    (tags.TryGetValue("building", out var ub) &&
                     ub is "apartments" or "school" or "hospital" or "commercial" or "retail"
                         or "civic" or "kindergarten" or "office" or "university" or "supermarket" or "mall"
                         or "warehouse" or "logistics")
                    || (tags.TryGetValue("amenity", out var uam) && uam is "school" or "hospital" or "kindergarten" or "university"));

                var isActiveCivic = !isAbandoned && tags.TryGetValue("building", out var ab) &&
                    ab is "apartments" or "school" or "hospital" or "commercial" or "retail" or "office" or "university" or "supermarket" or "mall"
                        or "house" or "detached" or "residential" or "garage" or "garages"
                        or "warehouse" or "logistics" or "greenhouse" or "civic" or "kindergarten";

                var isNonAbandonedLanduse = !isAbandoned && (
                    (tags.TryGetValue("landuse", out var lu) && lu is "residential" or "allotments" or "cemetery" or "farmland" or "orchard" or "commercial" or "retail" or "railway")
                    || (tags.TryGetValue("amenity", out var am) && am is "parking" or "school" or "hospital" or "kindergarten" or "university"));

                var isActiveInfra = !isAbandoned && (
                    (tags.TryGetValue("railway", out var rw) && rw is "yard" or "station" or "turntable")
                    || (tags.TryGetValue("power", out var pw) && pw is "tower" or "substation"));

                var name = tags.TryGetValue("name", out var n) && !string.IsNullOrWhiteSpace(n)
                    ? n.Trim()
                    : (isAbandoned ? "Объект OSM (забр./руины)" : (isActiveInfra ? "Ж/Д или энергообъект OSM" : (isNonAbandonedLanduse ? "Жилая/хоз. зона OSM" : "Активное здание OSM")));

                var summary = string.Join(", ", tags
                    .Where(kv => kv.Key is "abandoned" or "disused" or "ruins" or "building" or "landuse" or "military" or "historic" or "amenity" or "railway" or "power"
                                 || kv.Key.StartsWith("abandoned:", StringComparison.OrdinalIgnoreCase)
                                 || kv.Key.StartsWith("disused:", StringComparison.OrdinalIgnoreCase)
                                 || kv.Key.StartsWith("ruins:", StringComparison.OrdinalIgnoreCase))
                    .Select(kv => $"{kv.Key}={kv.Value}"));

                list.Add(new OsmFeatureHint(name, lat, lon, isAbandoned, isActiveCivic, summary, isNonAbandonedLanduse, isDenseUrbanCivic, isActiveInfra));
            }
        }
        catch
        {
            // Ignore malformed Overpass JSON
        }

        return list;
    }

    public static void ApplyOsmCrossCheck(
        IReadOnlyList<ReconCandidate> candidates,
        IReadOnlyList<OsmFeatureHint> osmFeatures)
    {
        if (candidates.Count == 0 || osmFeatures.Count == 0) return;

        foreach (var cand in candidates)
        {
            OsmFeatureHint? nearestAbandoned = null;
            double bestAbDist = 90.0;
            OsmFeatureHint? nearestInfra = null;
            double bestInfraDist = 65.0;
            OsmFeatureHint? nearestActive = null;
            double bestActDist = 55.0;
            OsmFeatureHint? nearestLanduse = null;
            double bestLuDist = 95.0;

            var nearbyActiveCount = 0;
            var hasDenseUrbanContext = false;

            foreach (var f in osmFeatures)
            {
                var d = GeoMath.HaversineDistanceM(cand.Lat, cand.Lon, f.Lat, f.Lon);
                if (!f.IsAbandonedOrRuins && (f.IsActiveCivicOrResidential || f.IsDenseUrbanCivic))
                {
                    if (d <= 350.0) nearbyActiveCount++;
                    if (f.IsDenseUrbanCivic && d <= 420.0) hasDenseUrbanContext = true;
                }

                if (f.IsAbandonedOrRuins && d < bestAbDist)
                {
                    bestAbDist = d;
                    nearestAbandoned = f;
                }
                else if (f.IsActiveInfrastructure && d < bestInfraDist)
                {
                    bestInfraDist = d;
                    nearestInfra = f;
                }
                else if (f.IsActiveCivicOrResidential && d < bestActDist)
                {
                    bestActDist = d;
                    nearestActive = f;
                }
                else if (f.IsNonAbandonedLanduse && d < bestLuDist)
                {
                    bestLuDist = d;
                    nearestLanduse = f;
                }
            }

            if (nearestAbandoned is not null)
            {
                cand.ConfidencePercent = ApplyLogitDelta(cand.ConfidencePercent, +20, 10, 99);
                if (cand.NonAiConfidencePercent.HasValue)
                    cand.NonAiConfidencePercent = ApplyLogitDelta(cand.NonAiConfidencePercent.Value, +20, 10, 99);
                cand.OsmBoosted = true;
                cand.OsmNote = $"OSM подтверждает ({Math.Round(bestAbDist)} м): {nearestAbandoned.Name} [{nearestAbandoned.TagSummary}]";
                if (!cand.Reasons.Contains("Подтверждено тегами OSM"))
                    cand.Reasons.Insert(0, "Подтверждено тегами OSM");
            }
            else if (nearestInfra is not null)
            {
                var delta = nearestInfra.TagSummary.Contains("railway", StringComparison.OrdinalIgnoreCase) ? -24 : -22;
                cand.ConfidencePercent = ApplyLogitDelta(cand.ConfidencePercent, delta, 8, 95);
                if (cand.NonAiConfidencePercent.HasValue)
                    cand.NonAiConfidencePercent = ApplyLogitDelta(cand.NonAiConfidencePercent.Value, delta, 8, 95);
                cand.OsmNote = $"OSM: ж/д или энергоинфраструктура ({nearestInfra.TagSummary})";
            }
            else if (nearestActive is not null)
            {
                // Do not wipe out abandoned villages just because of a mapped building=house in sparse rural context
                var isDenseUrban = hasDenseUrbanContext || nearestActive.IsDenseUrbanCivic || nearbyActiveCount >= 5;
                var delta = isDenseUrban ? -18 : -4;
                cand.ConfidencePercent = ApplyLogitDelta(cand.ConfidencePercent, delta, 8, 95);
                if (cand.NonAiConfidencePercent.HasValue)
                    cand.NonAiConfidencePercent = ApplyLogitDelta(cand.NonAiConfidencePercent.Value, delta, 8, 95);
                cand.OsmNote = isDenseUrban
                    ? $"OSM: городская активная застройка ({nearestActive.TagSummary})"
                    : $"OSM: сельская/одиночная постройка ({nearestActive.TagSummary}, штраф смягчён)";
            }
            else if (nearestLanduse is not null)
            {
                var isDenseResidential = hasDenseUrbanContext || nearbyActiveCount >= 5;
                var delta = isDenseResidential ? -20 : -5;
                cand.ConfidencePercent = ApplyLogitDelta(cand.ConfidencePercent, delta, 8, 95);
                if (cand.NonAiConfidencePercent.HasValue)
                    cand.NonAiConfidencePercent = ApplyLogitDelta(cand.NonAiConfidencePercent.Value, delta, 8, 95);
                cand.OsmNote = isDenseResidential
                    ? $"OSM: плотная жилая / хоз. зона ({nearestLanduse.TagSummary})"
                    : $"OSM: сельская жилая зона ({nearestLanduse.TagSummary}, штраф смягчён)";
            }
        }
    }

    public static WaybackReleaseInfo? ParseWaybackConfigJson(
        string json,
        int targetYearsAgo = 5,
        DateTimeOffset? referenceNow = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var releases = new List<WaybackReleaseInfo>();

            void TryReadItem(JsonElement el, int fallbackNum)
            {
                if (el.ValueKind != JsonValueKind.Object) return;
                var releaseNum = fallbackNum;
                if (el.TryGetProperty("releaseNum", out var rnProp) && rnProp.TryGetInt32(out var rn))
                    releaseNum = rn;
                if (releaseNum <= 0) return;

                var itemUrl = el.TryGetProperty("itemURL", out var urlProp) ? urlProp.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(itemUrl))
                {
                    itemUrl = $"https://wayback.maptiles.arcgis.com/arcgis/rest/services/World_Imagery/WMTS/1.0.0/default028mm/MapServer/tile/{releaseNum}/{{level}}/{{row}}/{{col}}";
                }

                var label = el.TryGetProperty("releaseDateLabel", out var lblProp)
                    ? lblProp.GetString() ?? ""
                    : "";
                long epochMs = 0;
                if (el.TryGetProperty("releaseDate", out var rdProp) && rdProp.ValueKind == JsonValueKind.Number && rdProp.TryGetInt64(out var ms))
                {
                    epochMs = ms;
                }
                if (string.IsNullOrWhiteSpace(label) && epochMs > 0)
                {
                    label = DateTimeOffset.FromUnixTimeMilliseconds(epochMs).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                }
                else if (string.IsNullOrWhiteSpace(label) && el.TryGetProperty("itemTitle", out var titleProp))
                {
                    label = titleProp.GetString() ?? releaseNum.ToString(CultureInfo.InvariantCulture);
                }

                if (epochMs == 0 && !string.IsNullOrWhiteSpace(label) && DateTimeOffset.TryParse(label, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedDt))
                {
                    epochMs = parsedDt.ToUnixTimeMilliseconds();
                }

                releases.Add(new WaybackReleaseInfo(releaseNum, string.IsNullOrWhiteSpace(label) ? $"#{releaseNum}" : label, itemUrl, epochMs));
            }

            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    var keyNum = int.TryParse(prop.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
                    TryReadItem(prop.Value, keyNum);
                }
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    TryReadItem(item, 0);
                }
            }

            if (releases.Count == 0) return null;

            var now = referenceNow ?? DateTimeOffset.UtcNow;
            var targetMs = now.AddYears(-Math.Clamp(targetYearsAgo, 1, 12)).ToUnixTimeMilliseconds();
            var dated = releases.Where(r => r.ReleaseEpochMs > 0).ToList();
            if (dated.Count > 0)
            {
                // Prefer releases older than ~2 years and closest to targetYearsAgo
                var maxAllowedMs = now.AddYears(-2).ToUnixTimeMilliseconds();
                var eligible = dated.Where(r => r.ReleaseEpochMs <= maxAllowedMs).ToList();
                var pool = eligible.Count > 0 ? eligible : dated;
                return pool.OrderBy(r => Math.Abs(r.ReleaseEpochMs - targetMs)).First();
            }

            // Fallback: pick oldest third by ReleaseNum
            var ordered = releases.OrderBy(r => r.ReleaseNum).ToList();
            return ordered[Math.Min(ordered.Count - 1, Math.Max(0, ordered.Count / 3))];
        }
        catch
        {
            return null;
        }
    }

    public static string BuildWaybackTileUrl(WaybackReleaseInfo release, int z, int x, int y)
    {
        var maxTile = 1 << Math.Clamp(z, 1, 20);
        var wrappedX = ((x % maxTile) + maxTile) % maxTile;
        var tpl = string.IsNullOrWhiteSpace(release.ItemUrlTemplate)
            ? $"https://wayback.maptiles.arcgis.com/arcgis/rest/services/World_Imagery/WMTS/1.0.0/default028mm/MapServer/tile/{release.ReleaseNum}/{{level}}/{{row}}/{{col}}"
            : release.ItemUrlTemplate;

        return tpl
            .Replace("{level}", z.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{row}", y.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{col}", wrappedX.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{z}", z.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{y}", y.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{x}", wrappedX.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsVegetationOrShadowPixel(int b, int g, int r, float l, float lRaw)
    {
        var exg = (2 * g) - r - b;
        var isVeg = (exg > 11 && g >= r + 1 && g >= b + 4 && l > 24f && l < 218f)
            || (g > r && g > b + 10 && exg > 8 && l > 26f && l < 178f)
            || (g >= r + 12 && b >= r + 8 && g >= b - 8 && l > 24f && l < 170f);
        if (isVeg) return true;
        return lRaw < 68f && ((g >= r + 5 && g >= b - 3 && exg >= 7) || (g >= r + 12 && (b - g) <= 12));
    }

    private static bool TrySampleMosaicPixel(
        IReadOnlyDictionary<(int tx, int ty), byte[]> tiles,
        int minTx,
        int minTy,
        int cols,
        int rows,
        int px,
        int py,
        out byte b,
        out byte g,
        out byte r,
        out float lum)
    {
        b = 0; g = 0; r = 0; lum = 0f;
        if (px < 0 || py < 0 || px >= cols * 256 || py >= rows * 256) return false;
        var tx = minTx + (px >> 8);
        var ty = minTy + (py >> 8);
        if (!tiles.TryGetValue((tx, ty), out var buf) || buf.Length < 256 * 256 * 4) return false;
        var lx = px & 255;
        var ly = py & 255;
        var bi = ((ly << 8) + lx) * 4;
        b = buf[bi];
        g = buf[bi + 1];
        r = buf[bi + 2];
        lum = 0.114f * b + 0.587f * g + 0.299f * r;
        return true;
    }

    private static double SampleGradientMag(
        IReadOnlyDictionary<(int tx, int ty), byte[]> tiles,
        int minTx,
        int minTy,
        int cols,
        int rows,
        int px,
        int py)
    {
        if (!TrySampleMosaicPixel(tiles, minTx, minTy, cols, rows, px - 1, py, out _, out _, out _, out var lL)) return -1.0;
        if (!TrySampleMosaicPixel(tiles, minTx, minTy, cols, rows, px + 1, py, out _, out _, out _, out var lR)) return -1.0;
        if (!TrySampleMosaicPixel(tiles, minTx, minTy, cols, rows, px, py - 1, out _, out _, out _, out var lT)) return -1.0;
        if (!TrySampleMosaicPixel(tiles, minTx, minTy, cols, rows, px, py + 1, out _, out _, out _, out var lB)) return -1.0;
        return Math.Abs(lR - lL) + Math.Abs(lB - lT);
    }

    public static (int ConfidenceDelta, string? Note, bool Confirmed) VerifyCandidateAcrossTime(
        ReconCandidate currentCandidate,
        IReadOnlyDictionary<(int tx, int ty), byte[]> historicalTiles,
        int minTx,
        int minTy,
        int cols,
        int rows,
        int zoom,
        ReconScanOptions baseOptions,
        string? releaseLabel = null,
        IReadOnlyDictionary<(int tx, int ty), byte[]>? currentTiles = null)
    {
        if (historicalTiles.Count == 0) return (0, null, false);
        var tagDate = string.IsNullOrWhiteSpace(releaseLabel) ? "Wayback" : $"Wayback {releaseLabel}";

        // Direct shift-tolerant pixel & gradient patch change detection when current tiles are available
        if (currentTiles is { Count: > 0 } &&
            GeoMath.IsValidCoordinate(currentCandidate.LatMin, currentCandidate.LonMin) &&
            GeoMath.IsValidCoordinate(currentCandidate.LatMax, currentCandidate.LonMax))
        {
            var mosaicW = cols * 256;
            var mosaicH = rows * 256;
            var rawLeft = (int)Math.Floor((GeoMath.LonToTileX(currentCandidate.LonMin, zoom) - minTx) * 256.0);
            var rawRight = (int)Math.Ceiling((GeoMath.LonToTileX(currentCandidate.LonMax, zoom) - minTx) * 256.0);
            var rawTop = (int)Math.Floor((GeoMath.LatToTileY(currentCandidate.LatMax, zoom) - minTy) * 256.0);
            var rawBot = (int)Math.Ceiling((GeoMath.LatToTileY(currentCandidate.LatMin, zoom) - minTy) * 256.0);

            if (rawRight < rawLeft) (rawLeft, rawRight) = (rawRight, rawLeft);
            if (rawBot < rawTop) (rawTop, rawBot) = (rawBot, rawTop);

            // Pad slightly so registration captures perimeter walls cleanly
            var cx = (rawLeft + rawRight) / 2;
            var cy = (rawTop + rawBot) / 2;
            var halfW = Math.Clamp(((rawRight - rawLeft) / 2) + 8, 16, 128);
            var halfH = Math.Clamp(((rawBot - rawTop) / 2) + 8, 16, 128);
            var x0 = Math.Clamp(cx - halfW, 5, Math.Max(5, mosaicW - 6));
            var x1 = Math.Clamp(cx + halfW, x0 + 1, Math.Max(x0 + 1, mosaicW - 6));
            var y0 = Math.Clamp(cy - halfH, 5, Math.Max(5, mosaicH - 6));
            var y1 = Math.Clamp(cy + halfH, y0 + 1, Math.Max(y0 + 1, mosaicH - 6));

            var areaPx = (x1 - x0) * (y1 - y0);
            var regStep = areaPx > 12000 ? 4 : 2;

            // 1. Find alignment shift (bestDx, bestDy) in [-4..+4] px via gradient magnitude similarity
            int bestDx = 0, bestDy = 0;
            var bestAlignScore = -1.0;
            for (var dy = -4; dy <= 4; dy += 2)
            {
                for (var dx = -4; dx <= 4; dx += 2)
                {
                    double sumDot = 0, sumA2 = 0, sumB2 = 0;
                    var valid = 0;
                    for (var y = y0; y <= y1; y += regStep)
                    {
                        for (var x = x0; x <= x1; x += regStep)
                        {
                            var gc = SampleGradientMag(currentTiles, minTx, minTy, cols, rows, x, y);
                            if (gc < 0) continue;
                            var gh = SampleGradientMag(historicalTiles, minTx, minTy, cols, rows, x + dx, y + dy);
                            if (gh < 0) continue;
                            sumDot += gc * gh;
                            sumA2 += gc * gc;
                            sumB2 += gh * gh;
                            valid++;
                        }
                    }
                    if (valid < 16) continue;
                    var denom = Math.Sqrt(sumA2 * sumB2);
                    var sim = denom > 1e-3 ? sumDot / denom : 0.0;
                    if (sim > bestAlignScore)
                    {
                        bestAlignScore = sim;
                        bestDx = dx;
                        bestDy = dy;
                    }
                }
            }

            // Refine +/-1 px around coarse shift
            var coarseDx = bestDx;
            var coarseDy = bestDy;
            for (var dy = coarseDy - 1; dy <= coarseDy + 1; dy++)
            {
                for (var dx = coarseDx - 1; dx <= coarseDx + 1; dx++)
                {
                    if (dx < -4 || dx > 4 || dy < -4 || dy > 4) continue;
                    if (dx == coarseDx && dy == coarseDy) continue;
                    double sumDot = 0, sumA2 = 0, sumB2 = 0;
                    var valid = 0;
                    for (var y = y0; y <= y1; y += regStep)
                    {
                        for (var x = x0; x <= x1; x += regStep)
                        {
                            var gc = SampleGradientMag(currentTiles, minTx, minTy, cols, rows, x, y);
                            if (gc < 0) continue;
                            var gh = SampleGradientMag(historicalTiles, minTx, minTy, cols, rows, x + dx, y + dy);
                            if (gh < 0) continue;
                            sumDot += gc * gh;
                            sumA2 += gc * gc;
                            sumB2 += gh * gh;
                            valid++;
                        }
                    }
                    if (valid < 16) continue;
                    var denom = Math.Sqrt(sumA2 * sumB2);
                    var sim = denom > 1e-3 ? sumDot / denom : 0.0;
                    if (sim > bestAlignScore)
                    {
                        bestAlignScore = sim;
                        bestDx = dx;
                        bestDy = dy;
                    }
                }
            }

            // 2. Collect paired patch statistics at aligned offset (bestDx, bestDy)
            var evalStep = areaPx > 22000 ? 2 : 1;
            var expectedSamples = Math.Max(1, ((x1 - x0) / evalStep + 1) * ((y1 - y0) / evalStep + 1));
            var samples = new List<(float Lc, float Lh, bool VegC, bool VegH)>(Math.Min(expectedSamples, 16384));
            double sumLc = 0, sumLc2 = 0, sumLh = 0, sumLh2 = 0;
            double sumGc = 0, sumGh = 0, sumGcGh = 0, sumGc2 = 0, sumGh2 = 0;
            int vegC = 0, vegH = 0, darkC = 0, darkH = 0, nonVegC = 0, nonVegH = 0, histStrongEdge = 0;

            for (var y = y0; y <= y1; y += evalStep)
            {
                for (var x = x0; x <= x1; x += evalStep)
                {
                    if (!TrySampleMosaicPixel(currentTiles, minTx, minTy, cols, rows, x, y, out var bc, out var gcPx, out var rc, out var lc))
                        continue;
                    if (!TrySampleMosaicPixel(historicalTiles, minTx, minTy, cols, rows, x + bestDx, y + bestDy, out var bh, out var ghPx, out var rh, out var lh))
                        continue;

                    var isVegC = IsVegetationOrShadowPixel(bc, gcPx, rc, lc, lc);
                    var isVegH = IsVegetationOrShadowPixel(bh, ghPx, rh, lh, lh);
                    if (isVegC) vegC++; else { nonVegC++; if (lc < 72f) darkC++; }
                    if (isVegH) vegH++; else { nonVegH++; if (lh < 72f) darkH++; }

                    var gradC = SampleGradientMag(currentTiles, minTx, minTy, cols, rows, x, y);
                    var gradH = SampleGradientMag(historicalTiles, minTx, minTy, cols, rows, x + bestDx, y + bestDy);
                    if (gradC >= 0 && gradH >= 0)
                    {
                        sumGc += gradC;
                        sumGh += gradH;
                        sumGcGh += gradC * gradH;
                        sumGc2 += gradC * gradC;
                        sumGh2 += gradH * gradH;
                        if (gradH > 68.0) histStrongEdge++;
                    }

                    sumLc += lc;
                    sumLc2 += lc * lc;
                    sumLh += lh;
                    sumLh2 += lh * lh;
                    samples.Add((lc, lh, isVegC, isVegH));
                }
            }

            if (samples.Count >= Math.Max(48, expectedSamples / 3))
            {
                var n = samples.Count;
                var meanLc = sumLc / n;
                var meanLh = sumLh / n;
                var stdC = Math.Sqrt(Math.Max(1.0, (sumLc2 / n) - meanLc * meanLc));
                var stdH = Math.Sqrt(Math.Max(1.0, (sumLh2 / n) - meanLh * meanLh));

                var meanGc = sumGc / n;
                var meanGh = sumGh / n;
                var varGc = Math.Max(1e-3, (sumGc2 / n) - meanGc * meanGc);
                var varGh = Math.Max(1e-3, (sumGh2 / n) - meanGh * meanGh);
                var structCorr = ((sumGcGh / n) - meanGc * meanGh) / Math.Sqrt(varGc * varGh);

                var vegFracC = (double)vegC / n;
                var vegFracH = (double)vegH / n;
                var vegGain = vegFracC - vegFracH;

                var darkFracC = nonVegC > 0 ? (double)darkC / nonVegC : 0.0;
                var darkFracH = nonVegH > 0 ? (double)darkH / nonVegH : 0.0;
                var darkGain = darkFracC - darkFracH;
                var histEdgeFrac = (double)histStrongEdge / n;

                // Measure two-way object turnover on non-vegetation pixels (moving semi-trailers / containers / railcars)
                int appearedBright = 0, disappearedBright = 0, bothNonVeg = 0;
                foreach (var s in samples)
                {
                    if (s.VegC || s.VegH) continue;
                    bothNonVeg++;
                    var zc = (s.Lc - meanLc) / stdC;
                    var zh = (s.Lh - meanLh) / stdH;
                    var dz = zc - zh;
                    if (dz > 1.05) appearedBright++;
                    else if (dz < -1.05) disappearedBright++;
                }
                var appFrac = bothNonVeg >= 24 ? (double)appearedBright / bothNonVeg : 0.0;
                var disFrac = bothNonVeg >= 24 ? (double)disappearedBright / bothNonVeg : 0.0;
                var twoWayTurnover = Math.Min(appFrac, disFrac);

                // Case A: Active vehicle/container yard turnover (objects moved both in and out while vegetation stayed low)
                if (twoWayTurnover >= 0.065
                    && vegGain < 0.05
                    && vegFracC < 0.14
                    && currentCandidate.SignalOvergrowth < 0.35
                    && currentCandidate.SignalRust < 0.55)
                {
                    return (-14, $"Динамика {tagDate}: смена техники/грузов на площадке (активный двор)", false);
                }

                // Case B: Brand-new structure built over historical forest / bare field
                if ((vegFracH >= 0.42 && vegGain <= -0.16 && currentCandidate.SignalDecay < 0.55)
                    || (histEdgeFrac < 0.10 && structCorr < 0.24 && vegFracH >= 0.25 && currentCandidate.SignalDecay < 0.48 && currentCandidate.SignalRust < 0.18))
                {
                    return (-12, $"Динамика {tagDate}: свежая застройка (в архиве был лес/пустырь)", false);
                }

                // Case C: Progressive roof collapse / hole formation on aligned structural walls
                if ((structCorr >= 0.26 || histEdgeFrac >= 0.14)
                    && (darkGain >= 0.065 || (stdC - stdH >= 9.0 && darkFracC >= 0.06))
                    && twoWayTurnover < 0.065)
                {
                    var pctBump = Math.Max(5, (int)Math.Round(Math.Max(darkGain * 100.0, (stdC - stdH) * 1.4)));
                    return (+12, $"Динамика {tagDate}: прогресс разрушений (+{pctBump}%)", true);
                }

                // Case D: Progressive vegetation encroachment on persistent walls
                if ((structCorr >= 0.24 || histEdgeFrac >= 0.14) && vegGain >= 0.065 && twoWayTurnover < 0.065)
                {
                    return (+10, $"Динамика {tagDate}: контур зарос на +{Math.Round(vegGain * 100.0)}%", true);
                }

                // Case E: Persistent long-term ruins with aligned geometry across dates
                if ((structCorr >= 0.34 || (histEdgeFrac >= 0.18 && darkFracH >= 0.06))
                    && twoWayTurnover < 0.055
                    && (currentCandidate.SignalDecay >= 0.34 || currentCandidate.SignalOvergrowth >= 0.28 || currentCandidate.SignalRust >= 0.22))
                {
                    return (+8, $"{tagDate}: стационарные руины подтверждены по снимкам", true);
                }

                // Case F: Smooth intact roof unchanged across 5 years
                if (structCorr >= 0.42 && Math.Abs(vegGain) < 0.05 && Math.Abs(darkGain) < 0.04
                    && stdC < 28.0 && currentCandidate.SignalDecay < 0.34 && currentCandidate.SignalRust < 0.14)
                {
                    return (-8, $"{tagDate}: целая кровля без признаков разрушения за ~5 лет", false);
                }

                return (0, $"{tagDate}: попиксельная сверка без явных изменений", false);
            }
        }

        // Fallback when paired currentTiles mosaic is not provided or incomplete
        var patches = new List<ReconTilePatch>(historicalTiles.Count);
        foreach (var kv in historicalTiles)
        {
            patches.Add(new ReconTilePatch(kv.Key.tx, kv.Key.ty, 256, 256, kv.Value));
        }

        var probeOpts = new ReconScanOptions
        {
            Profile = baseOptions.Profile,
            SatelliteSource = baseOptions.SatelliteSource,
            PreferFreshImagery = false,
            VerifyWithSecondarySource = false,
            ScanZoom = zoom,
            GridTilesSize = Math.Max(cols, rows),
            MinConfidence = 28,
            ExcludeKnownObjects = false,
        };

        var histRes = AnalyzeTileMosaicRect(patches, minTx, minTy, cols, rows, zoom, probeOpts);
        double bestHistScore = 0.0, bestHistStruct = 0.0, bestHistDecay = 0.0, bestHistOvergrowth = 0.0;
        var foundCell = false;

        foreach (var hc in histRes.HeatmapCells)
        {
            if (GeoMath.HaversineDistanceM(currentCandidate.Lat, currentCandidate.Lon, hc.Lat, hc.Lon) <= 58.0)
            {
                foundCell = true;
                if (hc.Score > bestHistScore) bestHistScore = hc.Score;
                if (hc.StructuralScore > bestHistStruct) bestHistStruct = hc.StructuralScore;
                if (hc.DecayScore > bestHistDecay) bestHistDecay = hc.DecayScore;
                if (hc.OvergrowthScore > bestHistOvergrowth) bestHistOvergrowth = hc.OvergrowthScore;
            }
        }

        var hasMatchingHistCand = histRes.Candidates.Any(c =>
            GeoMath.HaversineDistanceM(currentCandidate.Lat, currentCandidate.Lon, c.Lat, c.Lon) <= 68.0);

        // Case 1: Progressive structural decay / roof collapse since baseline year
        if ((bestHistStruct >= 0.20 || hasMatchingHistCand) && currentCandidate.SignalDecay >= bestHistDecay + 0.12)
        {
            return (+11, $"Динамика {tagDate}: прогресс разрушений (+{Math.Round((currentCandidate.SignalDecay - bestHistDecay) * 100)}%)", true);
        }

        // Case 2: Progressive vegetation encroachment around structure
        if (currentCandidate.SignalEdges >= 0.22 && currentCandidate.SignalOvergrowth >= bestHistOvergrowth + 0.12)
        {
            return (+9, $"Динамика {tagDate}: прогресс зарастания контура", true);
        }

        // Case 3: Persistent long-term ruins already abandoned at baseline snapshot
        if (hasMatchingHistCand || (bestHistScore >= 0.36 && bestHistDecay >= 0.30))
        {
            return (+8, $"{tagDate}: многолетние руины / запустение подтверждено", true);
        }

        // Case 4: Historical baseline had no structure/decay at all -> likely fresh construction or seasonal clearing
        if (!foundCell && currentCandidate.SignalDecay < 0.44 && currentCandidate.SignalRust < 0.16)
        {
            return (-10, $"{tagDate}: свежая застройка / в архиве объект не отмечен", false);
        }

        return (0, $"{tagDate}: архивная сверка без явных изменений", false);
    }

    public static (int ConfidenceDelta, string? Note, bool Confirmed) VerifyCandidateOnAlternateSource(
        ReconCandidate primaryCandidate,
        IReadOnlyDictionary<(int tx, int ty), byte[]> altTiles,
        int minTx,
        int minTy,
        int cols,
        int rows,
        int zoom,
        ReconScanOptions baseOptions)
    {
        if (altTiles.Count == 0) return (0, null, false);

        var patches = new List<ReconTilePatch>(altTiles.Count);
        foreach (var kv in altTiles)
        {
            patches.Add(new ReconTilePatch(kv.Key.tx, kv.Key.ty, 256, 256, kv.Value));
        }

        var probeOpts = new ReconScanOptions
        {
            Profile = baseOptions.Profile,
            SatelliteSource = baseOptions.SatelliteSource,
            PreferFreshImagery = baseOptions.PreferFreshImagery,
            VerifyWithSecondarySource = false,
            ScanZoom = zoom,
            GridTilesSize = Math.Max(cols, rows),
            MinConfidence = 36,
            ExcludeKnownObjects = false,
        };

        var altRes = AnalyzeTileMosaicRect(patches, minTx, minTy, cols, rows, zoom, probeOpts);
        var hasMatchingCand = altRes.Candidates.Any(c =>
            GeoMath.HaversineDistanceM(primaryCandidate.Lat, primaryCandidate.Lon, c.Lat, c.Lon) <= 68.0);

        double bestCellNear = 0.0;
        foreach (var hc in altRes.HeatmapCells)
        {
            if (GeoMath.HaversineDistanceM(primaryCandidate.Lat, primaryCandidate.Lon, hc.Lat, hc.Lon) <= 55.0)
            {
                if (hc.Score > bestCellNear) bestCellNear = hc.Score;
            }
        }

        if (hasMatchingCand || bestCellNear >= 0.36)
        {
            return (+8, "Подтверждено вторым спутником (Google+ArcGIS)", true);
        }

        if (bestCellNear < 0.18)
        {
            return (-7, "Расхождение со вторым спутником (возможен иной сезон/облака)", false);
        }

        return (0, null, false);
    }

    public static async Task<List<OsmFeatureHint>> QueryOverpassAsync(
        double south,
        double west,
        double north,
        double east,
        HttpClient http,
        CancellationToken ct = default)
    {
        var query = BuildOverpassQuery(south, west, north, east);
        try
        {
            using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("data", query)]);
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://overpass-api.de/api/interpreter")
            {
                Content = content,
            };
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("UrbexT-Desktop", "1.0"));
            using var res = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return [];
            var json = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseOverpassJson(json);
        }
        catch
        {
            return [];
        }
    }

    public static UrbexObject CandidateToTemplateObject(ReconCandidate cand, string authorNodeId, string? cropDataUri = null)
    {
        var desc = new StringBuilder();
        desc.AppendLine($"Обнаружено спутниковым сканером (индекс заброшенности {cand.ConfidencePercent}%).");
        desc.AppendLine($"Признаки: {string.Join("; ", cand.Reasons)}.");
        desc.Append($"Расчётная площадь пятна ~{cand.EstimatedAreaM2:0} м² ({cand.EstimatedWidthM:0}×{cand.EstimatedLengthM:0} м).");
        if (cand.MlModelScore.HasValue)
        {
            desc.AppendLine();
            desc.Append($"Оценка нейросети (Stage 2 ONNX): {Math.Round(cand.MlModelScore.Value * 100)}%.");
        }
        if (!string.IsNullOrWhiteSpace(cand.TemporalNote))
        {
            desc.AppendLine();
            desc.Append(cand.TemporalNote);
        }
        if (!string.IsNullOrWhiteSpace(cand.OsmNote))
        {
            desc.AppendLine();
            desc.Append(cand.OsmNote);
        }

        var paramsList = new List<ObjectParam>
        {
            new() { Key = "Индекс заброшенности", Value = $"{cand.ConfidencePercent}%" },
            new() { Key = "Контуры / геометрия", Value = $"{Math.Round(cand.SignalEdges * 100)}%" },
            new() { Key = "Коррозия / износ", Value = $"{Math.Round(cand.SignalRust * 100)}%" },
            new() { Key = "Зарастание", Value = $"{Math.Round(cand.SignalOvergrowth * 100)}%" },
        };
        if (cand.MlModelScore.HasValue)
        {
            paramsList.Add(new ObjectParam { Key = "Stage 2 ONNX", Value = $"{Math.Round(cand.MlModelScore.Value * 100)}%" });
        }

        return new UrbexObject
        {
            Id = $"obj-{Guid.NewGuid():N}"[..14],
            Title = cand.Title,
            Category = Catalogs.Catalogs.NormalizeCategory(cand.Category),
            Subtype = "Объект из спутниковой разведки",
            Icon = cand.IconId,
            Status = "unverified",
            BuildingState = cand.SignalDecay > 0.5 ? "partially_damaged" : "abandoned_solid",
            Lat = cand.Lat,
            Lon = cand.Lon,
            ElevationM = 0,
            Description = desc.ToString(),
            AccessNotes = "Требуется полевая разведка и уточнение подходов по месту.",
            PhotoUrl = cropDataUri,
            Photos = string.IsNullOrEmpty(cropDataUri) ? null : [cropDataUri],
            SecurityLevel = "none",
            EntryDifficulty = "moderate",
            CustomParams = paramsList,
            Zone = cand.Polygon.Select(p => new GeoPoint { Lat = p.Lat, Lon = p.Lon }).ToList(),
            ZoneColor = "#DF9E43",
            ZoneStyle = "dashed",
            ZonePattern = "cross_hatch",
            ZoneHatched = true,
            AuthorNodeId = authorNodeId,
        };
    }

    public static bool IsPlaceholderTileBgra(byte[] bgra, int width = 256, int height = 256)
    {
        if (width <= 0 || height <= 0 || bgra.Length < width * height * 4) return true;
        int b0 = bgra[0], g0 = bgra[1], r0 = bgra[2];
        var maxRgb = Math.Max(r0, Math.Max(g0, b0));
        var minRgb = Math.Min(r0, Math.Min(g0, b0));
        // Synthetic "Map data not yet available" tiles use a bright flat neutral grey/cream canvas
        if (minRgb < 175 || (maxRgb - minRgb) > 16) return false;

        var total = width * height;
        var matching = 0;
        for (var i = 0; i < total; i++)
        {
            var bi = i * 4;
            if (Math.Abs(bgra[bi] - b0) <= 2 &&
                Math.Abs(bgra[bi + 1] - g0) <= 2 &&
                Math.Abs(bgra[bi + 2] - r0) <= 2)
            {
                matching++;
            }
        }
        return matching >= total * 0.86;
    }

    public static byte[] ExtractSubTileUpscaledBgra(
        byte[] parentBgra,
        int parentW,
        int parentH,
        int subX,
        int subY,
        int zoomDelta)
    {
        const int outSize = 256;
        var dst = new byte[outSize * outSize * 4];
        if (zoomDelta <= 0 || parentW <= 0 || parentH <= 0 || parentBgra.Length < parentW * parentH * 4)
            return dst;

        var scale = 1 << Math.Clamp(zoomDelta, 1, 4);
        var cropW = Math.Max(1.0, parentW / (double)scale);
        var cropH = Math.Max(1.0, parentH / (double)scale);
        var sx0 = Math.Clamp(subX, 0, scale - 1) * cropW;
        var sy0 = Math.Clamp(subY, 0, scale - 1) * cropH;
        var sxMax = Math.Min(parentW - 1.001, sx0 + cropW - 1.0);
        var syMax = Math.Min(parentH - 1.001, sy0 + cropH - 1.0);

        for (var y = 0; y < outSize; y++)
        {
            var sy = Math.Clamp(sy0 + ((y + 0.5) / scale) - 0.5, sy0, Math.Max(sy0, syMax));
            var y0 = Math.Clamp((int)Math.Floor(sy), 0, parentH - 1);
            var y1 = Math.Min(parentH - 1, y0 + 1);
            var fy = sy - y0;
            var invFy = 1.0 - fy;

            for (var x = 0; x < outSize; x++)
            {
                var sx = Math.Clamp(sx0 + ((x + 0.5) / scale) - 0.5, sx0, Math.Max(sx0, sxMax));
                var x0 = Math.Clamp((int)Math.Floor(sx), 0, parentW - 1);
                var x1 = Math.Min(parentW - 1, x0 + 1);
                var fx = sx - x0;
                var invFx = 1.0 - fx;

                var w00 = invFx * invFy;
                var w10 = fx * invFy;
                var w01 = invFx * fy;
                var w11 = fx * fy;

                var i00 = (y0 * parentW + x0) * 4;
                var i10 = (y0 * parentW + x1) * 4;
                var i01 = (y1 * parentW + x0) * 4;
                var i11 = (y1 * parentW + x1) * 4;
                var di = (y * outSize + x) * 4;

                dst[di] = (byte)Math.Clamp(Math.Round(parentBgra[i00] * w00 + parentBgra[i10] * w10 + parentBgra[i01] * w01 + parentBgra[i11] * w11), 0, 255);
                dst[di + 1] = (byte)Math.Clamp(Math.Round(parentBgra[i00 + 1] * w00 + parentBgra[i10 + 1] * w10 + parentBgra[i01 + 1] * w01 + parentBgra[i11 + 1] * w11), 0, 255);
                dst[di + 2] = (byte)Math.Clamp(Math.Round(parentBgra[i00 + 2] * w00 + parentBgra[i10 + 2] * w10 + parentBgra[i01 + 2] * w01 + parentBgra[i11 + 2] * w11), 0, 255);
                dst[di + 3] = 255;
            }
        }

        return dst;
    }
}
