using System.Buffers;
using UrbexT.Core.Geo;

namespace UrbexT.Core.Recon;

public sealed record StructuralEvidence(
    int ConfidenceDelta,
    double Rectilinearity,
    double PerimeterLoop,
    double DeadEndTrail,
    double EntranceVoid,
    List<string> Reasons);

public static class ReconStructuralVerifier
{
    private static readonly double[] PerimeterScales = [0.85, 1.0, 1.15];
    private const int TrailRayCount = 24;
    private static readonly (double Dx, double Dy)[] TrailRayDirs = BuildTrailRayDirs();
    private static readonly (int Ox, int Oy)[] PortalRingOffsets = BuildPortalRingOffsets();

    private static (double Dx, double Dy)[] BuildTrailRayDirs()
    {
        var dirs = new (double Dx, double Dy)[TrailRayCount];
        for (var k = 0; k < TrailRayCount; k++)
        {
            var th = 2.0 * Math.PI * k / TrailRayCount;
            dirs[k] = (Math.Cos(th), Math.Sin(th));
        }
        return dirs;
    }

    private static (int Ox, int Oy)[] BuildPortalRingOffsets()
    {
        var list = new List<(int Ox, int Oy)>(24);
        for (var rr = 2; rr <= 4; rr++)
        {
            for (var t = 0; t < 8; t++)
            {
                var th = t * Math.PI / 4.0;
                list.Add(((int)Math.Round(rr * Math.Cos(th)), (int)Math.Round(rr * Math.Sin(th))));
            }
        }
        return list.ToArray();
    }

    public static StructuralEvidence VerifyOnTiles(
        ReconCandidate cand,
        IReadOnlyDictionary<(int tx, int ty), byte[]> tiles,
        int minTx,
        int minTy,
        int cols,
        int rows,
        int zoom,
        string profile)
    {
        var empty = new StructuralEvidence(0, 0, 0, 0, 0, []);
        if (tiles.Count == 0 || zoom < 16) return empty;

        var mpp = 156543.03392 * Math.Cos(cand.Lat * Math.PI / 180.0) / (1 << zoom);
        var cx = (GeoMath.LonToTileX(cand.Lon, zoom) - minTx) * 256.0;
        var cy = (GeoMath.LatToTileY(cand.Lat, zoom) - minTy) * 256.0;
        var bx0 = (GeoMath.LonToTileX(cand.LonMin, zoom) - minTx) * 256.0;
        var bx1 = (GeoMath.LonToTileX(cand.LonMax, zoom) - minTx) * 256.0;
        var by0 = (GeoMath.LatToTileY(cand.LatMax, zoom) - minTy) * 256.0;
        var by1 = (GeoMath.LatToTileY(cand.LatMin, zoom) - minTy) * 256.0;
        if (bx1 < bx0) (bx0, bx1) = (bx1, bx0);
        if (by1 < by0) (by0, by1) = (by1, by0);

        var half = (int)Math.Clamp(
            Math.Max(bx1 - bx0, by1 - by0) * 0.5 + Math.Min(160.0 / Math.Max(0.2, mpp), 140.0),
            48.0,
            224.0);
        var w = half * 2;
        var h = half * 2;
        var gx0 = (int)Math.Floor(cx - half);
        var gy0 = (int)Math.Floor(cy - half);
        var total = w * h;

        var buf = ArrayPool<byte>.Shared.Rent(total * 4);
        var valid = ArrayPool<byte>.Shared.Rent(total);
        var lum = ArrayPool<float>.Shared.Rent(total);
        var cls = ArrayPool<byte>.Shared.Rent(total);
        Array.Clear(valid, 0, total);
        Array.Fill(cls, (byte)255, 0, total);

        try
        {
            var validCount = 0;
            var txStart = Math.Max(0, gx0 / 256);
            var txEnd = Math.Min(cols - 1, (gx0 + w - 1) / 256);
            var tyStart = Math.Max(0, gy0 / 256);
            var tyEnd = Math.Min(rows - 1, (gy0 + h - 1) / 256);

            for (var ty = tyStart; ty <= tyEnd; ty++)
            {
                for (var tx = txStart; tx <= txEnd; tx++)
                {
                    if (!tiles.TryGetValue((minTx + tx, minTy + ty), out var tb) || tb.Length < 256 * 256 * 4)
                        continue;

                    var x0 = Math.Max(gx0, tx * 256);
                    var x1 = Math.Min(gx0 + w, tx * 256 + 256);
                    var y0 = Math.Max(gy0, ty * 256);
                    var y1 = Math.Min(gy0 + h, ty * 256 + 256);
                    var span = x1 - x0;
                    if (span <= 0 || y1 <= y0) continue;

                    for (var py = y0; py < y1; py++)
                    {
                        var srcIdx = ((py - ty * 256) * 256 + (x0 - tx * 256)) * 4;
                        var dstPx = (py - gy0) * w + (x0 - gx0);
                        Buffer.BlockCopy(tb, srcIdx, buf, dstPx * 4, span * 4);
                        Array.Fill(valid, (byte)1, dstPx, span);
                        validCount += span;
                    }
                }
            }

            if (validCount < total * 0.55) return empty;

            for (var i = 0; i < total; i++)
            {
                if (valid[i] == 0) continue;
                var bi = i * 4;
                int b = buf[bi];
                int g = buf[bi + 1];
                int r = buf[bi + 2];
                var l = 0.299f * r + 0.587f * g + 0.114f * b;
                lum[i] = l;

                var maxRgb = Math.Max(r, Math.Max(g, b));
                var minRgb = Math.Min(r, Math.Min(g, b));
                var chroma = maxRgb - minRgb;

                if ((l >= 234f && chroma <= 20) || (l >= 196f && chroma <= 20 && b >= r + 3 && (g - b <= 6)))
                {
                    cls[i] = 5;
                    continue;
                }
                if (b >= r + 18 && b >= g + 6 && l < 92f)
                {
                    cls[i] = 4;
                    continue;
                }
                if (SatelliteAnalyzer.IsVegetationOrShadowPixel(b, g, r, l, l))
                {
                    cls[i] = 1;
                    continue;
                }

                var isVividBlue = b > r + 18 && b > g + 6 && chroma > 32 && l > 96f;
                var isVividModernRed = (r - g > 46 && r - b > 70 && chroma > 80 && l > 108f)
                    || (r - g >= 24 && r - b >= 45 && l > 148f && chroma > 45);
                var isOxidizedHue = r > g + 10 && g >= b + 10 && (r - g) <= 85 && chroma <= 122 && l <= 152f;
                if (isVividBlue || isVividModernRed || (chroma > 68 && l > 136f && !isOxidizedHue))
                {
                    cls[i] = 2;
                    continue;
                }

                var rgDiff = Math.Abs(r - g);
                var gbDiff = Math.Abs(g - b);
                var rbDiff = Math.Abs(r - b);
                var redDomG = (r - g) / Math.Max(32.0, r);
                var redDomB = (r - b) / Math.Max(32.0, r);
                var isRust = !isVividModernRed
                    && g >= b + 10
                    && ((r - g >= 18 && r - b >= 30 && g <= r * 0.76) || (redDomG >= 0.26 && redDomB >= 0.42 && r - g >= 12))
                    && chroma <= 122
                    && l is >= 32f and <= 154f
                    && (g - b) <= 38;
                var isWarmDirt = r > b + 10 && g > b + 6 && l < 185f && chroma >= 14;
                var isConcrete = !isWarmDirt && rgDiff <= 18 && gbDiff <= 18 && rbDiff <= 22 && l is >= 74f and <= 234f;
                cls[i] = (isRust || isConcrete) ? (byte)3 : (byte)0;
            }

            var lx0 = Math.Clamp((int)Math.Round(bx0 - gx0), 1, Math.Max(1, w - 4));
            var lx1 = Math.Clamp((int)Math.Round(bx1 - gx0), lx0 + 2, Math.Max(lx0 + 2, w - 2));
            var ly0 = Math.Clamp((int)Math.Round(by0 - gy0), 1, Math.Max(1, h - 4));
            var ly1 = Math.Clamp((int)Math.Round(by1 - gy0), ly0 + 2, Math.Max(ly0 + 2, h - 2));

            return VerifyWindow(cand, lum, cls, w, h, mpp, lx0, ly0, lx1, ly1, profile, zoom);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
            ArrayPool<byte>.Shared.Return(valid);
            ArrayPool<float>.Shared.Return(lum);
            ArrayPool<byte>.Shared.Return(cls);
        }
    }

    public static StructuralEvidence VerifyOnMosaic(
        ReconCandidate cand,
        float[] mosaicLum,
        byte[] mosaicClass,
        int mosaicW,
        int mosaicH,
        int boxLeftPx,
        int boxTopPx,
        int boxRightPx,
        int boxBotPx,
        double mpp,
        int zoom,
        string profile)
    {
        var empty = new StructuralEvidence(0, 0, 0, 0, 0, []);
        if (mosaicW < 24 || mosaicH < 24 || zoom < 16) return empty;
        var reqLen = (long)mosaicW * mosaicH;
        if (mosaicLum.Length < reqLen || mosaicClass.Length < reqLen)
            return empty;

        var cx = (boxLeftPx + boxRightPx) * 0.5;
        var cy = (boxTopPx + boxBotPx) * 0.5;
        var half = (int)Math.Clamp(
            Math.Max(boxRightPx - boxLeftPx, boxBotPx - boxTopPx) * 0.5 + Math.Min(160.0 / Math.Max(0.2, mpp), 140.0),
            48.0,
            224.0);

        var wx0 = Math.Max(0, (int)Math.Floor(cx - half));
        var wy0 = Math.Max(0, (int)Math.Floor(cy - half));
        var wx1 = Math.Min(mosaicW, (int)Math.Ceiling(cx + half));
        var wy1 = Math.Min(mosaicH, (int)Math.Ceiling(cy + half));
        var winW = wx1 - wx0;
        var winH = wy1 - wy0;
        if (winW < 24 || winH < 24) return empty;

        var total = winW * winH;
        var winLum = ArrayPool<float>.Shared.Rent(total);
        var winCls = ArrayPool<byte>.Shared.Rent(total);
        try
        {
            for (var y = 0; y < winH; y++)
            {
                var srcOff = (wy0 + y) * mosaicW + wx0;
                var dstOff = y * winW;
                Array.Copy(mosaicLum, srcOff, winLum, dstOff, winW);
                Array.Copy(mosaicClass, srcOff, winCls, dstOff, winW);
            }

            var lx0 = Math.Clamp(boxLeftPx - wx0, 1, Math.Max(1, winW - 4));
            var lx1 = Math.Clamp(boxRightPx - wx0, lx0 + 2, Math.Max(lx0 + 2, winW - 2));
            var ly0 = Math.Clamp(boxTopPx - wy0, 1, Math.Max(1, winH - 4));
            var ly1 = Math.Clamp(boxBotPx - wy0, ly0 + 2, Math.Max(ly0 + 2, winH - 2));

            return VerifyWindow(cand, winLum, winCls, winW, winH, mpp, lx0, ly0, lx1, ly1, profile, zoom);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(winLum);
            ArrayPool<byte>.Shared.Return(winCls);
        }
    }

    public static int ApplyDelta(int percent, int delta, int min = 8, int max = 96)
        => SatelliteAnalyzer.ApplyLogitDelta(percent, delta, min, max);

    private static StructuralEvidence VerifyWindow(
        ReconCandidate cand,
        float[] lum,
        byte[] cls,
        int w,
        int h,
        double mpp,
        int bx0,
        int by0,
        int bx1,
        int by1,
        string profile,
        int zoom)
    {
        var n = w * h;
        var mag = ArrayPool<float>.Shared.Rent(n);
        Array.Clear(mag, 0, n);

        try
        {
            const int bins180 = 36;
            const int halfBins = 18;
            Span<double> hist = stackalloc double[bins180];
            double totalW = 0;
            var edgeCount = 0;

            for (var y = 1; y < h - 1; y++)
            {
                var row = y * w;
                for (var x = 1; x < w - 1; x++)
                {
                    var i = row + x;
                    var c = cls[i];
                    if (c == 255) continue;
                    var tl = lum[i - w - 1];
                    var t = lum[i - w];
                    var tr = lum[i - w + 1];
                    var le = lum[i - 1];
                    var ri = lum[i + 1];
                    var bl = lum[i + w - 1];
                    var bo = lum[i + w];
                    var br = lum[i + w + 1];

                    var gx = (tr + 2f * ri + br) - (tl + 2f * le + bl);
                    var gy = (bl + 2f * bo + br) - (tl + 2f * t + tr);
                    var mVal = Math.Abs(gx) + Math.Abs(gy);
                    mag[i] = mVal;

                    // 1. Rotation-invariant orthogonality: compute Atan2 lazily ONLY on strong mineral/edge pixels
                    if (mVal >= 42f && c is not (1 or 4 or 5))
                    {
                        var a = Math.Atan2(gy, gx);
                        if (a < 0) a += Math.PI;
                        if (a >= Math.PI) a -= Math.PI;
                        var bin = Math.Clamp((int)(a / Math.PI * bins180), 0, bins180 - 1);
                        hist[bin] += mVal;
                        totalW += mVal;
                        edgeCount++;
                    }
                }
            }

            double rect = 0;
            double orthoBalance = 0;
            if (edgeCount >= 60 && totalW > 0)
            {
                var bestPeak = 0;
                var bestSum = -1.0;
                for (var k = 0; k < halfBins; k++)
                {
                    var pairSum = hist[k] + hist[k + halfBins];
                    if (pairSum > bestSum)
                    {
                        bestSum = pairSum;
                        bestPeak = k;
                    }
                }

                var wA = hist[(bestPeak + bins180 - 1) % bins180]
                    + hist[bestPeak]
                    + hist[(bestPeak + 1) % bins180];
                var opp = bestPeak + halfBins;
                var wB = hist[(opp - 1) % bins180]
                    + hist[opp]
                    + hist[(opp + 1) % bins180];

                rect = (wA + wB) / totalW;
                var maxSide = Math.Max(wA, wB);
                orthoBalance = maxSide > 1.0 ? Math.Clamp(Math.Min(wA, wB) / (maxSide * 0.45), 0.0, 1.0) : 0.0;
            }

            // 2. Closed 4-side perimeter across candidate bounding box at scales {0.85, 1.0, 1.15}
            double loop = 0;
            var bcx = (bx0 + bx1) / 2;
            var bcy = (by0 + by1) / 2;
            var hw = Math.Max(3, (bx1 - bx0) / 2);
            var hh = Math.Max(3, (by1 - by0) / 2);

            static double SideCov(float[] m, int width, int totalPx, int ax0, int ay0, int ax1, int ay1, bool horizontal)
            {
                int hits = 0, samples = 0;
                var steps = Math.Max(4, (horizontal ? ax1 - ax0 : ay1 - ay0) / 2);
                for (var k = 0; k <= steps; k++)
                {
                    var px = horizontal ? ax0 + (ax1 - ax0) * k / steps : ax0;
                    var py = horizontal ? ay0 : ay0 + (ay1 - ay0) * k / steps;
                    samples++;
                    float best = 0;
                    for (var oy = -1; oy <= 1; oy++)
                    {
                        for (var ox = -1; ox <= 1; ox++)
                        {
                            var idx = (py + oy) * width + px + ox;
                            if ((uint)idx < (uint)totalPx && m[idx] > best) best = m[idx];
                        }
                    }
                    if (best > 34f) hits++;
                }
                return samples > 0 ? hits / (double)samples : 0.0;
            }

            foreach (var s in PerimeterScales)
            {
                var maxRx0 = Math.Max(2, w - 7);
                var maxRy0 = Math.Max(2, h - 7);
                var rx0 = Math.Clamp(bcx - (int)(hw * s), 2, maxRx0);
                var rx1 = Math.Clamp(bcx + (int)(hw * s), rx0 + 4, Math.Max(rx0 + 4, w - 3));
                var ry0 = Math.Clamp(bcy - (int)(hh * s), 2, maxRy0);
                var ry1 = Math.Clamp(bcy + (int)(hh * s), ry0 + 4, Math.Max(ry0 + 4, h - 3));

                var cov = Math.Min(
                    Math.Min(SideCov(mag, w, n, rx0, ry0, rx1, ry0, true), SideCov(mag, w, n, rx0, ry1, rx1, ry1, true)),
                    Math.Min(SideCov(mag, w, n, rx0, ry0, rx0, ry1, false), SideCov(mag, w, n, rx1, ry0, rx1, ry1, false)));
                if (cov > loop) loop = cov;
            }

            int inside = 0, badInside = 0, vegInside = 0;
            for (var y = by0; y < by1; y++)
            {
                var row = y * w;
                for (var x = bx0; x < bx1; x++)
                {
                    var c = cls[row + x];
                    if (c == 255) continue;
                    inside++;
                    if (c is 2 or 4) badInside++;
                    else if (c == 1) vegInside++;
                }
            }

            var hasDecayGround = cand.SignalDecay >= 0.16
                || cand.SignalRust >= 0.08
                || cand.SignalOvergrowth >= 0.14
                || profile == "forest_bunker";
            if (!hasDecayGround || (inside > 0 && (badInside / (double)inside > 0.45 || vegInside / (double)inside > 0.78)))
            {
                loop *= 0.25;
            }

            // 3. Long-range (up to ~170 m) dead-end forest access trail vs through-road
            double deadEnd = 0;
            var throughRoad = false;
            if (zoom >= 17 && profile is "forest_bunker" or "all")
            {
                const int rays = TrailRayCount;
                var r0 = Math.Max(hw, hh) + 4;
                var rMax = Math.Min(Math.Min(w, h) / 2 - 2, (int)(170.0 / Math.Max(0.2, mpp)));
                if (rMax > r0 + 12)
                {
                    Span<bool> qual = stackalloc bool[rays];
                    Span<double> qualFrac = stackalloc double[rays];
                    int vegRing = 0, ringTotal = 0, qualCount = 0;

                    for (var k = 0; k < rays; k++)
                    {
                        var (dx, dy) = TrailRayDirs[k];
                        int trail = 0, gap = 0, maxGap = 0, steps = 0;

                        for (var rr = r0; rr <= rMax; rr += 2)
                        {
                            var px = (int)(bcx + dx * rr);
                            var py = (int)(bcy + dy * rr);
                            if (px < 1 || py < 1 || px >= w - 1 || py >= h - 1) break;
                            var idx = py * w + px;
                            var c = cls[idx];
                            if (c == 255) break;

                            steps++;
                            ringTotal++;
                            if (c == 1)
                            {
                                vegRing++;
                                gap += 2;
                                if (gap > maxGap) maxGap = gap;
                                continue;
                            }

                            var trailPx = c is 0 or 3 && lum[idx] is > 52f and < 208f;
                            if (trailPx)
                            {
                                trail++;
                                gap = 0;
                            }
                            else
                            {
                                gap += 2;
                                if (gap > maxGap) maxGap = gap;
                            }
                        }

                        if (steps < 8) continue;
                        var frac = trail / (double)steps;
                        qualFrac[k] = frac;
                        if (frac >= 0.45 && maxGap <= 14)
                        {
                            qual[k] = true;
                            qualCount++;
                        }
                    }

                    var forestness = ringTotal > 0 ? vegRing / (double)ringTotal : 0.0;
                    if (qualCount > 0 && forestness >= 0.50)
                    {
                        var anyOpposite = false;
                        var best = 0.0;
                        var minQual = rays;
                        var maxQual = -1;
                        for (var k = 0; k < rays; k++)
                        {
                            if (!qual[k]) continue;
                            if (qualFrac[k] > best) best = qualFrac[k];
                            if (k < minQual) minQual = k;
                            if (k > maxQual) maxQual = k;
                            for (var o = -1; o <= 1; o++)
                            {
                                if (qual[(k + rays / 2 + o + rays) % rays])
                                {
                                    anyOpposite = true;
                                }
                            }
                        }

                        throughRoad = anyOpposite;
                        if (!anyOpposite)
                        {
                            var spread = qualCount >= 3 && (maxQual - minQual) > rays / 4;
                            deadEnd = Math.Clamp(forestness * best * (spread ? 0.5 : 1.0), 0.0, 1.0);
                        }
                    }
                }
            }

            // 4. Compact dark entrance/portal void next to concrete/soil rim (strictly suppressing tree-cast shadows!)
            double voidScore = 0;
            if (zoom >= 17)
            {
                const int shadowStep = 4;
                int core = 0, adj = 0, boxArea = 0;
                for (var y = Math.Max(2, by0); y < Math.Min(h - 2, by1); y++)
                {
                    var row = y * w;
                    for (var x = Math.Max(2, bx0); x < Math.Min(w - 2, bx1); x++)
                    {
                        var idx = row + x;
                        var c = cls[idx];
                        if (c == 255) continue;
                        boxArea++;
                        if (c != 0 || lum[idx] >= 64f) continue;

                        if (x >= shadowStep && x < w - shadowStep && y >= shadowStep && y < h - shadowStep)
                        {
                            var foliageNeighbors = (cls[idx - 1] == 1 ? 1 : 0)
                                + (cls[idx + 1] == 1 ? 1 : 0)
                                + (cls[idx - w] == 1 ? 1 : 0)
                                + (cls[idx + w] == 1 ? 1 : 0)
                                + (cls[idx - 2 * w] == 1 ? 1 : 0)
                                + (cls[idx + 2 * w] == 1 ? 1 : 0)
                                + (cls[idx - 2] == 1 ? 1 : 0)
                                + (cls[idx + 2] == 1 ? 1 : 0);
                            if (foliageNeighbors >= 2)
                            {
                                var brH = cls[idx - shadowStep] == 3 && cls[idx + shadowStep] == 3
                                    && lum[idx - shadowStep] >= 92f && lum[idx + shadowStep] >= 92f;
                                var brV = cls[idx - shadowStep * w] == 3 && cls[idx + shadowStep * w] == 3
                                    && lum[idx - shadowStep * w] >= 92f && lum[idx + shadowStep * w] >= 92f;
                                if (!brH && !brV) continue;
                            }
                        }

                        var darkNb = 0;
                        for (var oy = -1; oy <= 1; oy++)
                        {
                            for (var ox = -1; ox <= 1; ox++)
                            {
                                var nIdx = (y + oy) * w + x + ox;
                                if (cls[nIdx] == 0 && lum[nIdx] < 66f) darkNb++;
                            }
                        }
                        if (darkNb < 6) continue;

                        core++;
                        var nearMineral = false;
                        for (var oi = 0; oi < PortalRingOffsets.Length; oi++)
                        {
                            var (ox, oy) = PortalRingOffsets[oi];
                            var px = x + ox;
                            var py = y + oy;
                            if (px < 0 || py < 0 || px >= w || py >= h) continue;
                            var rc = cls[py * w + px];
                            if (rc == 3 || (rc == 0 && lum[py * w + px] >= 84f))
                            {
                                nearMineral = true;
                                break;
                            }
                        }
                        if (nearMineral) adj++;
                    }
                }

                if (boxArea >= 25 && core > 0)
                {
                    voidScore = Math.Clamp(core / Math.Max(6.0, boxArea * 0.015), 0.0, 1.0) * (adj / (double)core);
                }
            }

            // 5. Fusion: calibrated mild adjustments in SatelliteAnalyzer logit units
            var reasons = new List<string>();
            var delta = 0;
            if (rect >= 0.44 && orthoBalance >= 0.35)
            {
                delta += 3;
                reasons.Add("Ортогональная геометрия контуров (инвариантно к повороту)");
            }
            if (loop >= 0.56)
            {
                delta += 5;
                reasons.Add("Замкнутый линейный периметр (стены / ограда)");
            }
            if (deadEnd >= 0.45)
            {
                delta += profile == "forest_bunker" ? 7 : 4;
                reasons.Add("Тупиковый подъезд/тропа, обрывающаяся у объекта в лесу");
            }
            if (voidScore >= 0.45)
            {
                delta += 4;
                reasons.Add("Тёмный оголовок/проём у бетонной или грунтовой кромки");
            }
            if (throughRoad && rect < 0.42 && loop < 0.45)
            {
                delta -= 4;
                reasons.Add("Сквозная просека/дорога без замкнутого контура");
            }

            delta = Math.Clamp(delta, -4, 12);
            return new StructuralEvidence(
                delta,
                Math.Round(rect, 3),
                Math.Round(loop, 3),
                Math.Round(deadEnd, 3),
                Math.Round(voidScore, 3),
                reasons);
        }
        finally
        {
            ArrayPool<float>.Shared.Return(mag);
        }
    }
}
