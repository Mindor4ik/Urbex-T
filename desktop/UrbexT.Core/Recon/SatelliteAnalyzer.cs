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
    byte[] BgraPixels);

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
    public int ScanZoom { get; set; } = 18; // 16 | 17 | 18 (18 = max satellite resolution)
    public int GridTilesSize { get; set; } = 5; // 3 | 5 | 7 | 9 | 11 | 15
    public int MinConfidence { get; set; } = 56; // 35..85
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
    public List<ReconHeatCell> HeatmapCells { get; set; } = new();
    public List<ReconCandidate> Candidates { get; set; } = new();
}

public sealed record OsmFeatureHint(
    string Name,
    double Lat,
    double Lon,
    bool IsAbandonedOrRuins,
    bool IsActiveCivicOrResidential,
    string TagSummary);

public static class SatelliteAnalyzer
{
    public const int CellSizePx = 16;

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

    private sealed class CellMetrics
    {
        public int Gx;
        public int Gy;
        public double EdgeDensity;
        public double RectilinearRatio;
        public double RustFrac;
        public double ConcreteFrac;
        public double VegFrac;
        public double DarkVoidFrac;
        public double BrightFrac;
        public double DecayScore;
        public double OvergrowthInterleave;
        public double UniformRoofPenalty;
        public double CanopyContrast;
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
        var sw = System.Diagnostics.Stopwatch.StartNew();
        const int tilePx = 256;
        var mosaicW = Math.Max(tilePx, gridTilesSize * tilePx);
        var mosaicH = Math.Max(tilePx, gridTilesSize * tilePx);
        var mosaic = new byte[mosaicW * mosaicH * 4];
        var validTiles = 0;

        foreach (var tile in tiles)
        {
            var offsetTileX = tile.TileX - minTileX;
            var offsetTileY = tile.TileY - minTileY;
            if (offsetTileX < 0 || offsetTileX >= gridTilesSize || offsetTileY < 0 || offsetTileY >= gridTilesSize)
                continue;
            if (tile.Width != tilePx || tile.Height != tilePx || tile.BgraPixels.Length < tilePx * tilePx * 4)
                continue;

            validTiles++;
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
            centerLat, centerLon, zoom, gridTilesSize, validTiles,
            options, existingObjects);
        sw.Stop();
        res.ElapsedMs = sw.ElapsedMilliseconds;
        return res;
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
            options, existingObjects);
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
        IReadOnlyList<UrbexObject>? existingObjects)
    {
        var cols = Math.Max(1, width / CellSizePx);
        var rows = Math.Max(1, height / CellSizePx);
        var grid = new CellMetrics[cols, rows];
        var isCoarseZoom = zoom <= 15;
        var isFineZoom = zoom >= 17;
        var isUltraFineZoom = zoom >= 18;

        // 1. Precompute luminance plane for fast Sobel edges & micro-perforation checks
        var lum = new float[width * height];
        for (var i = 0; i < width * height; i++)
        {
            var bi = i * 4;
            lum[i] = 0.114f * bgra[bi] + 0.587f * bgra[bi + 1] + 0.299f * bgra[bi + 2];
        }

        // 2. Per-cell spectral, structural, shadow-relief & perforation feature extraction
        for (var gy = 0; gy < rows; gy++)
        {
            for (var gx = 0; gx < cols; gx++)
            {
                var x0 = gx * CellSizePx;
                var y0 = gy * CellSizePx;
                var x1 = Math.Min(width - 1, x0 + CellSizePx);
                var y1 = Math.Min(height - 1, y0 + CellSizePx);

                double sumLum = 0, sumLum2 = 0;
                int count = 0;
                int vegCount = 0, rustCount = 0, concreteCount = 0, darkVoidCount = 0, brightCount = 0;
                int vividColorCount = 0, shadowAdjCount = 0, perforationCount = 0;
                int strongEdgeCount = 0, rectEdgeCount = 0, horizEdgeCount = 0, vertEdgeCount = 0;

                for (var y = y0; y < y1; y++)
                {
                    for (var x = x0; x < x1; x++)
                    {
                        var p = y * width + x;
                        var bi = p * 4;
                        int b = bgra[bi];
                        int g = bgra[bi + 1];
                        int r = bgra[bi + 2];
                        var l = lum[p];

                        count++;
                        sumLum += l;
                        sumLum2 += l * l;

                        var maxRgb = Math.Max(r, Math.Max(g, b));
                        var minRgb = Math.Min(r, Math.Min(g, b));
                        var chroma = maxRgb - minRgb;

                        var exg = (2 * g) - r - b;
                        var isVeg = exg > 22 && g > r + 4 && g > b + 6 && l > 30 && l < 218;
                        if (isVeg) vegCount++;

                        // Suppress vivid synthetic roofs (bright blue/cyan/magenta/high-chroma modern painted metal)
                        var isVividBlueOrCyan = b > r + 18 && b > g + 6 && chroma > 32;
                        var isVividModernRed = r - g > 48 && r - b > 75 && chroma > 85 && l > 110;
                        if (!isVeg && (isVividBlueOrCyan || isVividModernRed || (chroma > 70 && l > 125)))
                            vividColorCount++;

                        // Weathered rust / oxidized metal roof: warm brown-red, moderate chroma (avoiding vivid modern roofs)
                        if (!isVividModernRed && r - g > 12 && r - b > 24 && g >= b - 10 && chroma <= 115 && l > 36 && l < 198)
                            rustCount++;

                        var rgDiff = Math.Abs(r - g);
                        var gbDiff = Math.Abs(g - b);
                        var rbDiff = Math.Abs(r - b);
                        if (!isVeg && rgDiff <= 18 && gbDiff <= 18 && rbDiff <= 24 && l >= 84 && l <= 204)
                            concreteCount++;

                        if (l < 62 && exg < 14) darkVoidCount++;
                        if (l > 188 && rbDiff < 24 && !isVeg) brightCount++;

                        if (x > 2 && x < width - 3 && y > 2 && y < height - 3)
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
                            if (mag > (isCoarseZoom ? 105f : 122f))
                            {
                                strongEdgeCount++;
                                if (ax > 1.75f * ay)
                                {
                                    rectEdgeCount++;
                                    vertEdgeCount++;
                                }
                                else if (ay > 1.75f * ax)
                                {
                                    rectEdgeCount++;
                                    horizEdgeCount++;
                                }
                            }

                            // Directional structural shadow relief (standing walls/ruins cast shadow against sunlit slabs)
                            if (l < 64 && (lum[p + 2] > 108 || lum[p + 2 * width] > 108 || lum[p - 2 * width] > 108))
                                shadowAdjCount++;

                            // High-frequency roof perforation / collapsed bay transitions (step=3 px)
                            var hStep = Math.Abs(l - lum[p + 3]);
                            var vStep = Math.Abs(l - lum[p + 3 * width]);
                            if ((l < 68 || lum[p + 3] < 68 || lum[p + 3 * width] < 68) && (hStep > 46 || vStep > 46))
                                perforationCount++;
                        }
                    }
                }

                if (count == 0) count = 1;
                var meanL = sumLum / count;
                var variance = Math.Max(0.0, (sumLum2 / count) - meanL * meanL);
                var stdDev = Math.Sqrt(variance);

                var vegFrac = (double)vegCount / count;
                var rustFrac = (double)rustCount / count;
                var concreteFrac = (double)concreteCount / count;
                var darkFrac = (double)darkVoidCount / count;
                var brightFrac = (double)brightCount / count;
                var vividFrac = (double)vividColorCount / count;
                var edgeDenom = isCoarseZoom ? 0.34 : (isFineZoom ? 0.44 : 0.40);
                var edgeDensity = Math.Clamp(strongEdgeCount / (count * edgeDenom), 0.0, 1.0);
                var rectRatio = strongEdgeCount > 0 ? Math.Clamp((double)rectEdgeCount / strongEdgeCount, 0.0, 1.0) : 0.0;

                // Orthogonal corner balance: rewards rectangular building footprints, penalizes 1-axis straight highways
                var minAxis = Math.Min(horizEdgeCount, vertEdgeCount);
                var maxAxis = Math.Max(1, Math.Max(horizEdgeCount, vertEdgeCount));
                var cornerBalance = strongEdgeCount > 6 ? Math.Clamp((double)minAxis / (maxAxis * 0.65), 0.0, 1.0) : 0.45;
                var isLinearRoad = rectRatio > 0.72 && cornerBalance < 0.22 && rustFrac < 0.05 && vegFrac < 0.12 && perforationCount < count * 0.06;

                var shadowRelief = Math.Clamp((double)shadowAdjCount / (count * 0.14), 0.0, 1.0);
                var perfScore = Math.Clamp((double)perforationCount / (count * 0.18), 0.0, 1.0);

                // Broken/damaged roof texture: bimodal dark voids + micro-perforation + height shadows + entropy
                var voidContrast = Math.Clamp(Math.Min(darkFrac, concreteFrac + brightFrac) * 4.5, 0.0, 1.0);
                var textureScore = Math.Clamp((stdDev - 13.0) / 40.0, 0.0, 1.0);
                var decayScore = Math.Clamp(
                    voidContrast * 0.36 + perfScore * 0.30 + textureScore * 0.22 + shadowRelief * 0.12,
                    0.0, 1.0);

                // Nature reclaiming man-made contours: patchy vegetation (10%..74%) paired with concrete/rust/walls
                var vegPatchBell = vegFrac is >= 0.09 and <= 0.74
                    ? Math.Sin(Math.Clamp((vegFrac - 0.09) / 0.65, 0.0, 1.0) * Math.PI)
                    : 0.0;
                var manMadePresence = Math.Clamp(
                    concreteFrac * 1.55 + rustFrac * 1.75 + edgeDensity * rectRatio * 1.15 + shadowRelief * 0.45,
                    0.0, 1.0);
                var overgrowth = Math.Clamp(vegPatchBell * manMadePresence * 1.38, 0.0, 1.0);

                // Active / intact roof & road penalties
                var uniformRoof = stdDev < 19.5 && rustFrac < 0.04 && vegFrac < 0.06 && perfScore < 0.14 && (brightFrac + concreteFrac) > 0.42;
                var vividModernRoof = vividFrac > 0.22 && perfScore < 0.20 && rustFrac < 0.06;
                var activePenalty = (uniformRoof ? 0.26 : 0.0)
                    + (vividModernRoof ? 0.30 : 0.0)
                    + (isLinearRoad ? 0.24 : 0.0);

                var structuralCombined = Math.Clamp(
                    edgeDensity * (0.34 + 0.38 * rectRatio + 0.28 * cornerBalance) + shadowRelief * 0.14,
                    0.0, 1.0);

                grid[gx, gy] = new CellMetrics
                {
                    Gx = gx,
                    Gy = gy,
                    EdgeDensity = structuralCombined,
                    RectilinearRatio = rectRatio,
                    RustFrac = Math.Clamp(rustFrac * 2.8, 0.0, 1.0),
                    ConcreteFrac = concreteFrac,
                    VegFrac = vegFrac,
                    DarkVoidFrac = darkFrac,
                    BrightFrac = brightFrac,
                    DecayScore = decayScore,
                    OvergrowthInterleave = overgrowth,
                    UniformRoofPenalty = Math.Clamp(activePenalty, 0.0, 0.55),
                };
            }
        }

        // 3. Canopy contrast (spots hidden concrete bunkers / clearings surrounded by dense forest)
        for (var gy = 0; gy < rows; gy++)
        {
            for (var gx = 0; gx < cols; gx++)
            {
                var c = grid[gx, gy];
                double ringVegSum = 0;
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
                            ringVegSum += grid[nx, ny].VegFrac;
                            ringCount++;
                        }
                    }
                }
                var surroundVeg = ringCount > 0 ? ringVegSum / ringCount : 0.0;
                if (surroundVeg > 0.46 && (c.ConcreteFrac + c.RustFrac + c.EdgeDensity * 0.5) > 0.14)
                {
                    c.CanopyContrast = Math.Clamp((surroundVeg - c.VegFrac) * 1.65, 0.0, 1.0);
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

        // 5. 8-connected component clustering into candidate sites
        var threshold = Math.Clamp(options.MinConfidence / 100.0, 0.30, 0.90);
        var visited = new bool[cols, rows];
        var rawCandidates = new List<ReconCandidate>();
        var queue = new Queue<(int x, int y)>();

        for (var gy = 0; gy < rows; gy++)
        {
            for (var gx = 0; gx < cols; gx++)
            {
                if (visited[gx, gy] || grid[gx, gy].SmoothedScore < threshold) continue;

                var cluster = new List<CellMetrics>();
                visited[gx, gy] = true;
                queue.Enqueue((gx, gy));

                while (queue.Count > 0)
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
                                visited[nx, ny] = true;
                                queue.Enqueue((nx, ny));
                            }
                        }
                    }
                }

                // Filter out tiny isolated speckles (zoom-aware)
                var peakScore = cluster.Max(c => c.SmoothedScore);
                var minClusterCells = (options.Profile == "forest_bunker" || isCoarseZoom)
                    ? (isUltraFineZoom ? 2 : 1)
                    : (isUltraFineZoom ? 4 : (isFineZoom ? 3 : 2));
                if (cluster.Count < minClusterCells && peakScore < 0.78) continue;

                var candidate = BuildCandidateFromCluster(
                    cluster, width, height, pxToLat, pxToLon, options.Profile);

                if (options.ExcludeKnownObjects && existingObjects is { Count: > 0 })
                {
                    var tooClose = existingObjects.Any(obj =>
                        GeoMath.HaversineDistanceM(candidate.Lat, candidate.Lon, obj.Lat, obj.Lon) <= options.KnownExclusionRadiusM);
                    if (tooClose) continue;
                }

                rawCandidates.Add(candidate);
            }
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
            HeatmapCells = heatCells,
            Candidates = sorted,
        };
    }

    private static double ComputeProfileScore(CellMetrics c, string profile)
    {
        var structScore = c.EdgeDensity;
        var pureForestPenalty = c.VegFrac > 0.78 && structScore < 0.25 && c.ConcreteFrac < 0.08
            ? 0.30
            : 0.0;

        var raw = profile switch
        {
            "industrial" =>
                structScore * 0.34 +
                c.RustFrac * 0.28 +
                c.DecayScore * 0.25 +
                Math.Clamp(c.ConcreteFrac * 1.4, 0.0, 1.0) * 0.13 -
                c.UniformRoofPenalty * 0.75 -
                pureForestPenalty,

            "overgrown_ruins" =>
                c.OvergrowthInterleave * 0.42 +
                c.DecayScore * 0.26 +
                structScore * 0.18 +
                c.RustFrac * 0.14 -
                c.UniformRoofPenalty -
                pureForestPenalty * 0.75,

            "forest_bunker" =>
                c.CanopyContrast * 0.38 +
                structScore * 0.24 +
                Math.Clamp(c.ConcreteFrac * 1.7, 0.0, 1.0) * 0.20 +
                c.OvergrowthInterleave * 0.18 -
                c.UniformRoofPenalty -
                pureForestPenalty * 0.6,

            _ =>
                structScore * 0.26 +
                c.DecayScore * 0.27 +
                c.OvergrowthInterleave * 0.23 +
                c.RustFrac * 0.16 +
                c.CanopyContrast * 0.08 -
                c.UniformRoofPenalty -
                pureForestPenalty,
        };

        return Math.Clamp(raw, 0.0, 1.0);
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
            if (c.SmoothedScore > maxScore) maxScore = c.SmoothedScore;
        }

        var count = cluster.Count;
        var avgScore = weightSum / count;
        var avgEdge = sumEdge / count;
        var avgRust = sumRust / count;
        var avgOvergrowth = sumVeg / count;
        var avgDecay = sumDecay / count;
        var avgCanopy = sumCanopy / count;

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
        if (reasons.Count == 0) reasons.Add("Спектральная аномалия поверхности");

        // Confidence combines peak cell + cluster consistency + multi-signal synergy bonus
        var sizeBonus = Math.Min(0.08, count * 0.011);
        var activeSignals = (avgEdge >= 0.34 ? 1 : 0) + (avgRust >= 0.24 ? 1 : 0) + (avgOvergrowth >= 0.26 ? 1 : 0) + (avgDecay >= 0.40 ? 1 : 0);
        var synergyBonus = activeSignals >= 3 ? 0.05 : (activeSignals == 2 ? 0.02 : 0.0);
        var conf = (int)Math.Clamp(Math.Round((avgScore * 0.54 + maxScore * 0.46 + sizeBonus + synergyBonus) * 100.0), 10, 98);

        var polygon = new List<GeoPoint>
        {
            new() { Lat = Math.Round(latMax, 6), Lon = Math.Round(lonMin, 6) },
            new() { Lat = Math.Round(latMax, 6), Lon = Math.Round(lonRight, 6) },
            new() { Lat = Math.Round(latBot, 6), Lon = Math.Round(lonRight, 6) },
            new() { Lat = Math.Round(latBot, 6), Lon = Math.Round(lonMin, 6) },
        };

        return new ReconCandidate
        {
            Id = $"recon-{Guid.NewGuid():N}"[..14],
            Title = title,
            Category = category,
            IconId = iconId,
            ConfidencePercent = conf,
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
            CropW = Math.Max(32, Math.Min(side, mosaicW - cropX)),
            CropH = Math.Max(32, Math.Min(side, mosaicH - cropY)),
            Polygon = polygon,
        };
    }

    private static (string title, string category, string iconId) ClassifyCandidate(
        double edge, double rust, double overgrowth, double decay, double canopy, double areaM2, string profile)
    {
        if (profile == "forest_bunker" || (canopy >= 0.30 && areaM2 < 2400))
        {
            return ("Предп. спецобъект / оголовок в массиве", "bunker", "bunker");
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
        sb.Append("[out:json][timeout:12];(");
        sb.Append($"nwr[\"abandoned\"]({bbox});");
        sb.Append($"nwr[\"disused\"]({bbox});");
        sb.Append($"nwr[\"ruins\"]({bbox});");
        sb.Append($"nwr[\"building\"=\"ruins\"]({bbox});");
        sb.Append($"nwr[\"landuse\"=\"brownfield\"]({bbox});");
        sb.Append($"nwr[\"military\"=\"bunker\"]({bbox});");
        sb.Append($"way[\"building\"~\"apartments|school|hospital|commercial|retail\"]({bbox});");
        sb.Append(");out center tags 120;");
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

                var isAbandoned = tags.ContainsKey("abandoned")
                    || tags.ContainsKey("disused")
                    || tags.ContainsKey("ruins")
                    || (tags.TryGetValue("building", out var bVal) && bVal.Equals("ruins", StringComparison.OrdinalIgnoreCase))
                    || (tags.TryGetValue("landuse", out var lVal) && lVal.Equals("brownfield", StringComparison.OrdinalIgnoreCase))
                    || (tags.TryGetValue("military", out var mVal) && mVal.Equals("bunker", StringComparison.OrdinalIgnoreCase));

                var isActiveCivic = !isAbandoned && tags.TryGetValue("building", out var ab) &&
                    ab is "apartments" or "school" or "hospital" or "commercial" or "retail";

                var name = tags.TryGetValue("name", out var n) && !string.IsNullOrWhiteSpace(n)
                    ? n.Trim()
                    : (isAbandoned ? "Объект OSM (забр./руины)" : "Активное здание OSM");

                var summary = string.Join(", ", tags
                    .Where(kv => kv.Key is "abandoned" or "disused" or "ruins" or "building" or "landuse" or "military")
                    .Select(kv => $"{kv.Key}={kv.Value}"));

                list.Add(new OsmFeatureHint(name, lat, lon, isAbandoned, isActiveCivic, summary));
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
            OsmFeatureHint? nearestActive = null;
            double bestActDist = 55.0;

            foreach (var f in osmFeatures)
            {
                var d = GeoMath.HaversineDistanceM(cand.Lat, cand.Lon, f.Lat, f.Lon);
                if (f.IsAbandonedOrRuins && d < bestAbDist)
                {
                    bestAbDist = d;
                    nearestAbandoned = f;
                }
                else if (f.IsActiveCivicOrResidential && d < bestActDist)
                {
                    bestActDist = d;
                    nearestActive = f;
                }
            }

            if (nearestAbandoned is not null)
            {
                cand.ConfidencePercent = Math.Clamp(cand.ConfidencePercent + 18, 10, 99);
                cand.OsmBoosted = true;
                cand.OsmNote = $"OSM подтверждает ({Math.Round(bestAbDist)} м): {nearestAbandoned.Name} [{nearestAbandoned.TagSummary}]";
                if (!cand.Reasons.Contains("Подтверждено тегами OSM"))
                    cand.Reasons.Insert(0, "Подтверждено тегами OSM");
            }
            else if (nearestActive is not null)
            {
                cand.ConfidencePercent = Math.Clamp(cand.ConfidencePercent - 18, 8, 95);
                cand.OsmNote = $"OSM: рядом жилая/активная застройка ({nearestActive.TagSummary})";
            }
        }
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
        desc.AppendLine($"Обнаружено спутниковым сканером (вероятность {cand.ConfidencePercent}%).");
        desc.AppendLine($"Признаки: {string.Join("; ", cand.Reasons)}.");
        desc.Append($"Расчётная площадь пятна ~{cand.EstimatedAreaM2:0} м² ({cand.EstimatedWidthM:0}×{cand.EstimatedLengthM:0} м).");
        if (!string.IsNullOrWhiteSpace(cand.OsmNote))
        {
            desc.AppendLine();
            desc.Append(cand.OsmNote);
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
            CustomParams =
            [
                new ObjectParam { Key = "Скан-вероятность", Value = $"{cand.ConfidencePercent}%" },
                new ObjectParam { Key = "Контуры / геометрия", Value = $"{Math.Round(cand.SignalEdges * 100)}%" },
                new ObjectParam { Key = "Коррозия / износ", Value = $"{Math.Round(cand.SignalRust * 100)}%" },
                new ObjectParam { Key = "Зарастание", Value = $"{Math.Round(cand.SignalOvergrowth * 100)}%" },
            ],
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
