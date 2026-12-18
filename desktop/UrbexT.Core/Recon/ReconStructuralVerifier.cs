using UrbexT.Core.Geo;

namespace UrbexT.Core.Recon;

public sealed record StructuralEvidence(
    double Rectilinearity,
    double DeadEndTrail,
    double EntranceVoid,
    int ConfidenceDelta,
    List<string> Reasons);

/// <summary>
/// Stage 1.5 macro structural verification:
/// rotation-invariant orthogonality, single-ended dead-end forest access tracks vs through-roads,
/// and concrete-bracketed dark entrance portals (while ignoring pine shadows in foliage).
/// </summary>
public static class ReconStructuralVerifier
{
    private const int TileSize = 256;
    private const int OrientationBins = 36; // 5° per bin over [0, 180°)
    private const int HalfBins = OrientationBins / 2;

    public static int ApplyDelta(int baseConfidence, int delta) =>
        Math.Clamp(baseConfidence + delta, 8, 96);

    public static StructuralEvidence VerifyOnTiles(
        ReconCandidate candidate,
        IReadOnlyDictionary<(int, int), byte[]> tiles,
        int tx0,
        int ty0,
        int cols,
        int rows,
        int zoom,
        string profile)
    {
        if (cols <= 0 || rows <= 0 || tiles.Count == 0)
            return EmptyEvidence();

        var width = cols * TileSize;
        var height = rows * TileSize;
        var totalPx = width * height;
        var lum = new float[totalPx];
        var pClass = new byte[totalPx];

        for (var ry = 0; ry < rows; ry++)
        {
            for (var rx = 0; rx < cols; rx++)
            {
                if (!tiles.TryGetValue((tx0 + rx, ty0 + ry), out var tile) || tile.Length < TileSize * TileSize * 4)
                    continue;

                var dstX0 = rx * TileSize;
                var dstY0 = ry * TileSize;
                for (var y = 0; y < TileSize; y++)
                {
                    var dstRow = (dstY0 + y) * width + dstX0;
                    var srcRow = y * TileSize * 4;
                    for (var x = 0; x < TileSize; x++)
                    {
                        var si = srcRow + x * 4;
                        int b = tile[si];
                        int g = tile[si + 1];
                        int r = tile[si + 2];
                        var lRaw = 0.114f * b + 0.587f * g + 0.299f * r;
                        var di = dstRow + x;
                        lum[di] = lRaw;
                        pClass[di] = ClassifyPixel(b, g, r, lRaw);
                    }
                }
            }
        }

        var bx0 = (int)Math.Floor((GeoMath.LonToTileX(candidate.LonMin, zoom) - tx0) * TileSize);
        var bx1 = (int)Math.Ceiling((GeoMath.LonToTileX(candidate.LonMax, zoom) - tx0) * TileSize);
        var by0 = (int)Math.Floor((GeoMath.LatToTileY(candidate.LatMax, zoom) - ty0) * TileSize);
        var by1 = (int)Math.Ceiling((GeoMath.LatToTileY(candidate.LatMin, zoom) - ty0) * TileSize);

        bx0 = Math.Clamp(bx0, 0, width - 1);
        bx1 = Math.Clamp(bx1, bx0 + 1, width);
        by0 = Math.Clamp(by0, 0, height - 1);
        by1 = Math.Clamp(by1, by0 + 1, height);

        var centerLat = candidate.Lat;
        var lonA = GeoMath.TileXToLon(tx0, zoom);
        var lonB = GeoMath.TileXToLon(tx0 + 1.0, zoom);
        var mpp = Math.Clamp(GeoMath.HaversineDistanceM(centerLat, lonA, centerLat, lonB) / TileSize, 0.2, 12.0);

        return VerifyOnMosaic(candidate, lum, pClass, width, height, bx0, by0, bx1, by1, mpp, zoom, profile);
    }

    public static StructuralEvidence VerifyOnMosaic(
        ReconCandidate candidate,
        float[] lum,
        byte[] pClass,
        int width,
        int height,
        int bx0,
        int by0,
        int bx1,
        int by1,
        double mpp,
        int zoom,
        string profile)
    {
        if (width < 24 || height < 24 || lum.Length < width * height || pClass.Length < width * height)
            return EmptyEvidence();

        bx0 = Math.Clamp(bx0, 0, width - 1);
        bx1 = Math.Clamp(bx1, bx0 + 1, width);
        by0 = Math.Clamp(by0, 0, height - 1);
        by1 = Math.Clamp(by1, by0 + 1, height);

        var rectilinearity = ComputeRectilinearity(lum, pClass, width, height, bx0, by0, bx1, by1);
        var (deadEndTrail, isThroughRoad) = ComputeAccessTrail(lum, pClass, width, height, bx0, by0, bx1, by1, mpp);
        var entranceVoid = ComputeEntranceVoid(lum, pClass, width, height, bx0, by0, bx1, by1);

        var reasons = new List<string>(3);
        var delta = 0;
        var isForestProfile = string.Equals(profile, "forest_bunker", StringComparison.OrdinalIgnoreCase);

        if (rectilinearity >= 0.44)
        {
            delta += rectilinearity >= 0.62 ? 6 : 4;
            reasons.Add($"Ортогональный контур ({rectilinearity:0.00})");
        }

        if (deadEndTrail >= 0.45)
        {
            delta += isForestProfile ? 7 : 5;
            reasons.Add("Тупиковый подъезд в лесу");
        }

        if (entranceVoid >= 0.45)
        {
            delta += 5;
            reasons.Add("Тёмный портал / проём в бетоне");
        }

        if (isThroughRoad && rectilinearity < 0.35 && entranceVoid < 0.35)
        {
            delta -= 10;
            reasons.Add("Сквозная дорога / просека без периметра");
        }

        delta = Math.Clamp(delta, -18, 20);
        return new StructuralEvidence(
            Math.Round(rectilinearity, 3),
            Math.Round(deadEndTrail, 3),
            Math.Round(entranceVoid, 3),
            delta,
            reasons);
    }

    private static double ComputeRectilinearity(
        float[] lum,
        byte[] pClass,
        int width,
        int height,
        int bx0,
        int by0,
        int bx1,
        int by1)
    {
        var pad = 6;
        var x0 = Math.Max(1, bx0 - pad);
        var y0 = Math.Max(1, by0 - pad);
        var x1 = Math.Min(width - 2, bx1 + pad);
        var y1 = Math.Min(height - 2, by1 + pad);

        var hist = new double[OrientationBins];
        var totalEnergy = 0.0;
        var edgeCount = 0;

        for (var y = y0; y <= y1; y++)
        {
            var row = y * width;
            for (var x = x0; x <= x1; x++)
            {
                var i = row + x;
                var c = pClass[i];
                var cl = pClass[i - 1];
                var cr = pClass[i + 1];
                var cu = pClass[i - width];
                var cd = pClass[i + width];

                if (c is 4 or 5 || cl is 4 or 5 || cr is 4 or 5 || cu is 4 or 5 || cd is 4 or 5)
                    continue;
                // Require man-made surface participation so natural foliage texture doesn't look rectilinear.
                if (c != 3 && cl != 3 && cr != 3 && cu != 3 && cd != 3)
                    continue;

                var gx = (lum[i - width + 1] + 2f * lum[i + 1] + lum[i + width + 1])
                       - (lum[i - width - 1] + 2f * lum[i - 1] + lum[i + width - 1]);
                var gy = (lum[i + width - 1] + 2f * lum[i + width] + lum[i + width + 1])
                       - (lum[i - width - 1] + 2f * lum[i - width] + lum[i - width + 1]);

                var mag = Math.Sqrt(gx * gx + gy * gy);
                if (mag < 28.0) continue;

                var angle = Math.Atan2(gy, gx);
                if (angle < 0) angle += Math.PI;
                if (angle >= Math.PI) angle -= Math.PI;

                var bin = (int)Math.Floor(angle / Math.PI * OrientationBins) % OrientationBins;
                hist[bin] += mag;
                totalEnergy += mag;
                edgeCount++;
            }
        }

        if (edgeCount < 16 || totalEnergy < 1e-3)
            return 0.0;

        var bestScore = 0.0;
        for (var b = 0; b < HalfBins; b++)
        {
            var e1 = hist[(b + OrientationBins - 1) % OrientationBins] + hist[b] + hist[(b + 1) % OrientationBins];
            var o = b + HalfBins;
            var e2 = hist[(o + OrientationBins - 1) % OrientationBins] + hist[o] + hist[(o + 1) % OrientationBins];
            var pairEnergy = e1 + e2;
            var maxSide = Math.Max(e1, e2);
            if (maxSide <= 1e-6) continue;

            var balance = Math.Min(e1, e2) / maxSide;
            var score = (pairEnergy / totalEnergy) * Math.Sqrt(Math.Clamp(balance, 0.0, 1.0));
            if (score > bestScore) bestScore = score;
        }

        return Math.Clamp(bestScore, 0.0, 1.0);
    }

    private static (double DeadEndTrail, bool IsThroughRoad) ComputeAccessTrail(
        float[] lum,
        byte[] pClass,
        int width,
        int height,
        int bx0,
        int by0,
        int bx1,
        int by1,
        double mpp)
    {
        var cx = (bx0 + bx1) * 0.5;
        var cy = (by0 + by1) * 0.5;
        var halfSpan = Math.Max(bx1 - bx0, by1 - by0) * 0.5;
        var rStart = Math.Max(halfSpan + 4.0, 18.0);
        var maxRadiusToEdge = Math.Min(
            Math.Min(cx, width - 1 - cx),
            Math.Min(cy, height - 1 - cy));
        var rTarget = Math.Clamp(72.0 / Math.Max(0.2, mpp), 80.0, 190.0);
        var rEnd = Math.Min(rTarget, maxRadiusToEdge - 4.0);

        if (rEnd - rStart < 28.0)
            return (0.0, false);

        const int sectors = 16;
        var hitFrac = new double[sectors];
        var vegTotal = 0;
        var ringTotal = 0;

        for (var s = 0; s < sectors; s++)
        {
            var angle = s * (2.0 * Math.PI / sectors);
            var cosA = Math.Cos(angle);
            var sinA = Math.Sin(angle);
            var perpX = -sinA;
            var perpY = cosA;

            var steps = 0;
            var hits = 0;
            for (var r = rStart; r <= rEnd; r += 4.0)
            {
                steps++;
                var foundTrack = false;
                for (var off = -4; off <= 4; off += 2)
                {
                    var px = (int)Math.Round(cx + cosA * r + perpX * off);
                    var py = (int)Math.Round(cy + sinA * r + perpY * off);
                    if ((uint)px >= (uint)width || (uint)py >= (uint)height) continue;
                    var idx = py * width + px;
                    var cls = pClass[idx];
                    if (off == 0)
                    {
                        ringTotal++;
                        if (cls == 1) vegTotal++;
                    }
                    if (cls == 3 && lum[idx] >= 92f)
                        foundTrack = true;
                }
                if (foundTrack) hits++;
            }

            hitFrac[s] = steps > 0 ? hits / (double)steps : 0.0;
        }

        var vegAround = ringTotal > 0 ? vegTotal / (double)ringTotal : 0.0;

        var active = new bool[sectors];
        for (var s = 0; s < sectors; s++)
            active[s] = hitFrac[s] >= 0.42;

        // Find connected active angular clusters (circularly wrapping sector 15 <-> 0)
        var visited = new bool[sectors];
        var clusters = new List<(double CenterSector, double PeakFrac)>();
        for (var s = 0; s < sectors; s++)
        {
            if (!active[s] || visited[s]) continue;
            var queue = new Queue<int>();
            queue.Enqueue(s);
            visited[s] = true;
            double sumSin = 0.0, sumCos = 0.0, peak = 0.0;
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                var ang = cur * (2.0 * Math.PI / sectors);
                sumSin += Math.Sin(ang);
                sumCos += Math.Cos(ang);
                if (hitFrac[cur] > peak) peak = hitFrac[cur];

                var prev = (cur + sectors - 1) % sectors;
                var next = (cur + 1) % sectors;
                if (active[prev] && !visited[prev]) { visited[prev] = true; queue.Enqueue(prev); }
                if (active[next] && !visited[next]) { visited[next] = true; queue.Enqueue(next); }
            }
            var meanAng = Math.Atan2(sumSin, sumCos);
            if (meanAng < 0) meanAng += 2.0 * Math.PI;
            clusters.Add((meanAng * sectors / (2.0 * Math.PI), peak));
        }

        if (clusters.Count == 0 || vegAround < 0.30)
            return (0.0, false);

        if (clusters.Count == 1)
        {
            var deadEnd = Math.Clamp(0.40 + 0.60 * clusters[0].PeakFrac, 0.0, 1.0);
            return (deadEnd, false);
        }

        // Check if two active clusters exit in roughly opposite directions (through-road).
        var isOpposite = false;
        for (var i = 0; i < clusters.Count && !isOpposite; i++)
        {
            for (var j = i + 1; j < clusters.Count; j++)
            {
                var diff = Math.Abs(clusters[i].CenterSector - clusters[j].CenterSector);
                var wrapDiff = Math.Min(diff, sectors - diff);
                if (wrapDiff >= 5.0) // >= ~112.5°
                {
                    isOpposite = true;
                    break;
                }
            }
        }

        return (0.0, isOpposite);
    }

    private static double ComputeEntranceVoid(
        float[] lum,
        byte[] pClass,
        int width,
        int height,
        int bx0,
        int by0,
        int bx1,
        int by1)
    {
        var x0 = Math.Max(4, bx0);
        var y0 = Math.Max(4, by0);
        var x1 = Math.Min(width - 5, bx1);
        var y1 = Math.Min(height - 5, by1);

        var bracketedVoidPx = 0;
        for (var y = y0; y < y1; y++)
        {
            var row = y * width;
            for (var x = x0; x < x1; x++)
            {
                var i = row + x;
                if (lum[i] >= 44f) continue;
                var cls = pClass[i];
                if (cls is 1 or 4 or 5) continue;

                var hasLeft = HasConcreteRay(lum, pClass, width, height, x, y, -1, 0, 14);
                var hasRight = HasConcreteRay(lum, pClass, width, height, x, y, 1, 0, 14);
                var hasUp = HasConcreteRay(lum, pClass, width, height, x, y, 0, -1, 14);
                var hasDown = HasConcreteRay(lum, pClass, width, height, x, y, 0, 1, 14);

                var sides = (hasLeft ? 1 : 0) + (hasRight ? 1 : 0) + (hasUp ? 1 : 0) + (hasDown ? 1 : 0);
                if (sides >= 3 || (hasLeft && hasRight) || (hasUp && hasDown))
                {
                    bracketedVoidPx++;
                }
            }
        }

        if (bracketedVoidPx < 8)
            return 0.0;

        return Math.Clamp(bracketedVoidPx / 48.0, 0.0, 1.0);
    }

    private static bool HasConcreteRay(
        float[] lum,
        byte[] pClass,
        int width,
        int height,
        int x,
        int y,
        int dx,
        int dy,
        int maxDist)
    {
        for (var step = 2; step <= maxDist; step += 2)
        {
            var nx = x + dx * step;
            var ny = y + dy * step;
            if ((uint)nx >= (uint)width || (uint)ny >= (uint)height) return false;
            var ni = ny * width + nx;
            if (pClass[ni] == 3 && lum[ni] >= 95f) return true;
            if (pClass[ni] == 1) return false;
        }
        return false;
    }

    private static byte ClassifyPixel(int b, int g, int r, float lRaw)
    {
        var maxRgb = Math.Max(r, Math.Max(g, b));
        var minRgb = Math.Min(r, Math.Min(g, b));
        var chroma = maxRgb - minRgb;

        if ((lRaw >= 234f && chroma <= 20) || (lRaw >= 196f && chroma <= 20 && b >= r + 3 && (g - b <= 6)))
            return 5;
        if (b >= r + 18 && b >= g + 6 && lRaw < 92f)
            return 4;
        if (SatelliteAnalyzer.IsVegetationOrShadowPixel(b, g, r, lRaw, lRaw))
            return 1;

        var isVividBlueOrCyan = b > r + 18 && b > g + 6 && chroma > 32 && lRaw > 96f;
        var isVividModernRed = (r - g > 46 && r - b > 70 && chroma > 80 && lRaw > 108f)
            || (r - g >= 24 && r - b >= 45 && lRaw > 148f && chroma > 45);
        var isOxidizedHue = r > g + 10 && g >= b + 10 && (r - g) <= 85 && chroma <= 122 && lRaw <= 152f;
        if (isVividBlueOrCyan || isVividModernRed || (chroma > 68 && lRaw > 136f && !isOxidizedHue))
            return 2;

        var rgDiff = Math.Abs(r - g);
        var gbDiff = Math.Abs(g - b);
        var rbDiff = Math.Abs(r - b);
        var redDomG = (r - g) / Math.Max(32.0, r);
        var redDomB = (r - b) / Math.Max(32.0, r);
        var isRust = !isVividModernRed
            && g >= b + 10
            && ((r - g >= 18 && r - b >= 30 && g <= r * 0.76) || (redDomG >= 0.26 && redDomB >= 0.42 && r - g >= 12))
            && chroma <= 122
            && lRaw >= 32f && lRaw <= 154f
            && (g - b) <= 38;
        var isWarmDirt = r > b + 10 && g > b + 6 && lRaw < 185f && chroma >= 14;
        var isConcreteOrSlate = !isWarmDirt && rgDiff <= 18 && gbDiff <= 18 && rbDiff <= 22 && lRaw >= 74f && lRaw <= 234f;
        return (isRust || isConcreteOrSlate) ? (byte)3 : (byte)0;
    }

    private static StructuralEvidence EmptyEvidence() => new(0.0, 0.0, 0.0, 0, []);
}
